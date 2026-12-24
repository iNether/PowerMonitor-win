// SPDX-License-Identifier: GPL-2.0-or-later
// The outages build's schedule card for the web page (1.4), in the window's own words:
// the countdown or timer with its bolt, today's and tomorrow's bars, the battery band
// if the grid went off now, tomorrow's guess while its plan isn't out, what the schedule
// means for the battery, and the day's list.

using System.Text.Json;

namespace Bluetti.Core.LocalApi;

/// <param name="Bolt">The bolt before the timer is shown; with its colour from Settings, if any.</param>
/// <param name="TimerColour">The timer's colour from Settings, if any.</param>
public sealed record PageOutageInput(OutageInput Input, string Status, OutageCountdown? Countdown, OutageTimer? Timer, string? TimerLine,
    bool Bolt, string? BoltColour, string? TimerColour, GridOffProjection? IfGridOffNow, GridOffProjection? IfGridOffByHistory,
    OutageGuess? Guess, ScheduleColours Colours);

public static class PageOutage
{
    public static string Json(PageOutageInput p)
    {
        var info = OutageText.Info(p.Input);
        var now = OutageCard.NowSlot(info);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("title", info.Title);
            w.WriteString("text", info.Text);
            ApiJson.Text(w, "detail", info.Detail);
            if (info.Verdict is { } v)
            {
                w.WriteStartObject("verdict");
                w.WriteString("tone", v switch { OutageVerdict.Short => "short", OutageVerdict.Tight => "tight", _ => "enough" });
                w.WriteString("label", v switch
                {
                    OutageVerdict.Short => Loc.T("Not enough battery"),
                    OutageVerdict.Tight => Loc.T("Tight"),
                    _ => Loc.T("Enough battery"),
                });
                w.WriteEndObject();
            }
            else w.WriteNull("verdict");
            if (info.Emergency is { } notice)
            {
                w.WriteStartObject("emergency");
                w.WriteString("title", Loc.T("Emergency outages"));
                w.WriteString("text", Loc.T(notice));
                w.WriteEndObject();
            }
            else w.WriteNull("emergency");
            Timer(w, p);
            w.WriteString("status", p.Status);
            w.WriteStartObject("colours");
            ApiJson.Text(w, "on", Hex(p.Colours.On));
            ApiJson.Text(w, "off", Hex(p.Colours.Off));
            ApiJson.Text(w, "maybe", Hex(p.Colours.Maybe));
            ApiJson.Text(w, "guess", Hex(p.Colours.Guess));
            w.WriteEndObject();
            w.WriteStartObject("planLabels");
            w.WriteString("on", Loc.T("Planned: power on"));
            w.WriteString("off", Loc.T("Planned: outage"));
            w.WriteString("maybe", Loc.T("Planned: possible outage"));
            w.WriteEndObject();
            if (p.IfGridOffNow is { } band)
            {
                w.WriteStartObject("band");
                w.WriteNumber("from", Math.Round(now, 3));
                // On battery the band stays shown; otherwise a finger on a bar shows it.
                w.WriteBoolean("always", band.OnBattery);
                w.WriteString("text", GridOffProjection.Block(info.Now, band, p.IfGridOffByHistory));
                Projection(w, "now", band);
                Projection(w, "usual", p.IfGridOffByHistory);
                w.WriteEndObject();
            }
            else w.WriteNull("band");
            w.WriteStartArray("days");
            Day(w, Loc.T("Today"), info.Today, info, false, now, null);
            Day(w, Loc.T("Tomorrow"), info.Tomorrow, info, true, null, info.Tomorrow is null ? p.Guess : null);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>The outage timer, as on the taskbar: the station's countdown during an outage, or else the schedule's timer.</summary>
    static void Timer(Utf8JsonWriter w, PageOutageInput p)
    {
        if (p.Countdown is null && p.Timer is null)
        {
            w.WriteNull("timer");
            return;
        }
        w.WriteStartObject("timer");
        w.WriteString("text", p.Countdown?.Text ?? p.Timer!.Text);
        ApiJson.Text(w, "tone", p.Countdown is { Early: true } ? "early" : p.Countdown is { Overdue: true } ? "overdue" : null);
        // Crossed out while counting to an outage.
        ApiJson.Text(w, "bolt", !p.Bolt ? null : p.Countdown is null && p.Timer is { GridOff: false } ? "off" : "on");
        ApiJson.Text(w, "colour", Hex(p.TimerColour));
        ApiJson.Text(w, "boltColour", Hex(p.BoltColour));
        if (p.Countdown is { } c)
        {
            w.WriteString("tip", Loc.T("Time to the planned end of the outage. Orange: the grid is back before it. Red: the planned end has passed and the grid is still off."));
            w.WriteString("words", c.Overdue ? Loc.F("{0} past the planned end of the outage", c.Text)
                : c.Early ? Loc.F("Grid back {0} before the planned end of the outage", c.Text)
                : Loc.F("{0} until the planned end of the outage", c.Text));
        }
        else
        {
            ApiJson.Text(w, "tip", p.TimerLine);
            w.WriteString("words", p.TimerLine ?? p.Timer!.Text);
        }
        w.WriteEndObject();
    }

    static void Projection(Utf8JsonWriter w, string name, GridOffProjection? p)
    {
        if (p is null)
        {
            w.WriteNull(name);
            return;
        }
        w.WriteStartObject(name);
        ApiJson.Number(w, "slots", p.Slots);
        w.WriteEndObject();
    }

    static void Day(Utf8JsonWriter w, string label, Slot[]? slots, OutageInfo info, bool tomorrow, double? now, OutageGuess? guess)
    {
        w.WriteStartObject();
        w.WriteString("label", label);
        w.WriteBoolean("today", !tomorrow);
        w.WriteNumber("start", tomorrow ? 48 : 0);
        w.WriteString("total", OutageCard.StripTotal(slots));
        w.WriteString("summary", OutageCard.Summary(slots, tomorrow));
        w.WriteString("notPublished", Loc.T("Not published yet"));
        if (slots is null) w.WriteNull("slots");
        else
        {
            w.WriteStartArray("slots");
            foreach (var s in slots) w.WriteStringValue(State(s));
            w.WriteEndArray();
        }
        if (now is { } n) w.WriteNumber("now", Math.Round(n, 3));
        else w.WriteNull("now");
        w.WriteStartArray("runs");
        if (slots is not null)
            foreach (var run in OutageCard.Runs(slots, now))
            {
                w.WriteStartObject();
                w.WriteNumber("from", Math.Round(run.From, 3));
                w.WriteNumber("to", Math.Round(run.To, 3));
                ApiJson.Text(w, "state", run.Slot is { } s ? State(s) : null);
                w.WriteBoolean("past", run.Past);
                // A 2 px gap where the state changes.
                w.WriteBoolean("gapBefore", run.From > 0 && run.From == Math.Round(run.From) && slots[(int)run.From - 1] != run.Slot);
                w.WriteBoolean("gapAfter", run.To < 48 && run.To == Math.Round(run.To) && slots[(int)run.To] != run.Slot);
                w.WriteEndObject();
            }
        w.WriteEndArray();
        w.WriteStartArray("guess");
        if (guess is not null)
            for (var i = 0; i < 48; i++)
            {
                // Neighbouring half hours of nearly the same share draw as one run, in steps of 0.05.
                var shade = Math.Round(guess.Opacity(i) * 20) / 20;
                if (shade <= 0) continue;
                var start = i;
                while (i + 1 < 48 && Math.Round(guess.Opacity(i + 1) * 20) / 20 == shade) i++;
                w.WriteStartObject();
                w.WriteNumber("from", start);
                w.WriteNumber("to", i + 1);
                w.WriteNumber("opacity", shade);
                w.WriteEndObject();
            }
        w.WriteEndArray();
        // What a finger on each half hour shows: the stretch's times, as the window's tooltip.
        w.WriteStartArray("texts");
        for (var i = 0; i < 48; i++)
            w.WriteStringValue(slots is null ? OutageCard.UnpublishedText(i) + (guess is null ? "" : "\n" + guess.Text(i)) : OutageCard.RangeText(slots, i));
        w.WriteEndArray();
        w.WriteStartArray("stretches");
        var day = OutageCard.ShownDay(info, tomorrow);
        foreach (var x in OutageCard.DayStretches(slots, day))
        {
            var (from, to) = OutageCard.StretchLines(x, day);
            var length = OutageCard.Length(x.End - x.Start);
            w.WriteStartObject();
            w.WriteString("from", from);
            w.WriteString("to", to);
            w.WriteString("state", State(x.State));
            w.WriteString("length", length);
            w.WriteBoolean("now", !tomorrow && x.Start <= info.Now && info.Now < x.End);
            w.WriteBoolean("past", !tomorrow && x.End <= info.Now);
            w.WriteString("words", (x.State switch { Slot.Off => Loc.T("Outage"), Slot.Maybe => Loc.T("Possible outage"), _ => Loc.T("Power on") })
                + $" {OutageCard.StretchText(x, day)}, {length}");
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    static string State(Slot s) => s switch { Slot.Off => "off", Slot.Maybe => "maybe", _ => "on" };

    static string? Hex(string? colour) => OutageColour.Parse(colour) is { } c ? $"#{c.R:x2}{c.G:x2}{c.B:x2}" : null;
}
