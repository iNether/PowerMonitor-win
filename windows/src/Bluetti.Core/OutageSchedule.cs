// SPDX-License-Identifier: GPL-2.0-or-later
// Downloads outage schedules (OutageFetcher) and keeps the days downloaded so far
// (OutageSchedule): today and tomorrow, saved to a file so a schedule stays known
// when an outage takes the internet down too. Translated from
// Sources/BluettiMonitor/OutageSchedule.swift and AppModel.swift on the ukraine
// branch. Looking up a queue by address is in AddressLookup.cs.

using System.Text;
using System.Text.Json;

namespace Bluetti.Core;

public static class OutageFetcher
{
    static readonly Lazy<HttpClient> Shared = new(() =>
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PowerMonitor");
        return http;
    });

    public static async Task<ScheduleFetch> FetchAsync(OutageRegion region, CancellationToken ct, HttpClient? http = null)
    {
        http ??= Shared.Value;
        switch (region.Schedule)
        {
            case ScheduleSource.Poltava:
                return await PoltavaAsync(http, ct);
            case ScheduleSource.Mykolaiv:
            {
                const string api = "https://off.energy.mk.ua/api";
                var active = GetAsync(http, $"{api}/v2/schedule/active", ct);
                var queues = GetAsync(http, $"{api}/outage-queue/by-type/3", ct);
                var series = GetAsync(http, $"{api}/schedule/time-series", ct);
                return OutageSources.ParseMykolaivSchedule(await active, await queues, await series) ?? throw Unreadable();
            }
            case ScheduleSource.Yasno y:
                return OutageSources.ParseYasnoSchedule(await GetAsync(http,
                    $"https://app.yasno.ua/api/blackout-service/public/shutdowns/regions/{y.Region}/dsos/{y.Dso}/planned-outages", ct))
                    ?? throw Unreadable();
            case ScheduleSource.DtekMirror m:
                return OutageSources.ParseDtekSchedule(await GetAsync(http, m.Url.AbsoluteUri, ct)) ?? throw Unreadable();
            default:
                throw new NotSupportedException(region.Id);
        }
    }

    static InvalidDataException Unreadable() => new(Loc.Key("The schedule came in a form the app doesn't understand."));

    static async Task<string> GetAsync(HttpClient http, string url, CancellationToken ct)
    {
        using var response = await http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct);
    }

    static async Task<ScheduleFetch> PoltavaAsync(HttpClient http, CancellationToken ct)
    {
        var today = Outages.KyivDay(DateTimeOffset.Now);
        var days = new List<DaySchedule>();
        foreach (var day in new[] { today, Outages.NextDay(today) })
        {
            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["seldate"] = $$"""{"date_in":"{{Outages.PoltavaDateString(day)}}"}""",
            });
            using var response = await http.PostAsync("https://www.poe.pl.ua/customs/newgpv-info.php", form, ct);
            response.EnsureSuccessStatusCode();
            if (Outages.ParsePoltavaSchedule(await response.Content.ReadAsStringAsync(ct)) is { } queues)
                days.Add(new DaySchedule(day, queues));
        }
        string? notice = null;
        try
        {
            notice = OutageSources.ParsePoltavaEmergency(
                await GetAsync(http, "https://www.poe.pl.ua/customs/dynamic-unloading-info.php", ct), today);
        }
        // The notice is extra: the schedule counts without it.
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { }
        return new ScheduleFetch(days, notice);
    }
}

/// <summary>A run of one slot in the plan: from, to, and whether power was planned on, off or maybe off.</summary>
public readonly record struct PlanSpan(DateTimeOffset From, DateTimeOffset To, Slot Slot);

public static class OutageSchedule
{
    /// <summary>Check every 15 minutes: tomorrow's schedule usually appears in the evening, and changes come at short notice.</summary>
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(15);
    /// <summary>After a failed download, try again sooner.</summary>
    public static readonly TimeSpan RetryEvery = TimeSpan.FromMinutes(3);

    public static string PathFor(string regionId) => Path.Combine(Files.Folder, $"schedule-{regionId}.json");

    /// <summary>The plans of past days, kept for the history chart.</summary>
    public static string HistoryPathFor(string regionId) => Path.Combine(Files.HistoryFolder, $"schedule-history-{regionId}.json");

    /// <summary>The planned state at <paramref name="t"/> (Unix seconds) for the history's 15-minute steps: 1 on, 2 off, 3 maybe, 0 not known.</summary>
    public static byte PlanAt(IEnumerable<DaySchedule> days, string queue, double t)
    {
        var at = DateTimeOffset.FromUnixTimeMilliseconds((long)(t * 1000));
        var day = Outages.KyivDay(at);
        if (SlotsFor(days, day, queue) is not { Length: 48 } slots) return 0;
        var i = (int)Math.Floor((at - day).TotalSeconds / 1800);
        return i is < 0 or >= 48 ? (byte)0 : (byte)(slots[i] switch { Slot.On => 1, Slot.Off => 2, _ => 3 });
    }

    /// <summary>The plan kept in the history's 15-minute steps, as stretches (for the chart where the saved plans don't reach).</summary>
    public static List<PlanSpan> SpansFromSteps(IEnumerable<Quarter> steps)
    {
        var output = new List<PlanSpan>();
        foreach (var q in steps.OrderBy(q => q.Start))
        {
            if (q.Plan is not (1 or 2 or 3)) continue;
            var slot = q.Plan switch { 1 => Slot.On, 2 => Slot.Off, _ => Slot.Maybe };
            var start = DateTimeOffset.FromUnixTimeMilliseconds((long)(q.Start * 1000));
            var end = start.AddSeconds(Quarter.Seconds);
            if (output.Count > 0 && output[^1].Slot == slot && output[^1].To == start) output[^1] = output[^1] with { To = end };
            else output.Add(new PlanSpan(start, end, slot));
        }
        return output;
    }

    /// <summary>
    /// Adds the current days to the plans kept for the history chart: a day seen again
    /// replaces its copy, so each day keeps the last plan published for it, and days that
    /// end before <paramref name="keep"/> ago (Settings' "Keep the history for") are dropped.
    /// </summary>
    public static List<DaySchedule> Remember(IEnumerable<DaySchedule> kept, IEnumerable<DaySchedule> current, DateTimeOffset now, TimeSpan keep)
    {
        var oldest = Outages.KyivDay(now - keep);
        var fresh = current.ToList();
        var freshDays = fresh.Select(d => d.Day).ToHashSet();
        return kept.Where(d => !freshDays.Contains(d.Day)).Concat(fresh)
            .Where(d => d.Day >= oldest).OrderBy(d => d.Day).ToList();
    }

    /// <summary>
    /// The plan of one queue between two times, as runs of the same slot: power on, an outage
    /// or a possible outage. Days without a plan for the queue are left out.
    /// </summary>
    public static List<PlanSpan> Spans(IEnumerable<DaySchedule> days, string queue, DateTimeOffset from, DateTimeOffset to)
    {
        var output = new List<PlanSpan>();
        var list = days.ToList();
        foreach (var day in list.OrderBy(d => d.Day))
        {
            if (day.Day >= to || day.Day.AddHours(26) <= from) continue;
            if (SlotsFor(list, day.Day, queue) is not { Length: 48 } slots) continue;
            for (var i = 0; i < 48; i++)
            {
                var start = day.Day.AddSeconds(i * 1800);
                var end = start.AddSeconds(1800);
                if (end <= from || start >= to) continue;
                if (output.Count > 0 && output[^1].Slot == slots[i] && output[^1].To == start)
                    output[^1] = output[^1] with { To = end };
                else output.Add(new PlanSpan(start, end, slots[i]));
            }
        }
        return output;
    }

    /// <summary>
    /// Adds freshly downloaded days to the saved ones: days from yesterday on are kept
    /// (an outage running past midnight needs yesterday), and a day downloaded again
    /// replaces the saved copy.
    /// </summary>
    public static List<DaySchedule> Merge(IEnumerable<DaySchedule> saved, IEnumerable<DaySchedule> fetched, DateTimeOffset now)
    {
        var yesterday = Outages.KyivDay(Outages.KyivDay(now).AddHours(-12));
        var fresh = fetched.Where(d => d.Day >= yesterday).ToList();
        var freshDays = fresh.Select(d => d.Day).ToHashSet();
        return saved.Where(d => d.Day >= yesterday && !freshDays.Contains(d.Day)).Concat(fresh).OrderBy(d => d.Day).ToList();
    }

    /// <summary>The sub-queues the operator publishes, or the usual 1.1–6.2 before anything is loaded.</summary>
    public static IReadOnlyList<string> QueuesIn(IEnumerable<DaySchedule> days)
    {
        var names = days.SelectMany(d => d.Queues.Keys).ToHashSet();
        return names.Count == 0 ? Outages.Queues : Outages.SortQueues(names);
    }

    /// <summary>One character per half hour: "." on, "X" off, "~" maybe.</summary>
    static string Pattern(Slot[] slots) =>
        new(slots.Select(s => s switch { Slot.Off => 'X', Slot.Maybe => '~', _ => '.' }).ToArray());

    static Slot[]? Slots(string? pattern) =>
        pattern is { Length: 48 } p && p.All(c => c is '.' or 'X' or '~')
            ? p.Select(c => c switch { 'X' => Slot.Off, '~' => Slot.Maybe, _ => Slot.On }).ToArray()
            : null;

    /// <summary><c>{"days":[{"day":"2026-12-05T00:00:00+02:00","queues":{"6.2":"....XX~...."}}]}</c></summary>
    public static string ToJson(IEnumerable<DaySchedule> days)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteStartArray("days");
            foreach (var d in days)
            {
                w.WriteStartObject();
                w.WriteString("day", d.Day);
                w.WriteStartObject("queues");
                foreach (var (name, slots) in d.Queues.OrderBy(q => q.Key, StringComparer.Ordinal))
                    w.WriteString(name, Pattern(slots));
                w.WriteEndObject();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static List<DaySchedule> FromJson(string text)
    {
        var days = new List<DaySchedule>();
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("days", out var list) || list.ValueKind != JsonValueKind.Array) return days;
            foreach (var d in list.EnumerateArray())
            {
                if (!d.TryGetProperty("day", out var dayValue) || !dayValue.TryGetDateTimeOffset(out var day)
                    || !d.TryGetProperty("queues", out var queues) || queues.ValueKind != JsonValueKind.Object) continue;
                var q = new Dictionary<string, Slot[]>();
                foreach (var p in queues.EnumerateObject())
                    if (Slots(p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null) is { } slots) q[p.Name] = slots;
                days.Add(new DaySchedule(day, q));
            }
        }
        catch (JsonException) { }
        return days;
    }

    public static List<DaySchedule> Load(string path)
    {
        try { return File.Exists(path) ? FromJson(File.ReadAllText(path)) : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    public static void Save(string path, IEnumerable<DaySchedule> days) => Files.WriteAtomic(path, ToJson(days));

    /// <summary>The slots of one queue for a day, all on for a day without outages; null if the day isn't known.</summary>
    public static Slot[]? SlotsFor(IEnumerable<DaySchedule> days, DateTimeOffset day, string queue)
    {
        var d = days.FirstOrDefault(x => x.Day == day);
        if (d is null) return null;
        if (d.Queues.Count == 0) return Enumerable.Repeat(Slot.On, 48).ToArray();
        return d.Queues.TryGetValue(queue, out var s) ? s : null;
    }
}
