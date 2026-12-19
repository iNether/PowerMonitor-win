// SPDX-License-Identifier: GPL-2.0-or-later
// Outage schedules for the regions of Ukraine, and parsers for the formats they
// come in. OutageFetcher downloads; everything here is pure and tested.
// Translated from Sources/BluettiCore/OutageSources.swift on the ukraine branch.
//
// Sources, checked 05.12.2026 upstream:
// - YASNO (Kyiv city, Dnipro region): official JSON with day status, which also
//   says when emergency outages replace the schedule.
// - Poltavaoblenergo and Mykolaivoblenergo: the operators' own endpoints.
// - Everyone else: GitHub mirrors in DTEK's format, scraped from the operators'
//   sites every few minutes (OE_OUTAGE_DATA, outage-data-ua).

using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bluetti.Core;

/// <param name="Emergency">The operator's notice that emergency outages are in force.</param>
public sealed record ScheduleFetch(IReadOnlyList<DaySchedule> Days, string? Emergency = null);

public abstract record ScheduleSource
{
    public sealed record Poltava : ScheduleSource;
    public sealed record Mykolaiv : ScheduleSource;
    public sealed record Yasno(int Region, int Dso) : ScheduleSource;
    /// <summary>A JSON file in DTEK's format.</summary>
    public sealed record DtekMirror(Uri Url) : ScheduleSource;
}

/// <summary>Where a queue can be looked up by address (see AddressLookup).</summary>
public abstract record AddressSource
{
    /// <summary>YASNO (Kyiv, Dnipro): search as you type at every step; Dnipro starts with the city.</summary>
    public sealed record Yasno(int Region, int Dso, bool HasCities) : AddressSource;
    /// <summary>Lviv, Ternopil, Zakarpattia: one API platform. Lviv answers per building (one row per consumer), the others per street.</summary>
    public sealed record Poweron(Uri Base, bool ByAccounts) : AddressSource;
    public sealed record Mykolaiv : AddressSource;
    public sealed record Poltava : AddressSource;
}

/// <param name="LookupPage">Where people look up their queue on the operator's site.</param>
/// <param name="Address">Where the app can look up a queue by address; null where the operator has no such service.</param>
public sealed record OutageRegion(string Id, string Name, string OperatorName, ScheduleSource Schedule, Uri LookupPage,
    AddressSource? Address = null)
{
    /// <summary>Credit the data's source asks for, with a link.</summary>
    public (string Text, Uri Url)? Attribution => Schedule switch
    {
        ScheduleSource.DtekMirror m when m.Url.AbsolutePath.Contains("OE_OUTAGE_DATA") =>
            (Loc.Key("Schedule data: OE_OUTAGE_DATA · report a wrong schedule in t.me/OUTAGE_CHAT"), new Uri("https://t.me/OUTAGE_CHAT")),
        ScheduleSource.DtekMirror =>
            (Loc.Key("Schedule data: outage-data-ua (scraped from the DTEK site)"), new Uri("https://github.com/uapowerguardkit/outage-data-ua")),
        _ => null,
    };
}

public static class OutageSources
{
    static ScheduleSource Yaroslav(string file) =>
        new ScheduleSource.DtekMirror(new Uri($"https://raw.githubusercontent.com/yaroslav2901/OE_OUTAGE_DATA/main/data/{file}"));

    static ScheduleSource Powerguard(string file) =>
        new ScheduleSource.DtekMirror(new Uri($"https://raw.githubusercontent.com/uapowerguardkit/outage-data-ua/main/data/{file}"));

    static Uri U(string s) => new(s);

    public static readonly IReadOnlyList<OutageRegion> Regions =
    [
        new("kyiv", Loc.Key("Kyiv"), Loc.Key("DTEK Kyiv Electric Networks (YASNO)"), new ScheduleSource.Yasno(25, 902),
            U("https://yasno.ua/grafiki-vidklyuchen"), new AddressSource.Yasno(25, 902, HasCities: false)),
        new("kyiv-region", Loc.Key("Kyiv region"), Loc.Key("DTEK Kyiv Regional Electric Networks"), Powerguard("kyiv-region.json"),
            U("https://www.dtek-krem.com.ua/ua/shutdowns")),
        // The schedule comes from YASNO's service; the page people go to is DTEK Dnipro's own.
        new("dnipro", Loc.Key("Dnipro region (DTEK)"), Loc.Key("DTEK Dnipro Electric Networks (YASNO)"), new ScheduleSource.Yasno(3, 301),
            U("https://www.dtek-dnem.com.ua/ua/shutdowns"), new AddressSource.Yasno(3, 301, HasCities: true)),
        new("dnipro-cek", Loc.Key("Dnipro region (CEK)"), Loc.Key("CEK (YASNO)"), new ScheduleSource.Yasno(3, 303), U("https://www.cek.dp.ua"),
            new AddressSource.Yasno(3, 303, HasCities: true)),
        new("odesa", Loc.Key("Odesa region"), Loc.Key("DTEK Odesa Electric Networks"), Powerguard("odesa.json"),
            U("https://www.dtek-oem.com.ua/ua/shutdowns")),
        new("lviv", Loc.Key("Lviv region"), Loc.Key("Lvivoblenergo"), Yaroslav("Lvivoblenerho.json"), U("https://poweron.loe.lviv.ua"),
            new AddressSource.Poweron(U("https://power-api.loe.lviv.ua"), ByAccounts: true)),
        new("poltava", Loc.Key("Poltava region"), Loc.Key("Poltavaoblenergo"), new ScheduleSource.Poltava(),
            U("https://www.poe.pl.ua/disconnection/power-outages/"), new AddressSource.Poltava()),
        new("mykolaiv", Loc.Key("Mykolaiv region"), Loc.Key("Mykolaivoblenergo"), new ScheduleSource.Mykolaiv(), U("https://off.energy.mk.ua"),
            new AddressSource.Mykolaiv()),
        new("ternopil", Loc.Key("Ternopil region"), Loc.Key("Ternopiloblenergo"), Yaroslav("Ternopiloblenerho.json"), U("https://poweron.toe.com.ua"),
            new AddressSource.Poweron(U("https://api-poweron.toe.com.ua"), ByAccounts: false)),
        new("zakarpattia", Loc.Key("Zakarpattia region"), Loc.Key("Zakarpattiaoblenergo"), Yaroslav("Zakarpattiaoblenerho.json"),
            U("https://zakarpat.energy"),
            new AddressSource.Poweron(U("https://api-outage-zakarpat-energy.inneti.net"), ByAccounts: false)),
        new("ivano-frankivsk", Loc.Key("Ivano-Frankivsk region"), Loc.Key("Prykarpattiaoblenergo"), Yaroslav("Prykarpattiaoblenerho.json"),
            U("https://be-svitlo.oe.if.ua")),
        new("zhytomyr", Loc.Key("Zhytomyr region"), Loc.Key("Zhytomyroblenergo"), Yaroslav("Zhytomyroblenergo.json"),
            U("https://www.ztoe.com.ua/unhooking-search.php")),
        new("khmelnytskyi", Loc.Key("Khmelnytskyi region"), Loc.Key("Khmelnytskoblenergo"), Yaroslav("Khmelnytskoblenerho.json"),
            U("https://hoe.com.ua/page/pogodinni-vidkljuchennja")),
        new("rivne", Loc.Key("Rivne region"), Loc.Key("Rivneoblenergo"), Yaroslav("Rivneoblenergo.json"), U("https://www.roe.vsei.ua/disconnections")),
        new("zaporizhzhia", Loc.Key("Zaporizhzhia region"), Loc.Key("Zaporizhzhiaoblenergo"), Yaroslav("Zaporizhzhiaoblenergo.json"),
            U("https://www.zoe.com.ua/outage/")),
        new("kharkiv", Loc.Key("Kharkiv region"), Loc.Key("Kharkivoblenergo"), Yaroslav("Kharkivoblenerho.json"), U("https://www.oblenergo.kharkov.ua")),
        new("chernihiv", Loc.Key("Chernihiv region"), Loc.Key("Chernihivoblenergo"), Yaroslav("Chernihivoblenergo.json"), U("https://www.energy.cn.ua")),
        new("cherkasy", Loc.Key("Cherkasy region"), Loc.Key("Cherkasyoblenergo"), Yaroslav("Cherkasyoblenergo.json"), U("https://www.cherkasyoblenergo.com")),
    ];

    public const string DefaultRegion = "dnipro";

    public static OutageRegion? Region(string? id) => Regions.FirstOrDefault(r => r.Id == id);

    static JsonElement? Parse(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException) { return null; }
    }

    static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Number => v.GetRawText(),
                _ => null,
            }
            : null;

    static int? Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            && v.TryGetDouble(out var d) ? (int)d : null;

    static JsonElement? Obj(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    static IEnumerable<JsonElement> Array(JsonElement? e) =>
        e is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray() : [];

    static Slot[] AllOn() => Enumerable.Repeat(Slot.On, 48).ToArray();

    // MARK: DTEK format (GitHub mirrors)

    /// <summary>Each hour's value covers two half hours.</summary>
    static readonly Dictionary<string, (Slot, Slot)> DtekHalves = new()
    {
        ["yes"] = (Slot.On, Slot.On), ["no"] = (Slot.Off, Slot.Off), ["first"] = (Slot.Off, Slot.On),
        ["second"] = (Slot.On, Slot.Off), ["maybe"] = (Slot.Maybe, Slot.Maybe), ["mfirst"] = (Slot.Maybe, Slot.On),
        ["msecond"] = (Slot.On, Slot.Maybe),
    };

    /// <summary><c>{"fact":{"data":{"&lt;unix day&gt;":{"GPV1.1":{"1":"yes",…,"24":"no"}}}}, "attention":{"text":…}}</c></summary>
    public static ScheduleFetch? ParseDtekSchedule(string text)
    {
        if (Parse(text) is not { ValueKind: JsonValueKind.Object } root || Obj(root, "fact") is not { } fact) return null;
        var days = new List<DaySchedule>();
        if (Obj(fact, "data") is { } data)
        {
            foreach (var day in data.EnumerateObject())
            {
                if (!double.TryParse(day.Name, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
                        out var ts) || day.Value.ValueKind != JsonValueKind.Object) continue;
                // Most files key days by Kyiv midnight, some by UTC midnight: both fall
                // in the right Kyiv day three hours later.
                var date = Outages.KyivDay(DateTimeOffset.FromUnixTimeMilliseconds((long)((ts + 3 * 3600) * 1000)));
                var queues = new Dictionary<string, Slot[]>();
                foreach (var group in day.Value.EnumerateObject())
                {
                    if (!group.Name.StartsWith("GPV", StringComparison.Ordinal) || group.Value.ValueKind != JsonValueKind.Object) continue;
                    var slots = new List<Slot>();
                    for (var h = 1; h <= 24; h++)
                    {
                        if (Str(group.Value, h.ToString(System.Globalization.CultureInfo.InvariantCulture)) is not { } v
                            || !DtekHalves.TryGetValue(v, out var pair)) break;
                        slots.Add(pair.Item1);
                        slots.Add(pair.Item2);
                    }
                    if (slots.Count == 48) queues[group.Name[3..]] = slots.ToArray();
                }
                if (queues.Count > 0) days.Add(new DaySchedule(date, queues));
            }
        }
        var attention = Obj(root, "attention") is { } a ? Str(a, "text") : null;
        return new ScheduleFetch(days.OrderBy(d => d.Day).ToList(), attention is null ? null : EmergencyNotice(attention));
    }

    static readonly Regex[] EmergencyPatterns =
    [
        new(@"(застосов\w*|діють|діятимуть|запроваджен\w*|введен\w*)\s+(аварійн|екстрен)"),
        new(@"(аварійн|екстрен)\w*\s+відключен\w*\s+(застосов|діють|запроваджен|введен)"),
        new(@"графік\w*(\s+\S+){0,3}\s+(не діють|не застосов)"),
    ];

    /// <summary>The notice, if it says the schedules are replaced by emergency outages.</summary>
    public static string? EmergencyNotice(string text)
    {
        // Not just the words: the usual notice asks to save power "щоб уникнути
        // екстрених відключень" while the schedule applies.
        var t = text.ToLowerInvariant();
        if (!EmergencyPatterns.Any(p => p.IsMatch(t))) return null;
        var clean = Regex.Replace(Regex.Replace(text, "<[^>]+>", " "), @"\s+", " ").Trim();
        return clean.Length > 240 ? clean[..240] + "…" : clean;
    }

    // MARK: YASNO

    /// <summary><c>{"1.1":{"today":{"slots":[{"start":0,"end":60,"type":"NotPlanned"},…],"date":"…+02:00","status":"ScheduleApplies"},"tomorrow":{…}}}</c></summary>
    public static ScheduleFetch? ParseYasnoSchedule(string text)
    {
        if (Parse(text) is not { ValueKind: JsonValueKind.Object } root || !root.EnumerateObject().Any()) return null;
        var byDay = new SortedDictionary<DateTimeOffset, Dictionary<string, Slot[]>>();
        var emergency = false;
        foreach (var queue in root.EnumerateObject())
        {
            if (queue.Value.ValueKind != JsonValueKind.Object) continue;
            foreach (var key in new[] { "today", "tomorrow" })
            {
                if (Obj(queue.Value, key) is not { } d || Str(d, "date") is not { } dateText
                    || !DateTimeOffset.TryParse(dateText, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var date)) continue;
                var day = Outages.KyivDay(date);
                Dictionary<string, Slot[]> Day() => byDay.TryGetValue(day, out var q) ? q : byDay[day] = [];
                switch (Str(d, "status"))
                {
                    case "EmergencyShutdowns":
                        emergency = true;
                        break;
                    case "NoOutages":
                        Day()[queue.Name] = AllOn();
                        break;
                    case "ScheduleApplies":
                        var spans = Array(d.TryGetProperty("slots", out var s) ? s : null).Select(x =>
                            Int(x, "start") is { } a && Int(x, "end") is { } b
                                ? (a, b, Str(x, "type") switch
                                {
                                    "Definite" => Slot.Off,
                                    "Possible" or "Probable" => Slot.Maybe,
                                    _ => Slot.On,
                                })
                                : ((int, int, Slot)?)null).OfType<(int Start, int End, Slot Slot)>().ToList();
                        Day()[queue.Name] = Enumerable.Range(0, 48).Select(i =>
                        {
                            var mid = i * 30 + 15;
                            foreach (var span in spans)
                                if (span.Start <= mid && mid < span.End) return span.Slot;
                            return Slot.On;
                        }).ToArray();
                        break;
                    // anything else: waiting for the schedule
                }
            }
        }
        var days = byDay.Select(kv => new DaySchedule(kv.Key, kv.Value)).ToList();
        return new ScheduleFetch(days, emergency ? Loc.Key("The operator has switched to emergency outages; the schedule does not apply.") : null);
    }

    // MARK: Mykolaivoblenergo

    /// <summary>
    /// <c>active</c>: <c>[{"from":"…Z","series":[{"time_series_id":17,"outage_queue_id":26,"type":"OFF"}]}]</c>
    /// (only the half hours that are not on); <c>queues</c>: <c>[{"id":14,"name":"1.1"}]</c>;
    /// <c>series</c>: <c>[{"id":1,"start":"00:00:00"}]</c>.
    /// </summary>
    public static ScheduleFetch? ParseMykolaivSchedule(string active, string queues, string series)
    {
        if (Parse(active) is not { ValueKind: JsonValueKind.Array } days
            || Parse(queues) is not { ValueKind: JsonValueKind.Array } qs
            || Parse(series) is not { ValueKind: JsonValueKind.Array } ts) return null;
        var queueName = new Dictionary<int, string>();
        foreach (var q in qs.EnumerateArray())
            if (Int(q, "id") is { } id && Str(q, "name") is { } name) queueName[id] = name;
        var slotIndex = new Dictionary<int, int>();
        foreach (var t in ts.EnumerateArray())
        {
            if (Int(t, "id") is not { } id || Str(t, "start") is not { } start) continue;
            var parts = start.Split(':').Select(p => int.TryParse(p, out var i) ? i : (int?)null).OfType<int>().ToArray();
            if (parts.Length >= 2) slotIndex[id] = parts[0] * 2 + parts[1] / 30;
        }
        var output = new List<DaySchedule>();
        foreach (var d in days.EnumerateArray())
        {
            if (Str(d, "from") is not { } fromText || !DateTimeOffset.TryParse(fromText, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var from)) continue;
            var day = queueName.Values.Distinct().ToDictionary(n => n, _ => AllOn());
            foreach (var s in Array(d.TryGetProperty("series", out var se) ? se : null))
            {
                if (Int(s, "outage_queue_id") is not { } qid || !queueName.TryGetValue(qid, out var q)
                    || Int(s, "time_series_id") is not { } sid || !slotIndex.TryGetValue(sid, out var i) || i >= 48) continue;
                switch (Str(s, "type"))
                {
                    case "OFF" or "SURE_OFF": day[q][i] = Slot.Off; break;
                    case "PROBABLY_OFF": day[q][i] = Slot.Maybe; break;
                }
            }
            output.Add(new DaySchedule(Outages.KyivDay(from.AddHours(3)), day));
        }
        return output.Count == 0 ? null : new ScheduleFetch(output.OrderBy(d => d.Day).ToList());
    }

    // MARK: Poltavaoblenergo notices

    /// <summary>
    /// <c>[{"unloaddata":"05-12-2026","unloadingtypename":"ГАВ","note":"з 00:00 по 23:59",…}]</c>:
    /// emergency (ГАВ, СГАВ) entries for the day.
    /// </summary>
    public static string? ParsePoltavaEmergency(string text, DateTimeOffset day)
    {
        if (Parse(text) is not { ValueKind: JsonValueKind.Array } rows) return null;
        var date = Outages.PoltavaDateString(day);
        var hits = rows.EnumerateArray()
            .Where(r => Str(r, "unloaddata") == date && (Str(r, "unloadingtypename") ?? "").Contains("ГАВ"))
            .Select(r => string.Join(" ", new[] { Str(r, "unloadingtypename"), Str(r, "note"), Str(r, "unloadingreasonname") }.OfType<string>()))
            .ToList();
        return hits.Count == 0 ? null : string.Join("; ", hits);
    }
}
