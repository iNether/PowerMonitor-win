// SPDX-License-Identifier: GPL-2.0-or-later
using System.Text.Json;
using Bluetti.Core.LocalApi;
using Xunit;

namespace Bluetti.Core.Tests;

public class PageOutageTests
{
    static DateTimeOffset Day => Outages.KyivDay(2026, 12, 5);

    // off 10:00–12:00, maybe until 12:30; off 22:00 to midnight
    static readonly Slot[] Today = (new string('.', 20) + "XXXX~" + new string('.', 19) + "XXXX")
        .Select(c => c == 'X' ? Slot.Off : c == '~' ? Slot.Maybe : Slot.On).ToArray();

    internal static string Sample(string? onColour = null)
    {
        var periods = new[] { new OffPeriod(Day.AddHours(10), Day.AddHours(12), Day.AddHours(12.5)), new OffPeriod(Day.AddHours(22), Day.AddHours(24), Day.AddHours(24)) };
        var days = new[] { new DaySchedule(Day, new Dictionary<string, Slot[]> { ["1.1"] = Today }) };
        var now = Day.AddHours(9);
        var reading = new Reading { Soc = 60, AcIn = 400, AcOut = 300, Model = "AC500", Packs = 1, Updated = now };
        var input = new OutageInput("1.1", days, periods, null, null, reading, null, now, _ => 300);
        var timer = Outages.Timer(periods, now);
        var band = OutageText.IfGridOffNow(input, 300);
        return PageOutage.Json(new PageOutageInput(input, "Updated 08:55", OutageText.Countdown(input), timer,
            timer is null ? null : OutageText.ScheduleLine(input, timer), true, null, null, band, null, null, new ScheduleColours(onColour)));
    }

    [Fact]
    public void TheScheduleCardIsTheWindows()
    {
        var json = JsonDocument.Parse(Sample("#00ff00")).RootElement;
        Assert.Equal("#00ff00", json.GetProperty("colours").GetProperty("on").GetString());
        // Counting down to the outage at 10:00: the schedule's timer with the bolt crossed out.
        var timer = json.GetProperty("timer");
        Assert.Equal("1:00", timer.GetProperty("text").GetString());
        Assert.Equal("off", timer.GetProperty("bolt").GetString());
        var today = json.GetProperty("days")[0];
        Assert.Equal("Today", today.GetProperty("label").GetString());
        Assert.Equal(18, today.GetProperty("now").GetDouble());
        Assert.Equal("off", today.GetProperty("slots")[20].GetString());
        Assert.Equal("Outage 10:00–12:00", today.GetProperty("texts")[21].GetString());
        // The past part of the morning is its own run, so it can be dimmed.
        var runs = today.GetProperty("runs").EnumerateArray().ToList();
        Assert.True(runs[0].GetProperty("past").GetBoolean());
        Assert.Equal(18, runs[0].GetProperty("to").GetDouble());
        Assert.True(runs.Single(r => r.GetProperty("from").GetDouble() == 20).GetProperty("gapBefore").GetBoolean());
        Assert.Equal(["on", "off", "maybe", "on", "off"], today.GetProperty("stretches").EnumerateArray().Select(s => s.GetProperty("state").GetString()));
        Assert.True(today.GetProperty("stretches")[0].GetProperty("now").GetBoolean());
        Assert.Equal("24:00", today.GetProperty("stretches")[4].GetProperty("to").GetString());
        // Tomorrow isn't out yet.
        var tomorrow = json.GetProperty("days")[1];
        Assert.Equal(JsonValueKind.Null, tomorrow.GetProperty("slots").ValueKind);
        Assert.StartsWith("Not published yet 00:00–00:30", tomorrow.GetProperty("texts")[0].GetString());
        // The battery band from now, shown on hover while the grid is on.
        var band = json.GetProperty("band");
        Assert.Equal(18, band.GetProperty("from").GetDouble());
        Assert.False(band.GetProperty("always").GetBoolean());
        Assert.True(band.GetProperty("now").GetProperty("slots").GetDouble() > 0);
        Assert.Equal("Planned: outage", json.GetProperty("planLabels").GetProperty("off").GetString());
    }
}

public class OutageGuessSettingTests
{
    [Fact]
    public void TheGuessStaysOnForOldSettingsAndCanBeTurnedOff()
    {
        Assert.True(new AppSettings().OutageGuess);
        // Settings saved before 1.4 have no such field: the guess shows, as it did.
        Assert.True(AppSettings.FromJson("{}")!.OutageGuess);
        Assert.False(AppSettings.FromJson("{\"outageGuess\": false}")!.OutageGuess);
    }
}
