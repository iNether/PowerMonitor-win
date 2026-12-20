// SPDX-License-Identifier: GPL-2.0-or-later
// Guessing tomorrow's outages from the kept plans while the real plan isn't out.

using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class OutageGuessTests
{
    static readonly DateTimeOffset Tomorrow = Outages.KyivDay(2026, 12, 21);

    static DaySchedule Day(int back, params int[] offSlots)
    {
        var slots = Enumerable.Repeat(Slot.On, 48).ToArray();
        foreach (var s in offSlots) slots[s] = Slot.Off;
        return new DaySchedule(Outages.KyivDay(Tomorrow.AddDays(-back).AddHours(12)), new Dictionary<string, Slot[]> { ["4.2"] = slots });
    }

    [Fact]
    public void HalfTheDaysOrMoreMakeAnOutage()
    {
        // 18:00 off on 3 of 4 days, 08:00 on 1 of 4.
        var plans = new[] { Day(1, 36, 16), Day(2, 36), Day(3, 36), Day(4) };
        var g = OutageGuess.For(plans, "4.2", Tomorrow)!;
        Assert.Equal(4, g.Days);
        Assert.True(g.Off[36]);
        Assert.False(g.Off[16]);
        Assert.Equal(3, g.OffDays[36]);
        Assert.Equal("Guess, not published: off on 3 of 4 days", g.Text(36));
    }

    [Fact]
    public void TheSameWeekdayCountsTwice()
    {
        // 10:00 off a week ago and one other day of 4: 3 of 6 by weight, so off.
        var plans = new[] { Day(7, 20), Day(1, 20), Day(2), Day(3) };
        Assert.True(OutageGuess.For(plans, "4.2", Tomorrow)!.Off[20]);
        var without = new[] { Day(6, 20), Day(1), Day(2), Day(3) };
        Assert.False(OutageGuess.For(without, "4.2", Tomorrow)!.Off[20]);
    }

    [Fact]
    public void NoGuessFromTooFewDaysOrAnotherQueue()
    {
        Assert.Null(OutageGuess.For([Day(1, 36), Day(2, 36)], "4.2", Tomorrow));
        Assert.Null(OutageGuess.For([Day(1, 36), Day(2, 36), Day(3, 36)], "1.1", Tomorrow));
        // Older than a week doesn't count.
        Assert.Null(OutageGuess.For([Day(8, 36), Day(9, 36), Day(10, 36)], "4.2", Tomorrow));
    }
}
