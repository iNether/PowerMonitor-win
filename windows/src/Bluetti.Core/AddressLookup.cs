// SPDX-License-Identifier: GPL-2.0-or-later
// Looks up the outage queue of an address on the operator's own service, step by
// step (city, street, house; some operators start with a district). Ukrainian build
// only. Translated from Sources/BluettiMonitor/OutageSchedule.swift on the ukraine
// branch; the parts that read answers are pure and tested.

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bluetti.Core;

public sealed record LookupItem(string Id, string Name);

/// <summary>The queue ("4.2"), or a message why there is none.</summary>
public sealed record LookupResult(string? Queue, string? Message)
{
    public static LookupResult Found(string queue) => new(queue, null);
    public static LookupResult Fail(string message) => new(null, message);
}

/// <summary>The operator answered 404: the address isn't in its list.</summary>
public sealed class LookupNotFoundException : Exception
{
    public LookupNotFoundException() : base("Not found") { }
}

/// <summary>City → street → house (some operators add a district first) → queue.</summary>
public abstract class AddressLookup
{
    protected readonly HttpClient Http;

    protected AddressLookup(HttpClient http) => Http = http;

    /// <summary>Step names: "City", "Street", "House", "District", "Town", "Branch".</summary>
    public abstract IReadOnlyList<string> Steps { get; }

    /// <summary>Whether a step lists everything at once (filtered here) rather than searching as you type.</summary>
    public abstract bool ListsAll(int step);

    public abstract Task<IReadOnlyList<LookupItem>> OptionsAsync(int step, IReadOnlyList<LookupItem> chosen, string query, CancellationToken ct);

    public abstract Task<LookupResult> QueueAsync(IReadOnlyList<LookupItem> chosen, CancellationToken ct);

    static readonly Lazy<HttpClient> Shared = new(() =>
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PowerMonitor");
        // The search is in Ukrainian whatever the Windows language: the operators' place and
        // street names come back in Ukrainian where a service would otherwise localise them.
        http.DefaultRequestHeaders.AcceptLanguage.ParseAdd(AddressLanguage);
        return http;
    });

    /// <summary>The address search's language: Ukrainian.</summary>
    public const string AddressLanguage = "uk-UA";

    public static AddressLookup For(AddressSource source, HttpClient? http = null)
    {
        http ??= Shared.Value;
        return source switch
        {
            AddressSource.Yasno y => new YasnoLookup(http, y.Region, y.Dso, y.HasCities),
            AddressSource.Poweron p => new PoweronLookup(http, p.Base, p.ByAccounts),
            AddressSource.Mykolaiv => new MykolaivLookup(http),
            AddressSource.Poltava => new PoltavaLookup(http),
            _ => throw new NotSupportedException(source.ToString()),
        };
    }

    // MARK: HTTP

    protected async Task<string> GetAsync(string url, CancellationToken ct, bool json = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (json) request.Headers.Accept.ParseAdd("application/json");
        return await SendAsync(request, ct);
    }

    protected async Task<string> PostAsync(string url, IDictionary<string, string> form, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(FormBody(form), Encoding.UTF8) };
        request.Content.Headers.ContentType = new("application/x-www-form-urlencoded") { CharSet = "UTF-8" };
        return await SendAsync(request, ct);
    }

    async Task<string> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await Http.SendAsync(request, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) throw new LookupNotFoundException();
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct);
    }

    /// <summary>key=value pairs, everything but letters, digits and "-._~" percent-encoded, as the Mac app sends them.</summary>
    public static string FormBody(IDictionary<string, string> form) =>
        string.Join("&", form.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));

    /// <summary>The query sorted by name; null values left out.</summary>
    public static string Url(string baseUrl, IEnumerable<KeyValuePair<string, string?>> query)
    {
        var parts = query.Where(kv => kv.Value is not null).OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value!)}").ToList();
        return parts.Count == 0 ? baseUrl : $"{baseUrl}?{string.Join("&", parts)}";
    }

    // MARK: Reading answers

    static JsonElement? Parse(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException) { return null; }
    }

    /// <summary>A string, or a number as text.</summary>
    public static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Number => v.GetRawText(),
                _ => null,
            }
            : null;

    public static JsonElement? Obj(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    /// <summary>Plain arrays, or API Platform's <c>hydra:member</c>.</summary>
    public static IReadOnlyList<JsonElement> Rows(string text)
    {
        if (Parse(text) is not { } j) return [];
        if (j.ValueKind == JsonValueKind.Array) return j.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object).ToList();
        if (j.ValueKind == JsonValueKind.Object && j.TryGetProperty("hydra:member", out var m) && m.ValueKind == JsonValueKind.Array)
            return m.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object).ToList();
        return [];
    }

    public static List<LookupItem> Items(string text, string id, string name) =>
        Rows(text).Select(r => Str(r, id) is { } i && Str(r, name) is { } n ? new LookupItem(i, n) : null).OfType<LookupItem>().ToList();

    /// <summary>The items whose names contain the query, best matches first.</summary>
    public static IReadOnlyList<LookupItem> Filter(IReadOnlyList<LookupItem> items, string query)
    {
        var q = query.Trim().ToLowerInvariant();
        if (q.Length == 0) return items;
        return Ranked(items.Where(i => i.Name.ToLowerInvariant().Contains(q)).ToList(), q);
    }

    /// <summary>Exact and whole-word matches first: "Львів" before "Сороки-Львівські", "м. Дніпро" before "Верхньодніпровськ", house "10" before "110".</summary>
    public static IReadOnlyList<LookupItem> Ranked(IReadOnlyList<LookupItem> items, string query)
    {
        var q = query.Trim().ToLowerInvariant();
        if (q.Length == 0) return items;
        int Rank(string name)
        {
            var n = name.ToLowerInvariant();
            // The name without "м.", "вул." and the like, and without "(… громада)".
            var words = n.Split([' ', ',', '(', ')'], StringSplitOptions.RemoveEmptyEntries);
            if (n == q || words.Contains(q)) return 0;
            if (n.StartsWith(q, StringComparison.Ordinal) || words.Any(w => w.StartsWith(q, StringComparison.Ordinal))) return 1;
            return 2;
        }
        return items.Select((item, i) => (item, i, rank: Rank(item.Name))).OrderBy(x => x.rank).ThenBy(x => x.i)
            .Select(x => x.item).ToList();
    }

    // MARK: Pure parts of the answers (tested)

    /// <summary>YASNO's <c>{"group":"4","subgroup":"2"}</c>.</summary>
    public static LookupResult YasnoQueue(string text) =>
        Parse(text) is { ValueKind: JsonValueKind.Object } j && Str(j, "group") is { } g
            ? LookupResult.Found($"{g}.{Str(j, "subgroup") ?? "1"}")
            : LookupResult.Fail(Loc.T("No queue for this address"));

    /// <summary>The queues of one building (one per consumer): the queue if they agree, otherwise the most common one and a note.</summary>
    public static LookupResult BuildingQueue(IEnumerable<string> queues)
    {
        var valid = queues.Where(q => Regex.IsMatch(q, @"^\d+\.\d+$")).ToList();
        if (valid.Count == 0) return LookupResult.Fail(Loc.T("No queue for this building"));
        // A building with several consumers: the most common queue.
        var counts = valid.GroupBy(q => q).Select(g => (Queue: g.Key, Count: g.Count())).ToList();
        var best = counts.OrderByDescending(c => c.Count).First().Queue;
        if (counts.Count > 1)
            return LookupResult.Fail(Loc.F("Different queues in this building ({0}); most use {1}. Check yours by personal account.",
                string.Join(", ", Outages.SortQueues(counts.Select(c => c.Queue))), best));
        return LookupResult.Found(best);
    }

    /// <summary>The house numbers listed in the street's rows (<c>"buildingNames":"1, 3, 5А"</c>).</summary>
    public static IEnumerable<string> Buildings(JsonElement row) =>
        (Str(row, "buildingNames") ?? "").Split(',').Select(b => b.Trim()).Where(b => b.Length > 0);

    /// <summary>Mykolaivoblenergo: the row whose outage type is the hourly schedule (ГПВ).</summary>
    public static LookupResult MykolaivQueue(string text)
    {
        foreach (var r in Rows(text))
        {
            var type = Obj(r, "outageType") is { } t ? Str(t, "name") : null;
            if (type == "ГПВ" && (Obj(r, "outage") is { } o ? Str(o, "name") : null) is { } q) return LookupResult.Found(q);
        }
        return LookupResult.Fail(Loc.T("This house is not in the hourly schedule"));
    }

    /// <summary>Poltavaoblenergo's answer for one house.</summary>
    public static LookupResult PoltavaQueue(string text)
    {
        if (Rows(text) is not [var r, ..]) return LookupResult.Fail(Loc.T("Nothing found for this address"));
        if (Str(r, "gp_qnum_1") is { Length: > 0 } a && Str(r, "gp_qnum_2") is { Length: > 0 } b) return LookupResult.Found($"{a}.{b}");
        var message = Regex.Replace(Str(r, "fn_accident_message") ?? "", "<[^>]+>", " ").Trim();
        if (message.Contains("декілька підключень"))
            return LookupResult.Fail(Loc.T("This address has several connections with different queues. Check yours by personal account on poe.pl.ua."));
        return LookupResult.Fail(message.Length == 0 ? Loc.T("No queue for this address") : message);
    }
}

/// <summary>YASNO (Kyiv, Dnipro): search as you type at every step.</summary>
sealed class YasnoLookup(HttpClient http, int region, int dso, bool hasCities) : AddressLookup(http)
{
    const string Base = "https://app.yasno.ua/api/blackout-service/public/shutdowns/addresses/v2";

    public override IReadOnlyList<string> Steps => hasCities ? [Loc.Key("City"), Loc.Key("Street"), Loc.Key("House")] : [Loc.Key("Street"), Loc.Key("House")];
    public override bool ListsAll(int step) => false;

    Dictionary<string, string?> Params(IReadOnlyList<LookupItem> chosen)
    {
        var p = new Dictionary<string, string?> { ["regionId"] = region.ToString(), ["dsoId"] = dso.ToString() };
        var offset = hasCities ? 1 : 0;
        if (hasCities && chosen.Count > 0) p["cityId"] = chosen[0].Id;
        if (chosen.Count > offset) p["streetId"] = chosen[offset].Id;
        if (chosen.Count > offset + 1) p["houseId"] = chosen[offset + 1].Id;
        return p;
    }

    public override async Task<IReadOnlyList<LookupItem>> OptionsAsync(int step, IReadOnlyList<LookupItem> chosen, string query, CancellationToken ct)
    {
        if (query.Length == 0) return [];
        var kind = Steps[step] switch { "City" => "cities", "Street" => "streets", _ => "houses" };
        var p = Params(chosen);
        p["query"] = query;
        return Ranked(Items(await GetAsync(Url($"{Base}/{kind}", p), ct), "id", "value"), query);
    }

    public override async Task<LookupResult> QueueAsync(IReadOnlyList<LookupItem> chosen, CancellationToken ct)
    {
        try { return YasnoQueue(await GetAsync(Url($"{Base}/group", Params(chosen)), ct)); }
        catch (LookupNotFoundException) { return LookupResult.Fail(Loc.T("This address is not in the operator's list")); }
    }
}

/// <summary>
/// Lviv, Ternopil, Zakarpattia: one API platform. Lviv answers per building (one row
/// per consumer), the others per street (buildings listed in a row).
/// </summary>
sealed class PoweronLookup(HttpClient http, Uri baseUri, bool byAccounts) : AddressLookup(http)
{
    IReadOnlyList<JsonElement> _streetRows = [];

    public override IReadOnlyList<string> Steps => [Loc.Key("City"), Loc.Key("Street"), Loc.Key("House")];
    public override bool ListsAll(int step) => step == 2 && !byAccounts;

    string Api(string path, Dictionary<string, string?> q) => Url(new Uri(baseUri, $"api/{path}").AbsoluteUri, q);

    public override async Task<IReadOnlyList<LookupItem>> OptionsAsync(int step, IReadOnlyList<LookupItem> chosen, string query, CancellationToken ct)
    {
        switch (step)
        {
            case 0:
            {
                if (query.Length < 2) return [];
                var rows = Rows(await GetAsync(Api("pw_cities", new() { ["pagination"] = "false", ["name"] = query }), ct, json: true));
                var found = rows.Select(r =>
                {
                    if (Str(r, "id") is not { } id || Str(r, "name") is not { } name) return null;
                    var otg = Obj(r, "otg") is { } o ? Str(o, "name") : null;
                    return new LookupItem(id, otg is null ? name : $"{name} ({otg} громада)");
                }).OfType<LookupItem>().ToList();
                return Ranked(found, query);
            }
            case 1:
                if (query.Length < 2) return [];
                return Ranked(Items(await GetAsync(Api("pw_streets", new()
                    { ["pagination"] = "false", ["city.id"] = chosen[0].Id, ["name"] = query }), ct, json: true), "id", "name"), query);
            default:
            {
                if (byAccounts)
                {
                    // Any house number: checked when asking for the queue.
                    var q = query.Trim();
                    return q.Length == 0 ? [] : [new LookupItem(q, q)];
                }
                var street = _streetRows.Count > 0 && Obj(_streetRows[0], "street") is { } s ? Str(s, "id") : null;
                if (_streetRows.Count == 0 || street != chosen[1].Id)
                    _streetRows = Rows(await GetAsync(Api("pw_address_queues", new()
                        { ["city.id"] = chosen[0].Id, ["street.id"] = chosen[1].Id }), ct, json: true));
                var houses = _streetRows.SelectMany(Buildings).Distinct().Select(h => new LookupItem(h, h)).ToList();
                return Filter(houses, query);
            }
        }
    }

    public override async Task<LookupResult> QueueAsync(IReadOnlyList<LookupItem> chosen, CancellationToken ct)
    {
        var house = chosen[2].Id;
        IEnumerable<string> queues;
        if (byAccounts)
        {
            var found = Rows(await GetAsync(Api("pw_accounts", new()
            {
                ["pagination"] = "false", ["city.id"] = chosen[0].Id, ["street.id"] = chosen[1].Id, ["buildingName"] = house,
            }), ct, json: true));
            if (found.Count == 0) return LookupResult.Fail(Loc.F("No house {0} on this street in the operator's list", house));
            queues = found.Select(r => Str(r, "chergGpv")).OfType<string>();
        }
        else
        {
            queues = _streetRows.Where(r => Buildings(r).Contains(house)).Select(r => Str(r, "chergGpv")).OfType<string>();
        }
        return BuildingQueue(queues);
    }
}

/// <summary>Mykolaivoblenergo: district → town → street → house, each a full list.</summary>
sealed class MykolaivLookup(HttpClient http) : AddressLookup(http)
{
    const string Base = "https://off.energy.mk.ua/api/addr";
    readonly Dictionary<string, List<LookupItem>> _cache = [];

    public override IReadOnlyList<string> Steps => [Loc.Key("District"), Loc.Key("Town"), Loc.Key("Street"), Loc.Key("House")];
    public override bool ListsAll(int step) => true;

    public override async Task<IReadOnlyList<LookupItem>> OptionsAsync(int step, IReadOnlyList<LookupItem> chosen, string query, CancellationToken ct)
    {
        var (path, id, name) = step switch
        {
            0 => ("filii", "idfilial", "fullname"),
            1 => ($"filii/{chosen[0].Id}/ns", "idnaspunkt", "naznaspunkt"),
            2 => ($"ns/{chosen[1].Id}/street", "idstreet", "nazstreet"),
            _ => ($"street/{chosen[2].Id}/dom", "iddom", "nazdom"),
        };
        if (!_cache.TryGetValue(path, out var items))
            _cache[path] = items = Items(await GetAsync($"{Base}/{path}", ct), id, name);
        return Filter(items, query);
    }

    public override async Task<LookupResult> QueueAsync(IReadOnlyList<LookupItem> chosen, CancellationToken ct) =>
        MykolaivQueue(await GetAsync($"{Base}/dom/{chosen[3].Id}/outage-queue", ct));
}

/// <summary>Poltavaoblenergo: branch → town → street → house, each a full list.</summary>
sealed class PoltavaLookup(HttpClient http) : AddressLookup(http)
{
    const string Base = "https://www.poe.pl.ua/customs";
    readonly Dictionary<string, List<LookupItem>> _cache = [];

    /// <summary>The branches are only in the form on the site's home page: a copy from December 2026, as in the Mac app.</summary>
    static readonly (string Id, string Name)[] Branches =
    [
        ("102", "Великокохнівська дільниця"), ("103", "Гадяцька дільниця"), ("104", "Глобинська дільниця"),
        ("112", "Горішньоплавнівська дільниця"), ("105", "Гребінківська дільниця"), ("106", "Диканська дільниця"),
        ("108", "Зінківська дільниця"), ("109", "Карлівська дільниця"), ("110", "Кобеляцька дільниця"),
        ("111", "Козельщинська дільниця"), ("113", "Котелевська дільниця"), ("114", "Красногорівська дільниця"),
        ("115", "Кременчуцька об'єднана філія"), ("116", "Лохвицька дільниця"), ("117", "Лубенська об'єднана філія"),
        ("118", "Машівська дільниця"), ("119", "Миргородська об'єднана філія"), ("120", "Новосанжарська дільниця"),
        ("121", "Оржицька дільниця"), ("122", "Пирятинська дільниця"),
        ("131", "Полтавська дільниця районних електромереж"), ("123", "Полтавська об'єднана філія"),
        ("124", "Решетилівська дільниця"), ("125", "Семенівська дільниця"), ("126", "Хорольська дільниця"),
        ("127", "Чорнухинська дільниця"), ("128", "Чутівська дільниця"), ("129", "Шишацька дільниця"),
    ];

    /// <summary>Ukrainian letters as they are, like the Mac app's JSONSerialization.</summary>
    static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public override IReadOnlyList<string> Steps => [Loc.Key("Branch"), Loc.Key("Town"), Loc.Key("Street"), Loc.Key("House")];
    public override bool ListsAll(int step) => true;

    public override async Task<IReadOnlyList<LookupItem>> OptionsAsync(int step, IReadOnlyList<LookupItem> chosen, string query, CancellationToken ct)
    {
        var key = $"{step}|{string.Join("|", chosen.Take(step).Select(c => c.Id))}";
        if (!_cache.TryGetValue(key, out var items)) _cache[key] = items = await LoadAsync(step, chosen, ct);
        return Filter(items, query);
    }

    async Task<List<LookupItem>> LoadAsync(int step, IReadOnlyList<LookupItem> chosen, CancellationToken ct)
    {
        if (step == 0) return Branches.Select(b => new LookupItem(b.Id, b.Name)).ToList();
        var type = new[] { "", "city", "street", "building" }[step];
        var request = new Dictionary<string, string>
        {
            ["operation_type"] = type, ["filial_id"] = chosen[0].Id,
            ["city_id"] = step >= 2 ? chosen[1].Id : "", ["street_id"] = step >= 3 ? chosen[2].Id : "",
        };
        var text = await PostAsync($"{Base}/search-disconnection-cabinet.php",
            new Dictionary<string, string> { ["disconn"] = JsonSerializer.Serialize(request, Plain) }, ct);
        // Houses come with running numbers as ids; the name is what the result needs.
        return Items(text, step == 3 ? "instance_name" : "instance_id", "instance_name");
    }

    public override async Task<LookupResult> QueueAsync(IReadOnlyList<LookupItem> chosen, CancellationToken ct)
    {
        var request = new Dictionary<string, string> { ["cityid"] = chosen[1].Id, ["streerid"] = chosen[2].Id, ["house"] = chosen[3].Name };
        return PoltavaQueue(await PostAsync($"{Base}/disconnectinforesult-cabinet.php",
            new Dictionary<string, string> { ["disconn"] = JsonSerializer.Serialize(request, Plain) }, ct));
    }
}
