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
    public void NeedsAnHourOfHistory()
    {
        Assert.Null(HistoryMath.AverageOutput(Minutes(59, _ => 300)));
        Assert.Null(HistoryMath.AverageOutput([]));
    }

    [Fact]
    public void TheHoverLineSaysItComesFromTheHistory()
    {
        var now = Outages.KyivDay(2026, 12, 5).AddHours(9);
        Assert.Equal("At the usual load (from the history): until 15:09 (~6 h 9 min)",
            new GridOffProjection(300, 60, 369).UntilByHistory(now));
        Assert.Equal("At the usual load (from the history): nothing draws power",
            new GridOffProjection(0, 60, null).UntilByHistory(now));
    }
}
