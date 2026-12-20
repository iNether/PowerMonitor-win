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

    /// <summary>The hover line: "Guess, not published: off on 5 of 7 days".</summary>
    public string Text(int slot) => Off[slot]
        ? Loc.F("Guess, not published: off on {0} of {1} days", OffDays[slot], Days)
        : Loc.F("Guess, not published: on, off on {0} of {1} days", OffDays[slot], Days);
}
