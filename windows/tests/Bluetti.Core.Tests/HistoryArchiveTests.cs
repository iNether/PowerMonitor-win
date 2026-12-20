// SPDX-License-Identifier: GPL-2.0-or-later
using System.IO.Compression;
using System.Text;
using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class HistoryArchiveTests
{
    const string Ac500 = "AC500/2300000000001";
    static readonly double Feb1 = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    static string TempDir() => Path.Combine(Path.GetTempPath(), "pm-archive-" + Guid.NewGuid().ToString("N"));

    /// <summary>A reading every minute from <paramref name="from"/> to <paramref name="to"/>: 100 W in for the first 10 minutes of each quarter of an hour, 50 W out with a 900 W minute.</summary>
    static void Fill(History h, double from, double to)
    {
        for (var t = from; t <= to; t += 60)
        {
            var inQuarter = t % Quarter.Seconds;
            h.Add(t, inQuarter < 600 ? 100 : 0, inQuarter is >= 300 and < 360 ? 900 : 50, 40 + Math.Floor((t - from) / 86400));
        }
    }

    [Fact]
    public void OlderMinutesAreCompactedIntoQuarters()
    {
        var h = new History { Keep = History.DayKeep };
        h.SetDevice(Ac500);
        Fill(h, Feb1, Feb1 + 2 * History.DayKeep);
        Assert.True(h.Minutes[0].T >= Feb1 + History.DayKeep - Quarter.Seconds);
        Assert.InRange(h.Quarters.Count, 95, 97);
        var q = h.Quarters[0];
        Assert.Equal(Feb1, q.Start);
        Assert.Equal(900, q.Peak);                 // the kettle isn't averaged away
        Assert.Equal(10, q.InMinutes);             // minutes with power coming in
        Assert.InRange(q.Input, 66, 67);
        Assert.Equal(40, q.SocStart);
        Assert.Equal(40, q.SocEnd);
        Assert.Equal(0, q.Plan);
        // The full history reads both: buckets, then minutes, without overlap.
        var all = h.Points(History.MaxKeep, Feb1 + 2 * History.DayKeep);
        Assert.Equal(h.Quarters.Count + h.Minutes.Count + 1, all.Count);
        Assert.True(all.Zip(all.Skip(1)).All(p => p.First.T < p.Second.T));
        // The window's own span (a day) doesn't reach the buckets.
        Assert.DoesNotContain(all[0], h.Points(History.DayKeep - 1800, Feb1 + 2 * History.DayKeep));
    }

    [Fact]
    public void QuartersOlderThanThreeYearsGo()
    {
        var h = new History { Keep = History.DayKeep };
        h.SetDevice(Ac500);
        Fill(h, Feb1, Feb1 + 2 * History.DayKeep);
        h.Trim(Feb1 + 4 * History.DayKeep); // every minute is a bucket now
        Assert.Empty(h.Minutes);
        var count = h.Quarters.Count;
        h.Trim(Feb1 + History.MaxKeep + 3600);
        Assert.Equal(count - 3, h.Quarters.Count);
        h.Trim(Feb1 + History.MaxKeep + 3 * History.DayKeep);
        Assert.Empty(h.Quarters);
    }

    [Fact]
    public void PackReadsBackWithItsStations()
    {
        Quarter[] rows = [new(Feb1, 120.5f, 60.25f, 900, 15, 40, 45, 2), new(Feb1 + 900, 0, 30, 31, 0, Quarter.NoSoc, Quarter.NoSoc, 1)];
        StationSpan[] stations = [new(0, "AC300/1"), new(Feb1 + 900, Ac500)];
        var back = Quarter.Unpack(Quarter.Pack(Ac500, rows, stations))!.Value;
        Assert.Equal(Ac500, back.Device);
        Assert.Equal(rows, back.Quarters);
        Assert.Equal(stations, back.Stations);
        Assert.Null(Quarter.Unpack([1, 2, 3]));
        Assert.Null(Quarter.Unpack(Gzip(w => { w.Write(0x12345678u); w.Write(1); })));
    }

    static byte[] Gzip(Action<BinaryWriter> write)
    {
        using var output = new MemoryStream();
        using (var zip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        using (var w = new BinaryWriter(zip, Encoding.UTF8)) write(w);
        return output.ToArray();
    }

    [Fact]
    public void ALaterVersionsFieldsAreSkippedAndMissingOnesReadEmpty()
    {
        // Version 2 of the future: no peak, and a new two-byte field at the end of each row.
        var bytes = Gzip(w =>
        {
            w.Write(0x41484d50u);
            w.Write(2);
            w.Write(Ac500);
            w.Write(1);
            w.Write(0.0);
            w.Write(Ac500);
            (string, byte)[] fields = [("minute", 4), ("input", 4), ("output", 4), ("inMinutes", 1), ("socStart", 1), ("socEnd", 1), ("plan", 1), ("solar", 2)];
            w.Write((byte)fields.Length);
            foreach (var (name, size) in fields) { w.Write(name); w.Write(size); }
            w.Write(18);
            w.Write(1);
            w.Write((int)(Feb1 / 60));
            w.Write(100f);
            w.Write(50f);
            w.Write((byte)7);
            w.Write((byte)30);
            w.Write((byte)31);
            w.Write((byte)2);
            w.Write((short)1234);
        });
        var q = Assert.Single(Quarter.Unpack(bytes)!.Value.Quarters);
        Assert.Equal(Feb1, q.Start);
        Assert.Equal(100, q.Input);
        Assert.Equal(50, q.Output);
        Assert.True(float.IsNaN(q.Peak));
        Assert.Equal(7, q.InMinutes);
        Assert.Equal(31, q.SocEnd);
        Assert.Equal(2, q.Plan);
    }

    [Fact]
    public void OneFileAMonthSavedAndLoaded()
    {
        var dir = TempDir();
        var csv = Path.Combine(dir, "history.csv");
        try
        {
            var h = new History { Keep = History.DayKeep };
            h.SetDevice(Ac500);
            // From the last two days of January into February.
            Fill(h, Feb1 - 2 * History.DayKeep, Feb1 + 2 * History.DayKeep);
            h.Save(csv, final: true);
            var jan = Path.Combine(dir, "history-2026-01.bin");
            var feb = Path.Combine(dir, "history-2026-02.bin");
            Assert.True(File.Exists(jan));
            Assert.True(File.Exists(feb));
            Assert.Equal(192, Quarter.Unpack(File.ReadAllBytes(jan))!.Value.Quarters.Count);
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));

            var loaded = History.Load(csv, DateTimeOffset.FromUnixTimeSeconds((long)(Feb1 + 2 * History.DayKeep + 60)), History.DayKeep);
            Assert.Equal(h.Quarters, loaded.Quarters);
            Assert.Equal(h.Minutes, loaded.Minutes);

            // A later save rewrites only the month that changed.
            var janWritten = File.GetLastWriteTimeUtc(jan);
            File.SetLastWriteTimeUtc(jan, janWritten.AddDays(-1));
            Fill(loaded, Feb1 + 2 * History.DayKeep + 60, Feb1 + 2 * History.DayKeep + 7200);
            loaded.Save(csv, final: true);
            Assert.Equal(janWritten.AddDays(-1), File.GetLastWriteTimeUtc(jan));

            // Three years on, the old months' files go.
            var later = new History { Keep = History.DayKeep };
            later.Replace(loaded);
            later.Trim(Feb1 + History.MaxKeep + 40 * History.DayKeep);
            later.Save(csv, final: true);
            Assert.False(File.Exists(jan));
            Assert.False(File.Exists(feb));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AnotherStationsHistoryIsKeptAndMarked()
    {
        var dir = TempDir();
        var csv = Path.Combine(dir, "history.csv");
        try
        {
            var h = new History { Keep = History.DayKeep };
            h.SetDevice(Ac500);
            Fill(h, Feb1, Feb1 + 2 * History.DayKeep);
            Assert.True(h.SetDevice("AC300/1"));
            var switched = Feb1 + 2 * History.DayKeep + 60;
            Fill(h, switched + 60, switched + 3600);
            Assert.True(h.FromOtherStation(Feb1 + 3600));
            Assert.Equal(Ac500, h.StationAt(Feb1 + 3600));
            Assert.False(h.FromOtherStation(switched + 600));
            // Only this station's history counts for its battery.
            var mine = h.PointsOfThisStation(History.MaxKeep, switched + 3600);
            Assert.All(mine, p => Assert.True(p.T >= switched));
            Assert.True(h.Points(History.MaxKeep, switched + 3600).Count > mine.Count);

            h.Save(csv, final: true);
            var loaded = History.Load(csv, DateTimeOffset.FromUnixTimeSeconds((long)(switched + 3660)), History.DayKeep);
            Assert.Equal("AC300/1", loaded.Device);
            Assert.True(loaded.FromOtherStation(Feb1 + 3600));
            Assert.True(loaded.FromOtherStation(Feb1 + History.DayKeep * 1.5));
            Assert.False(loaded.FromOtherStation(switched + 600));
            // The month file says whose its rows are, so it holds even once the minutes are gone.
            var file = Quarter.Unpack(File.ReadAllBytes(Path.Combine(dir, "history-2026-02.bin")))!.Value;
            Assert.Contains(new StationSpan(0, Ac500), file.Stations);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SameDaysOfEarlierYears()
    {
        var h = new History { Keep = History.DayKeep };
        h.SetDevice(Ac500);
        Fill(h, Feb1, Feb1 + 2 * History.DayKeep);
        var yearOn = new DateTimeOffset(2027, 2, 1, 12, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        h.Trim(yearOn - 3600); // the minutes become buckets too
        var found = h.SameDaysEarlierYears(yearOn, days: 1);
        Assert.NotEmpty(found);
        Assert.All(found, q => Assert.InRange(q.Start, Feb1 - History.DayKeep + 43200, Feb1 + History.DayKeep + 43200));
        Assert.Empty(h.SameDaysEarlierYears(yearOn + 30 * History.DayKeep, days: 7));
    }

    [Fact]
    public void HistoryMovesIntoItsFolder()
    {
        var dir = TempDir();
        var history = Path.Combine(dir, Files.HistoryFolderName);
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "history.csv"), "old");
            File.WriteAllText(Path.Combine(dir, "history-2026-01.bin"), "jan");
            File.WriteAllText(Path.Combine(dir, "settings.json"), "{}");
            Directory.CreateDirectory(history);
            File.WriteAllText(Path.Combine(history, "history-2026-01.bin"), "kept");
            var moved = Files.MoveHistory(dir, history);
            Assert.Equal(["history.csv"], moved);
            Assert.Equal("old", File.ReadAllText(Path.Combine(history, "history.csv")));
            Assert.Equal("kept", File.ReadAllText(Path.Combine(history, "history-2026-01.bin")));
            Assert.True(File.Exists(Path.Combine(dir, "settings.json")));
            Assert.Empty(Files.MoveHistory(dir, history));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void KeepEveryMinuteForUpToTwoWeeks()
    {
        Assert.Equal(14 * 1440, AppSettings.FromJson(new AppSettings { HistoryKeepMinutes = 14 * 1440 }.ToJson())!.HistoryKeepMinutes);
        Assert.Equal(7 * 1440, AppSettings.FromJson(new AppSettings { HistoryKeepMinutes = 30 * 1440 }.ToJson())!.HistoryKeepMinutes);
    }
}
