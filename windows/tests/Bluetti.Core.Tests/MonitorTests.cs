// SPDX-License-Identifier: GPL-2.0-or-later
// The station monitor (polling, backoff, reconnects, switching), the power
// average behind the time until empty, history, settings and formatting.

using System.Buffers.Binary;
using Bluetti.Core;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Bluetti.Core.Tests;

public class PowerAverageTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    static Reading R(double seconds, double soc, double acIn, double acOut, double dcOut = 0, string model = "AC500", int? packs = null) =>
        new() { Model = model, Updated = T0.AddSeconds(seconds), Soc = soc, AcIn = acIn, DcIn = 0, AcOut = acOut, DcOut = dcOut, Packs = packs };

    [Fact]
    public void TimeUntilEmptyCountsTheInvertersLosses()
    {
        // BLUETTI's AC500 FAQ: 3072 Wh x 90% / 1000 W. At 50% and 300 W out: 1536 Wh x 0.9 / 300 W.
        Assert.Equal(new Eta.ToEmpty(276), (R(0, 50, 0, 300) with { Efficiency = 0.9 }).Eta);
        Assert.Equal(new Eta.ToEmpty(307), R(0, 50, 0, 300).Eta);
        // Charging isn't changed.
        Assert.Equal(new Eta.ToFull(128), (R(0, 50, 750, 30) with { Efficiency = 0.9 }).EtaFor(720));
        // Settings: 90% unless set; a value Settings doesn't allow goes back to 90%.
        Assert.Equal(90, new AppSettings().InverterEfficiency);
        Assert.Equal(85, AppSettings.FromJson(new AppSettings { InverterEfficiency = 85 }.ToJson())!.InverterEfficiency);
        Assert.Equal(90, AppSettings.FromJson(new AppSettings { InverterEfficiency = 0 }.ToJson())!.InverterEfficiency);
        Assert.Equal(90, AppSettings.FromJson("{}")!.InverterEfficiency);
    }

    [Fact]
    public void EtaUsesOnePackOnAnAc500()
    {
        // 50 % of one 3072 Wh pack at 300 W: 1536 Wh / 300 W = 5 h 7 min.
        Assert.Equal(new Eta.ToEmpty(307), R(0, 50, 0, 300).Eta);
        Assert.Equal(new Eta.ToEmpty(614), R(0, 50, 0, 300, packs: 2).Eta);
        Assert.Equal(new Eta.ToFull(128), R(0, 50, 750, 30).EtaFor(720)); // 1536 Wh / 720 W
        Assert.Null(R(0, 50, 200, 210).Eta); // passthrough: under 30 W either way
        Assert.Equal(new Eta.Charged(), R(0, 100, 200, 210).Eta);
        Assert.Null(R(0, 99, 0, 10).EtaFor(-5)); // over 99 h
    }

    [Fact]
    public void AveragesOverTheWindow()
    {
        var avg = new PowerAverage();
        Assert.Null(avg.Net);
        avg.Add(R(0, 50, 0, 400));
        avg.Add(R(3, 50, 0, 200));
        Assert.Equal(-300, avg.Net);
        Assert.Equal(TimeSpan.FromSeconds(3), avg.Span);
        Assert.Equal(new Eta.ToEmpty(307), avg.Estimate(R(6, 50, 0, 900))); // the average, not this reading's 900 W

        // Readings older than 5 minutes drop out.
        avg.Add(R(302, 50, 0, 600));
        Assert.Equal(2, avg.Count);
        Assert.Equal(-400, avg.Net);

        // Repeated or older readings are ignored; readings without power too.
        avg.Add(R(302, 50, 0, 5000));
        avg.Add(new Reading { Model = "AC500", Updated = T0.AddSeconds(305), Soc = 50 });
        Assert.Equal(2, avg.Count);
    }

    [Fact]
    public void StartsOverWhenTheBatterySwitchesDirection()
    {
        var avg = new PowerAverage();
        avg.Add(R(0, 50, 1000, 300)); // charging from the grid
        avg.Add(R(3, 50, 1000, 300));
        avg.Add(R(6, 50, 250, 250)); // idle: no reset
        Assert.Equal(3, avg.Count);
        avg.Add(R(9, 50, 0, 300)); // grid off: draining
        Assert.Equal(1, avg.Count);
        Assert.Equal(-300, avg.Net);
    }
}

public class HistoryTests
{
    [Fact]
    public void KeepsRawForAnHourAndMinutesForADay()
    {
        var h = new History();
        Assert.True(h.Add(60, 100, 10, 50));
        Assert.True(h.Add(90, 300, 30, 51));
        Assert.False(h.Add(90, 1, 1, 1)); // not newer
        Assert.True(h.Add(125, 0, 0, 52)); // next minute: the first one is averaged
        Assert.Equal([new HistoryPoint(90, 200, 20, 51)], h.Minutes);
        Assert.Equal(3, h.Raw.Count);

        // The open minute counts in the 24-hour view.
        Assert.Equal([new HistoryPoint(90, 200, 20, 51), new HistoryPoint(150, 0, 0, 52)], h.Points(24 * 3600, 130));
        Assert.Equal(2, h.Points(60, 130).Count);

        h.Add(125 + 3600, 5, 5, 60);
        Assert.Equal([125.0, 3725.0], h.Raw.Select(p => p.T)); // an hour back, inclusive
    }

    [Fact]
    public void KeepsNoMoreThanTheLimit()
    {
        // 15 minutes kept: raw and minutes both stop at 15 minutes back.
        var h = new History { Keep = 900 };
        for (var t = 0; t <= 3600; t += 5) h.Add(t, 100, 50, 60);
        Assert.Equal(2700, h.Raw[0].T);
        // Minutes leave in whole quarters of an hour, as they're compacted.
        Assert.True(h.Minutes[0].T >= 3600 - 900 - 60 - Quarter.Seconds);
        Assert.True(h.Points(900, 3600).Count > 100); // every reading for the 15-minute view

        // A shorter limit set later drops the rest on the next trim.
        var day = new History();
        for (var t = 0; t <= 7200; t += 5) day.Add(t, 100, 50, 60);
        day.Keep = 900;
        day.Trim(7200);
        Assert.Equal(6300, day.Raw[0].T);
        Assert.True(day.Minutes[0].T >= 7200 - 900);
    }

    [Fact]
    public void SavesAndLoads()
    {
        var h = new History();
        Assert.False(h.SetDevice("AC500/2300000000001"));
        h.Add(60, 100, 10, 50);
        h.Add(125, 0, 0, 52);
        var json = h.ToJson();
        // Compact, and only the minutes: every reading of the last hour stays in memory.
        Assert.DoesNotContain("\n", json);
        Assert.Contains("\"raw\":[]", json);
        var loaded = History.FromJson(json, 130)!;
        Assert.Equal("AC500/2300000000001", loaded.Device);
        Assert.Empty(loaded.Raw);
        Assert.Equal(h.Minutes, loaded.Minutes);
        Assert.Equal(h.Points(86400, 130), loaded.Points(86400, 130));
        // The hour view falls back to the saved minutes, then the new readings follow.
        Assert.Equal([new HistoryPoint(90, 100, 10, 50), new HistoryPoint(150, 0, 0, 52)], loaded.Points(3600, 130));
        Assert.False(loaded.Add(125, 1, 1, 1)); // remembers the last reading
        Assert.True(loaded.Add(200, 50, 5, 53));
        Assert.Equal([90.0, 150.0, 200.0], loaded.Points(3600, 200).Select(p => p.T));

        // A day later only the minutes that are still within 24 hours stay.
        Assert.Empty(History.FromJson(h.ToJson(), 200000)!.Raw);
        Assert.Null(History.FromJson("not json", 0));
        Assert.Null(History.FromJson("{\"version\":2}", 0));

        Assert.False(loaded.SetDevice("AC500/2300000000001")); // same station keeps it
        Assert.Single(loaded.Raw);
        Assert.True(loaded.SetDevice("AC300/1"));
        // Another station keeps the history, marked as the earlier station's.
        Assert.Single(loaded.Raw);
        Assert.Equal("AC500/2300000000001", loaded.StationAt(150));
        Assert.True(loaded.FromOtherStation(200));
        Assert.True(loaded.Add(400, 5, 5, 5));
        Assert.Equal("AC300/1", loaded.StationAt(400));
        Assert.False(loaded.FromOtherStation(400));
    }

    [Fact]
    public void HistoryFileOnlyGrows()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pm-history-" + Guid.NewGuid().ToString("N"));
        var csv = Path.Combine(dir, "history.csv");
        var t0 = DateTimeOffset.FromUnixTimeSeconds(0);
        try
        {
            var h = new History();
            h.SetDevice("AC500/2300000000001");
            h.Add(60, 100.24, 10, 50);
            h.Add(125, 0, 0, 52);           // closes the first minute
            Assert.True(h.HasUnsaved);
            h.Save(csv);
            var first = File.ReadAllText(csv);
            Assert.Equal("PowerMonitor history,2,AC500/2300000000001\n90,100.2,10,50\n", first);

            h.Add(190, 30, 3, 53);          // closes the second minute
            h.Save(csv);
            var second = File.ReadAllText(csv);
            Assert.StartsWith(first, second); // added to the end, nothing rewritten
            Assert.EndsWith("\n150,0,0,52\n", second);
            h.Save(csv);
            Assert.Equal(second, File.ReadAllText(csv)); // nothing new, nothing written

            // On quit the minute under way goes too, and the rest of it isn't counted again.
            h.Save(csv, final: true);
            Assert.EndsWith("\n210,30,3,53\n", File.ReadAllText(csv));
            Assert.False(h.Add(230, 1, 1, 1));
            Assert.False(h.HasUnsaved);

            var loaded = History.Load(csv, t0.AddSeconds(240));
            Assert.Equal("AC500/2300000000001", loaded.Device);
            Assert.Equal([90.0, 150.0, 210.0], loaded.Minutes.Select(p => p.T));
            Assert.False(loaded.Add(235, 1, 1, 1)); // the last saved minute is done
            Assert.True(loaded.Add(250, 40, 4, 54));
            loaded.Save(csv, final: true);
            Assert.Equal(4, File.ReadAllLines(csv).Length - 1);

            // Another station: the file is written afresh, keeping the earlier minutes and saying whose they are.
            loaded.SetDevice("AC300/1");
            loaded.Add(400, 5, 5, 5);
            loaded.Save(csv, final: true);
            const string both = "PowerMonitor history,2,AC300/1\nstation,0,AC500/2300000000001\nstation,300,AC300/1\n" +
                "90,100.2,10,50\n150,0,0,52\n210,30,3,53\n270,40,4,54\n390,5,5,5\n";
            Assert.Equal(both, File.ReadAllText(csv));
            var reloaded = History.Load(csv, t0.AddSeconds(420));
            Assert.Equal("AC300/1", reloaded.Device);
            Assert.True(reloaded.FromOtherStation(270));
            Assert.False(reloaded.FromOtherStation(390));

            // A line cut short by a crash is skipped, and the next save writes the file afresh.
            File.AppendAllText(csv, "450,1");
            var cut = History.Load(csv, t0.AddSeconds(460));
            Assert.Equal(5, cut.Minutes.Count);
            cut.Add(500, 6, 6, 6);
            cut.Save(csv, final: true);
            Assert.Equal(both + "510,6,6,6\n", File.ReadAllText(csv));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void HistoryJsonIsCarriedOver()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pm-history-" + Guid.NewGuid().ToString("N"));
        var csv = Path.Combine(dir, "history.csv");
        var json = Path.Combine(dir, "history.json");
        try
        {
            var old = new History();
            old.SetDevice("AC500/2300000000001");
            old.Add(60, 100, 10, 50);
            old.Add(125, 0, 0, 52);
            Directory.CreateDirectory(dir);
            File.WriteAllText(json, old.ToJson());

            var h = History.Load(csv, DateTimeOffset.FromUnixTimeSeconds(130));
            Assert.Equal(old.Minutes, h.Minutes);
            Assert.False(h.Add(125, 1, 1, 1)); // the old file's last reading is remembered
            h.Save(csv, final: true);
            Assert.False(File.Exists(json));
            Assert.Equal("PowerMonitor history,2,AC500/2300000000001\n90,100,10,50\n150,0,0,52\n", File.ReadAllText(csv));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ChartHelpers()
    {
        HistoryPoint P(double t) => new(t, 0, 0, 0);
        var runs = HistoryMath.Runs([P(0), P(3), P(6), P(200), P(203)]);
        Assert.Equal([3, 2], runs.Select(r => r.Count));
        Assert.Equal(100, HistoryMath.NiceMax(80));
        Assert.Equal(2000, HistoryMath.NiceMax(1800));
        Assert.Equal(2500, HistoryMath.NiceMax(2000));
        var down = HistoryMath.Downsample([new(0, 10, 0, 1), new(2, 30, 0, 2), new(4, 50, 0, 3)], 2);
        Assert.Equal([new HistoryPoint(1, 20, 0, 2), new HistoryPoint(4, 50, 0, 3)], down);
    }
}

public class SettingsAndFormatTests
{
    [Fact]
    public void SettingsRoundTrip()
    {
        var s = new AppSettings { Connection = Connection.Wifi, WifiHost = "192.168.1.20", BluetoothAddress = 0xC8_47_80_12_34_56 }
            .WithPacks("2300000000001", 1);
        var json = s.ToJson();
        Assert.Contains("\"wifi\"", json, StringComparison.OrdinalIgnoreCase);
        var back = AppSettings.FromJson(json)!;
        Assert.Equal(Connection.Wifi, back.Connection);
        Assert.Equal("192.168.1.20", back.WifiHost);
        Assert.Equal(s.BluetoothAddress, back.BluetoothAddress);
        Assert.Equal(1, back.PacksFor("2300000000001"));
        Assert.Null(back.PacksFor("other"));
        Assert.Null(back.PacksFor(null));
        Assert.Equal(3, back.Interval);
        Assert.Null(AppSettings.FromJson("[1,2"));

        // One name per station, by serial, whichever way it is reached.
        var named = AppSettings.FromJson(s.WithName("2300000000001", "  Kitchen AC500 ").ToJson())!;
        Assert.Equal("Kitchen AC500", named.NameFor("2300000000001"));
        Assert.Null(named.NameFor("other"));
        Assert.Null(named.NameFor(null));
        Assert.Null(named.WithName("2300000000001", " ").NameFor("2300000000001"));
        Assert.Null(AppSettings.FromJson("{\"Names\":null}")!.NameFor("2300000000001"));

        var path = Path.Combine(Path.GetTempPath(), $"bluetti-settings-{Guid.NewGuid():N}", "settings.json");
        try
        {
            Assert.Equal(new AppSettings().ToJson(), AppSettings.Load(path).ToJson()); // no file: defaults
            s.Save(path);
            Assert.Equal(json, AppSettings.Load(path).ToJson());
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    [Fact]
    public void Formatting()
    {
        Assert.Equal("546 W", Format.Power(546.4));
        Assert.Equal("1.8 kW", Format.Power(1797));
        Assert.Equal("12 kW", Format.Power(12345));
        Assert.Equal("—", Format.Power(null));
        Assert.Equal("45 min", Format.Minutes(45));
        Assert.Equal("3 h", Format.Minutes(180));
        Assert.Equal("3 h 20 min", Format.Minutes(200));
        Assert.Equal("3:05", Format.Clock(185));
        Assert.Equal("empty in 5 h 7 min", Format.Eta(new Eta.ToEmpty(307)));
        Assert.Equal("Grid passthrough", Format.AcMode("BYPASS_OUTPUT_C"));
        Assert.Equal("OffGrid", Format.AcMode("OffGrid"));
    }
}

/// <summary>A data source driven by the test.</summary>
sealed class FakeSource(TimeProvider time) : IStationSource
{
    readonly object _gate = new();
    int _connects, _reads, _closes;
    public int Connects { get { lock (_gate) return _connects; } }
    public int Reads { get { lock (_gate) return _reads; } }
    public int Closes { get { lock (_gate) return _closes; } }
    public bool Open { get; private set; }
    public bool Lost { get; set; }
    public Exception? FailReads { get; set; }
    public bool AcOn { get; set; } = true;
    public bool Encrypted { get; set; }
    public List<(Output, bool)> Writes { get; } = [];

    public string Description => "fake";
    public TimeSpan MinInterval => TimeSpan.FromSeconds(2);
    public bool IsConnected => Open && !Lost;
    public StationInfo? Station { get; private set; }

    public Task ConnectAsync(CancellationToken ct)
    {
        lock (_gate) _connects++;
        Open = true;
        Lost = false;
        Station = new StationInfo("AC500", "2300000000001");
        return Task.CompletedTask;
    }

    public Task<Reading> ReadAsync(CancellationToken ct)
    {
        lock (_gate) _reads++;
        if (FailReads is { } e) throw e;
        return Task.FromResult(new Reading
        {
            Model = "AC500", Updated = time.GetUtcNow(), Soc = 50, AcIn = 0, DcIn = 0, AcOut = 300, DcOut = 0, AcOn = AcOn,
            CanSwitch = new HashSet<Output> { Output.Ac },
        });
    }

    public string? CannotSwitch(Output output) => Encrypted ? "encrypted" : output == Output.Ac ? null : "no DC switch";

    public Task SetOutputAsync(Output output, bool on, CancellationToken ct)
    {
        Writes.Add((output, on));
        if (output == Output.Ac) AcOn = on;
        return Task.CompletedTask;
    }

    public Task CloseAsync()
    {
        if (Open) lock (_gate) _closes++;
        Open = false;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => new(CloseAsync());
}

public class StationMonitorTests
{
    static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition(), "timed out waiting");
    }

    /// <summary>Gives the loop time to run; nothing should happen meanwhile.</summary>
    static Task Settle() => Task.Delay(150);

    /// <summary>Moves the fake clock on once the loop waits for its next poll, so the wait starts from the right time.</summary>
    static async Task Advance(StationMonitor m, FakeTimeProvider time, double seconds)
    {
        await Until(() => m.IsSleeping);
        time.Advance(TimeSpan.FromSeconds(seconds));
    }

    [Fact]
    public async Task PollsAtAFixedPeriodAndBacksOff()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        var source = new FakeSource(time);
        var errors = new List<string>();
        await using var m = new StationMonitor(source, new MonitorOptions { Interval = 3, PacksFor = s => s == "2300000000001" ? 2 : null }, time);
        m.Failed += errors.Add;
        m.Start();

        // The source counts the read before the monitor stores it: wait for both.
        await Until(() => source.Reads == 1 && m.Latest is not null && m.Estimate is not null);
        Assert.Equal(1, source.Connects);
        Assert.Equal(2, m.Latest!.Packs); // the saved pack count for this serial
        Assert.Equal(new Eta.ToEmpty(614), m.Estimate);

        await Advance(m, time, 2.9);
        await Settle();
        Assert.Equal(1, source.Reads);
        await Advance(m, time, 0.1);
        await Until(() => source.Reads == 2);
        Assert.Equal(1, source.Connects); // stayed connected
        Assert.Equal(2, m.Average.Count);

        // A failure drops the link and doubles the wait.
        source.FailReads = new ModbusException("timed out");
        await Advance(m, time, 3);
        await Until(() => source.Reads == 3);
        await Until(() => errors.Count == 1);
        Assert.Equal("timed out", errors[0]);
        Assert.False(source.Open);
        Assert.Equal(TimeSpan.FromSeconds(6), m.CurrentInterval);
        await Advance(m, time, 3);
        await Settle();
        Assert.Equal(3, source.Reads);

        source.FailReads = null;
        await Advance(m, time, 3);
        await Until(() => source.Reads == 4);
        Assert.Equal(2, source.Connects); // reconnected
        Assert.Equal(0, m.Failures);

        // Refresh polls at once.
        m.Refresh();
        await Until(() => source.Reads == 5);

        // A lost link is reopened on the next poll.
        source.Lost = true;
        await Advance(m, time, 3);
        await Until(() => source.Reads == 6);
        Assert.Equal(3, source.Connects);

        await m.StopAsync();
        Assert.False(source.Open);
        var reads = source.Reads;
        time.Advance(TimeSpan.FromSeconds(30));
        await Settle();
        Assert.Equal(reads, source.Reads);
    }

    [Fact]
    public async Task ConnectsPerReadingWhenAsked()
    {
        var time = new FakeTimeProvider();
        var source = new FakeSource(time);
        await using var m = new StationMonitor(source, new MonitorOptions { KeepConnected = false }, time);
        m.Start();
        await Until(() => source.Reads == 1);
        await Until(() => source.Closes == 1);
        await Advance(m, time, 3);
        await Until(() => source.Reads == 2);
        await Until(() => source.Closes == 2);
        Assert.Equal(2, source.Connects);
    }

    [Fact]
    public async Task WifiNeverPollsFasterThanItsFloor()
    {
        var m = new StationMonitor(new ModbusTcpSource("192.0.2.1"), new MonitorOptions { Interval = 3 });
        Assert.Equal(TimeSpan.FromSeconds(15), m.CurrentInterval);
        await m.DisposeAsync();
    }

    [Fact]
    public async Task SwitchesAndReadsBack()
    {
        var time = new FakeTimeProvider();
        var source = new FakeSource(time);
        await using var m = new StationMonitor(source, new MonitorOptions(), time);
        var switching = m.SetOutputAsync(Output.Ac, false);
        await Until(() => source.Writes.Count == 1);
        Assert.Equal(1, source.Reads); // read first on a fresh link
        Assert.False(switching.IsCompleted); // waits a second before reading back
        for (var i = 0; i < 100 && !switching.IsCompleted; i++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(20);
        }
        Assert.True(await switching);
        Assert.Equal(2, source.Reads);
        Assert.False(m.Latest!.AcOn);

        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => m.SetOutputAsync(Output.Dc, true));
        Assert.Equal("no DC switch", e.Message);
        Assert.Single(source.Writes);

        source.Encrypted = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.SetOutputAsync(Output.Ac, true));
        Assert.Single(source.Writes);
    }
}

public class ModbusTcpSourceTests
{
    static void Text(Dictionary<int, ushort> regs, int addr, string text, int registers)
    {
        var b = new byte[2 * registers];
        System.Text.Encoding.ASCII.GetBytes(text).CopyTo(b, 0);
        for (var i = 0; i < registers; i++) regs[addr + i] = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(2 * i));
    }

    [Fact]
    public async Task ReadsAndSwitchesAnAc500()
    {
        ModbusTcpSource.RequestGap = TimeSpan.Zero;
        var regs = new Dictionary<int, ushort>
        {
            [50002] = 315, [50004] = 0, [50006] = 0, [50022] = 1, [51004] = 42, [57001] = 1, [57005] = 1,
        };
        Text(regs, 50200, "AC500", 6);
        // 2300000000001 = 0x0217_82AE_D801: four registers, low word first.
        foreach (var (i, w) in new[] { (0, 0xD801), (1, 0x82AE), (2, 0x0217), (3, 0) }) regs[50206 + i] = (ushort)w;
        await using var station = new FakeStation(regs);
        station.WriteEchoes[57005] = 3008;

        await using var source = new ModbusTcpSource("127.0.0.1", station.Port);
        Assert.Equal(TimeSpan.FromSeconds(15), source.MinInterval);
        await source.ConnectAsync(default);
        Assert.Equal(new StationInfo("AC500", "2300000000001"), source.Station);
        Assert.True(source.IsConnected);

        var r = await source.ReadAsync(default);
        Assert.Equal(42, r.Soc);
        Assert.Equal(315, r.AcOut);
        Assert.Null(r.DcOut);
        Assert.True(r.DcOn);

        Assert.Null(source.CannotSwitch(Output.Dc));
        await source.SetOutputAsync(Output.Dc, false, default);
        Assert.Equal([(57005, 0)], station.Writes);
        Assert.False((await source.ReadAsync(default)).DcOn);
        Assert.True(source.IsConnected); // the echoed 3008 still means success

        station.SilentAt = 51004;
        await Assert.ThrowsAsync<ModbusException>(() => source.ReadAsync(default));
        Assert.False(source.IsConnected); // out of step: the monitor reconnects
        await source.CloseAsync();
        Assert.Equal(1, station.Connections);
    }
}

public class ChartScaleTests
{
    [Fact]
    public void ChartTopIsTheStationsCapacityUnlessSettingsFixesIt()
    {
        // One 3072 Wh pack: the top is 3072 W, whatever the readings, with round lines under it.
        Assert.Equal(3072, ChartScale.Top(null, 3072, 1500));
        Assert.Equal([200.0, 800.0, 1800.0, 3072.0], ChartScale.GridWatts(3072));
        // Two packs.
        Assert.Equal(6144, ChartScale.Top(null, 6144, 1500));
        Assert.Equal([500.0, 1500.0, 3500.0, 6144.0], ChartScale.GridWatts(6144));
        // Custom wins; with no capacity known, the top fits the readings as before.
        Assert.Equal(2000, ChartScale.Top(2000, 3072, 1500));
        Assert.Equal(1600, ChartScale.Top(null, null, 1500));
        // A fitted top keeps its own round lines.
        Assert.Equal([50.0, 200.0, 450.0, 800.0], ChartScale.GridWatts(ChartScale.WattTop(600)));
        // Settings: a top out of range goes back to Automatic.
        var saved = new AppSettings { ChartTopWatts = 2500 }.ToJson();
        Assert.Equal(2500, AppSettings.FromJson(saved)!.ChartTopWatts);
        Assert.Null(AppSettings.FromJson(new AppSettings { ChartTopWatts = -5 }.ToJson())!.ChartTopWatts);
    }

    [Fact]
    public void WattAxisIsRoundOnThePercentLines()
    {
        // 600 W of charge: the top is 800 W, and the lines read 50, 200, 450 and 800 W.
        var top = ChartScale.WattTop(600);
        Assert.Equal(800, top);
        Assert.Equal([50.0, 200.0, 450.0, 800.0], ChartScale.Lines.Select(h => ChartScale.WattsAt(h, top)));
        Assert.Equal(80, ChartScale.WattTop(0));
        Assert.Equal(3200, ChartScale.WattTop(3000));
        Assert.Equal(32000, ChartScale.WattTop(20000));
        // From 1000 W up the labels are in kW.
        Assert.Equal("450 W", ChartScale.Label(450));
        Assert.Equal("1 kW", ChartScale.Label(1000));
        Assert.Equal("2.25 kW", ChartScale.Label(2250));
        Assert.Equal("1.8 kW", ChartScale.Label(1800));
    }

    [Fact]
    public void SquareRootKeepsSmallLoadsVisible()
    {
        // 50 W next to a 3000 W charge still takes an eighth of the height, not a sixtieth.
        Assert.Equal(0.125, ChartScale.WattHeight(50, 3200), 3);
        Assert.Equal(0.5, ChartScale.WattHeight(800, 3200), 3);
        Assert.Equal(0, ChartScale.WattHeight(-5, 3200));
        Assert.Equal(1, ChartScale.WattHeight(9999, 3200));
    }

    [Fact]
    public void TimeTicksAreRoundAndAwayFromTheEdges()
    {
        // An hour ending 12:07 UTC (shown here in UTC): marks every 15 minutes, none within 8 % of an edge.
        var to = new DateTimeOffset(2026, 12, 17, 12, 7, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var ticks = ChartScale.TimeTicks(to - 3600, to, 7200);
        Assert.Equal(["11:15", "11:30", "11:45", "12:00"], ticks.Select(t => DateTimeOffset.FromUnixTimeSeconds((long)t).ToString("HH:mm")));
    }

    [Fact]
    public void ChartRangeIsOneTheWindowOffers()
    {
        Assert.Equal(3600, new AppSettings().ChartRange);
        Assert.True(new AppSettings().GatherData);
        Assert.False(AppSettings.FromJson(new AppSettings { GatherData = false }.ToJson())!.GatherData);
        Assert.Equal(30, new AppSettings().HistorySaveMinutes);
        Assert.Equal(60, AppSettings.FromJson(new AppSettings { HistorySaveMinutes = 60 }.ToJson())!.HistorySaveMinutes);
        Assert.Equal(30, AppSettings.FromJson(new AppSettings { HistorySaveMinutes = 7 }.ToJson())!.HistorySaveMinutes);
        Assert.Equal(7 * 1440, new AppSettings().HistoryKeepMinutes);
        Assert.Equal(7 * 1440, AppSettings.FromJson(new AppSettings { HistoryKeepMinutes = 7 * 1440 }.ToJson())!.HistoryKeepMinutes);
        Assert.Equal(60, AppSettings.FromJson(new AppSettings { HistoryKeepMinutes = 60 }.ToJson())!.HistoryKeepMinutes);
        Assert.Equal(7 * 1440, AppSettings.FromJson(new AppSettings { HistoryKeepMinutes = 9 }.ToJson())!.HistoryKeepMinutes);
        // The chart never asks for more than is kept.
        Assert.Equal(900, new AppSettings { ChartRange = 86400, HistoryKeepMinutes = 15 }.ChartRangeKept);
        Assert.Equal(3600, new AppSettings { ChartRange = 3600 }.ChartRangeKept);
        Assert.Equal(900, AppSettings.FromJson(new AppSettings { ChartRange = 900 }.ToJson())!.ChartRange);
        Assert.Equal(3600, AppSettings.FromJson(new AppSettings { ChartRange = 1234 }.ToJson())!.ChartRange);
    }
}
