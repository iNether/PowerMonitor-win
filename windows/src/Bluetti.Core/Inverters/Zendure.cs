// SPDX-License-Identifier: GPL-2.0-or-later
// Zendure SolarFlow (800, 800 Plus, 800 Pro, 1600 AC+, 2400 AC), read over its local
// HTTP API. New in the Windows port. The API is Zendure's zenSDK
// (github.com/Zendure/zenSDK): GET /properties/report answers
// { "sn": ..., "properties": { ... } }. It is turned on by adding HEMS in the Zendure
// app. The API can also write settings (POST /properties/write); this app never does.
//
// Properties used: electricLevel (%), solarInputPower, gridInputPower,
// outputHomePower, gridOffPower (the off-grid socket), outputPackPower (battery
// charging), packInputPower (battery discharging), all in W; remainOutTime (minutes).

using System.Text.Json;
using Bluetti.Core.Brands;

namespace Bluetti.Core.Inverters;

public sealed class ZendureClient : IInverterLink
{
    readonly HttpClient _http;
    readonly bool _ownsHttp;
    readonly Uri _report;

    ZendureClient(HttpClient http, bool ownsHttp, Uri report, StationInfo station)
    {
        _http = http;
        _ownsHttp = ownsHttp;
        _report = report;
        Station = station;
    }

    public bool IsBroken { get; private set; }
    public StationInfo Station { get; }

    public static async Task<ZendureClient> ConnectAsync(string host, int port, HttpClient? http, Action<string>? log, CancellationToken ct)
    {
        var owns = http is null;
        http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        try
        {
            var report = new UriBuilder("http", host, port, "/properties/report").Uri;
            using var doc = await GetAsync(http, report, ct);
            var station = Zendure.Identify(doc.RootElement);
            log?.Invoke($"{station.Model} answered.");
            return new ZendureClient(http, owns, report, station);
        }
        catch
        {
            if (owns) http.Dispose();
            throw;
        }
    }

    static async Task<JsonDocument> GetAsync(HttpClient http, Uri uri, CancellationToken ct)
    {
        try
        {
            using var resp = await http.GetAsync(uri, ct);
            if (!resp.IsSuccessStatusCode) throw new ModbusException($"the device answered HTTP {(int)resp.StatusCode}");
            await using var body = await resp.Content.ReadAsStreamAsync(ct);
            return await JsonDocument.ParseAsync(body, cancellationToken: ct);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ModbusException("no answer");
        }
        catch (HttpRequestException e)
        {
            throw new ModbusException(e.Message);
        }
        catch (JsonException)
        {
            throw new ModbusException("the device's answer isn't the Zendure API");
        }
    }

    public async Task<Reading> ReadAsync(CancellationToken ct)
    {
        try
        {
            using var doc = await GetAsync(_http, _report, ct);
            return Zendure.Parse(doc.RootElement, Station, DateTimeOffset.Now);
        }
        catch (ModbusException)
        {
            IsBroken = true;
            throw;
        }
    }

    public ValueTask DisposeAsync()
    {
        IsBroken = true;
        if (_ownsHttp) _http.Dispose();
        return ValueTask.CompletedTask;
    }
}

public static class Zendure
{
    public static StationInfo Identify(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("properties", out var p) || p.ValueKind != JsonValueKind.Object)
            throw new ModbusException("the device's answer isn't the Zendure API");
        var product = Text(root, "product") ?? Text(p, "product");
        var serial = Text(root, "sn");
        return new StationInfo(product is null ? "Zendure SolarFlow" : $"Zendure {product}", serial);
    }

    static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s.Trim() : null;

    static double? Num(JsonElement p, string name) =>
        p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : null;

    public static Reading Parse(JsonElement root, StationInfo station, DateTimeOffset now)
    {
        if (!root.TryGetProperty("properties", out var p) || p.ValueKind != JsonValueKind.Object)
            throw new ModbusException("the device's answer isn't the Zendure API");
        var charge = Num(p, "outputPackPower");
        var discharge = Num(p, "packInputPower");
        double? battery = charge is null && discharge is null ? null : (charge ?? 0) - (discharge ?? 0);
        var home = Num(p, "outputHomePower");
        var offGrid = Num(p, "gridOffPower");
        var grid = Num(p, "gridInputPower");
        var minutes = Num(p, "remainOutTime");
        return InverterRead.Inverter(Brand.Zendure, station, now) with
        {
            Soc = Num(p, "electricLevel") is { } soc ? InverterRead.Percent(soc) : null,
            AcIn = grid,
            DcIn = Num(p, "solarInputPower"),
            AcOut = home is null && offGrid is null ? null : (home ?? 0) + (offGrid ?? 0),
            GridWatts = grid,
            BatteryWatts = battery,
            ReportedEta = battery < 0 && minutes is > 0 and <= Reading.MaxEtaMinutes ? new Eta.ToEmpty((int)minutes) : null,
        };
    }
}
