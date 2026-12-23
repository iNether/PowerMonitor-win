// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using System.Text.Json;
using Bluetti.Core.LocalApi;
using Xunit;

namespace Bluetti.Core.Tests;

public class PageViewTests
{
    [Fact]
    public void TheRowsAreTheWindows()
    {
        var r = new Reading { Model = "AC500", Soc = 50, AcIn = 400, DcIn = 0, AcOut = 150, DcOut = 0, GridVoltage = 200, AcOn = true, DcOn = true };
        var rows = WindowRows.For(r, new GridRange());
        Assert.Equal(["Input", "Output", "Grid", "AC output", "DC output"], rows.Select(x => x.Label));
        Assert.Equal("200 V", rows[2].Value);
        // Below the yellow limit, as on the strip.
        Assert.Equal(VoltageLevel.Warning, rows[2].Level);
        Assert.Equal(VoltageLevel.Danger, WindowRows.For(r with { GridVoltage = 170 }, new GridRange())[2].Level);
        Assert.Equal("On", rows[3].Value);
        Assert.Equal(Output.Ac, rows[3].Output);
        // A station on the grid that reports 0 V gets no grid row.
        Assert.DoesNotContain(WindowRows.For(r with { GridVoltageHidden = true }, new GridRange()), x => x.Label == "Grid");
    }

    [Fact]
    public void TurningOffAsksOnlyWhenSomethingIsPluggedIn()
    {
        var r = new Reading { Model = "AC180", AcOut = 0.4, DcOut = 35 };
        Assert.Null(WindowRows.OffQuestion(r, Output.Ac));
        var q = WindowRows.OffQuestion(r, Output.Dc);
        Assert.Equal("Turn off DC output?", q?.Title);
        Assert.Contains("35 W", q?.Text);
        // Unknown load: ask.
        Assert.NotNull(WindowRows.OffQuestion(new Reading { Model = "AC180" }, Output.Ac));
    }

    [Fact]
    public void TheChartIsDrawnAsTheWindowDrawsIt()
    {
        const double to = 1_800_000_000, from = to - 3600;
        // A reading a minute, with a 20-minute gap in the middle.
        var points = Enumerable.Range(0, 61).Select(i => from + i * 60).Where(t => t < from + 1200 || t > from + 2400)
            .Select(t => new HistoryPoint(t, 300, 150, 60)).ToList();
        points.Add(new HistoryPoint(from - 600, 5000, 5000, 60)); // before the span: not drawn, not counted
        var plan = new List<PlanSpan> { new(from - 7200, from + 1800, "off"), new(from + 1800, to + 7200, "on"), new(to + 7200, to + 9000, "maybe") };
        var json = JsonDocument.Parse(PageJson.Chart(points, from, to, 7200, null, 3072, 300,
            t => t < from + 600 ? "AC300" : null, plan, CultureInfo.InvariantCulture)).RootElement;
        Assert.Equal(3072, json.GetProperty("top").GetDouble());
        Assert.False(json.GetProperty("days").GetBoolean());
        // The window's gridlines on the square-root scale: 200, 800 and 1800 W, then the top.
        Assert.Equal(["200 W", "800 W", "1.8 kW", "3.07 kW"], json.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("label").GetString()));
        Assert.Equal(Math.Sqrt(800.0 / 3072), json.GetProperty("lines")[1].GetProperty("height").GetDouble(), 3);
        // Time marks every 15 minutes in the PC's time (UTC+2 here), away from the edges.
        var ticks = json.GetProperty("ticks").EnumerateArray().Select(t => t.GetProperty("label").GetString()).ToList();
        Assert.All(ticks, t => Assert.Matches(@"^\d\d:(00|15|30|45)$", t));
        Assert.Equal(7200, json.GetProperty("offset").GetDouble());
        // Two runs, broken at the gap.
        var runs = json.GetProperty("runs").EnumerateArray().ToList();
        Assert.Equal(2, runs.Count);
        var first = runs[0][0];
        Assert.Equal(300, first[1].GetDouble());
        Assert.Equal(150, first[2].GetDouble());
        Assert.Equal(60, first[3].GetDouble());
        Assert.Equal("AC300", first[4].GetString());
        Assert.Equal(JsonValueKind.Null, runs[1][0][4].ValueKind);
        // Only the plan inside the span.
        Assert.Equal(["off", "on"], json.GetProperty("plan").EnumerateArray().Select(p => p[2].GetString()));
    }

    [Fact]
    public void ThePageOffersTheSpansTheHistoryHas()
    {
        const double now = 1_800_000_000;
        Assert.Equal([900.0], PageJson.Spans(now - 60, now).Select(s => s.Seconds));
        var week = PageJson.Spans(now - 10 * 86400, now);
        Assert.Equal(["15 min", "1 h", "24 h", "7 d", "All"], week.Select(s => s.Label));
        Assert.True(week[^1].All);
        Assert.Equal(10 * 86400, week[^1].Seconds);
    }
}
