// SPDX-License-Identifier: GPL-2.0-or-later
// EcoFlow over the internet, through EcoFlow's own developer API ("IoT open platform"):
// the station is read from EcoFlow's servers, as the phone app sees it, so it works
// away from Bluetooth range. The user makes an access key and a secret key on EcoFlow's
// developer site with the account the station is in; every request is signed with
// HMAC-SHA256 of its parameters and the secret key. Read only: the outputs aren't
// switched this way. Experimental: the fields differ by model, so a few names are tried
// for each value.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Bluetti.Core.Brands;

/// <param name="Serial">The station to read; null or empty: the first one on the account that's online.</param>
public sealed record EcoFlowCloudAccount(EcoFlowAccount.Region Region, string AccessKey, string SecretKey, string? Serial = null);

public sealed class EcoFlowCloudSource : IStationSource
{
    /// <summary>Every 10 seconds at most: the readings are what the station last sent EcoFlow, and the API is rate limited.</summary>
    public static readonly TimeSpan PollFloor = TimeSpan.FromSeconds(10);

    readonly EcoFlowCloudAccount _account;
    readonly HttpClient _http;
    readonly Func<DateTimeOffset> _now;

    public EcoFlowCloudSource(EcoFlowCloudAccount account, HttpMessageHandler? handler = null, Func<DateTimeOffset>? now = null)
    {
        _account = account;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.BaseAddress = BaseUrl(account.Region);
        _http.Timeout = TimeSpan.FromSeconds(15);
        _now = now ?? (() => DateTimeOffset.Now);
    }

    /// <summary>EcoFlow's API server for the region the account was made in.</summary>
    public static Uri BaseUrl(EcoFlowAccount.Region region) => new($"https://{EcoFlowAccount.Host(region)}.ecoflow.com/");

    public string Description => "EcoFlow over the internet";
    public TimeSpan MinInterval => PollFloor;
    public bool IsConnected { get; private set; }
    public StationInfo? Station { get; private set; }
    public bool StaysConnected => true;

    public async Task ConnectAsync(CancellationToken ct)
    {
        using var doc = await GetAsync("iot-open/sign/device/list", [], ct);
        var devices = ParseDevices(doc.RootElement);
        var wanted = _account.Serial?.Trim();
        var device = string.IsNullOrEmpty(wanted)
            ? devices.FirstOrDefault(d => d.Online) ?? devices.FirstOrDefault()
            : devices.FirstOrDefault(d => string.Equals(d.Serial, wanted, StringComparison.OrdinalIgnoreCase));
        if (device is null)
            throw new InvalidOperationException(string.IsNullOrEmpty(wanted)
                ? "No station on this EcoFlow account: the access key has to be made with the account the station is in."
                : $"No station with serial number {wanted} on this EcoFlow account.");
        if (!device.Online) throw new InvalidOperationException($"EcoFlow says the station {device.Serial} is offline: it isn't on Wi-Fi.");
        Station = new StationInfo(ModelFor(device), device.Serial, device.Name);
        IsConnected = true;
    }

    public async Task<Reading> ReadAsync(CancellationToken ct)
    {
        if (Station is not { Serial: { } serial } station) throw new InvalidOperationException("Not connected to EcoFlow.");
        using var doc = await GetAsync("iot-open/sign/device/quota/all", [("sn", serial)], ct);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("EcoFlow sent no readings for the station.");
        return Parse(station.Model, data, _now());
    }

    public string? CannotSwitch(Output output) => "the outputs can't be switched over EcoFlow's internet access";

    public Task SetOutputAsync(Output output, bool on, CancellationToken ct) =>
        throw new InvalidOperationException(CannotSwitch(output));

    /// <summary>Nothing stays open between requests.</summary>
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

    // MARK: requests

    async Task<JsonDocument> GetAsync(string path, IReadOnlyList<(string Key, string Value)> query, CancellationToken ct)
    {
        var nonce = RandomNumberGenerator.GetInt32(100000, 1000000).ToString(CultureInfo.InvariantCulture);
        var timestamp = _now().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        var url = query.Count == 0 ? path
            : path + "?" + string.Join("&", query.Select(q => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(q.Value)}"));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("accessKey", _account.AccessKey);
        request.Headers.Add("nonce", nonce);
        request.Headers.Add("timestamp", timestamp);
        request.Headers.Add("sign", Sign(query, _account.AccessKey, nonce, timestamp, _account.SecretKey));
        HttpResponseMessage answer;
        try
        {
            answer = await _http.SendAsync(request, ct);
        }
        catch (HttpRequestException e)
        {
            IsConnected = false;
            throw new InvalidOperationException($"EcoFlow's server doesn't answer: {e.Message}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            IsConnected = false;
            throw new TimeoutException("EcoFlow's server didn't answer in time.");
        }
        using (answer)
        {
            var text = await answer.Content.ReadAsStringAsync(ct);
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(text);
            }
            catch (JsonException)
            {
                IsConnected = false;
                throw new InvalidOperationException($"EcoFlow's server answered {(int)answer.StatusCode} with no readings.");
            }
            if (Code(doc.RootElement) is { } code && code != "0")
            {
                var message = doc.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                doc.Dispose();
                IsConnected = false;
                throw new InvalidOperationException(Problem(code, message));
            }
            if (!answer.IsSuccessStatusCode)
            {
                doc.Dispose();
                IsConnected = false;
                throw new InvalidOperationException($"EcoFlow's server answered {(int)answer.StatusCode}.");
            }
            return doc;
        }
    }

    static string? Code(JsonElement root) =>
        !root.TryGetProperty("code", out var c) ? null
        : c.ValueKind == JsonValueKind.String ? c.GetString()
        : c.ValueKind == JsonValueKind.Number ? c.GetRawText() : null;

    /// <summary>EcoFlow's error, in words a person can act on where the code is known.</summary>
    static string Problem(string code, string? message) => code switch
    {
        "8521" or "8524" or "8513" => "EcoFlow refused the access key or secret key: check them, and the region, in Settings.",
        "1006" => "EcoFlow doesn't give this station's readings through its developer API.",
        _ => $"EcoFlow answered with code {code}" + (string.IsNullOrWhiteSpace(message) ? "." : $": {message}"),
    };

    /// <summary>
    /// The signature: the parameters sorted by name as name=value joined with &amp;, then
    /// accessKey, nonce and timestamp in that order, HMAC-SHA256 with the secret key, in lower-case hex.
    /// </summary>
    public static string Sign(IEnumerable<(string Key, string Value)> parameters, string accessKey, string nonce, string timestamp, string secretKey)
    {
        var text = new StringBuilder();
        foreach (var (key, value) in parameters.OrderBy(p => p.Key, StringComparer.Ordinal)) text.Append(key).Append('=').Append(value).Append('&');
        text.Append("accessKey=").Append(accessKey).Append("&nonce=").Append(nonce).Append("&timestamp=").Append(timestamp);
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secretKey), Encoding.UTF8.GetBytes(text.ToString()));
        return Convert.ToHexStringLower(hash);
    }

    // MARK: answers

    public sealed record Device(string Serial, string? Name, string? Product, bool Online);

    public static List<Device> ParseDevices(JsonElement root)
    {
        var devices = new List<Device>();
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return devices;
        foreach (var d in data.EnumerateArray())
        {
            if (Text(d, "sn") is not { Length: > 0 } sn) continue;
            var online = d.TryGetProperty("online", out var o) && (o.ValueKind == JsonValueKind.True || o.ValueKind == JsonValueKind.Number && o.GetDouble() != 0);
            devices.Add(new Device(sn, Text(d, "deviceName"), Text(d, "productName"), online));
        }
        return devices;
    }

    /// <summary>The model by the serial number's prefix, as over Bluetooth, else what EcoFlow calls it.</summary>
    public static string ModelFor(Device d) =>
        EcoFlowModel.ForSerial(d.Serial)?.Name ?? d.Product ?? "EcoFlow";

    // Each value under the names different models use: the Delta Pro 3 and Delta 3 family first,
    // then the Delta 2, River 2 and Delta Pro.
    static readonly string[] SocKeys = ["cmsBattSoc", "pd.soc", "bmsMaster.soc", "bms_bmsStatus.soc", "soc"];
    static readonly string[] InKeys = ["powInSumW", "pd.wattsInSum"];
    static readonly string[] OutKeys = ["powOutSumW", "pd.wattsOutSum"];
    static readonly string[] AcInKeys = ["powGetAcIn", "inv.inputWatts"];
    static readonly string[] AcOutKeys = ["powGetAcOut", "inv.outputWatts"];
    static readonly string[] DischargeKeys = ["cmsDsgRemTime", "bmsMaster.remainTime"];
    static readonly string[] ChargeKeys = ["cmsChgRemTime"];

    /// <summary>The quota answer as a reading; throws, naming the fields it got, when there's no battery level among them.</summary>
    public static Reading Parse(string model, JsonElement data, DateTimeOffset now)
    {
        double? Find(string[] keys)
        {
            foreach (var k in keys)
                if (data.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d)) return d;
            return null;
        }
        if (Find(SocKeys) is not { } soc)
        {
            var names = data.EnumerateObject().Select(p => p.Name).Take(40).ToList();
            throw new InvalidOperationException("EcoFlow sent no battery level for this model" +
                (names.Count > 0 ? $"; its fields: {string.Join(", ", names)}" : "."));
        }
        double? totalIn = Find(InKeys), totalOut = Find(OutKeys), acIn = Find(AcInKeys), acOut = Find(AcOutKeys);
        // What isn't AC is DC (solar, the car port, USB).
        var dcIn = totalIn is { } i ? Math.Max(0, i - (acIn ?? 0)) : (double?)null;
        // With no AC figure, all of the output counts as AC.
        var dcOut = totalOut is { } o && acOut is { } ac ? Math.Max(0, o - ac) : (double?)null;
        Eta? eta = null;
        var net = (totalIn ?? 0) - (totalOut ?? 0);
        if (net < 0 && Find(DischargeKeys) is { } empty and > 0 and < 60 * 24 * 30) eta = new Eta.ToEmpty((int)Math.Round(empty));
        else if (net > 0 && Find(ChargeKeys) is { } full and > 0 and < 60 * 24 * 7) eta = new Eta.ToFull((int)Math.Round(full));
        // The Delta 2 and River 2 give one time: negative while charging.
        if (eta is null && Find(["pd.remainTime"]) is { } remain && remain != 0 && Math.Abs(remain) < 60 * 24 * 30)
            eta = remain < 0 ? new Eta.ToFull((int)Math.Round(-remain)) : net < 0 ? new Eta.ToEmpty((int)Math.Round(remain)) : null;
        return new Reading
        {
            Brand = Brand.EcoFlow,
            Model = model,
            Soc = Math.Clamp(soc, 0, 100),
            AcIn = acIn,
            DcIn = dcIn,
            AcOut = acOut ?? totalOut,
            DcOut = dcOut,
            ReportedEta = eta,
            Updated = now,
        };
    }

    static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() : null;
}
