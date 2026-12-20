// SPDX-License-Identifier: GPL-2.0-or-later
// A guess at tomorrow's outages while the operator hasn't published them yet, from the plans
// kept for the history chart (schedule-history-<region>.json): for each half hour, the
// queue's plans over the last 7 days, the same weekday a week ago counting twice. Outages
// build only. Shown as faded bars and named a guess; notifications and the forecast never
// use it, and it goes as soon as the real plan is out.

namespace Bluetti.Core;

/// <param name="Off">Each half hour of the day: guessed off.</param>
/// <param name="OffDays">Each half hour: on how many of the <paramref name="Days"/> days it was planned off or maybe off.</param>
/// <param name="Days">How many of the last 7 days had a plan for the queue.</param>
public sealed record OutageGuess(bool[] Off, int[] OffDays, int Days)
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

    /// <summary>How far back the guess looks.</summary>
    public const int LookBack = 7;
    /// <summary>Fewer days with a plan than this, and there's no guess.</summary>
    public const int MinDays = 3;

    public bool Any => Off.Any(o => o);

    /// <summary>The guess for <paramref name="day"/> (a Kyiv midnight) from the kept plans of <paramref name="queue"/>; null with too few days.</summary>
    public static OutageGuess? For(IEnumerable<DaySchedule> plans, string queue, DateTimeOffset day)
    {
        var list = plans.ToList();
        var weekAgo = Outages.KyivDay(day.AddDays(-LookBack).AddHours(12));
        var offWeight = new double[48];
        var offDays = new int[48];
        double total = 0;
        var days = 0;
        for (var back = 1; back <= LookBack; back++)
        {
            var past = Outages.KyivDay(day.AddDays(-back).AddHours(12));
            if (OutageSchedule.SlotsFor(list, past, queue) is not { Length: 48 } slots) continue;
            var weight = past == weekAgo ? 2.0 : 1.0;
            days++;
            total += weight;
            for (var i = 0; i < 48; i++)
                if (slots[i] != Slot.On)
                {
                    offWeight[i] += weight;
                    offDays[i]++;
                }
        }
        if (days < MinDays) return null;
        return new OutageGuess(offWeight.Select(w => w >= total / 2).ToArray(), offDays, days);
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

    /// <summary>The hover lines: the plan's guess, then what really happened if the history has it.</summary>
    public string Text(int slot)
    {
        var plan = Off[slot]
            ? Loc.F("Guess, not published: off on {0} of {1} days", OffDays[slot], Days)
            : Loc.F("Guess, not published: on, off on {0} of {1} days", OffDays[slot], Days);
        if (ActualDays is { } days && ActualOff is { } off && days[slot] > 0)
            plan += "\n" + Loc.F("Power actually went off on {0} of {1} days", off[slot], days[slot]);
        if (PastYearsDays is { } pastDays && PastYearsOff is { } pastOff && pastDays[slot] > 0)
            plan += "\n" + Loc.F("Around this date in earlier years: off on {0} of {1} days", pastOff[slot], pastDays[slot]);
        return plan;
    }
}
