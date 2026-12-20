// SPDX-License-Identifier: GPL-2.0-or-later

using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class OutageNotifierTests
{
    // Sub-queue 6.2 on 05.12.2026: off 05:00–06:30, 10:30–13:30, 16:30–19:30, 22:30–24:00.
    const string Q62 = "..........XXX~......." + "XXXXXX~.....XXXXXX~.....XXX";

    static DateTimeOffset At(int h, int m = 0) => Outages.KyivDay(2026, 12, 5).AddHours(h).AddMinutes(m);

    static readonly List<DaySchedule> Days =
        [new(At(0), new Dictionary<string, Slot[]> { ["6.2"] = Q62.Select(c => c == 'X' ? Slot.Off : c == '~' ? Slot.Maybe : Slot.On).ToArray() })];

    static OutageInput Input(DateTimeOffset now, Reading? r = null, bool stationOff = false) =>
        new("6.2", Days, Outages.OffPeriods(Days, "6.2"), null, null, r, null, now, StationOff: stationOff);

    static Reading R(double soc, double acOut) => new() { Model = "AC500", Soc = soc, GridVoltage = 230, AcIn = acOut, AcOut = acOut, Packs = 1 };

    [Fact]
    public void WarnsTenMinutesBeforeOnceWhenOn()
    {
        var settings = new AppSettings { NotifyOutageSoon = true };
        var n = new OutageNotifier(() => settings);
        Assert.Empty(n.Check(Input(At(10, 15), stationOff: true), null));
        var soon = Assert.Single(n.Check(Input(At(10, 21), stationOff: true), null));
        Assert.Equal(NoticeKind.OutageSoon, soon.Kind);
        Assert.Equal("Planned outage in 9 min: 10:30–13:30", soon.Title);
        Assert.Equal("Queue 6.2", soon.Text);
        Assert.Empty(n.Check(Input(At(10, 25), stationOff: true), null));
        // The next one gets its own.
        Assert.Single(n.Check(Input(At(16, 22), stationOff: true), null));
    }

    [Fact]
    public void OnByDefaultAtTenMinutesAndTheTimeCanChange()
    {
        var settings = new AppSettings();
        Assert.True(settings.NotifyOutageSoon);
        Assert.Equal(10, settings.OutageSoonMinutes);
        Assert.Single(new OutageNotifier(() => settings).Check(Input(At(10, 25), stationOff: true), null));
        // Half an hour ahead: 10:00 is too early for 10 minutes, but not for 30.
        Assert.Empty(new OutageNotifier(() => settings).Check(Input(At(10, 0), stationOff: true), null));
        var early = settings with { OutageSoonMinutes = 30 };
        Assert.Equal("Planned outage in 30 min: 10:30–13:30",
            Assert.Single(new OutageNotifier(() => early).Check(Input(At(10, 0), stationOff: true), null)).Title);
        // Off, or a time Settings doesn't offer.
        Assert.Empty(new OutageNotifier(() => settings with { NotifyOutageSoon = false }).Check(Input(At(10, 25), stationOff: true), null));
        Assert.Equal(10, AppSettings.FromJson("""{"outageSoonMinutes": 0}""")!.OutageSoonMinutes);
    }

    [Fact]
    public void SaysOnceWhenTheBatteryWontLast()
    {
        var settings = new AppSettings();
        var n = new OutageNotifier(() => settings);
        // 20% of 3072 Wh at 1 kW lasts well under the 3 hours of 10:30–13:30.
        var wont = Assert.Single(n.Check(Input(At(9), R(20, 1000)), "AC500"));
        Assert.Equal(NoticeKind.WontLast, wont.Kind);
        Assert.StartsWith("Outage 10:30–13:30; the battery lasts about", wont.Text);
        Assert.Empty(n.Check(Input(At(9, 5), R(19, 1000)), "AC500"));
        // A full battery at a small load: nothing to say.
        Assert.Empty(new OutageNotifier(() => settings).Check(Input(At(9), R(100, 100)), "AC500"));
    }
}
