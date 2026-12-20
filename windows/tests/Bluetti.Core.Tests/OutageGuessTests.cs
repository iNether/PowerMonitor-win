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

    [Fact]
    public void WhatReallyHappenedComesFromTheInput()
    {
        var plans = new[] { Day(1, 36), Day(2, 36), Day(3, 36) };
        var g = OutageGuess.For(plans, "4.2", Tomorrow)!;
        // 18:00 to 18:30, Kyiv: no input on 2 of 3 days, 400 W on the third.
        var points = new List<HistoryPoint>();
        for (var back = 1; back <= 3; back++)
        {
            var start = Tomorrow.AddDays(-back).AddHours(18);
            for (var m = 0; m < 30; m++)
                points.Add(new HistoryPoint(start.AddMinutes(m).ToUnixTimeSeconds() + 30, back == 2 ? 400 : 0, 150, 60));
        }
        var both = g.WithActual(points, Tomorrow);
        Assert.Equal(2, both.ActualOff![36]);
        Assert.Equal(3, both.ActualDays![36]);
        Assert.Equal(0, both.ActualDays[20]);
        Assert.Equal("Guess, not published: off on 3 of 3 days\nPower actually went off on 2 of 3 days", both.Text(36));
        Assert.Equal("Guess, not published: on, off on 0 of 3 days", both.Text(20));
    }

    [Fact]
    public void OlderDaysAndEarlierYearsComeFromTheSteps()
    {
        var plans = new[] { Day(1, 36), Day(2, 36), Day(3, 36) };
        var g = OutageGuess.For(plans, "4.2", Tomorrow)!;
        static Quarter Step(DateTimeOffset start, byte inMinutes) =>
            new(start.ToUnixTimeSeconds(), inMinutes > 7 ? 300 : 0, 150, 400, inMinutes, 60, 58, 2);
        // 18:00 to 18:30, Kyiv, kept only as 15-minute steps: off 4 days ago, on 5 days ago.
        var steps = new List<Quarter>();
        foreach (var (back, inMinutes) in new[] { (4, (byte)0), (5, (byte)15) })
        {
            var start = Tomorrow.AddDays(-back).AddHours(18);
            steps.Add(Step(start, inMinutes));
            steps.Add(Step(start.AddMinutes(15), inMinutes));
        }
        var actual = g.WithActual([], Tomorrow, steps);
        Assert.Equal(1, actual.ActualOff![36]);
        Assert.Equal(2, actual.ActualDays![36]);

        // A year before: three days around the date, off on two of them at 18:00.
        var lastYear = new List<Quarter>();
        foreach (var (back, inMinutes) in new[] { (365, (byte)0), (366, (byte)2), (364, (byte)15) })
        {
            var start = Tomorrow.AddDays(-back).AddHours(18);
            lastYear.Add(Step(start, inMinutes));
            lastYear.Add(Step(start.AddMinutes(15), inMinutes));
        }
        var all = actual.WithPastYears(lastYear);
        Assert.Equal(2, all.PastYearsOff![36]);
        Assert.Equal(3, all.PastYearsDays![36]);
        Assert.Equal("Guess, not published: off on 3 of 3 days\nPower actually went off on 1 of 2 days\n" +
            "Around this date in earlier years: off on 2 of 3 days", all.Text(36));
        Assert.Same(actual, actual.WithPastYears([])); // nothing then, no line
    }

    [Fact]
    public void StepsKeepThePlanAndGiveItBack()
    {
        var plans = new[] { Day(1, 36, 37) };
        var day = Tomorrow.AddDays(-1);
        Assert.Equal(2, OutageSchedule.PlanAt(plans, "4.2", day.AddHours(18).AddMinutes(10).ToUnixTimeSeconds()));
        Assert.Equal(1, OutageSchedule.PlanAt(plans, "4.2", day.AddHours(17).ToUnixTimeSeconds()));
        Assert.Equal(0, OutageSchedule.PlanAt(plans, "1.1", day.AddHours(17).ToUnixTimeSeconds()));
        Assert.Equal(0, OutageSchedule.PlanAt(plans, "4.2", Tomorrow.AddHours(1).ToUnixTimeSeconds()));

        var t = day.AddHours(17).AddMinutes(30).ToUnixTimeSeconds();
        Quarter Step(double start, byte plan) => new(start, 0, 100, 100, 0, 50, 50, plan);
        var spans = OutageSchedule.SpansFromSteps([Step(t, 1), Step(t + 900, 2), Step(t + 1800, 2), Step(t + 2700, 0), Step(t + 3600, 3)]);
        Assert.Equal(3, spans.Count);
        Assert.Equal(Slot.Off, spans[1].Slot);
        Assert.Equal(1800, (spans[1].To - spans[1].From).TotalSeconds);
        Assert.Equal(Slot.Maybe, spans[2].Slot);
    }
}
