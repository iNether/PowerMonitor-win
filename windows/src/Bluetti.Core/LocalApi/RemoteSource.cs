// SPDX-License-Identifier: GPL-2.0-or-later
// "Another Power Monitor": reads the station that Power Monitor on another PC of the home
// network reads, through that PC's local API (Settings > Other apps > Local API, with
// "Allow from the home network" on, which needs its token). New in 1.2. The outputs can be
// switched from here only when that PC allows remote control.

using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Bluetti.Core.Brands;

namespace Bluetti.Core.LocalApi;

/// <summary>Where the other Power Monitor's API answers.</summary>
public sealed record RemoteAddress(string Host, int Port, string Token)
{
    public Uri Base => new($"http://{(Host.Contains(':') && !Host.StartsWith('[') ? $"[{Host}]" : Host)}:{Port}/");
}

public sealed class RemoteSource : IStationSource
{
    /// <summary>Every 2 seconds at most: the other PC reads the station itself, mostly every 3.</summary>
    public static readonly TimeSpan PollFloor = TimeSpan.FromSeconds(2);
    /// <summary>The history the API gives at most, in minutes: a day.</summary>
    public const int HistoryMinutes = 24 * 60;

    readonly RemoteAddress _address;
    readonly HttpClient _http;
    bool _remoteControl;
    IReadOnlySet<Output> _switchable = new HashSet<Output>();

    public RemoteSource(RemoteAddress address, HttpMessageHandler? handler = null)
    {
        _address = address;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.BaseAddress = address.Base;
        _http.Timeout = TimeSpan.FromSeconds(10);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", address.Token);
    }

    public string Description => $"Power Monitor at {_address.Host}";
    public TimeSpan MinInterval => PollFloor;
    public bool IsConnected { get; private set; }
    public StationInfo? Station { get; private set; }
    public bool StaysConnected => true;

    /// <summary>Reads the status once: the other PC answers, takes the token and has a station.</summary>
    public Task ConnectAsync(CancellationToken ct) => ReadAsync(ct);

    public async Task<Reading> ReadAsync(CancellationToken ct)
    {
        using var doc = await GetAsync("api/v1/status", ct);
        var root = doc.RootElement;
        var (reading, station, remoteControl) = Parse(root);
        _remoteControl = remoteControl;
        _switchable = reading.CanSwitch;
        Station = station;
        IsConnected = true;
        return reading;
    }

    /// <summary>The other PC's history, oldest first: minute averages of the last day.</summary>
    public async Task<List<HistoryPoint>> HistoryAsync(CancellationToken ct)
    {
        using var doc = await GetAsync($"api/v1/history?minutes={HistoryMinutes}", ct);
        return ParseHistory(doc.RootElement);
    }

    public string? CannotSwitch(Output output) =>
        !_remoteControl ? "Allow remote control is off in Power Monitor on the other PC"
        : !_switchable.Contains(output) ? "the station can't switch this output"
        : null;

    public async Task SetOutputAsync(Output output, bool on, CancellationToken ct)
    {
        using var body = new StringContent(on ? """{"on":true}""" : """{"on":false}""", Encoding.UTF8, "application/json");
        using var answer = await _http.PostAsync(output == Output.Ac ? "api/v1/outputs/ac" : "api/v1/outputs/dc", body, ct);
        if (!answer.IsSuccessStatusCode) throw new InvalidOperationException(await ProblemAsync(answer, ct));
    }

    public Task CloseAsync()
    {
        IsConnected = false;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _http.Dispose();
        return ValueTask.CompletedTask;
    }

    async Task<JsonDocument> GetAsync(string path, CancellationToken ct)
    {
        HttpResponseMessage answer;
        try
        {
            answer = await _http.GetAsync(path, ct);
        }
        catch (HttpRequestException e)
        {
            IsConnected = false;
            throw new InvalidOperationException($"Power Monitor at {_address.Host} doesn't answer: {e.Message}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            IsConnected = false;
            throw new TimeoutException($"Power Monitor at {_address.Host} didn't answer in time.");
        }
        using (answer)
        {
            if (!answer.IsSuccessStatusCode)
            {
                IsConnected = false;
                throw new InvalidOperationException(await ProblemAsync(answer, ct));
            }
            var text = await answer.Content.ReadAsStringAsync(ct);
            try
            {
                return JsonDocument.Parse(text);
            }
            catch (JsonException)
            {
                IsConnected = false;
                throw new InvalidOperationException($"The answer from {_address.Host} isn't Power Monitor's.");
            }
        }
    }

    async Task<string> ProblemAsync(HttpResponseMessage answer, CancellationToken ct)
    {
        if (answer.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            return "The other Power Monitor refused the token. Copy it again from its Settings.";
        try
        {
            using var doc = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("message", out var m) && m.GetString() is { Length: > 0 } message) return message;
        }
        catch (JsonException) { }
        return $"Power Monitor at {_address.Host} answered {(int)answer.StatusCode}.";
    }

    /// <summary>The status answer as a reading, the station, and whether that PC allows remote control.</summary>
    public static (Reading Reading, StationInfo Station, bool RemoteControl) Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out _))
            throw new InvalidOperationException("The answer isn't Power Monitor's.");
        if (!Bool(root, "connected"))
            throw new InvalidOperationException("The other Power Monitor isn't connected to its station" +
                (Text(root, "problem") is { } p ? $": {p}" : "."));
        if (!root.TryGetProperty("device", out var device) || device.ValueKind != JsonValueKind.Object || Text(device, "model") is not { } model)
            throw new InvalidOperationException("The other Power Monitor hasn't read its station yet.");
        var brandName = Text(device, "brand");
        var brand = Enum.GetValues<Brand>().FirstOrDefault(b => b.DisplayName().Equals(brandName, StringComparison.OrdinalIgnoreCase));
        var kind = Text(device, "kind");
        var id = Text(device, "id");

        var battery = Obj(root, "battery");
        var input = Obj(root, "input");
        var output = Obj(root, "output");
        var grid = Obj(root, "grid");
        var outputs = Obj(root, "outputs");
        var remoteControl = Bool(root, "remoteControl");
        var acIn = Num(input, "acWatts");
        var acOut = Num(output, "acWatts");
        var switchable = new HashSet<Output>();
        bool? On(string name, Output o)
        {
            if (outputs is not { } all || !all.TryGetProperty(name, out var x) || x.ValueKind != JsonValueKind.Object) return null;
            if (Bool(x, "switchable")) switchable.Add(o);
            return x.TryGetProperty("on", out var on) && on.ValueKind is JsonValueKind.True or JsonValueKind.False ? on.GetBoolean() : null;
        }
        var acOn = On("ac", Output.Ac);
        var dcOn = On("dc", Output.Dc);
        var minutes = Num(battery, "estimateMinutes") is { } m ? (int)m : 0;
        Eta? eta = Text(battery, "estimate") switch
        {
            "toFull" when minutes > 0 => new Eta.ToFull(minutes),
            "toEmpty" when minutes > 0 => new Eta.ToEmpty(minutes),
            "charged" => new Eta.Charged(),
            _ => null,
        };
        var reading = new Reading
        {
            Brand = brand,
            Model = model,
            Updated = Time(root, "updated") ?? DateTimeOffset.Now,
            Soc = Num(battery, "percent"),
            AcIn = acIn,
            DcIn = Num(input, "dcWatts"),
            AcOut = acOut,
            DcOut = Num(output, "dcWatts"),
            GridVoltage = Num(grid, "volts"),
            GridWatts = Num(grid, "watts"),
            // Without AC power on both sides, the battery's own watts are all there is to go by.
            BatteryWatts = acIn is null || acOut is null ? Num(battery, "watts") : null,
            BatteryVolts = Num(battery, "volts"),
            BatteryAmps = Num(battery, "amps"),
            ReportedCapacityWh = Num(battery, "capacityWh"),
            ReportedEta = eta,
            AcOn = acOn,
            DcOn = dcOn,
            CanSwitch = switchable,
            IsInverter = kind == "inverter",
            IsBattery = kind == "battery",
        };
        var station = new StationInfo(model, id is null ? null : "pm-" + id, Text(device, "name"));
        return (reading, station, remoteControl);
    }

    public static List<HistoryPoint> ParseHistory(JsonElement root)
    {
        var points = new List<HistoryPoint>();
        if (!root.TryGetProperty("points", out var all) || all.ValueKind != JsonValueKind.Array) return points;
        foreach (var p in all.EnumerateArray())
        {
            if (Time(p, "time") is not { } t || Num(p, "inputWatts") is not { } i || Num(p, "outputWatts") is not { } o) continue;
            points.Add(new HistoryPoint(t.ToUnixTimeMilliseconds() / 1000.0, i, o, Num(p, "percent") ?? double.NaN));
        }
        return points;
    }

    static JsonElement? Obj(JsonElement e, string name) =>
        e.TryGetProperty(name, out var x) && x.ValueKind == JsonValueKind.Object ? x : null;

    static double? Num(JsonElement? e, string name) =>
        e is { } o && o.TryGetProperty(name, out var x) && x.ValueKind == JsonValueKind.Number && x.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;

    static string? Text(JsonElement? e, string name) =>
        e is { } o && o.TryGetProperty(name, out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() : null;

    static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var x) && x.ValueKind == JsonValueKind.True;

    static DateTimeOffset? Time(JsonElement e, string name) =>
        Text(e, name) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : null;
}
