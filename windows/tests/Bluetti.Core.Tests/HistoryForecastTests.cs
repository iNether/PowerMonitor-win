// SPDX-License-Identifier: GPL-2.0-or-later

using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class HistoryForecastTests
{
    static List<HistoryPoint> Minutes(int count, Func<int, double> output) =>
        Enumerable.Range(0, count).Select(i => new HistoryPoint(i * 60.0 + 30, 0, output(i), 60)).ToList();

    [Fact]
    public void AveragesTheGatheredMinutes()
    {
        // Half the hour at 100 W, half at 500 W.
        Assert.Equal(300, HistoryMath.AverageOutput(Minutes(60, i => i < 30 ? 100 : 500))!.Value, 6);
        // A whole day of 200 W with a 2 kW kettle for 10 minutes.
        Assert.Equal(200 + 1800.0 * 10 / 1440, HistoryMath.AverageOutput(Minutes(1440, i => i < 10 ? 2000 : 200))!.Value, 6);
    }

    [Fact]
    public void NeedsFiveMinutesOfHistory()
    {
        Assert.Null(HistoryMath.AverageOutput(Minutes(4, _ => 300)));
        Assert.Equal(300, HistoryMath.AverageOutput(Minutes(5, _ => 300))!.Value, 6);
        Assert.Null(HistoryMath.AverageOutput([]));
    }

    [Fact]
    public void TheHoverLineSaysItComesFromTheHistory()
    {
        var now = Outages.KyivDay(2026, 12, 5).AddHours(9);
        Assert.Equal("At the usual load of the last 6 h: until 15:09 (~6 h 9 min)",
            new GridOffProjection(300, 60, 369) { HistoryMinutes = 360 }.UntilByHistory(now));
        Assert.Equal("At the usual load of the last 25 min: nothing draws power",
            new GridOffProjection(0, 60, null) { HistoryMinutes = 25 }.UntilByHistory(now));
    }
}
