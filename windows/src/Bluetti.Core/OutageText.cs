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

    /// <summary>The hover line on the schedule bar: "If the grid goes off now: until 21:09 (~6 h 9 min)".</summary>
    public string Until(DateTimeOffset now) => Minutes is { } m
        ? $"If the grid goes off now: until {Day(now, now.AddMinutes(m))}{Outages.Clock(now.AddMinutes(m))} (~{Format.Minutes(m)})"
        : "If the grid goes off now: nothing draws power";

    /// <summary>"" today, "tomorrow " the next day, "Sat " after that (Kyiv days).</summary>
    static string Day(DateTimeOffset now, DateTimeOffset at)
    {
        var days = (Outages.KyivDay(at) - Outages.KyivDay(now)).TotalDays;
        return days < 0.5 ? "" : days < 1.5 ? "tomorrow " : Outages.InKyiv(at).ToString("ddd ", System.Globalization.CultureInfo.InvariantCulture);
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
        t.GridOff ? $"Outage ends {Outages.Clock(t.Target)} ({t.Text})" : $"Next outage {Span(t.Period, i.Now)} ({t.Text})";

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
        if (Countdown(i) is { Early: false }) return null;
        var watts = loadW ?? r.TotalOut;
        if (watts <= PowerAverage.IdleWatts) return new GridOffProjection(watts, soc, null);
        var minutes = (int)Math.Round(soc / 100 * cap * r.Efficiency / watts * 60, MidpointRounding.AwayFromZero);
        return new GridOffProjection(watts, soc, Math.Min(minutes, Reading.MaxEtaMinutes));
    }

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
        var title = $"Queue {i.Queue}";
        Slot[]? Slots(DateTimeOffset day) => OutageSchedule.SlotsFor(i.Days, day, i.Queue);
        OutageInfo Make(string text, string? detail, OutageVerdict? verdict = null, OutageCountdown? countdown = null) =>
            new(title, text, detail, verdict, countdown, i.Emergency, Slots(today), Slots(Outages.NextDay(today)), today, i.Now);

        if (i.Days.Count == 0)
            return Make(i.Error is null ? "Loading the schedule..." : "No schedule", i.Error);

        // Outage-only mode: what the schedule says, with nothing about a battery.
        if (i.StationOff)
        {
            var t = Outages.Timer(i.Periods, i.Now);
            return t is { GridOff: true }
                ? Make($"Grid off until {Range(t.Period.PlannedEnd, t.Period.LatestEnd)}", null, countdown: Countdown(i))
                : Make(t is null ? "No outages scheduled" : $"Next outage {Span(t.Period, i.Now)}", null);
        }

        var countdown = Countdown(i);
        var f = Forecast(i);
        if (f is null)
        {
            if (countdown is { Early: true } e)
                return Make($"Grid back early, planned off until {Outages.Clock(e.Target)}", null, countdown: countdown);
            var next = Outages.NextOffPeriod(i.Periods, i.Now);
            return Make(next is null ? "No outages scheduled" : $"Next outage {Span(next, i.Now)}",
                i.Reading is null ? "No data from the station" : null);
        }
        var text = f.Phase switch
        {
            _ when countdown is { Early: true } c => $"Grid back early, planned off until {Outages.Clock(c.Target)}",
            OutagePhase.Now when countdown is { Overdue: true } c => $"Grid still off, planned until {Outages.Clock(c.Target)}",
            OutagePhase.Now => $"Grid off until {Range(f.Period!.End, f.Period.LatestEnd)}",
            OutagePhase.Next => $"Next outage {Span(f.Period!, i.Now)}",
            _ when countdown is { Overdue: true } c => $"Grid still off, planned until {Outages.Clock(c.Target)}",
            _ => "Grid off, not on the schedule",
        };
        var battery = f.Runtime is not { } m ? "Battery is not running down"
            : f.Phase == OutagePhase.Next
                ? $"From {f.StartSoc:0}% at {Outages.Clock(f.Period!.Start)}: ~{Format.Minutes(m)} at {Format.Power(f.LoadW)}"
                // While the grid is off, a clock time compares directly with "until 14:00".
                : $"Battery until ~{Outages.Clock(i.Now.AddMinutes(m))}";
        var unscheduled = f.Phase == OutagePhase.Unscheduled;
        var verdict = f.Verdict switch
        {
            OutageVerdict.Enough => unscheduled ? "" : " · enough",
            OutageVerdict.Tight => unscheduled ? " · unknown when the grid is back" : " · cutting it close",
            _ => " · not enough",
        };
        return Make(text, battery + verdict, f.Verdict, countdown);
    }

    /// <summary>The tooltip line: "Outage ends 14:00 (1:20)", "Outage planned until 14:00 (0:15)".</summary>
    public static string? TooltipLine(OutageCountdown? c) => c is null ? null
        : c.Early ? $"Grid back early, outage planned until {Outages.Clock(c.Target)} ({c.Text})"
        : c.Overdue ? $"Outage planned until {Outages.Clock(c.Target)} ({c.Text})"
        : $"Outage ends {Outages.Clock(c.Target)} ({c.Text})";

    /// <summary>Outage-only mode's taskbar text: the timer, or why there is none.</summary>
    public static string OnlyStrip(OutageInput i, OutageTimer? t) =>
        t is not null ? t.Text : i.Days.Count == 0 ? "No schedule" : "No outages";

    /// <summary>Outage-only mode's tooltip line: "Grid off until 14:00, 1:20 left", "Next outage 16:30–20:00, in 3:20".</summary>
    public static string OnlyTooltip(OutageInput i, OutageTimer? t) =>
        i.Days.Count == 0 ? (i.Error is null ? "Loading the outage schedule" : "No outage schedule")
        : t is null ? "No outages scheduled"
        : t.GridOff ? $"Grid off until {Outages.Clock(t.Target)}, {t.Text} left"
        : $"Next outage {Span(t.Period, i.Now)}, in {t.Text}";

    /// <summary>"16:30–20:00", with "tomorrow" when it isn't today.</summary>
    public static string Span(OffPeriod p, DateTimeOffset now)
    {
        var r = Range(p.Start, p.LatestEnd);
        return Outages.KyivDay(p.Start) == Outages.KyivDay(now) ? r : $"tomorrow {r}";
    }

    static string Range(DateTimeOffset a, DateTimeOffset b) => a == b ? Outages.Clock(a) : $"{Outages.Clock(a)}–{Outages.Clock(b)}";

    /// <summary>"Updated 12:05 · today and tomorrow", or what went wrong.</summary>
    public static string Status(IReadOnlyList<DaySchedule> days, DateTimeOffset? updated, string? error, DateTimeOffset now)
    {
        if (error is not null && updated is null) return $"Could not load: {error}";
        if (updated is not { } u) return days.Count == 0 ? "Not loaded yet" : "Saved earlier";
        var today = Outages.KyivDay(now);
        var text = days.Any(d => d.Day > today)
            ? $"Updated {Outages.Clock(u)} · today and tomorrow"
            : $"Updated {Outages.Clock(u)} · tomorrow is not published yet";
        return error is null ? text : $"{text} · last try failed: {error}";
    }
}
