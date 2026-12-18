// SPDX-License-Identifier: GPL-2.0-or-later
// What the schedule card in the window draws: a 24-hour ring (midnight at the top,
// one segment per half hour) or strips for today and tomorrow, the ring's centre,
// the day's total and its outages. Ukrainian build only. Translated from
// Sources/BluettiMonitor/ScheduleView.swift on the ukraine branch; the drawing is
// in the app, everything it draws from is here.

namespace Bluetti.Core;

/// <summary>How the card draws the day: a 24-hour ring, or strips for today and tomorrow.</summary>
public enum ScheduleStyle { Ring, Strips }

public enum RingSymbol { Emergency, Calendar, PowerOn, PowerOff }

public enum RingTint { Secondary, Green, Red }

/// <summary>The ring's centre: an icon, a value ("2 h 30 min") and a caption ("until the outage").</summary>
public sealed record RingCenter(RingSymbol Symbol, RingTint Tint, string Value, string Caption);

/// <summary>A stretch of equal slots, from and to in slot units; Past when it ends before now.</summary>
public readonly record struct SlotRun(double From, double To, Slot? Slot, bool Past);

public static class OutageCard
{
    /// <summary>Position of now in today's slots (0..48).</summary>
    public static double NowSlot(OutageInfo info) => (info.Now - info.DayStart).TotalSeconds / 1800;

    public static DateTimeOffset ShownDay(OutageInfo info, bool tomorrow) => tomorrow ? Outages.NextDay(info.DayStart) : info.DayStart;

    /// <summary>The ring's centre: for today, how long until the power changes; for tomorrow, the day's total.</summary>
    public static RingCenter Center(OutageInfo info, bool tomorrow)
    {
        if (info.Emergency is not null)
            return new(RingSymbol.Emergency, RingTint.Red, Loc.T("Emergency"), Loc.T("the schedule may not apply"));
        var slots = tomorrow ? info.Tomorrow : info.Today;
        if (slots is null)
            return new(RingSymbol.Calendar, RingTint.Secondary, tomorrow ? Loc.T("Tomorrow") : Loc.T("Today"), Loc.T("not published yet"));
        if (tomorrow)
        {
            var offMinutes = slots.Count(s => s != Slot.On) * 30;
            return new(RingSymbol.Calendar, RingTint.Secondary, offMinutes == 0 ? Loc.T("No outages") : Format.Minutes(offMinutes),
                offMinutes == 0 ? Loc.T("planned tomorrow") : Loc.T("without power tomorrow"));
        }
        var all = slots.Concat(info.Tomorrow ?? []).ToArray();
        var now = NowSlot(info);
        var i = (int)Math.Floor(now);
        if (i < 0 || i >= all.Length) return new(RingSymbol.Calendar, RingTint.Secondary, Loc.T("Today"), "");
        var on = all[i] == Slot.On;
        // Power: until the first slot that may be off. Outage: until power is surely back.
        int? next = null;
        for (var j = i + 1; j < all.Length; j++)
            if (on ? all[j] != Slot.On : all[j] == Slot.On) { next = j; break; }
        var symbol = on ? RingSymbol.PowerOn : RingSymbol.PowerOff;
        var tint = on ? RingTint.Green : RingTint.Secondary;
        if (next is not { } n)
            return new(symbol, tint, on ? Loc.T("Power on") : Loc.T("Power off"), on ? Loc.T("no more outages planned") : Loc.T("until the end of the schedule"));
        var minutes = (int)Math.Round((n - now) * 30, MidpointRounding.AwayFromZero);
        return new(symbol, tint, Format.Minutes(minutes), on ? Loc.T("until the outage") : Loc.T("until power is back"));
    }

    /// <summary>Outages of the shown day (one that runs on past midnight ends at 24:00 here).</summary>
    public static IReadOnlyList<OffPeriod> DayPeriods(Slot[]? slots, DateTimeOffset day) =>
        slots is { Length: 48 }
            ? Outages.OffPeriods([new DaySchedule(day, new Dictionary<string, Slot[]> { ["q"] = slots })], "q")
            : [];

    /// <summary>
    /// The whole day as runs of one state: power on, off, or maybe off, in order from
    /// midnight to midnight, for the list under the schedule. Empty without a day's slots.
    /// </summary>
    public static IReadOnlyList<DayStretch> DayStretches(Slot[]? slots, DateTimeOffset day)
    {
        if (slots is not { Length: 48 }) return [];
        var list = new List<DayStretch>();
        var start = 0;
        for (var i = 1; i <= 48; i++)
        {
            if (i < 48 && slots[i] == slots[start]) continue;
            list.Add(new DayStretch(day.AddSeconds(start * 1800), day.AddSeconds(i * 1800), slots[start]));
            start = i;
        }
        return list;
    }

    /// <summary>A stretch's range: "03:30–05:00", with "24:00" at the end of the day.</summary>
    public static string StretchText(DayStretch s, DateTimeOffset day) => $"{Clock(s.Start, day)}–{Clock(s.End, day)}";

    /// <summary>A stretch's start and end for the day list, which puts them on two lines: "05:30", "24:00".</summary>
    public static (string Start, string End) StretchLines(DayStretch s, DateTimeOffset day) => (Clock(s.Start, day), Clock(s.End, day));

    /// <summary>A short length for the two-column list: "3h 30m", "1h", "30m".</summary>
    public static string Length(TimeSpan t)
    {
        var minutes = (int)Math.Round(t.TotalMinutes);
        int h = minutes / 60, m = minutes % 60;
        return h == 0 ? Loc.F("{0}m", m) : m == 0 ? Loc.F("{0}h", h) : Loc.F("{0}h {1}m", h, m);
    }

    /// <summary>"HH:mm"; the end of the shown day reads better as 24:00 than 00:00.</summary>
    public static string Clock(DateTimeOffset t, DateTimeOffset day) =>
        t >= day.AddHours(23.9) && Outages.KyivDay(t) != Outages.KyivDay(day) ? "24:00" : Outages.Clock(t);

    /// <summary>One outage of the day: "14:00–16:30", or one time when it's only a "maybe".</summary>
    public static string PeriodText(OffPeriod p, DateTimeOffset day) =>
        p.End > p.Start ? $"{Clock(p.Start, day)}–{Clock(p.End, day)}" : Clock(p.Start, day);

    /// <summary>"back by 17:00", when the switching half hour follows the definite part.</summary>
    public static string? BackBy(OffPeriod p, DateTimeOffset day) => p.LatestEnd > p.End ? Loc.F("back by {0}", Clock(p.LatestEnd, day)) : null;

    /// <summary>The line under the ring: "Off 4 h, up to 5 h".</summary>
    public static string Summary(Slot[]? slots, bool tomorrow)
    {
        if (slots is null) return tomorrow ? Loc.T("Tomorrow's schedule is not published yet") : Loc.T("No schedule for today");
        var (off, maybe) = Minutes(slots);
        if (off + maybe == 0) return Loc.T("No outages planned");
        return maybe > 0 ? Loc.F("Off {0}, up to {1}", Format.Minutes(off), Format.Minutes(off + maybe)) : Loc.F("Off {0}", Format.Minutes(off));
    }

    /// <summary>Beside a strip: "off 4 h–5 h".</summary>
    public static string StripTotal(Slot[]? slots)
    {
        if (slots is null) return "";
        var (off, maybe) = Minutes(slots);
        if (off + maybe == 0) return Loc.T("no outages");
        return maybe > 0 ? Loc.F("off {0}–{1}", Format.Minutes(off), Format.Minutes(off + maybe)) : Loc.F("off {0}", Format.Minutes(off));
    }

    static (int Off, int Maybe) Minutes(Slot[] slots) =>
        (slots.Count(s => s == Slot.Off) * 30, slots.Count(s => s == Slot.Maybe) * 30);

    /// <summary>
    /// What a stretch of the bar is, for its tooltip: "Outage 08:00–11:30". The whole
    /// stretch of equal half hours around <paramref name="slot"/>, not split at now.
    /// </summary>
    public static string RangeText(Slot[] slots, int slot)
    {
        var s = slots[slot];
        int from = slot, to = slot + 1;
        while (from > 0 && slots[from - 1] == s) from--;
        while (to < slots.Length && slots[to] == s) to++;
        static string At(int i) => $"{i / 2:00}:{(i % 2) * 30:00}";
        var what = s switch { Slot.Off => Loc.T("Outage"), Slot.Maybe => Loc.T("Maybe"), _ => Loc.T("Power on") };
        return $"{what} {At(from)}–{At(to)}";
    }

    /// <summary>A half hour of a day whose schedule isn't out yet: "Not published yet 14:00–14:30".</summary>
    public static string UnpublishedText(int slot)
    {
        static string At(int i) => $"{i / 2:00}:{(i % 2) * 30:00}";
        return Loc.T("Not published yet") + $" {At(slot)}–{At(slot + 1)}";
    }

    /// <summary>Stretches of equal slots, split at now so the past part can be dimmed.</summary>
    public static IReadOnlyList<SlotRun> Runs(Slot[]? slots, double? now)
    {
        var cuts = new SortedSet<double> { 0, 48 };
        for (var i = 1; i < 48; i++)
            if (slots?[i] != slots?[i - 1]) cuts.Add(i);
        if (now is > 0 and < 48) cuts.Add(now.Value);
        var list = cuts.ToList();
        return list.Zip(list.Skip(1), (a, b) => new SlotRun(a, b, slots?[Math.Min(47, (int)a)], now is { } n && b <= n)).ToList();
    }

    /// <summary>
    /// Colours the tray icon: during an outage, and in the last hour before one, when
    /// there is still time to charge or cut the load. Earlier, the forecast is only in
    /// the window, so a charging battery doesn't look like a problem.
    /// </summary>
    public static OutageVerdict? IconVerdict(OutageForecast? f, DateTimeOffset now)
    {
        if (f is null) return null;
        if (f.Phase == OutagePhase.Next && f.Period is { } p && p.Start - now > TimeSpan.FromHours(1)) return null;
        return f.Verdict;
    }
}

/// <summary>A run of the day with one state, from <paramref name="Start"/> to <paramref name="End"/>.</summary>
public sealed record DayStretch(DateTimeOffset Start, DateTimeOffset End, Slot State);
