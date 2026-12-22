// SPDX-License-Identifier: GPL-2.0-or-later
// What the window, the tooltip and the taskbar text say about planned outages,
// and when the grid went off. Ukrainian build only. The texts follow the Mac
// app's schedule card (AppModel.outageInfo on the ukraine branch); the countdown
// is new.

namespace Bluetti.Core;

/// <summary>Keeps when the grid went off, for the countdown past the planned end.</summary>
public sealed class GridWatch
{
    /// <summary>When a reading first showed the grid off; null while it is on or before any reading.</summary>
    public DateTimeOffset? OffSince { get; private set; }

    public void Update(Reading r, IReadOnlyList<OffPeriod> periods)
    {
        if (Outages.GridOff(r, periods, r.Updated, OffSince is not null)) OffSince ??= r.Updated;
        else OffSince = null;
    }

    /// <summary>Another station, or no readings for a while: what was seen no longer counts.</summary>
    public void Reset() => OffSince = null;
}

/// <summary>The schedule card in the window.</summary>
/// <param name="Title">"Queue 4.2".</param>
/// <param name="Text">What the schedule says now: "Grid off until 14:00", "Next outage 16:30–20:00".</param>
/// <param name="Detail">What it means for the battery, or why there's nothing to show.</param>
/// <param name="Today">Today's slots for the queue (Kyiv day); null if not known.</param>
public sealed record OutageInfo(string Title, string Text, string? Detail, OutageVerdict? Verdict, OutageCountdown? Countdown,
    string? Emergency, Slot[]? Today, Slot[]? Tomorrow, DateTimeOffset DayStart, DateTimeOffset Now);

/// <summary>The battery time if the grid went off now; <paramref name="Minutes"/> is null when nothing draws power.</summary>
public sealed record GridOffProjection(double LoadW, double Soc, int? Minutes)
{
    /// <summary>Where the battery would run out, in the schedule bar's half-hour slots after now; null for no end.</summary>
    public double? Slots => Minutes is { } m ? m / 30.0 : null;

    /// <summary>The heading over the hover lines on the schedule bar.</summary>
    public static string Heading => Loc.T("If the grid goes off now:");

    /// <summary>The grid is off and the station runs from its battery: the band stays shown and the heading says so.</summary>
    public bool OnBattery { get; init; }

    /// <summary>The heading over the hover lines while <see cref="OnBattery"/>.</summary>
    public static string OnBatteryHeading => Loc.T("On battery now:");

    /// <summary>The hover line at the last seconds' load: "at current 300 W: until tomorrow 03:46 ~11 h 10 min".</summary>
    public string Until(DateTimeOffset now) => Minutes is { } m
        ? Loc.F("at current {0}: until {1} ~{2}", Format.Power(LoadW), Day(now, now.AddMinutes(m)), Format.Minutes(m))
        : Covered ? Loc.F("at current {0}: what comes in covers it", Format.Power(LoadW))
        : Loc.F("at current {0}: nothing draws power", Format.Power(LoadW));

    /// <summary>On battery, what comes in (solar) covers the load, so the battery doesn't run down.</summary>
    bool Covered => OnBattery && LoadW > PowerAverage.SmallLoadWatts;

    /// <summary>How much history the load is the average of, in minutes.</summary>
    public int HistoryMinutes { get; init; }

    /// <summary>The same at the history's load: "at usual 200 W: until tomorrow 03:46 ~11 h 10 min".</summary>
    public string UntilByHistory(DateTimeOffset now) => Median
        ? Minutes is { } m
            ? Loc.F("at median day's {0}: until {1} ~{2}", Format.Power(LoadW), Day(now, now.AddMinutes(m)), Format.Minutes(m))
            : Loc.F("at median day's {0}: nothing draws power", Format.Power(LoadW))
        : Minutes is { } n
            ? Loc.F("at usual {0}: until {1} ~{2}", Format.Power(LoadW), Day(now, now.AddMinutes(n)), Format.Minutes(n))
            : Covered ? Loc.F("at usual {0}: what comes in covers it", Format.Power(LoadW))
            : Loc.F("at usual {0}: nothing draws power", Format.Power(LoadW));

    /// <summary>The whole hover block: the heading, then each line indented under it.</summary>
    public static string Block(DateTimeOffset now, GridOffProjection current, GridOffProjection? usual) =>
        (current.OnBattery ? OnBatteryHeading : Heading) + "\n" + Indent + current.Until(now) + (usual is null ? "" : "\n" + Indent + usual.UntilByHistory(now));

    const string Indent = "\u2003";

    /// <summary>The load is the median of the days' averages (Settings), not one average of all the history.</summary>
    public bool Median { get; init; }

    /// <summary>How much history: "25 min", "6 h", "72 h" up to 4 days, then "7 days".</summary>
    public static string Span(int minutes) =>
        minutes < 1440 ? Format.Minutes(minutes)
        : minutes < 5 * 1440 ? Loc.F("{0} h", (int)Math.Round(minutes / 60.0))
        : Loc.F("{0} days", (int)Math.Round(minutes / 1440.0));

    /// <summary>"21:09" today, "tomorrow 03:10" the next day, "Sat 03:10" after that (Kyiv days).</summary>
    static string Day(DateTimeOffset now, DateTimeOffset at)
    {
        var days = (Outages.KyivDay(at) - Outages.KyivDay(now)).TotalDays;
        var clock = Outages.Clock(at);
        return days < 0.5 ? clock : days < 1.5 ? Loc.F("tomorrow {0}", clock)
            : Outages.InKyiv(at).ToString("ddd ", Loc.Culture) + clock;
    }
}

/// <summary>Everything the outage texts are made from.</summary>
/// <param name="Reading">The latest reading; null when there's none, or it's too old to go by.</param>
/// <param name="OutputW">Average output: the last 10 minutes during an outage, the last hour before one.</param>
/// <param name="StationOff">Outage-only mode: no station is read, so the schedule alone decides.</param>
public sealed record OutageInput(string Queue, IReadOnlyList<DaySchedule> Days, IReadOnlyList<OffPeriod> Periods,
    string? Error, string? Emergency, Reading? Reading, DateTimeOffset? GridOffSince, DateTimeOffset Now,
    Func<bool, double?>? OutputW = null, bool StationOff = false);

public static class OutageText
{
    /// <summary>The countdown, during an outage on the schedule (or past it while the grid is still off), when a fresh reading says how the grid is.
    /// In outage-only mode, the countdown to the planned end of the outage on the schedule.</summary>
    public static OutageCountdown? Countdown(OutageInput i) =>
        i.StationOff ? Outages.Timer(i.Periods, i.Now) is { GridOff: true } t ? new OutageCountdown(t.Period, t.Target, t.Left) : null
        : i.Reading is null ? null : Outages.Countdown(i.Periods, i.Now, i.GridOffSince);

    /// <summary>
    /// The bolt before the outage timer on the taskbar, in both modes: plain while an outage
    /// is on (by the schedule, or past its planned end while the grid is still off), crossed
    /// out while counting to the next one; null with no timer. It follows the outage's period,
    /// not the grid: when the grid comes back early, the timer turns orange and the bolt stays.
    /// </summary>
    public static bool? BoltCrossed(OutageInput i) =>
        Countdown(i) is not null ? false : Outages.Timer(i.Periods, i.Now) is { } t ? !t.GridOff : null;

    /// <summary>
    /// Power station mode's timer from the schedule alone, for when the station can't say
    /// how the grid is (no fresh reading) or no outage is on: to the planned end of the
    /// outage on the schedule, or to the start of the next one. Null while
    /// <see cref="Countdown"/> has something to show, since a reading says more.
    /// </summary>
    public static OutageTimer? ScheduleTimer(OutageInput i) =>
        i.StationOff || Countdown(i) is not null ? null : Outages.Timer(i.Periods, i.Now);

    /// <summary>The tooltip line for <see cref="ScheduleTimer"/>: "Outage ends 14:00 (1:20)", "Next outage 16:30–20:00 (3:20)".</summary>
    public static string ScheduleLine(OutageInput i, OutageTimer t) =>
        t.GridOff ? Loc.F("Outage ends {0} ({1})", Outages.Clock(t.Target), t.Text) : Loc.F("Next outage {0} ({1})", Span(t.Period, i.Now), t.Text);

    /// <summary>
    /// How long the battery would last if the grid went off right now, at <paramref name="loadW"/>
    /// (the last few seconds' average output). Null in outage-only mode, without a fresh reading or a
    /// known capacity, and while the schedule card counts down an outage the station is in.
    /// </summary>
    /// <remarks>
    /// Shown whenever the station is connected otherwise. The grid-off guess alone doesn't hide it:
    /// over Wi-Fi an AC300 or AC500 may say "off grid" with 0 V and no grid input while the grid is
    /// there (a full battery, or a mode that runs the load from the battery), and the line then
    /// went missing with the grid on.
    /// </remarks>
    public static GridOffProjection? IfGridOffNow(OutageInput i, double? loadW)
    {
        if (i.StationOff || i.Reading is not { Soc: { } soc } r || r.CapacityWhNow is not { } cap) return null;
        var onBattery = OnBattery(i);
        var watts = loadW ?? r.TotalOut;
        // On battery, what comes in (solar) slows the drain.
        var drain = onBattery ? watts - r.TotalIn : watts;
        if (drain <= PowerAverage.SmallLoadWatts) return new GridOffProjection(watts, soc, null) { OnBattery = onBattery };
        var minutes = (int)Math.Round(soc / 100 * cap * r.Efficiency / drain * 60, MidpointRounding.AwayFromZero);
        return new GridOffProjection(watts, soc, Math.Min(minutes, Reading.MaxEtaMinutes)) { OnBattery = onBattery };
    }

    /// <summary>
    /// The station runs from its battery in an outage: the grid is off by what it measures, during
    /// (or past the end of) one on the schedule. A grid that only looks off outside the schedule,
    /// as an AC500 can show over Wi-Fi, doesn't count.
    /// </summary>
    public static bool OnBattery(OutageInput i) => !i.StationOff && Countdown(i) is { GridOn: false };

    public static OutageForecast? Forecast(OutageInput i)
    {
        if (i.Days.Count == 0 || i.Reading is not { Soc: { } soc } r || r.CapacityWhNow is not { } cap) return null;
        // As in the Mac app: the voltage says whether the grid is off; without one, no AC
        // input counts only while the schedule says the grid is off. Past the planned end,
        // an outage that goes on (the countdown's red part) counts as well.
        var off = Outages.GridOff(r, i.Periods, i.Now, wasOff: false) || Countdown(i) is { Overdue: true };
        var output = i.OutputW?.Invoke(off) ?? r.TotalOut;
        return Outages.Forecast(i.Periods, i.Now, off, soc, cap, output, r.TotalIn, efficiency: r.Efficiency);
    }

    public static OutageInfo Info(OutageInput i)
    {
        var today = Outages.KyivDay(i.Now);
        var title = Loc.F("Queue {0}", i.Queue);
        Slot[]? Slots(DateTimeOffset day) => OutageSchedule.SlotsFor(i.Days, day, i.Queue);
        OutageInfo Make(string text, string? detail, OutageVerdict? verdict = null, OutageCountdown? countdown = null) =>
            new(title, text, detail, verdict, countdown, i.Emergency, Slots(today), Slots(Outages.NextDay(today)), today, i.Now);

        if (i.Days.Count == 0)
            return Make(i.Error is null ? Loc.T("Loading the schedule...") : Loc.T("No schedule"), i.Error is null ? null : Loc.T(i.Error));

        // Outage-only mode: what the schedule says, with nothing about a battery.
        if (i.StationOff)
        {
            var t = Outages.Timer(i.Periods, i.Now);
            return t is { GridOff: true }
                ? Make(Loc.F("Grid off until {0}", Range(t.Period.PlannedEnd, t.Period.LatestEnd)), null, countdown: Countdown(i))
                : Make(t is null ? Loc.T("No outages scheduled") : Loc.F("Next outage {0}", Span(t.Period, i.Now)), null);
        }

        var countdown = Countdown(i);
        var f = Forecast(i);
        if (f is null)
        {
            if (countdown is { Early: true } e)
                return Make(Loc.F("Grid back early, planned off until {0}", Outages.Clock(e.Target)), null, countdown: countdown);
            var next = Outages.NextOffPeriod(i.Periods, i.Now);
            return Make(next is null ? Loc.T("No outages scheduled") : Loc.F("Next outage {0}", Span(next, i.Now)),
                i.Reading is null ? Loc.T("No data from the station") : null);
        }
        var text = f.Phase switch
        {
            _ when countdown is { Early: true } c => Loc.F("Grid back early, planned off until {0}", Outages.Clock(c.Target)),
            OutagePhase.Now when countdown is { Overdue: true } c => Loc.F("Grid still off, planned until {0}", Outages.Clock(c.Target)),
            OutagePhase.Now => Loc.F("Grid off until {0}", Range(f.Period!.End, f.Period.LatestEnd)),
            OutagePhase.Next => Loc.F("Next outage {0}", Span(f.Period!, i.Now)),
            _ when countdown is { Overdue: true } c => Loc.F("Grid still off, planned until {0}", Outages.Clock(c.Target)),
            _ => Loc.T("Grid off, not on the schedule"),
        };
        var battery = f.Runtime is not { } m ? Loc.T("Battery is not running down")
            : f.Phase == OutagePhase.Next
                ? Loc.F("From {0}% at {1}: ~{2} at {3}", f.StartSoc.ToString("0", System.Globalization.CultureInfo.InvariantCulture), Outages.Clock(f.Period!.Start), Format.Minutes(m), Format.Power(f.LoadW))
                // While the grid is off, a clock time compares directly with "until 14:00".
                : Loc.F("Battery until ~{0}", Outages.Clock(i.Now.AddMinutes(m)));
        var unscheduled = f.Phase == OutagePhase.Unscheduled;
        var verdict = f.Verdict switch
        {
            OutageVerdict.Enough => unscheduled ? "" : " · " + Loc.T("enough"),
            OutageVerdict.Tight => " · " + (unscheduled ? Loc.T("unknown when the grid is back") : Loc.T("cutting it close")),
            _ => " · " + Loc.T("not enough"),
        };
        return Make(text, battery + verdict, f.Verdict, countdown);
    }

    /// <summary>The tooltip line: "Outage ends 14:00 (1:20)", "Outage planned until 14:00 (0:15)".</summary>
    public static string? TooltipLine(OutageCountdown? c) => c is null ? null
        : c.Early ? Loc.F("Grid back early, outage planned until {0} ({1})", Outages.Clock(c.Target), c.Text)
        : c.Overdue ? Loc.F("Outage planned until {0} ({1})", Outages.Clock(c.Target), c.Text)
        : Loc.F("Outage ends {0} ({1})", Outages.Clock(c.Target), c.Text);

    /// <summary>Outage-only mode's taskbar text: the timer, or why there is none.</summary>
    public static string OnlyStrip(OutageInput i, OutageTimer? t) =>
        t is not null ? t.Text : i.Days.Count == 0 ? Loc.T("No schedule") : Loc.T("No outages");

    /// <summary>Outage-only mode's tooltip line: "Grid off until 14:00, 1:20 left", "Next outage 16:30–20:00, in 3:20".</summary>
    public static string OnlyTooltip(OutageInput i, OutageTimer? t) =>
        i.Days.Count == 0 ? (i.Error is null ? Loc.T("Loading the outage schedule") : Loc.T("No outage schedule"))
        : t is null ? Loc.T("No outages scheduled")
        : t.GridOff ? Loc.F("Grid off until {0}, {1} left", Outages.Clock(t.Target), t.Text)
        : Loc.F("Next outage {0}, in {1}", Span(t.Period, i.Now), t.Text);

    /// <summary>"16:30–20:00", with "tomorrow" when it isn't today.</summary>
    public static string Span(OffPeriod p, DateTimeOffset now)
    {
        var r = Range(p.Start, p.LatestEnd);
        return Outages.KyivDay(p.Start) == Outages.KyivDay(now) ? r : Loc.F("tomorrow {0}", r);
    }

    static string Range(DateTimeOffset a, DateTimeOffset b) => a == b ? Outages.Clock(a) : $"{Outages.Clock(a)}–{Outages.Clock(b)}";

    /// <summary>"Updated 12:05 · today and tomorrow", or what went wrong.</summary>
    public static string Status(IReadOnlyList<DaySchedule> days, DateTimeOffset? updated, string? error, DateTimeOffset now)
    {
        if (error is not null && updated is null) return Loc.F("Could not load: {0}", Loc.T(error));
        if (updated is not { } u) return days.Count == 0 ? Loc.T("Not loaded yet") : Loc.T("Saved earlier");
        var today = Outages.KyivDay(now);
        var text = days.Any(d => d.Day > today)
            ? Loc.F("Updated {0} · today and tomorrow", Outages.Clock(u))
            : Loc.F("Updated {0} · tomorrow is not published yet", Outages.Clock(u));
        return error is null ? text : text + " · " + Loc.F("last try failed: {0}", Loc.T(error));
    }
}
