// SPDX-License-Identifier: GPL-2.0-or-later
// The full history window's view: zooming, moving along and the edges it stays within.

using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public sealed class ChartViewTests
{
    const double Now = 1_000_000, Day = 24 * 3600, Earliest = Now - 7 * Day;

    [Fact]
    public void LastSpanEndsNowAndStopsAtTheOldestReading()
    {
        Assert.Equal(new ChartView(Now - 3 * 3600, Now), ChartView.Last(3 * 3600, Now, Earliest));
        // Asked for more than is kept: everything kept.
        Assert.Equal(new ChartView(Earliest, Now), ChartView.Last(14 * Day, Now, Earliest));
    }

    [Fact]
    public void WheelZoomKeepsThePointerTimeInPlace()
    {
        var view = new ChartView(Now - 4 * 3600, Now);
        var at = Now - 3600;
        var zoomed = view.Zoom(at, 0.5, Earliest, Now);
        Assert.Equal(2 * 3600, zoomed.Span, 6);
        // The pointer's time sits at the same share of the width as before.
        Assert.Equal((at - view.From) / view.Span, (at - zoomed.From) / zoomed.Span, 6);
    }

    [Fact]
    public void ZoomStopsAtTwoMinutesAndAtEverythingKept()
    {
        var view = new ChartView(Now - 600, Now);
        Assert.Equal(ChartView.MinSpan, view.Zoom(Now - 300, 0.01, Earliest, Now).Span, 6);
        Assert.Equal(new ChartView(Earliest, Now), view.Zoom(Now - 300, 1e6, Earliest, Now));
    }

    [Fact]
    public void PanningStopsAtNowAndAtTheOldestReading()
    {
        var view = new ChartView(Now - 3600, Now);
        Assert.Equal(view, view.Pan(0.5, Earliest, Now));
        var back = view.Pan(-0.5, Earliest, Now);
        Assert.Equal(new ChartView(Now - 5400, Now - 1800), back);
        Assert.Equal(Earliest, new ChartView(Earliest + 60, Earliest + 3660).Pan(-1, Earliest, Now).From);
    }

    [Fact]
    public void DraggingEitherWaySelectsTheStretch()
    {
        Assert.Equal(new ChartView(Now - 7200, Now - 3600), ChartView.Between(Now - 3600, Now - 7200, Earliest, Now));
        // A tiny drag still shows two minutes.
        Assert.Equal(ChartView.MinSpan, ChartView.Between(Now - 3600, Now - 3590, Earliest, Now).Span, 6);
    }

    [Fact]
    public void FollowsWhileTheRightEdgeIsAtNow()
    {
        Assert.True(new ChartView(Now - 3600, Now).Follows(Now + 2));
        Assert.False(new ChartView(Now - 7200, Now - 3600).Follows(Now));
    }

    [Fact]
    public void InsideKeepsOnePointBeyondEachEdge()
    {
        var points = Enumerable.Range(0, 10).Select(i => new HistoryPoint(i * 60.0, 1, 2, 50)).ToList();
        var inside = new ChartView(150, 330).Inside(points);
        Assert.Equal([120.0, 180, 240, 300, 360], inside.Select(p => p.T));
    }

    [Theory]
    [InlineData(3 * 3600, 30 * 60)]
    [InlineData(6 * 3600, 3600)]
    [InlineData(24 * 3600, 6 * 3600)]
    [InlineData(7 * 24 * 3600, 24 * 3600)]
    [InlineData(14 * 24 * 3600, 2 * 24 * 3600)]
    public void TimeMarksSpaceOutForLongerSpans(double range, double step)
    {
        var ticks = ChartScale.TimeTicks(Now - range, Now, 0);
        Assert.True(ticks.Count >= 2);
        Assert.All(ticks.Skip(1).Zip(ticks), pair => Assert.Equal(step, pair.First - pair.Second, 6));
    }

    [Fact]
    public void LongSpansLabelTheDay()
    {
        Assert.Equal("HH:mm", ChartScale.TickFormat(Day));
        Assert.Equal("ddd d", ChartScale.TickFormat(7 * Day));
        Assert.Equal("ddd HH:mm", ChartScale.HoverFormat(3 * Day));
    }
}
