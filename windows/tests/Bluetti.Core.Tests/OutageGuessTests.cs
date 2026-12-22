// SPDX-License-Identifier: GPL-2.0-or-later
// Guessing tomorrow's outages from the kept plans while the real plan isn't out.

using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class OutageGuessTests
{
    static readonly DateTimeOffset Tomorrow = Outages.KyivDay(2026, 12, 21);

    static DaySchedule Day(int back, params int[] offSlots) => Day(back, offSlots, []);

    static DaySchedule Day(int back, int[] offSlots, int[] maybeSlots)
    {
        var slots = Enumerable.Repeat(Slot.On, 48).ToArray();
        foreach (var s in offSlots) slots[s] = Slot.Off;
        foreach (var s in maybeSlots) slots[s] = Slot.Maybe;
        return new DaySchedule(Outages.KyivDay(Tomorrow.AddDays(-back).AddHours(12)), new Dictionary<string, Slot[]> { ["4.2"] = slots });
    }

    [Fact]
    public void EachHalfHourIsShadedByHowOftenItWasOff()
    {
        // 18:00 off on 3 of 4 days, 08:00 on the latest of them.
        var plans = new[] { Day(1, 36, 16), Day(2, 36), Day(3, 36), Day(4) };
        var g = OutageGuess.For(plans, "4.2", Tomorrow)!;
        double W(int age) => OutageGuess.Weight(age, false);
        var total = W(1) + W(2) + W(3) + W(4);
        Assert.Equal((W(1) + W(2) + W(3)) / total, g.Share[36], 6);
        Assert.Equal(W(1) / total, g.Share[16], 6);
        Assert.Equal(0, g.Share[0]);
        Assert.True(g.Opacity(36) > 0);
        // Half or less isn't drawn; above, the shade climbs steeply to 0.45.
        Assert.Equal(0, g.Opacity(16));
        Assert.Equal(0, g.Opacity(0));
        Assert.Equal(0.05 + 0.8 * (g.Share[36] - 0.5), g.Opacity(36), 6);
        Assert.Equal(4, g.Days);
        Assert.Equal(3, g.OffDays[36]);
        Assert.Equal("Guess, not published: likely off (77%)\nPlanned off on 3 of the last 4 days", g.Text(36));
        Assert.Equal("Guess, not published: may be off (27%)\nPlanned off on 1 of the last 4 days", g.Text(16));
        Assert.Equal("Guess, not published: likely on\nPlanned off on 0 of the last 4 days", g.Text(0));
    }

    [Fact]
    public void AHalfHourOffHalfTheTimeIsNotDrawn()
    {
        // 18:00 off on 2 of 4 days of the same weight pattern: 50% or a hair under, a coin toss.
        var plans = new[] { Day(1, 36), Day(2), Day(3, 36, 20), Day(4, 20) };
        var g = OutageGuess.For(plans, "4.2", Tomorrow);
        if (g is not null)
            for (var i = 0; i < 48; i++)
                if (g.Share[i] <= 0.5) Assert.Equal(0, g.Opacity(i));
        // Off every day at 18:00, never at 20:00: drawn as dark as it gets, the rest not at all.
        var sure = OutageGuess.For(new[] { Day(1, 36), Day(2, 36), Day(3, 36) }, "4.2", Tomorrow)!;
        Assert.Equal(0.45, sure.Opacity(36), 6);
        Assert.Equal(0, sure.Opacity(20));
        Assert.True(sure.Any);
    }

    [Fact]
    public void AFlatDayGivesNoGuess()
    {
        // Every half hour off on 2 of 4 days: one shade all day, which tells nothing.
        var all = Enumerable.Range(0, 48).ToArray();
        Assert.Null(OutageGuess.For(new[] { Day(1, all), Day(2, all), Day(3), Day(4) }, "4.2", Tomorrow));
        // Off a little more often in one half hour, but under 10 points apart: still nothing.
        var plans = new[] { Day(1, all), Day(2, all), Day(3), Day(4), Day(5), Day(6), Day(7), Day(8), Day(9), Day(10), Day(11, 36) };
        Assert.Null(OutageGuess.For(plans, "4.2", Tomorrow));
        // Never off at all is flat too.
        Assert.Null(OutageGuess.For(new[] { Day(1), Day(2), Day(3) }, "4.2", Tomorrow));
    }

    [Fact]
    public void RecentDaysAndTheSameWeekdayCountMost()
    {
        // Half as much every two weeks; the same weekday in the last four weeks twice.
        Assert.Equal(1, OutageGuess.Weight(1, false), 6);
        Assert.Equal(0.5, OutageGuess.Weight(15, false), 6);
        Assert.Equal(2 * Math.Pow(0.5, 6 / 14.0), OutageGuess.Weight(7, true), 6);
        Assert.Equal(Math.Pow(0.5, 34 / 14.0), OutageGuess.Weight(35, true), 6);
        // Around this date a year or two back: a little, where it would otherwise be nothing.
        Assert.Equal(OutageGuess.SeasonWeight, OutageGuess.Weight(365, false));
        Assert.Equal(OutageGuess.SeasonWeight, OutageGuess.Weight(733, false));
        Assert.True(OutageGuess.Weight(200, false) < 0.001);

        var plans = new[] { Day(7, 20), Day(1, 20), Day(2), Day(3) };
        var without = new[] { Day(6, 20), Day(1, 20), Day(2), Day(3) };
        Assert.True(OutageGuess.For(plans, "4.2", Tomorrow)!.Share[20] > OutageGuess.For(without, "4.2", Tomorrow)!.Share[20]);
    }

    [Fact]
    public void APossibleOutageIsNamedNotCounted()
    {
        // DTEK's long "possible" stretches: every half hour possible on every day, a definite outage only at 18:00.
        var everything = Enumerable.Range(0, 48).ToArray();
        var plans = new[] { Day(1, [36], everything.Where(i => i != 36).ToArray()), Day(2, [36], everything.Where(i => i != 36).ToArray()), Day(3, [], everything) };
        var g = OutageGuess.For(plans, "4.2", Tomorrow)!;
        Assert.Equal(0, g.Share[10]);
        Assert.Equal(0, g.Opacity(10));
        Assert.True(g.Share[36] > 0.5);
        Assert.Equal(3, g.MaybeDays[10]);
        Assert.Equal("Guess, not published: likely on\nPlanned off on 0 of the last 3 days, possible on 3", g.Text(10));
        // Nothing definite at all: no guess shown.
        Assert.Null(OutageGuess.For([Day(1, [], everything), Day(2, [], everything), Day(3, [], everything)], "4.2", Tomorrow));
    }

    [Fact]
    public void DaysThePlanFileLostComeFromTheHistorysSteps()
    {
        // Two days in the plan file, two more only in the 15-minute steps: 18:00 off in the steps on both.
        var plans = new[] { Day(1, 36), Day(2, 36) };
        var steps = new List<Quarter>();
        foreach (var back in new[] { 20, 21 })
        {
            var start = Tomorrow.AddDays(-back);
            for (var q = 0; q < 96; q++)
            {
                var t = start.AddMinutes(q * 15).ToUnixTimeSeconds();
                var slot = q / 2;
                // Half the day not gathered: those half hours don't count.
                if (slot < 24) continue;
                byte plan = slot == 36 ? (byte)2 : slot == 40 && q % 2 == 1 ? (byte)3 : (byte)1;
                steps.Add(new Quarter(t, 0, 100, 100, 0, 50, 50, plan));
            }
        }
        Assert.Null(OutageGuess.For(plans, "4.2", Tomorrow));
        var g = OutageGuess.For(plans, "4.2", Tomorrow, steps)!;
        Assert.Equal(1, g.Share[36], 6);
        Assert.Equal(0, g.Share[40], 6);   // a possible quarter isn't an outage
        Assert.Equal(0, g.Share[10], 6);   // known only from the plan file's two days
        Assert.Equal(2, g.Days);           // the steps' days are older than the last week
        // A day in both: the plan file wins.
        var same = OutageGuess.For([Day(20), Day(1, 36), Day(2, 36)], "4.2", Tomorrow, steps)!;
        Assert.True(same.Share[36] < 1);
    }

    [Fact]
    public void NoGuessFromTooFewDaysOrAnotherQueue()
    {
        Assert.Null(OutageGuess.For([Day(1, 36), Day(2, 36)], "4.2", Tomorrow));
        Assert.Null(OutageGuess.For([Day(1, 36), Day(2, 36), Day(3, 36)], "1.1", Tomorrow));
        // Older days count, less: a guess from last month's plans, without the last week's counts.
        var older = OutageGuess.For([Day(20, 36), Day(21, 36), Day(22, 36)], "4.2", Tomorrow)!;
        Assert.Equal(1, older.Share[36], 6);
        Assert.Equal(0, older.Days);
        Assert.Equal("Guess, not published: likely off (100%)", older.Text(36));
        // Past two years: nothing.
        Assert.Null(OutageGuess.For([Day(740, 36), Day(741, 36), Day(742, 36)], "4.2", Tomorrow));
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
        Assert.Equal("Guess, not published: likely off (100%)\nPlanned off on 3 of the last 3 days\nPower actually went off on 2 of 3 days", both.Text(36));
        Assert.Equal("Guess, not published: likely on\nPlanned off on 0 of the last 3 days", both.Text(20));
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
        Assert.Equal("Guess, not published: likely off (100%)\nPlanned off on 3 of the last 3 days\nPower actually went off on 1 of 2 days\n" +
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
