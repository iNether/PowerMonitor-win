// SPDX-License-Identifier: GPL-2.0-or-later
// Planned hourly outage schedules (ГПВ) from the grid operator, whether the
// battery lasts until the grid is back, and the countdown to the planned end
// of an outage. Ukrainian build only. Translated from Sources/BluettiCore/Outages.swift
// on the ukraine branch; the countdown is new in the Windows port.
//
// Operators publish one table per day: sub-queues (1.1 ... 6.2) in half-hour
// slots, each "on", "off" or "maybe" (the half hour after an outage while the grid
// is switched back, power may still be off).

using System.Globalization;
using System.Text.RegularExpressions;

namespace Bluetti.Core;

public enum Slot { On, Off, Maybe }

/// <summary>One day of the schedule.</summary>
/// <param name="Day">Midnight, Kyiv time.</param>
/// <param name="Queues">48 half-hour slots per sub-queue. Empty: no outages planned that day.</param>
public sealed record DaySchedule(DateTimeOffset Day, IReadOnlyDictionary<string, Slot[]> Queues)
{
    public bool Equals(DaySchedule? other) =>
        other is not null && Day == other.Day && Queues.Count == other.Queues.Count
        && Queues.All(q => other.Queues.TryGetValue(q.Key, out var s) && s.AsSpan().SequenceEqual(q.Value));

    public override int GetHashCode() => HashCode.Combine(Day, Queues.Count);
}

/// <summary>An outage of one sub-queue.</summary>
/// <param name="End">End of the definite "off" part: the grid may be back from here...</param>
/// <param name="LatestEnd">...and should be back by here (end of the switching half hour).</param>
public sealed record OffPeriod(DateTimeOffset Start, DateTimeOffset End, DateTimeOffset LatestEnd)
{
    /// <summary>
    /// The planned end the countdown runs to: the end of the definite part, which is
    /// where the operator's table ends the outage. A period that is only "maybe" has
    /// no definite part, so its end is the end of the maybe.
    /// </summary>
    public DateTimeOffset PlannedEnd => End > Start ? End : LatestEnd;
}

public enum OutageVerdict
{
    /// <summary>The battery lasts until the grid is back, with a margin.</summary>
    Enough,
    /// <summary>Close, or nobody knows when the grid is back.</summary>
    Tight,
    /// <summary>The battery runs out before the grid is back.</summary>
    Short,
}

public enum OutagePhase
{
    /// <summary>The grid is off now, as scheduled.</summary>
    Now,
    /// <summary>The grid is on; this is the next scheduled outage.</summary>
    Next,
    /// <summary>The grid is off but the schedule does not say so.</summary>
    Unscheduled,
}

/// <param name="Runtime">Minutes the battery lasts at the recent load; null if it is not running down.</param>
/// <param name="LoadW">The load the runtime assumes, W.</param>
/// <param name="StartSoc">Battery level the runtime starts from: now, or projected to the start of the next outage.</param>
public sealed record OutageForecast(OutagePhase Phase, OffPeriod? Period, int? Runtime, OutageVerdict Verdict,
    double LoadW, double StartSoc);

/// <summary>
/// Time to the planned end of the outage that is on now: positive until the end,
/// negative once it has passed and the grid is still off.
/// </summary>
/// <param name="GridOn">The grid is back before the planned end.</param>
public sealed record OutageCountdown(OffPeriod Period, DateTimeOffset Target, TimeSpan Left, bool GridOn = false)
{
    /// <summary>Past the planned end and the grid is still off: shown in red.</summary>
    public bool Overdue => Left <= TimeSpan.Zero;

    /// <summary>The grid came back before the planned end: shown in orange.</summary>
    public bool Early => GridOn && !Overdue;

    /// <summary>Whole minutes, rounded up either way, with no sign: "1:20" until the end, "0:15" after it
    /// (orange or red says which).</summary>
    public string Text
    {
        get
        {
            var minutes = (int)Math.Ceiling(Math.Abs(Left.TotalMinutes));
            if (Overdue) minutes = Math.Max(1, minutes);
            return Format.Clock(minutes);
        }
    }
}

/// <summary>
/// Outage-only mode's timer, from the schedule alone (no station says whether the grid
/// is really off): to the planned end of the outage that is on, or to the start of the
/// next one.
/// </summary>
/// <param name="GridOff">An outage is on: the timer counts down to the power coming back.</param>
public sealed record OutageTimer(OffPeriod Period, bool GridOff, DateTimeOffset Target, TimeSpan Left)
{
    /// <summary>Whole minutes, rounded up, with no sign: "1:20".</summary>
    public string Text => Format.Clock(Math.Max(0, (int)Math.Ceiling(Left.TotalMinutes)));
}

public static class Outages
{
    /// <summary>
    /// Outage-only mode's timer: during an outage on the schedule, the time to its planned
    /// end; otherwise the time to the start of the next one; null when none is scheduled.
    /// </summary>
    public static OutageTimer? Timer(IEnumerable<OffPeriod> periods, DateTimeOffset now)
    {
        var list = periods as IReadOnlyCollection<OffPeriod> ?? periods.ToList();
        if (list.Where(p => p.Start <= now && now < p.PlannedEnd).MaxBy(p => p.Start) is { } on)
            return new OutageTimer(on, true, on.PlannedEnd, on.PlannedEnd - now);
        // As for the forecast, a stretch of "maybe" slots alone isn't counted as an outage ahead.
        var next = list.Where(p => p.End > p.Start && p.Start > now).MinBy(p => p.Start);
        return next is null ? null : new OutageTimer(next, false, next.Start, next.Start - now);
    }

    /// <summary>Sub-queues in the order the operators list them.</summary>
    public static readonly IReadOnlyList<string> Queues =
        Enumerable.Range(1, 6).SelectMany(q => new[] { $"{q}.1", $"{q}.2" }).ToArray();

    public static readonly TimeZoneInfo KyivTimeZone = FindKyiv();

    static TimeZoneInfo FindKyiv()
    {
        foreach (var id in new[] { "Europe/Kyiv", "Europe/Kiev", "FLE Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { }
        }
        return TimeZoneInfo.Local;
    }

    /// <summary>The moment in Kyiv time.</summary>
    public static DateTimeOffset InKyiv(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, KyivTimeZone);

    /// <summary>Kyiv midnight of the day <paramref name="t"/> falls in.</summary>
    public static DateTimeOffset KyivDay(DateTimeOffset t)
    {
        var local = InKyiv(t).Date;
        return new DateTimeOffset(local, KyivTimeZone.GetUtcOffset(local));
    }

    /// <summary>Kyiv midnight of a calendar date.</summary>
    public static DateTimeOffset KyivDay(int year, int month, int day)
    {
        var local = new DateTime(year, month, day);
        return new DateTimeOffset(local, KyivTimeZone.GetUtcOffset(local));
    }

    /// <summary>Kyiv midnight of the next day.</summary>
    public static DateTimeOffset NextDay(DateTimeOffset day) => KyivDay(day.AddHours(36));

    /// <summary>"HH:mm" in Kyiv time.</summary>
    public static string Clock(DateTimeOffset t) => InKyiv(t).ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>"1.2" before "10.1": numeric order of queue names.</summary>
    public static IReadOnlyList<string> SortQueues(IEnumerable<string> names) =>
        names.OrderBy(n => n, Comparer<string>.Create(static (a, b) =>
        {
            var x = a.Split('.').Select(p => int.TryParse(p, out var i) ? i : 0).ToArray();
            var y = b.Split('.').Select(p => int.TryParse(p, out var i) ? i : 0).ToArray();
            for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
                if (x[i] != y[i]) return x[i].CompareTo(y[i]);
            return x.Length.CompareTo(y.Length);
        })).ToArray();

    // MARK: Poltavaoblenergo

    /// <summary>The day as poe.pl.ua expects it: "05-12-2026".</summary>
    public static string PoltavaDateString(DateTimeOffset day) =>
        InKyiv(day).ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);

    static readonly Regex PoltavaTable = new("""<table class="gpv-table".*?</table>""", RegexOptions.Singleline);
    static readonly Regex Row = new("<tr[^>]*>(.*?)</tr>", RegexOptions.Singleline);
    static readonly Regex QueueCell = new("""<td class="gpv-q"[^>]*>\s*(\d\.\d)\s*</td>""", RegexOptions.Singleline);
    static readonly Regex SlotCell = new("<td class=\"(gpv-c[^\"]*)\"", RegexOptions.Singleline);

    /// <summary>
    /// Parses the HTML that <c>POST https://www.poe.pl.ua/customs/newgpv-info.php</c> returns.
    /// null: nothing published yet (empty answer) or a page this does not understand.
    /// Empty: no outages planned that day.
    /// </summary>
    public static Dictionary<string, Slot[]>? ParsePoltavaSchedule(string html)
    {
        var table = PoltavaTable.Match(html);
        if (!table.Success) return html.Contains("не прогнозується") ? [] : null;
        var queues = new Dictionary<string, Slot[]>();
        foreach (Match row in Row.Matches(table.Value))
        {
            var name = QueueCell.Match(row.Groups[1].Value);
            if (!name.Success) continue;
            var slots = SlotCell.Matches(row.Groups[1].Value).Select(c =>
            {
                var cls = c.Groups[1].Value;
                return cls.Contains("gpv-s1") ? Slot.On
                    : cls.Contains("gpv-s2") ? Slot.Off
                    : cls.Contains("gpv-s3") ? Slot.Maybe
                    : (Slot?)null;
            }).ToList();
            if (slots.Count == 48 && slots.All(s => s is not null) && !queues.ContainsKey(name.Groups[1].Value))
                queues[name.Groups[1].Value] = slots.Select(s => s!.Value).ToArray();
        }
        return queues.Count == 0 ? null : queues;
    }

    // MARK: Outages

    /// <summary>Outages of one sub-queue, merged across midnight. A day without data for the queue breaks the run.</summary>
    public static List<OffPeriod> OffPeriods(IEnumerable<DaySchedule> days, string queue)
    {
        var output = new List<OffPeriod>();
        OffPeriod? current = null;
        DateTimeOffset? lastDay = null;
        foreach (var day in days.OrderBy(d => d.Day))
        {
            Slot[] slots;
            if (day.Queues.Count == 0) slots = Enumerable.Repeat(Slot.On, 48).ToArray();
            else if (day.Queues.TryGetValue(queue, out var s) && s.Length == 48) slots = s;
            else
            {
                if (current is not null) { output.Add(current); current = null; }
                continue;
            }
            if (lastDay is { } last && NextDay(last) != day.Day && current is not null)
            {
                output.Add(current);
                current = null;
            }
            lastDay = day.Day;
            for (var i = 0; i < 48; i++)
            {
                var t = day.Day.AddSeconds(i * 1800);
                var next = t.AddSeconds(1800);
                switch (slots[i])
                {
                    case Slot.On:
                        if (current is not null) { output.Add(current); current = null; }
                        break;
                    case Slot.Off:
                        current = (current ?? new OffPeriod(t, next, next)) with { End = next, LatestEnd = next };
                        break;
                    case Slot.Maybe:
                        current = (current ?? new OffPeriod(t, t, next)) with { LatestEnd = next };
                        break;
                }
            }
        }
        if (current is not null) output.Add(current);
        return output;
    }

    /// <summary>
    /// The coming outage while the grid is on. One that has started already is left out
    /// once its definite part is over or half an hour has passed: the grid is back, or
    /// the operator skipped it.
    /// </summary>
    public static OffPeriod? NextOffPeriod(IEnumerable<OffPeriod> periods, DateTimeOffset now) =>
        periods.FirstOrDefault(p => p.End > p.Start && p.End > now && p.Start.AddMinutes(30) > now);

    /// <summary>
    /// Whether the grid is off. The station's grid voltage says so where it reports one.
    /// Without it (the AC300/AC500 over Wi-Fi), no AC input counts as the grid being off
    /// while the schedule says it is, or while an outage seen earlier goes on
    /// (<paramref name="wasOff"/>): no input after the planned end means the station isn't
    /// charging yet.
    /// </summary>
    public static bool GridOff(Reading r, IEnumerable<OffPeriod> periods, DateTimeOffset now, bool wasOff) =>
        r.GridVoltage is { } v ? v < 1
        : (r.AcIn ?? 0) < 1 && (wasOff || periods.Any(p => p.Start <= now && now < p.LatestEnd));

    /// <param name="gridOff">What the station measures.</param>
    /// <param name="outputW">Average output over the last minutes.</param>
    /// <param name="inputW">Average input. While the grid is off all input is solar/DC; while it is on, input may be the grid charging the battery.</param>
    /// <param name="margin">The battery must last this much longer than the outage to be "enough"; 30 minutes by default.</param>
    /// <param name="efficiency">The inverter's efficiency, 0 to 1: the share of the stored energy the load gets.</param>
    public static OutageForecast? Forecast(IReadOnlyList<OffPeriod> periods, DateTimeOffset now, bool gridOff, double soc,
        double capacityWh, double outputW, double inputW, TimeSpan? margin = null, double efficiency = 1)
    {
        var m = margin ?? TimeSpan.FromMinutes(30);
        var energy = Math.Clamp(soc, 0, 100) / 100 * capacityWh;
        double? Runtime(double wh, double drain) => drain > 5 ? wh * efficiency / drain * 3600 : null;
        OutageVerdict Verdict(double? lasts, DateTimeOffset from, OffPeriod p)
        {
            if (lasts is not { } s) return OutageVerdict.Enough;
            if (s < (p.End - from).TotalSeconds) return OutageVerdict.Short;
            if (s < (p.LatestEnd - from + m).TotalSeconds) return OutageVerdict.Tight;
            return OutageVerdict.Enough;
        }
        static int? Minutes(double? s) => s is { } x ? (int)Math.Round(x / 60, MidpointRounding.AwayFromZero) : null;

        if (gridOff)
        {
            var lasts = Runtime(energy, outputW - inputW);
            // The grid goes off within half an hour after the scheduled start; allow a
            // few minutes of clock difference before it.
            var p = periods.FirstOrDefault(p => p.Start.AddMinutes(-15) <= now && now < p.LatestEnd);
            if (p is null)
                return new OutageForecast(OutagePhase.Unscheduled, null, Minutes(lasts),
                    lasts is null ? OutageVerdict.Enough : OutageVerdict.Tight, outputW, soc);
            return new OutageForecast(OutagePhase.Now, p, Minutes(lasts), Verdict(lasts, now, p), outputW, soc);
        }

        var next = NextOffPeriod(periods, now);
        if (next is null) return null;
        // Grid charging until the outage starts; solar is ignored during it.
        var from = now > next.Start ? now : next.Start;
        var charged = Math.Min(capacityWh, energy + Math.Max(0, inputW - outputW) * (from - now).TotalSeconds / 3600);
        var runtime = Runtime(charged, outputW);
        return new OutageForecast(OutagePhase.Next, next, Minutes(runtime), Verdict(runtime, from, next), outputW,
            charged / capacityWh * 100);
    }

    /// <summary>
    /// The countdown to the planned end of the outage that is on now, or null when no
    /// outage on the schedule is on.
    /// </summary>
    /// <param name="gridOffSince">When the app saw the grid go off (its first reading, if it was off already); null while the grid is on.</param>
    /// <remarks>
    /// The outage is the latest one on the schedule that has started (15 minutes of clock
    /// difference allowed, as in the forecast). Before its planned end the countdown is
    /// positive. After it, while the grid is still off, it goes negative, but only if the
    /// grid went off before that end: if it went off later, this is another outage the
    /// schedule doesn't show. With the grid on between the planned start and end, the
    /// grid is back early (or never went off), and the countdown says how early.
    /// </remarks>
    public static OutageCountdown? Countdown(IEnumerable<OffPeriod> periods, DateTimeOffset now, DateTimeOffset? gridOffSince)
    {
        if (gridOffSince is not { } since)
        {
            var on = periods.Where(p => p.Start <= now && now < p.PlannedEnd).MaxBy(p => p.Start);
            return on is null ? null : new OutageCountdown(on, on.PlannedEnd, on.PlannedEnd - now, GridOn: true);
        }
        var p = periods.Where(p => p.Start.AddMinutes(-15) <= now).MaxBy(p => p.Start);
        if (p is null) return null;
        var target = p.PlannedEnd;
        if (now >= target && since >= target) return null;
        return new OutageCountdown(p, target, target - now);
    }
}
