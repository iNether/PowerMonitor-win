// SPDX-License-Identifier: GPL-2.0-or-later
using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class FormatTests
{
    [Theory]
    [InlineData(0, "Updated just now")]
    [InlineData(4.9, "Updated just now")]
    [InlineData(12, "Updated 12 s ago")]
    [InlineData(59, "Updated 59 s ago")]
    [InlineData(60, "Updated 1 min ago")]
    [InlineData(3599, "Updated 59 min ago")]
    [InlineData(7300, "Updated 2 h ago")]
    [InlineData(-3, "Updated just now")] // clock moved back
    public void UpdatedSaysHowLongAgo(double seconds, string text) =>
        Assert.Equal(text, Format.Updated(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData(0, "Connecting... estimate: 15 seconds")]
    [InlineData(2.5, "Connecting... estimate: 13 seconds")]
    [InlineData(14.2, "Connecting... estimate: 1 second")]
    [InlineData(15, "Connecting... taking longer than usual")]
    [InlineData(40, "Connecting... taking longer than usual")]
    public void ConnectingCountsDown(double seconds, string text) =>
        Assert.Equal(text, Format.Connecting(TimeSpan.FromSeconds(seconds)));
}
