// SPDX-License-Identifier: GPL-2.0-or-later
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Bluetti.Core;
using Bluetti.Core.LocalApi;
using Xunit;

namespace Bluetti.Core.Tests;

/// <summary>The grid voltage in the history: kept where the station sends one, and nothing where it doesn't.</summary>
public class GridVoltageHistoryTests
{
    const string Ac500 = "AC500/2300000000001";
    static readonly double Feb1 = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    static Reading R(double t, double? volts, bool hidden = false) => new()
    {
        Model = "AC500", Soc = 50, AcIn = 100, AcOut = 40, GridVoltage = volts, GridVoltageHidden = hidden,
        Updated = DateTimeOffset.FromUnixTimeMilliseconds((long)(t * 1000)),
    };

    [Fact]
    public void AMinuteAveragesTheVoltsItGot()
    {
        var h = new History();
        h.SetDevice(Ac500);
        h.Add(R(Feb1 + 5, 230));
        h.Add(R(Feb1 + 20, null)); // one reading without a voltage doesn't pull the average down
        h.Add(R(Feb1 + 40, 226));
        h.Add(R(Feb1 + 65, null));  // the next minute closes this one
        Assert.Equal(228, Assert.Single(h.Minutes).Volts);
        Assert.Equal(230, h.Raw[0].Volts);
        Assert.True(double.IsNaN(h.Raw[1].Volts));
    }

    [Fact]
    public void NoVoltsMeansNone()
    {
        var h = new History();
        h.SetDevice(Ac500);
        h.Add(R(Feb1 + 5, null));
        h.Add(R(Feb1 + 30, null, hidden: true));
        h.Add(R(Feb1 + 65, 0)); // the grid off is a voltage: 0 V
        Assert.True(double.IsNaN(Assert.Single(h.Minutes).Volts));
        h.Add(R(Feb1 + 125, 0));
        Assert.Equal(0, h.Minutes[1].Volts);
    }

    [Fact]
    public void TheMinutesFileKeepsTheVoltsAndReadsOlderLines()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pm-volts-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "history.csv");
        try
        {
            var h = new History();
            h.SetDevice(Ac500);
            h.Add(R(Feb1 + 5, 231.4));
            h.Add(R(Feb1 + 65, null));
            h.Add(R(Feb1 + 125, null));
            h.Save(path);
            var lines = File.ReadAllLines(path);
            Assert.EndsWith(",231.4", lines[1]);
            Assert.Equal(4, lines[2].Split(',').Length); // no voltage, no field
            // A line from an earlier build has four fields.
            File.AppendAllText(path, $"{Feb1 + 210:0},10,20,55\n");
            var back = History.Load(path, DateTimeOffset.FromUnixTimeSeconds((long)Feb1 + 300));
            Assert.Equal(3, back.Minutes.Count);
            Assert.Equal(231.4, back.Minutes[0].Volts, 3);
            Assert.True(double.IsNaN(back.Minutes[1].Volts));
            Assert.True(double.IsNaN(back.Minutes[2].Volts));
            Assert.Equal(55, back.Minutes[2].Soc);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void QuartersAverageTheVoltsAndKeepThemInTheMonthFile()
    {
        var h = new History { Keep = History.DayKeep };
        h.SetDevice(Ac500);
        for (var t = Feb1; t <= Feb1 + 2 * History.DayKeep; t += 60)
            h.Add(t, 100, 50, 60, t < Feb1 + 450 ? 220 : t < Feb1 + 900 ? 240 : double.NaN);
        var first = h.Quarters[0];
        Assert.InRange(first.Volts, 229.3f, 229.4f); // 8 minutes at 220 V, 7 at 240 V
        Assert.True(float.IsNaN(h.Quarters[1].Volts));
        Assert.Equal(first.Volts, (float)first.Point.Volts);
        var back = Quarter.Unpack(Quarter.Pack(Ac500, [first, h.Quarters[1]]))!.Value.Quarters;
        Assert.Equal(first.Volts, back[0].Volts);
        Assert.True(float.IsNaN(back[1].Volts));
    }

    [Fact]
    public void AnOlderMonthFileReadsWithoutVolts()
    {
        // Version 1, as 1.3 wrote it: no voltage field.
        using var output = new MemoryStream();
        using (var zip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        using (var w = new BinaryWriter(zip, Encoding.UTF8))
        {
            w.Write(0x41484d50u);
            w.Write(1);
            w.Write(Ac500);
            w.Write(1);
            w.Write(0.0);
            w.Write(Ac500);
            (string, byte)[] fields = [("minute", 4), ("input", 4), ("output", 4), ("peak", 4), ("inMinutes", 1), ("socStart", 1), ("socEnd", 1), ("plan", 1)];
            w.Write((byte)fields.Length);
            foreach (var (name, size) in fields) { w.Write(name); w.Write(size); }
            w.Write(20);
            w.Write(1);
            w.Write((int)(Feb1 / 60));
            w.Write(100f);
            w.Write(50f);
            w.Write(900f);
            w.Write((byte)15);
            w.Write((byte)40);
            w.Write((byte)45);
            w.Write((byte)1);
        }
        var q = Assert.Single(Quarter.Unpack(output.ToArray())!.Value.Quarters);
        Assert.Equal(900, q.Peak);
        Assert.Equal(45, q.SocEnd);
        Assert.True(float.IsNaN(q.Volts));
        Assert.True(double.IsNaN(q.Point.Volts));
    }

    [Fact]
    public void ThinningAveragesOnlyTheVoltsThereAre()
    {
        HistoryPoint[] pts = [new(0, 1, 1, 50, 230), new(60, 1, 1, 50), new(120, 1, 1, 50, 234), new(180, 1, 1, 50)];
        var two = HistoryMath.Downsample(pts, 2);
        Assert.Equal(230, two[0].Volts);
        Assert.Equal(234, two[1].Volts);
        Assert.True(double.IsNaN(HistoryMath.Downsample([new(0, 1, 1, 50), new(60, 1, 1, 50), new(120, 1, 1, 50)], 1)[0].Volts));
    }

    [Fact]
    public void ThePagesChartPointsCarryTheVolts()
    {
        const double to = 1_800_000_000, from = to - 600;
        var points = Enumerable.Range(0, 11).Select(i => new HistoryPoint(from + i * 60, 300, 150, 60, i < 5 ? 229.6 : double.NaN)).ToList();
        var json = JsonDocument.Parse(PageJson.Chart(points, from, to, 0, null, 3072, 300, null, [])).RootElement;
        var run = json.GetProperty("runs")[0];
        Assert.Equal(229.6, run[0][5].GetDouble());
        Assert.Equal(JsonValueKind.Null, run[10][5].ValueKind);
    }

    [Fact]
    public void TheOldHistoryJsonStillReads()
    {
        var h = new History();
        h.SetDevice(Ac500);
        h.Add(Feb1 + 5, 10, 20, 50);
        h.Add(Feb1 + 65, 10, 20, 50);
        var back = History.FromJson(h.ToJson(), Feb1 + 120)!;
        Assert.True(double.IsNaN(Assert.Single(back.Minutes).Volts));
    }
}
