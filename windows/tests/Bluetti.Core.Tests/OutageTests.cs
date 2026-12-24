// SPDX-License-Identifier: GPL-2.0-or-later
// Ported from Tests/BluettiCoreTests/OutageTests.swift on the ukraine branch, plus the countdown.
using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class OutageTests
{
    /// <summary>A row the way poe.pl.ua writes it; <paramref name="pattern"/> has one character per half hour.</summary>
    static string Row(string queue, string pattern)
    {
        var cells = pattern.Select(ch =>
        {
            var s = ch == 'X' ? "gpv-s2" : ch == '~' ? "gpv-s3" : "gpv-s1";
            return $"<td class=\"gpv-c {s} gpv-h gpv-past\" title=\"{queue}\"></td>";
        });
        return $"<tr class=\"gpv-first\"><td class=\"gpv-q\" title=\"Черга\">{queue}</td>{string.Concat(cells)}</tr>";
    }

    static string Page(params string[] rows) => $"""
        <div class="gpvinfodetail">У зв'язку зі складною ситуацією…</div>
        <table class="gpv-table"><thead><tr><th class="gpv-q" rowspan="2">Черга</th></tr></thead>
        <tbody>{string.Join("\n", rows)}</tbody></table>
        <table class="gpv-vtable"><tr><td class="gpv-q">1.1</td></tr></table>
        """;

    // 05.12.2026, sub-queue 6.2 as published: off 05:00–06:30, 10:30–13:30, 16:30–19:30, 22:30–24:00.
    const string Q62 = "..........XXX~......." + "XXXXXX~.....XXXXXX~.....XXX";

    static DateTimeOffset At(int h, int m = 0, int day = 5) => Outages.KyivDay(2026, 12, day).AddHours(h).AddMinutes(m);

    static Slot[] Slots(string pattern) =>
        pattern.Select(c => c == 'X' ? Slot.Off : c == '~' ? Slot.Maybe : Slot.On).ToArray();

    [Fact]
    public void ParsesThePoltavaTable()
    {
        Assert.Equal(48, Q62.Length);
        var q = Outages.ParsePoltavaSchedule(Page(Row("6.1", new string('.', 48)), Row("6.2", Q62)));
        Assert.NotNull(q);
        Assert.Equal(["6.1", "6.2"], q.Keys.Order());
        Assert.Equal(Slot.Off, q["6.2"][10]);
        Assert.Equal(Slot.Maybe, q["6.2"][13]);
        Assert.Equal(Slot.On, q["6.2"][14]);

        Assert.Null(Outages.ParsePoltavaSchedule(""));
        Assert.Empty(Outages.ParsePoltavaSchedule("<div>На 5 липня 2026 року застосування графіка … не прогнозується.</div>")!);
        Assert.Null(Outages.ParsePoltavaSchedule(Page(Row("6.2", "XX")))); // a row without 48 slots is not trusted
        Assert.Equal("05-12-2026", Outages.PoltavaDateString(At(0)));
    }

    [Fact]
    public void KyivDaysAndClock()
    {
        Assert.Equal(TimeSpan.FromHours(2), At(0).Offset);
        Assert.Equal(At(0), Outages.KyivDay(At(23, 59)));
        Assert.Equal(At(0, day: 6), Outages.NextDay(At(0)));
        Assert.Equal("16:30", Outages.Clock(At(16, 30).ToUniversalTime()));
        // Summer time: 30 March 2026 starts at 00:00 +03:00.
        Assert.Equal(TimeSpan.FromHours(3), Outages.KyivDay(2026, 3, 30).Offset);
    }

    [Fact]
    public void Periods()
    {
        var today = new DaySchedule(At(0), new Dictionary<string, Slot[]> { ["6.2"] = Outages.ParsePoltavaSchedule(Page(Row("6.2", Q62)))!["6.2"] });
        var tomorrow = new DaySchedule(At(0, day: 6), new Dictionary<string, Slot[]> { ["6.2"] = Slots("XX~" + new string('.', 45)) });
        var p = Outages.OffPeriods([tomorrow, today], "6.2");
        Assert.Equal(4, p.Count);
        Assert.Equal(new OffPeriod(At(5), At(6, 30), At(7)), p[0]);
        Assert.Equal(new OffPeriod(At(10, 30), At(13, 30), At(14)), p[1]);
        // 22:30 today runs on into tomorrow
        Assert.Equal(new OffPeriod(At(22, 30), At(1, day: 6), At(1, 30, day: 6)), p[3]);

        // With the grid on: 13:34 is past the 10:30–13:30 outage (its switching half
        // hour runs to 14:00), so the next one is 16:30.
        Assert.Equal(At(16, 30), Outages.NextOffPeriod(p, At(13, 34))?.Start);
        Assert.Equal(At(10, 30), Outages.NextOffPeriod(p, At(10, 45))?.Start); // may still go off
        Assert.Equal(At(16, 30), Outages.NextOffPeriod(p, At(11, 30))?.Start); // skipped by the operator

        // a day with no outages planned
        Assert.Empty(Outages.OffPeriods([new DaySchedule(At(0), new Dictionary<string, Slot[]>())], "6.2"));
        // a day without this queue breaks the run
        Assert.Equal(At(0, day: 6), Outages.OffPeriods([today, new DaySchedule(At(0, day: 6),
            new Dictionary<string, Slot[]> { ["1.1"] = [] })], "6.2").Last().End);
    }

    [Fact]
    public void Forecast()
    {
        var p = new OffPeriod(At(10, 30), At(13, 30), At(14));
        OutageForecast? F(DateTimeOffset now, bool off, double soc, double output, double input) =>
            Outages.Forecast([p], now, off, soc, 2048, output, input);
        // Grid off at 13:00, an hour to go: 50 % of 2048 Wh at 400 W lasts 2 h 34 min.
        Assert.Equal(OutageVerdict.Enough, F(At(13), true, 50, 400, 0)?.Verdict);
        Assert.Equal(154, F(At(13), true, 50, 400, 0)?.Runtime);
        // At 90% efficiency: 1024 Wh x 0.9 / 400 W, 2 h 18 min.
        Assert.Equal(138, Outages.Forecast([p], At(13), true, 50, 2048, 400, 0, efficiency: 0.9)?.Runtime);
        Assert.Equal(OutagePhase.Now, F(At(13), true, 50, 400, 0)?.Phase);
        // 10 % at 400 W: 31 min, the grid may be back at 13:30 but should be by 14:00.
        Assert.Equal(OutageVerdict.Tight, F(At(13), true, 10, 400, 0)?.Verdict);
        // 5 %: 15 min, before the outage ends.
        Assert.Equal(OutageVerdict.Short, F(At(13), true, 5, 400, 0)?.Verdict);
        // Solar covers the load.
        Assert.Equal(OutageVerdict.Enough, F(At(13), true, 5, 300, 400)?.Verdict);
        // Off outside the schedule: nobody knows when it is back.
        Assert.Equal(OutagePhase.Unscheduled, F(At(15), true, 80, 400, 0)?.Phase);
        Assert.Equal(OutageVerdict.Tight, F(At(15), true, 80, 400, 0)?.Verdict);

        // Grid on at 09:00, next outage 10:30–14:00 (3.5 h): 40 % at 300 W lasts 2 h 44 min…
        Assert.Equal(OutageVerdict.Short, F(At(9), false, 40, 300, 300)?.Verdict);
        // …unless the grid charges it for 1.5 h at 1000 W first.
        Assert.Equal(OutageVerdict.Enough, F(At(9), false, 40, 300, 1300)?.Verdict);
        Assert.Equal(OutagePhase.Next, F(At(9), false, 40, 300, 300)?.Phase);
        // Nothing scheduled after it.
        Assert.Null(F(At(15), false, 40, 300, 300));
    }

    [Fact]
    public void CountdownRunsToThePlannedEndThenPastIt()
    {
        OffPeriod[] p = [new(At(10, 30), At(13, 30), At(14)), new(At(16, 30), At(19, 30), At(20))];

        // Grid on before the first outage, between outages, or after the planned end: nothing to count.
        Assert.Null(Outages.Countdown(p, At(9), null));
        Assert.Null(Outages.Countdown(p, At(14, 30), null));
        // Grid on during a planned outage: back early, in orange.
        var early = Outages.Countdown(p, At(12), null);
        Assert.True(early!.Early);
        Assert.False(early.Overdue);
        Assert.Equal("1:30", early.Text);
        Assert.Equal("Grid back early, outage planned until 13:30 (1:30)", OutageText.TooltipLine(early));
        // Off since 10:32: 1 h 30 min to the planned end at 13:30, in the text colour.
        var c = Outages.Countdown(p, At(12), At(10, 32));
        Assert.NotNull(c);
        Assert.False(c.Early);
        Assert.Equal(At(13, 30), c.Target);
        Assert.False(c.Overdue);
        Assert.Equal("1:30", c.Text);
        // 20 seconds left still shows a minute.
        Assert.Equal("0:01", Outages.Countdown(p, At(13, 29).AddSeconds(40), At(10, 32))!.Text);
        // Past the end, still off: red, counting up.
        var late = Outages.Countdown(p, At(13, 45), At(10, 32));
        Assert.True(late!.Overdue);
        Assert.Equal("0:15", late.Text);
        Assert.Equal("2:00", Outages.Countdown(p, At(15, 30), At(10, 32))!.Text);
        // The next outage takes over once it starts (15 minutes early allowed).
        Assert.Equal(At(19, 30), Outages.Countdown(p, At(16, 20), At(10, 32))!.Target);
        // Off only since 15:00, after the planned end: not this outage.
        Assert.Null(Outages.Countdown(p, At(15, 30), At(15)));
        // Off before the first outage of the schedule: nothing to count to.
        Assert.Null(Outages.Countdown(p, At(9), At(8)));
        // A period that is only "maybe" counts to the end of the maybe.
        Assert.Equal(At(9), Outages.Countdown([new OffPeriod(At(8, 30), At(8, 30), At(9))], At(8, 40), At(8, 35))!.Target);
    }

    static Reading R(double? volts, double? acIn) => new()
    {
        Model = "AC500", Soc = 60, AcIn = acIn, AcOut = 300, DcIn = 0, DcOut = 0, GridVoltage = volts, Updated = At(12),
    };

    [Fact]
    public void GridOffFromVoltageOrFromNoInput()
    {
        OffPeriod[] p = [new(At(10, 30), At(13, 30), At(14))];
        // Over Bluetooth the voltage decides.
        Assert.True(Outages.GridOff(R(0, 0), p, At(16), false));
        Assert.False(Outages.GridOff(R(229, 0), p, At(12), false));
        // Over Wi-Fi (no voltage): no input counts only in the scheduled window...
        Assert.True(Outages.GridOff(R(null, 0), p, At(12), false));
        Assert.False(Outages.GridOff(R(null, 0), p, At(16), false));
        // ...or while an outage seen earlier goes on: the station isn't charging yet.
        Assert.True(Outages.GridOff(R(null, 0), p, At(16), true));
        Assert.False(Outages.GridOff(R(null, 900), p, At(16), true));

        var watch = new GridWatch();
        watch.Update(R(0, 0), p);
        Assert.Equal(At(12), watch.OffSince);
        watch.Update(R(0, 0) with { Updated = At(12, 5) }, p);
        Assert.Equal(At(12), watch.OffSince); // keeps the first
        watch.Update(R(230, 900) with { Updated = At(14, 5) }, p);
        Assert.Null(watch.OffSince);
    }

    [Fact]
    public void Texts()
    {
        var days = new List<DaySchedule>
        {
            new(At(0), new Dictionary<string, Slot[]> { ["6.2"] = Slots(Q62) }),
        };
        var periods = Outages.OffPeriods(days, "6.2");
        OutageInfo Info(DateTimeOffset now, Reading? r, DateTimeOffset? offSince) =>
            OutageText.Info(new OutageInput("6.2", days, periods, null, null, r, offSince, now));

        var on = R(229, 600);
        var next = Info(At(9), on, null);
        Assert.Equal("Queue 6.2", next.Title);
        Assert.Equal("Next outage 10:30–14:00", next.Text);

        // Grid on during the planned outage: back early.
        var back = Info(At(12), on, null);
        Assert.Equal("Grid back early, planned off until 13:30", back.Text);
        Assert.True(back.Countdown!.Early);
        Assert.Equal("1:30", back.Countdown.Text);
        Assert.Null(next.Countdown);
        Assert.StartsWith("From ", next.Detail);

        var off = R(0, 0);
        var now = Info(At(12), off, At(10, 31));
        Assert.Equal("Grid off until 13:30–14:00", now.Text);
        Assert.Equal("1:30", now.Countdown!.Text);
        Assert.StartsWith("Battery until ~", now.Detail);

        var late = Info(At(14, 10), off, At(10, 31));
        Assert.Equal("Grid still off, planned until 13:30", late.Text);
        Assert.Equal("0:40", late.Countdown!.Text);
        Assert.Equal("Outage planned until 13:30 (0:40)", OutageText.TooltipLine(late.Countdown));
        Assert.Equal("Outage ends 13:30 (1:30)", OutageText.TooltipLine(now.Countdown));
        Assert.Equal("80%   2:00   0:40", TrayText.StripCountdown("80%   2:00", late.Countdown));

        // No reading: the schedule alone, no countdown.
        var none = Info(At(12), null, null);
        Assert.Equal("No data from the station", none.Detail);
        Assert.Null(none.Countdown);
        Assert.Equal(48, none.Today!.Length);
        Assert.Null(none.Tomorrow);

        Assert.Equal("Loading the schedule...",
            OutageText.Info(new OutageInput("6.2", [], [], null, null, on, null, At(9))).Text);
        Assert.Equal("Updated 12:05 · tomorrow is not published yet", OutageText.Status(days, At(12, 5), null, At(12, 6)));
        Assert.Equal("Could not load: offline", OutageText.Status([], null, "offline", At(12)));
    }

    [Fact]
    public void ScheduleKeepsYesterdayOnAndSavesToJson()
    {
        DaySchedule Day(int d, string pattern) => new(At(0, day: d), new Dictionary<string, Slot[]> { ["1.1"] = Slots(pattern) });
        var saved = new[] { Day(3, new string('X', 48)), Day(4, new string('.', 48)), Day(5, new string('.', 48)) };
        var fetched = new[] { Day(5, "XX" + new string('.', 46)), Day(6, new string('~', 48)) };
        var merged = OutageSchedule.Merge(saved, fetched, At(12));
        Assert.Equal([At(0, day: 4), At(0, day: 5), At(0, day: 6)], merged.Select(d => d.Day));
        Assert.Equal(Slot.Off, merged[1].Queues["1.1"][0]); // the new copy of today

        var back = OutageSchedule.FromJson(OutageSchedule.ToJson(merged));
        Assert.Equal(merged, back);
        Assert.Empty(OutageSchedule.FromJson("not json"));
        Assert.Equal(Outages.Queues, OutageSchedule.QueuesIn([]));
        Assert.Equal(["1.1"], OutageSchedule.QueuesIn(merged));
    }

    [Fact]
    public void PlansAreKeptAsLongAsTheHistory()
    {
        DaySchedule Day(int d, string pattern) => new(At(0, day: d), new Dictionary<string, Slot[]> { ["1.1"] = Slots(pattern) });
        var kept = new[] { Day(1, new string('X', 48)), Day(3, new string('.', 48)), Day(5, new string('.', 48)) };
        var current = new[] { Day(5, "XX" + new string('.', 46)), Day(6, new string('~', 48)) };
        var plans = OutageSchedule.Remember(kept, current, At(12), TimeSpan.FromDays(3));
        // Day 1 is older than three days; day 5 takes its newer plan.
        Assert.Equal([At(0, day: 3), At(0, day: 5), At(0, day: 6)], plans.Select(d => d.Day));
        Assert.Equal(Slot.Off, plans[1].Queues["1.1"][0]);
    }

    [Fact]
    public void PlanSpansJoinTheSameSlotsAcrossMidnight()
    {
        DaySchedule Day(int d, string pattern) => new(At(0, day: d), new Dictionary<string, Slot[]> { ["1.1"] = Slots(pattern) });
        // Day 4 ends with an outage from 23:00, day 5 starts with one until 01:00, then maybe until 01:30.
        var days = new[] { Day(4, new string('.', 46) + "XX"), Day(5, "XX~" + new string('.', 45)) };
        var spans = OutageSchedule.Spans(days, "1.1", At(22, day: 4), At(3, day: 5));
        Assert.Equal(
            [new PlanSpan(At(22, day: 4), At(23, day: 4), Slot.On), new PlanSpan(At(23, day: 4), At(1, day: 5), Slot.Off),
             new PlanSpan(At(1, day: 5), At(1, 30, day: 5), Slot.Maybe), new PlanSpan(At(1, 30, day: 5), At(3, day: 5), Slot.On)],
            spans);
        Assert.Empty(OutageSchedule.Spans(days, "2.1", At(22, day: 4), At(3, day: 5)));
    }

    [Fact]
    public void OutageOnlyFollowsTheScheduleAlone()
    {
        var days = new List<DaySchedule> { new(At(0), new Dictionary<string, Slot[]> { ["6.2"] = Slots(Q62) }) };
        var periods = Outages.OffPeriods(days, "6.2");
        OutageInput Input(DateTimeOffset now) => new("6.2", days, periods, null, null, null, null, now, StationOff: true);

        // Before the outage: the time to its start, crossed-out bolt.
        var before = Outages.Timer(periods, At(9))!;
        Assert.False(before.GridOff);
        Assert.Equal(At(10, 30), before.Target);
        Assert.Equal("1:30", before.Text);
        Assert.Equal("Next outage 10:30–14:00", OutageText.Info(Input(At(9))).Text);
        Assert.Null(OutageText.Info(Input(At(9))).Detail); // nothing about a station
        Assert.Equal("Next outage 10:30–14:00, in 1:30", OutageText.OnlyTooltip(Input(At(9)), before));

        // During it: the time to its planned end, plain bolt, never orange or red.
        var during = Outages.Timer(periods, At(12))!;
        Assert.True(during.GridOff);
        Assert.Equal(At(13, 30), during.Target);
        Assert.Equal("1:30", OutageText.OnlyStrip(Input(At(12)), during));
        var info = OutageText.Info(Input(At(12)));
        Assert.Equal("Grid off until 13:30–14:00", info.Text);
        Assert.Equal("1:30", info.Countdown!.Text);
        Assert.False(info.Countdown.Early);
        Assert.False(info.Countdown.Overdue);
        Assert.Equal("Grid off until 13:30, 1:30 left", OutageText.OnlyTooltip(Input(At(12)), during));

        // Seconds round up, as the countdown does.
        Assert.Equal("0:01", Outages.Timer(periods, At(10, 29).AddSeconds(30))!.Text);

        // Nothing scheduled, or no schedule yet.
        Assert.Null(Outages.Timer([], At(12)));
        Assert.Equal("No outages", OutageText.OnlyStrip(Input(At(12)), null));
        var empty = new OutageInput("6.2", [], [], null, null, null, null, At(12), StationOff: true);
        Assert.Equal("No schedule", OutageText.OnlyStrip(empty, null));
        Assert.Equal("Loading the outage schedule", OutageText.OnlyTooltip(empty, null));
    }

    [Fact]
    public void StationModeTimerFallsBackToTheSchedule()
    {
        var days = new List<DaySchedule> { new(At(0), new Dictionary<string, Slot[]> { ["6.2"] = Slots(Q62) }) };
        var periods = Outages.OffPeriods(days, "6.2");
        OutageInput Input(DateTimeOffset now, Reading? r, DateTimeOffset? since) => new("6.2", days, periods, null, null, r, since, now);

        // Station connected, grid on, no outage yet: the time to the next one.
        var before = OutageText.ScheduleTimer(Input(At(9), R(229, 600), null))!;
        Assert.False(before.GridOff);
        Assert.Equal("1:30", before.Text);
        Assert.Equal("Next outage 10:30–14:00 (1:30)", OutageText.ScheduleLine(Input(At(9), null, null), before));

        // No reading during the outage: the schedule's countdown to its planned end.
        var during = OutageText.ScheduleTimer(Input(At(12), null, null))!;
        Assert.True(during.GridOff);
        Assert.Equal("Outage ends 13:30 (1:30)", OutageText.ScheduleLine(Input(At(12), null, null), during));

        // A reading during the outage: the station's countdown wins.
        Assert.Null(OutageText.ScheduleTimer(Input(At(12), R(0, 0), At(10, 31))));
        Assert.Null(OutageText.ScheduleTimer(Input(At(12), R(0, 0), At(10, 31)) with { StationOff = true }));
        Assert.Equal("80%   2:00   1:30", TrayText.StripCountdown("80%   2:00", during.Text));
    }

    [Fact]
    public void BatteryTimeIfTheGridWentOffNow()
    {
        var days = new List<DaySchedule> { new(At(0), new Dictionary<string, Slot[]> { ["6.2"] = Slots(Q62) }) };
        var periods = Outages.OffPeriods(days, "6.2");
        OutageInput Input(DateTimeOffset now, Reading? r, DateTimeOffset? since) => new("6.2", days, periods, null, null, r, since, now);

        // One 3072 Wh pack at 60% is 1843 Wh: about 6 h 9 min at 300 W.
        var p = OutageText.IfGridOffNow(Input(At(9), R(229, 600), null), 300)!;
        Assert.Equal(369, p.Minutes);
        Assert.Equal("at current 300 W: until 15:09 ~6 h 9 min", p.Until(At(9)));
        Assert.Equal(12.3, p.Slots!.Value, 6);
        // The hover block: the heading, then each load on its own indented line.
        Assert.Equal("If the grid goes off now:\n\u2003at current 300 W: until 15:09 ~6 h 9 min\n\u2003at usual 300 W: until 15:09 ~6 h 9 min",
            GridOffProjection.Block(At(9), p, p));
        Assert.Equal("If the grid goes off now:\n\u2003at current 300 W: until 15:09 ~6 h 9 min", GridOffProjection.Block(At(9), p, null));
        Assert.Equal(369, OutageText.IfGridOffNow(Input(At(9), R(229, 600), null), null)!.Minutes); // the reading's own output
        // Charging from the grid at 1500 W while 300 W goes out: the time comes from the output
        // alone, not from the balance, which would say the battery isn't draining at all.
        Assert.Equal(369, OutageText.IfGridOffNow(Input(At(9), R(229, 1500), null), 300)!.Minutes);
        Assert.Equal(369, OutageText.IfGridOffNow(Input(At(9), R(229, 1500), null), null)!.Minutes);
        // With the inverter's losses (90%, BLUETTI's figure for the AC500): 1843 Wh x 0.9 / 300 W.
        Assert.Equal(332, OutageText.IfGridOffNow(Input(At(9), R(229, 600) with { Efficiency = 0.9 }, null), 300)!.Minutes);
        Assert.Null(OutageText.IfGridOffNow(Input(At(9), R(229, 600), null), 0)!.Minutes);
        Assert.Equal("at current 0 W: nothing draws power", OutageText.IfGridOffNow(Input(At(9), R(229, 600), null), 0)!.Until(At(9)));
        // A 20 W router still runs the battery down: a time, not "nothing draws power".
        Assert.NotNull(OutageText.IfGridOffNow(Input(At(9), R(229, 600), null), 20)!.Minutes);
        Assert.Null(OutageText.IfGridOffNow(Input(At(9), R(229, 600), null), 5)!.Minutes);

        // Past midnight: the day goes with the time.
        Assert.Equal("at current 200 W: until 18:13 ~9 h 13 min", OutageText.IfGridOffNow(Input(At(9), R(229, 600), null), 200)!.Until(At(9)));
        Assert.StartsWith("at current 50 W: until tomorrow 21:52 ~", OutageText.IfGridOffNow(Input(At(9), R(229, 600), null), 50)!.Until(At(9)));
        Assert.StartsWith("at current 35 W: until Mon 13:40 ~", OutageText.IfGridOffNow(Input(At(9), R(229, 600), null), 35)!.Until(At(9)));

        // No reading, or outage-only mode: nothing to project.
        Assert.Null(OutageText.IfGridOffNow(Input(At(9), null, null), 300));
        Assert.Null(OutageText.IfGridOffNow(Input(At(9), R(229, 600), null) with { StationOff = true }, 300));

        // Outside a planned outage, a reading that looks like the grid is off (0 V and no grid
        // input, as an AC500 can say over Wi-Fi with the grid there) still shows it.
        Assert.Equal(369, OutageText.IfGridOffNow(Input(At(9), R(0, 0), At(8, 30)), 300)!.Minutes);
        Assert.Equal(369, OutageText.IfGridOffNow(Input(At(9), R(0, 0), null), 300)!.Minutes);
        Assert.False(OutageText.IfGridOffNow(Input(At(9), R(0, 0), At(8, 30)), 300)!.OnBattery);
        Assert.False(p.OnBattery);
    }

    [Fact]
    public void OnBatteryTheTimeStaysInView()
    {
        var days = new List<DaySchedule> { new(At(0), new Dictionary<string, Slot[]> { ["6.2"] = Slots(Q62) }) };
        var periods = Outages.OffPeriods(days, "6.2");
        OutageInput Input(DateTimeOffset now, Reading? r, DateTimeOffset? since) => new("6.2", days, periods, null, null, r, since, now);

        // In the outage, with the grid off: the same time, marked as on battery, under its own heading.
        var p = OutageText.IfGridOffNow(Input(At(12), R(0, 0), At(10, 31)), 300)!;
        Assert.True(p.OnBattery);
        Assert.True(OutageText.OnBattery(Input(At(12), R(0, 0), At(10, 31))));
        Assert.Equal(369, p.Minutes);
        Assert.Equal("On battery now:\n\u2003at current 300 W: until 18:09 ~6 h 9 min", GridOffProjection.Block(At(12), p, null));
        // Solar coming in slows the drain: 1843 Wh at 300 - 100 W.
        Assert.Equal(553, OutageText.IfGridOffNow(Input(At(12), R(0, 0) with { DcIn = 100 }, At(10, 31)), 300)!.Minutes);
        // More coming in than going out: no end.
        var covered = OutageText.IfGridOffNow(Input(At(12), R(0, 0) with { DcIn = 400 }, At(10, 31)), 300)!;
        Assert.Null(covered.Minutes);
        Assert.Equal("at current 300 W: what comes in covers it", covered.Until(At(12)));
        // The grid back early in the outage: a projection again, not on battery.
        Assert.False(OutageText.IfGridOffNow(Input(At(12), R(229, 600), null), 300)!.OnBattery);
        Assert.False(OutageText.OnBattery(Input(At(12), R(229, 600), null)));
        // Outage-only mode reads no station.
        Assert.False(OutageText.OnBattery(Input(At(12), R(0, 0), At(10, 31)) with { StationOff = true }));
    }

    [Fact]
    public void TheTimersBoltFollowsTheOutageNotTheGrid()
    {
        OffPeriod[] p = [new(At(10, 30), At(13, 30), At(14))];
        OutageInput Input(DateTimeOffset now, Reading? r, DateTimeOffset? since, bool only = false) =>
            new("6.2", new List<DaySchedule>(), p, null, null, r, since, now, StationOff: only);

        // Before the outage: crossed out, counting to it.
        Assert.True(OutageText.BoltCrossed(Input(At(9), R(229, 600), null)));
        // During it, plain: with the grid off, with the grid back early, and with no reading.
        Assert.False(OutageText.BoltCrossed(Input(At(12), R(0, 0), At(10, 31))));
        Assert.True(OutageText.Countdown(Input(At(12), R(229, 600), null))!.Early);
        Assert.False(OutageText.BoltCrossed(Input(At(12), R(229, 600), null)));
        Assert.False(OutageText.BoltCrossed(Input(At(12), null, null)));
        // Past the planned end with the grid still off: still the outage's.
        Assert.False(OutageText.BoltCrossed(Input(At(14, 20), R(0, 0), At(10, 31))));
        // Outage-only mode goes by the schedule alone.
        Assert.True(OutageText.BoltCrossed(Input(At(9), null, null, only: true)));
        Assert.False(OutageText.BoltCrossed(Input(At(12), null, null, only: true)));
        // Nothing ahead: no bolt.
        Assert.Null(OutageText.BoltCrossed(Input(At(20), R(229, 600), null)));
    }

    [Fact]
    public void RecentOutputAveragesTheLastSeconds()
    {
        var o = new RecentOutput();
        o.Add(100, 300);
        o.Add(103, 500);
        o.Add(103, 9999); // not newer
        Assert.Equal(400, o.Last(5, 104));
        // Nothing in the last 5 seconds (Wi-Fi reads every 15 s at most): the latest reading.
        Assert.Equal(500, o.Last(5, 120));
        Assert.Equal(400, o.Average(0));
        Assert.Null(o.Average(200));
        o.Add(103 + RecentOutput.Keep + 1, 50); // an hour on, the old ones go
        Assert.Equal(50, o.Average(0));
        o.Clear();
        Assert.Null(o.Last(5, 120));
    }

    [Fact]
    public void OutageOnlySettings()
    {
        var d = new AppSettings();
        Assert.True(d.StationOn);
        Assert.False(d.OutageOnly);
        Assert.True(d.OutageIcon);
        Assert.False(d.OutageColours); // the bolt in the text colour unless Settings says so
        Assert.False(d.OutageTimerColour); // only the bolt is coloured unless Settings says so
        Assert.Equal("#FF180B", d.OutageSoonColour);
        Assert.Equal("#FF9624", d.OutageBackColour);
        Assert.True((d with { OutagesOn = true, StationOn = false }).OutageOnly);
        Assert.False((d with { OutagesOn = false, StationOn = false }).OutageOnly);

        // Missing fields keep their defaults; a colour that can't be read goes back to its own.
        var old = AppSettings.FromJson("{}")!;
        Assert.True(old.StationOn && old.OutageIcon && !old.OutageColours);
        // A value saved earlier stays.
        Assert.True(AppSettings.FromJson("{\"outageColours\":true}")!.OutageColours);
        var bad = AppSettings.FromJson(new AppSettings { OutageSoonColour = "red", OutageBackColour = "#00ff00" }.ToJson())!;
        Assert.Equal("#FF180B", bad.OutageSoonColour);
        Assert.Equal("#00ff00", bad.OutageBackColour);
        Assert.DoesNotContain("OutageOnly", d.ToJson());

        // The schedule's colours: null keeps the theme's, one that can't be read goes back to null.
        // From 1.4: power on #4F9445, an outage #595959 and a possible one #F28E00, unless Settings says otherwise.
        Assert.Equal(new ScheduleColours("#4F9445", "#595959", "#F28E00"), d.ScheduleColours);
        var schedule = AppSettings.FromJson(new AppSettings { ScheduleOnColour = "#00AA00", ScheduleOffColour = "grey", ScheduleMaybeColour = "#FF9500" }.ToJson())!;
        Assert.Equal(new ScheduleColours("#00AA00", OutageColour.OffDefault, "#FF9500"), schedule.ScheduleColours);
        Assert.DoesNotContain("\"ScheduleColours\"", d.ToJson());

        Assert.Equal(((byte)0xFF, (byte)0x18, (byte)0x0B), OutageColour.Parse("#FF180B"));
        Assert.Equal(((byte)0xFF, (byte)0x96, (byte)0x24), OutageColour.Parse(" ff9624 "));
        Assert.Null(OutageColour.Parse("#FFF"));
        Assert.Null(OutageColour.Parse(null));
        Assert.Equal("#0A0B0C", OutageColour.Text(10, 11, 12));
    }

    [Fact]
    public void TheDayListHasEveryStretch()
    {
        var slots = Slots("......." + new string('X', 3) + "~" + new string('.', 37));
        var day = At(0);
        var list = OutageCard.DayStretches(slots, day);
        Assert.Equal([Slot.On, Slot.Off, Slot.Maybe, Slot.On], list.Select(x => x.State));
        Assert.Equal("00:00–03:30", OutageCard.StretchText(list[0], day));
        Assert.Equal("03:30–05:00", OutageCard.StretchText(list[1], day));
        Assert.Equal("05:30–24:00", OutageCard.StretchText(list[3], day));
        Assert.Equal(("05:30", "24:00"), OutageCard.StretchLines(list[3], day));
        Assert.Equal("3h 30m", OutageCard.Length(list[0].End - list[0].Start));
        Assert.Equal("30m", OutageCard.Length(list[2].End - list[2].Start));
        Assert.Equal("1h", OutageCard.Length(TimeSpan.FromHours(1)));
        Assert.Empty(OutageCard.DayStretches(null, day));
    }
}
