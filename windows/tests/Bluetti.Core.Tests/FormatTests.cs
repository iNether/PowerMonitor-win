// SPDX-License-Identifier: GPL-2.0-or-later
using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class FormatTests
{
    [Theory]
    [InlineData(0, null)]
    [InlineData(10.9, null)]
    [InlineData(11, "11s ago")]
    [InlineData(59, "59s ago")]
    [InlineData(60, "1m ago")]
    [InlineData(3599, "59m ago")]
    [InlineData(7300, "2h ago")]
    [InlineData(-3, null)] // clock moved back
    public void AgoSaysHowLongAgoOnceOverTenSeconds(double seconds, string? text) =>
        Assert.Equal(text, Format.Ago(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData(0, "Connecting... estimate: 15 seconds")]
    [InlineData(2.5, "Connecting... estimate: 13 seconds")]
    [InlineData(14.2, "Connecting... estimate: 1 second")]
    [InlineData(15, "Connecting... taking longer than usual")]
    [InlineData(40, "Connecting... taking longer than usual")]
    public void ConnectingCountsDown(double seconds, string text) =>
        Assert.Equal(text, Format.Connecting(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData("the encryption key exchange did not finish in 15 s. The station may not have sent its challenge.", "Bluetooth handshake timed out")]
    [InlineData("no answer from 192.168.1.10:502", "No answer over Wi-Fi")]
    [InlineData("timed out after 4 bytes: 01030C", "No answer from the station")]
    [InlineData("No Wi-Fi address set", "No Wi-Fi address set")]
    [InlineData("The station's Bluetooth service is missing", "Station busy or out of reach")]
    [InlineData("The station's Bluetooth characteristics are missing", "Unknown Bluetooth layout")]
    [InlineData("something odd happened while reading the registers of the station. More here.",
        "Something odd happened while reading the registers of the station")]
    [InlineData("something odd happened while reading the registers of the station and then something else went wrong too",
        "Something odd happened while reading the registers of the station and then…")]
    public void ProblemIsShort(string message, string text) =>
        Assert.Equal(text, Format.Problem(message));

    [Theory]
    [InlineData("Station AA:BB not found. Is it in range and switched on?", "Station AA:BB not found.\nIs it in range and switched on?")]
    [InlineData("no answer from 192.168.1.20:502", "No answer from 192.168.1.20:502")]
    public void ProblemLinesPutsEachSentenceOnItsOwnLine(string message, string text) =>
        Assert.Equal(text, Format.ProblemLines(message));
}
