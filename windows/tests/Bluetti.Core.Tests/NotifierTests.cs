// SPDX-License-Identifier: GPL-2.0-or-later

using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class NotifierTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 19, 12, 0, 0, TimeSpan.FromHours(2));

    static Reading R(double soc, double? volts = 230, double acIn = 0, double acOut = 300) =>
        new() { Model = "AC500", Soc = soc, GridVoltage = volts, AcIn = acIn, AcOut = acOut };

    /// <summary>A notifier fed readings a step apart, as the app does.</summary>
    sealed class Feed
    {
        public AppSettings Settings = new() { NotifyGrid = true, NotifyDisconnected = true, NotifyRemoteSwitch = true };
        public readonly Notifier Notifier;
        DateTimeOffset _now = T0;

        public Feed() => Notifier = new Notifier(() => Settings);

        public List<NoticeKind> Step(Reading? r, double seconds = 3, bool connected = true, DateTimeOffset? since = null)
        {
            _now = _now.AddSeconds(seconds);
            return Notifier.Check(new NoticeInput(_now, connected ? r : null, connected, since, "AC500")).Select(n => n.Kind).ToList();
        }

        public DateTimeOffset Now => _now;
    }

    [Fact]
    public void LowBatteryOnceThenAgainAfterCharging()
    {
        var f = new Feed();
        Assert.Empty(f.Step(R(31)));
        Assert.Equal([NoticeKind.LowBattery], f.Step(R(30)));
        Assert.Empty(f.Step(R(29)));
        Assert.Empty(f.Step(R(31)));
        Assert.Empty(f.Step(R(30))); // hovering at the line: no second one
        Assert.Empty(f.Step(R(35)));
        Assert.Equal([NoticeKind.LowBattery], f.Step(R(30)));
    }

    [Fact]
    public void LowBatteryWaitsWhileCharging()
    {
        var f = new Feed();
        Assert.Empty(f.Step(R(20, acIn: 1000, acOut: 100)));
        Assert.Equal([NoticeKind.LowBattery], f.Step(R(20)));
    }

    [Fact]
    public void LowBatteryLevelAndSwitchComeFromSettings()
    {
        var f = new Feed();
        f.Settings = f.Settings with { LowBatteryPercent = 50 };
        Assert.Equal([NoticeKind.LowBattery], f.Step(R(45)));
        var off = new Feed();
        off.Settings = off.Settings with { NotifyLowBattery = false };
        Assert.Empty(off.Step(R(10)));
    }

    [Fact]
    public void ChargedOnlyOnTheWayUp()
    {
        var f = new Feed();
        f.Settings = f.Settings with { NotifyCharged = true };
        Assert.Empty(f.Step(R(100))); // full when the app starts: nothing new
        Assert.Empty(f.Step(R(96)));
        Assert.Empty(f.Step(R(100)));
        Assert.Empty(f.Step(R(95)));
        Assert.Equal([NoticeKind.Charged], f.Step(R(100)));
        // Off by default.
        var quiet = new Feed();
        Assert.Empty(quiet.Step(R(90)));
        Assert.Empty(quiet.Step(R(100)));
    }

    [Fact]
    public void GridVoltageInTheRed()
    {
        var f = new Feed();
        Assert.Empty(f.Step(R(80, 230)));
        Assert.Equal([NoticeKind.GridRange], f.Step(R(80, 170)));
        Assert.Empty(f.Step(R(80, 168)));
        Assert.Empty(f.Step(R(80, 230)));
        Assert.Empty(f.Step(R(80, 170))); // back for seconds only
        Assert.Empty(f.Step(R(80, 230)));
        Assert.Empty(f.Step(R(80, 230), seconds: 61));
        Assert.Equal([NoticeKind.GridRange], f.Step(R(80, 260)));
    }

    [Fact]
    public void GridOffAndBackByVoltage()
    {
        var f = new Feed();
        Assert.Empty(f.Step(R(80, 230))); // the first state is no news
        Assert.Empty(f.Step(R(80, 0)));
        Assert.Empty(f.Step(R(80, 230))); // a blip
        Assert.Empty(f.Step(R(80, 0)));
        Assert.Empty(f.Step(R(80, 0), seconds: 20));
        Assert.Equal([NoticeKind.GridOff], f.Step(R(80, 0), seconds: 11));
        Assert.Empty(f.Step(R(80, 230)));
        Assert.Equal([NoticeKind.GridBack], f.Step(R(80, 230), seconds: 30));
    }

    [Fact]
    public void GridByAcInputWhenNoVoltage()
    {
        var f = new Feed();
        Assert.Empty(f.Step(R(80, null, acIn: 400)));
        Assert.Empty(f.Step(R(80, null, acIn: 10))); // can't tell
        Assert.Empty(f.Step(R(80, null, acIn: 0), seconds: 300));
        Assert.Empty(f.Step(R(80, null, acIn: 0), seconds: 60));
        Assert.Equal([NoticeKind.GridOff], f.Step(R(80, null, acIn: 0), seconds: 61));
        // The AC500 over Wi-Fi: 0 V reported, hidden, while on the grid.
        var wifi = new Feed();
        Assert.Empty(wifi.Step(R(80, null, acIn: 0) with { GridVoltageHidden = true }));
        Assert.Empty(wifi.Step(R(80, null, acIn: 0) with { GridVoltageHidden = true }, seconds: 600));
    }

    [Fact]
    public void DisconnectedAfterFiveMinutesOnce()
    {
        var f = new Feed();
        Assert.Empty(f.Step(null, connected: false, since: T0)); // never connected yet: nothing
        Assert.Empty(f.Step(R(80)));
        var lost = f.Now;
        Assert.Empty(f.Step(null, seconds: 200, connected: false, since: lost));
        Assert.Equal([NoticeKind.Disconnected], f.Step(null, seconds: 100, connected: false, since: lost));
        Assert.Empty(f.Step(null, seconds: 600, connected: false, since: lost));
        Assert.Empty(f.Step(R(80)));
        lost = f.Now;
        Assert.Equal([NoticeKind.Disconnected], f.Step(null, seconds: 301, connected: false, since: lost));
    }

    [Fact]
    public void RemoteSwitchNamesWhoAndWhat()
    {
        var f = new Feed();
        var n = f.Notifier.RemoteSwitch("Home Assistant (MQTT)", Output.Ac, false, "AC500")!;
        Assert.Equal("Home Assistant (MQTT) turned the AC output off", n.Title);
        Assert.Equal("AC500", n.Text);
        f.Settings = f.Settings with { NotifyRemoteSwitch = false };
        Assert.Null(f.Notifier.RemoteSwitch("API on this PC", Output.Dc, true, null));
    }

    [Fact]
    public void OddPercentagesInSettingsGoBack()
    {
        var s = AppSettings.FromJson("""{"lowBatteryPercent": 0, "chargedPercent": 150}""")!;
        Assert.Equal(30, s.LowBatteryPercent);
        Assert.Equal(100, s.ChargedPercent);
    }

    [Fact]
    public void FreshSettingsNotifyOnlyLowBatteryAndTheRedGridVoltage()
    {
        var s = new AppSettings();
        Assert.True(s.NotifyLowBattery);
        Assert.Equal(30, s.LowBatteryPercent);
        Assert.False(s.NotifyCharged);
        Assert.True(s.NotifyGridRange);
        Assert.False(s.NotifyGrid);
        Assert.False(s.NotifyDisconnected);
        Assert.False(s.NotifyRemoteSwitch);
    }
}

public class NotifierSettlingTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 24, 7, 0, 0, TimeSpan.FromHours(2));

    [Fact]
    public void HoldsForTenSecondsAfterAConnection()
    {
        Assert.True(Notifier.Settling(true, T0, T0));
        Assert.True(Notifier.Settling(true, T0, T0.AddSeconds(9.9)));
        Assert.False(Notifier.Settling(true, T0, T0.AddSeconds(10)));
        Assert.False(Notifier.Settling(true, T0, T0.AddMinutes(5)));
    }

    [Fact]
    public void NeverHoldsWhileDisconnected()
    {
        // The disconnected notification still needs its checks.
        Assert.False(Notifier.Settling(false, T0, T0.AddSeconds(1)));
        Assert.False(Notifier.Settling(false, null, T0));
        Assert.False(Notifier.Settling(true, null, T0));
    }
}
