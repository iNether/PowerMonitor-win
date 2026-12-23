// SPDX-License-Identifier: GPL-2.0-or-later
// What the web page shows, in the window's own words and figures (1.4): the app works
// them out once, so the page in a phone's browser says the same as the window on the PC.
// Only for the page: served while Settings' Web page is on, and not part of the API's
// promised shape.

using System.Globalization;
using System.Text.Json;

namespace Bluetti.Core.LocalApi;

/// <summary>A stretch of the planned outage schedule: "on", "off" or "maybe", in Unix seconds.</summary>
public sealed record PagePlan(double From, double To, string State);

/// <summary>
/// The window's top part for the page: the title and source, the battery, the time until full or empty,
/// the rows, the status, and what the chart needs to look like the window's.
/// </summary>
/// <param name="ChartTop">Settings' fixed top for the chart, in watts; null to follow the capacity.</param>
/// <param name="Earliest">The oldest kept reading, Unix seconds.</param>
/// <param name="HomeSpan">The chart span the window opens with, in seconds.</param>
/// <param name="OutageJson">The outages build's schedule card as a JSON object; null in the main build.</param>
/// <param name="ShowStation">False in the outages build's outage-only mode: no station, so the window shows only the schedule.</param>
public sealed record PageView(
    string Title, string Source, double? Percent, string Eta, string Average,
    string Status, string? StatusTip, IReadOnlyList<WindowRow> Rows,
    bool Connected, bool Switching, bool RemoteControl, Reading? Latest,
    double? ChartTop, double? CapacityWh, double Earliest, double HomeSpan,
    string? OutageJson = null, bool ShowStation = true);

public static class PageJson
{
    /// <summary>The chart's spans, as in the history window: none longer than the history kept, then all of it.</summary>
    public static IReadOnlyList<(double Seconds, string Label, bool All)> Spans(double earliest, double now)
    {
        var all = now - earliest;
        var list = new[] { 15 * 60.0, 3600, 24 * 3600, 7 * 86400, 30 * 86400, 365 * 86400 }
            .Where((s, i) => i == 0 || s < all)
            .Select(s => (s, ChartView.Label(s), false)).ToList();
        if (all > list[^1].s + 3600) list.Add((Math.Min(all, History.MaxKeep), Loc.T("All"), true));
        return list;
    }

    public static string View(PageView v, DateTimeOffset now) => ApiJson.Write(w =>
    {
        w.WriteNumber("schema", ApiJson.Schema);
        w.WriteString("time", now);
        w.WriteString("title", v.Title);
        w.WriteBoolean("station", v.ShowStation);
        w.WriteString("source", v.Source);
        ApiJson.Number(w, "percent", v.Percent);
        w.WriteString("eta", v.Eta);
        w.WriteString("average", v.Average);
        w.WriteString("status", v.Status);
        ApiJson.Text(w, "statusTip", v.StatusTip);
        w.WriteBoolean("connected", v.Connected);
        w.WriteBoolean("switching", v.Switching);
        w.WriteBoolean("remoteControl", v.RemoteControl);
        w.WriteStartArray("rows");
        foreach (var r in v.Rows)
        {
            w.WriteStartObject();
            w.WriteString("label", r.Label);
            w.WriteString("value", r.Value);
            ApiJson.Text(w, "level", r.Level switch { VoltageLevel.Warning => "warning", VoltageLevel.Danger => "danger", _ => null });
            ApiJson.Text(w, "output", r.Output switch { Output.Ac => "ac", Output.Dc => "dc", _ => null });
            if (r.On is { } on) w.WriteBoolean("on", on);
            else w.WriteNull("on");
            // The switch shows only where the window shows it, and only while Settings allow remote control.
            w.WriteBoolean("canSwitch", r.CanSwitch && r.On is not null && v.RemoteControl);
            if (r.Output is { } output && WindowRows.OffQuestion(v.Latest, output) is { } q)
            {
                w.WriteStartObject("ask");
                w.WriteString("title", q.Title);
                w.WriteString("text", q.Text);
                w.WriteEndObject();
            }
            else w.WriteNull("ask");
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartObject("chart");
        ApiJson.Number(w, "custom", v.ChartTop);
        ApiJson.Number(w, "capacityWh", v.CapacityWh);
        w.WriteNumber("home", v.HomeSpan);
        w.WriteStartArray("spans");
        foreach (var (seconds, label, isAll) in Spans(v.Earliest, now.ToUnixTimeMilliseconds() / 1000.0))
        {
            w.WriteStartObject();
            w.WriteNumber("seconds", Math.Round(seconds));
            w.WriteString("label", label);
            w.WriteBoolean("all", isAll);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
        if (v.OutageJson is { } outage)
        {
            w.WritePropertyName("outage");
            w.WriteRawValue(outage);
        }
        else w.WriteNull("outage");
    });

    /// <summary>
    /// The chart from <paramref name="from"/> to <paramref name="to"/> (Unix seconds), drawn as the window
    /// draws it: the watt axis's top and gridlines on its square-root scale, the time marks and their
    /// labels in the PC's time, and the readings broken at gaps and thinned to about
    /// <paramref name="width"/> points. Each point is [time, in, out, battery %, other station or null].
    /// </summary>
    /// <param name="offset">The PC's offset from UTC at <paramref name="to"/>, in seconds.</param>
    public static string Chart(IReadOnlyList<HistoryPoint> all, double from, double to, double offset, double? custom, double? capacityWh,
        int width, Func<double, string?>? other, IReadOnlyList<PagePlan> plan, CultureInfo culture) => ApiJson.Write(w =>
    {
        var points = all.Where(p => p.T >= from && p.T <= to).ToList();
        var top = ChartScale.Top(custom, capacityWh, points.Count == 0 ? 0 : points.Max(p => Math.Max(p.Input, p.Output)));
        w.WriteNumber("schema", ApiJson.Schema);
        w.WriteNumber("from", Math.Round(from, 3));
        w.WriteNumber("to", Math.Round(to, 3));
        w.WriteNumber("offset", offset);
        w.WriteNumber("top", Math.Round(top, 2));
        w.WriteBoolean("days", to - from > 24 * 3600);
        w.WriteStartArray("lines");
        foreach (var watts in ChartScale.GridWatts(top))
        {
            w.WriteStartObject();
            w.WriteNumber("height", Math.Round(ChartScale.WattHeight(watts, top), 4));
            w.WriteString("label", ChartScale.Label(watts));
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("ticks");
        var format = ChartScale.TickFormat(to - from);
        foreach (var t in ChartScale.TimeTicks(from, to, offset))
        {
            w.WriteStartObject();
            w.WriteNumber("time", Math.Round(t, 3));
            w.WriteString("label", DateTimeOffset.FromUnixTimeMilliseconds((long)(t * 1000)).ToOffset(TimeSpan.FromSeconds(offset)).ToString(format, culture));
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("runs");
        var count = Math.Max(1, points.Count);
        foreach (var run in HistoryMath.Runs(points))
        {
            w.WriteStartArray();
            foreach (var p in HistoryMath.Downsample(run, Math.Max(2, width * run.Count / count)))
            {
                w.WriteStartArray();
                w.WriteNumberValue(Math.Round(p.T, 1));
                Value(w, p.Input);
                Value(w, p.Output);
                Value(w, double.IsNaN(p.Soc) || p.Soc < 0 ? null : p.Soc);
                if (other?.Invoke(p.T) is { } station) w.WriteStringValue(station);
                else w.WriteNullValue();
                w.WriteEndArray();
            }
            w.WriteEndArray();
        }
        w.WriteEndArray();
        w.WriteStartArray("plan");
        foreach (var s in plan)
        {
            if (s.To <= from || s.From >= to) continue;
            w.WriteStartArray();
            w.WriteNumberValue(Math.Round(s.From, 1));
            w.WriteNumberValue(Math.Round(s.To, 1));
            w.WriteStringValue(s.State);
            w.WriteEndArray();
        }
        w.WriteEndArray();
    });

    static void Value(Utf8JsonWriter w, double? v)
    {
        if (v is { } x && double.IsFinite(x)) w.WriteNumberValue(Math.Round(x, 1));
        else w.WriteNullValue();
    }
}
