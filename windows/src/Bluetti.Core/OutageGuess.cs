// SPDX-License-Identifier: GPL-2.0-or-later
// A guess at tomorrow's outages while the operator hasn't published them yet, from the plans
// kept for the history chart (schedule-history-<region>.json, two years): for each half hour,
// how often the queue's plan had a definite outage then, the recent days counting most (half as
// much every two weeks), the same weekday in the last four weeks twice, and the days around this
// date in earlier years a little. A possible outage isn't counted, only named in the tooltip.
// Outages build only. Shown as faded bars, darker the likelier, and named a guess; notifications
// and the forecast never use it, and it goes as soon as the real plan is out.

namespace Bluetti.Core;

/// <param name="Share">Each half hour of the day: how likely an outage is, 0 to 1, from the weighted plans.</param>
/// <param name="OffDays">Each half hour: on how many of the last <see cref="LookBack"/> days it was planned off.</param>
/// <param name="MaybeDays">Each half hour: on how many of those days it was a possible outage.</param>
/// <param name="Days">How many of the last <see cref="LookBack"/> days had a plan for the queue.</param>
public sealed record OutageGuess(double[] Share, int[] OffDays, int[] MaybeDays, int Days)
{
    /// <summary>Each half hour: on how many of the last 7 days the station got no power in (from the gathered history).</summary>
    public int[]? ActualOff { get; init; }
    /// <summary>Each half hour: on how many of the last 7 days the history covers it.</summary>
    public int[]? ActualDays { get; init; }
    /// <summary>Each half hour: on how many days around this date in earlier years the station got no power in.</summary>
    public int[]? PastYearsOff { get; init; }
    /// <summary>Each half hour: on how many days around this date in earlier years the history covers it.</summary>
    public int[]? PastYearsDays { get; init; }
    /// <summary>Minutes of a half hour the history has to hold for that day to count.</summary>
    public const int MinMinutes = 10;

    /// <summary>The days the tooltip counts, and the actual line looks back over.</summary>
    public const int LookBack = 7;
    /// <summary>How far back the plans go: two years.</summary>
    public const int MaxAgeDays = 730;
    /// <summary>A day's plan counts half as much every this many days.</summary>
    public const double HalfLifeDays = 14;
    /// <summary>What a day around this date in an earlier year counts at least.</summary>
    public const double SeasonWeight = 0.25;
    /// <summary>Fewer days with a plan than this, and there's no guess.</summary>
    public const int MinDays = 3;
    /// <summary>Below this a half hour isn't shaded.</summary>
    public const double MinShare = 0.1;

    public bool Any => Share.Any(s => s >= MinShare);

    /// <summary>How dark a half hour's faded bar is, 0 for none.</summary>
    public double Opacity(int slot) => Share[slot] < MinShare ? 0 : 0.12 + 0.5 * Share[slot];

    /// <summary>What a day's plan counts for <paramref name="day"/>, <paramref name="age"/> days later.</summary>
    public static double Weight(double age, bool sameWeekday)
    {
        var w = Math.Pow(0.5, (age - 1) / HalfLifeDays) * (sameWeekday && age <= 28 ? 2 : 1);
        // Around the same date one or two years back, so a season's pattern comes back.
        var years = Math.Round(age / 365.25);
        if (years >= 1 && Math.Abs(age - years * 365.25) <= 7) w = Math.Max(w, SeasonWeight);
        return w;
    }

    /// <summary>The guess for <paramref name="day"/> (a Kyiv midnight) from the kept plans of <paramref name="queue"/>; null with too few days.</summary>
    public static OutageGuess? For(IEnumerable<DaySchedule> plans, string queue, DateTimeOffset day)
    {
        var list = plans.Where(d => d.Day < day && (day - d.Day).TotalDays <= MaxAgeDays + 1).ToList();
        var offWeight = new double[48];
        var offDays = new int[48];
        var maybeDays = new int[48];
        double total = 0;
        int all = 0, recent = 0;
        foreach (var past in list.Select(d => d.Day).Distinct())
        {
            if (OutageSchedule.SlotsFor(list, past, queue) is not { Length: 48 } slots) continue;
            var age = Math.Round((day - past).TotalDays);
            var weight = Weight(age, Outages.InKyiv(past.AddHours(12)).DayOfWeek == Outages.InKyiv(day.AddHours(12)).DayOfWeek);
            all++;
            total += weight;
            var counted = age <= LookBack;
            if (counted) recent++;
            for (var i = 0; i < 48; i++)
            {
                if (slots[i] == Slot.Off) offWeight[i] += weight;
                if (!counted) continue;
                if (slots[i] == Slot.Off) offDays[i]++;
                else if (slots[i] == Slot.Maybe) maybeDays[i]++;
            }
        }
        if (all < MinDays || total <= 0) return null;
        return new OutageGuess(offWeight.Select(w => w / total).ToArray(), offDays, maybeDays, recent);
    }

    /// <summary>
    /// Adds the second guess, from what really happened: for each half hour of the last 7 days the
    /// history covers, whether the input stayed at or below <see cref="PowerAverage.IdleWatts"/> for most
    /// of it, which is the power being off whatever the plan said.
    /// </summary>
    /// <param name="steps">History older than the minutes, in 15-minute steps.</param>
    public OutageGuess WithActual(IEnumerable<HistoryPoint> minutes, DateTimeOffset day, IEnumerable<Quarter>? steps = null)
    {
        var from = Outages.KyivDay(day.AddDays(-LookBack).AddHours(12));
        var (off, days) = Tally(Samples(minutes, steps ?? []), from, day);
        return this with { ActualOff = off, ActualDays = days };
    }

    /// <summary>
    /// Adds the third line: the same half hours around this date in earlier years (from the
    /// 15-minute steps of <see cref="History.SameDaysEarlierYears"/>), whatever the plans were then.
    /// </summary>
    public OutageGuess WithPastYears(IEnumerable<Quarter> steps)
    {
        var (off, days) = Tally(Samples([], steps), DateTimeOffset.MinValue, DateTimeOffset.MaxValue);
        return days.Any(d => d > 0) ? this with { PastYearsOff = off, PastYearsDays = days } : this;
    }

    /// <summary>Minutes of history, each with whether power came in: a minute is one, a 15-minute step fifteen.</summary>
    static IEnumerable<(DateTimeOffset T, int All, int Off)> Samples(IEnumerable<HistoryPoint> minutes, IEnumerable<Quarter> steps)
    {
        foreach (var p in minutes)
            if (double.IsFinite(p.Input))
                yield return (DateTimeOffset.FromUnixTimeMilliseconds((long)(p.T * 1000)), 1, p.Input <= PowerAverage.IdleWatts ? 1 : 0);
        foreach (var q in steps)
        {
            if (!float.IsFinite(q.Input)) continue;
            var off = q.InMinutes <= 15 ? 15 - q.InMinutes : q.Input <= PowerAverage.IdleWatts ? 15 : 0;
            yield return (DateTimeOffset.FromUnixTimeMilliseconds((long)((q.Start + Quarter.Seconds / 2) * 1000)), 15, off);
        }
    }

    /// <summary>For each half hour of the day: on how many days it was mostly without power in, and how many days the history covers it.</summary>
    static (int[] Off, int[] Days) Tally(IEnumerable<(DateTimeOffset T, int All, int Off)> samples, DateTimeOffset from, DateTimeOffset to)
    {
        // Per day and half hour: minutes seen, minutes with no power in.
        var seen = new Dictionary<(DateTimeOffset, int), (int All, int Off)>();
        foreach (var (t, n, offMinutes) in samples)
        {
            if (t < from || t >= to) continue;
            var start = Outages.KyivDay(t);
            var slot = Math.Clamp((int)((t - start).TotalMinutes / 30), 0, 47);
            var (all, off) = seen.GetValueOrDefault((start, slot));
            seen[(start, slot)] = (all + n, off + offMinutes);
        }
        var offDays = new int[48];
        var days = new int[48];
        foreach (var ((_, slot), (all, off)) in seen)
        {
            if (all < MinMinutes) continue;
            days[slot]++;
            if (off * 2 >= all) offDays[slot]++;
        }
        return (offDays, days);
    }

    /// <summary>The hover lines: the plan's guess, the last week's plans, then what really happened if the history has it.</summary>
    public string Text(int slot)
    {
        var percent = (int)Math.Round(Share[slot] * 100);
        var plan = Share[slot] >= 0.5 ? Loc.F("Guess, not published: likely off ({0}%)", percent)
            : Share[slot] >= MinShare ? Loc.F("Guess, not published: may be off ({0}%)", percent)
            : Loc.T("Guess, not published: likely on");
        if (Days > 0)
            plan += "\n" + (MaybeDays[slot] > 0
                ? Loc.F("Planned off on {0} of the last {1} days, possible on {2}", OffDays[slot], Days, MaybeDays[slot])
                : Loc.F("Planned off on {0} of the last {1} days", OffDays[slot], Days));
        if (ActualDays is { } days && ActualOff is { } off && days[slot] > 0)
            plan += "\n" + Loc.F("Power actually went off on {0} of {1} days", off[slot], days[slot]);
        if (PastYearsDays is { } pastDays && PastYearsOff is { } pastOff && pastDays[slot] > 0)
            plan += "\n" + Loc.F("Around this date in earlier years: off on {0} of {1} days", pastOff[slot], pastDays[slot]);
        return plan;
    }
}
