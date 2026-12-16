// SPDX-License-Identifier: GPL-2.0-or-later
// Power and battery history for the chart: every reading for the last hour,
// one-minute averages for the last 24 hours. Translated from
// Sources/BluettiCore/History.swift; the file format is the Windows app's own.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bluetti.Core;

/// <param name="T">Unix seconds.</param>
public sealed record HistoryPoint(double T, double Input, double Output, double Soc);

public sealed class History
{
    public const double RawKeep = 3600;
    public const double MinutesKeep = 24 * 3600;

    List<HistoryPoint> _raw = [];
    List<HistoryPoint> _minutes = [];
    Bucket? _bucket;
    double _last;

    /// <summary>The station this history belongs to.</summary>
    public string Device { get; private set; } = "";
    public IReadOnlyList<HistoryPoint> Raw => _raw;
    public IReadOnlyList<HistoryPoint> Minutes => _minutes;

    sealed class Bucket(double minute)
    {
        public double Minute { get; } = minute;
        public int N;
        public double Input, Output, Soc;
        public HistoryPoint Point => new(Minute + 30, Input / N, Output / N, Soc);
    }

    /// <summary>A different station starts a fresh history. True if it cleared one.</summary>
    public bool SetDevice(string id)
    {
        var cleared = id.Length > 0 && Device.Length > 0 && id != Device && (_raw.Count > 0 || _minutes.Count > 0);
        if (id.Length > 0 && Device.Length > 0 && id != Device) Clear();
        if (id.Length > 0) Device = id;
        return cleared;
    }

    public void Clear()
    {
        _raw = [];
        _minutes = [];
        _bucket = null;
        _last = 0;
    }

    /// <summary>Adds a reading; false if it is not newer than the last one.</summary>
    public bool Add(double t, double input, double output, double soc)
    {
        if (t <= _last) return false;
        _last = t;
        _raw.Add(new HistoryPoint(t, input, output, soc));
        _raw.RemoveAll(p => p.T < t - RawKeep);

        var minute = Math.Floor(t / 60) * 60;
        if (_bucket is { } b && b.Minute != minute) Flush();
        _bucket ??= new Bucket(minute);
        _bucket.N++;
        _bucket.Input += input;
        _bucket.Output += output;
        _bucket.Soc = soc;
        return true;
    }

    /// <summary>Average output over the readings since <paramref name="since"/> (Unix seconds); null if there are none.</summary>
    public double? AverageOutput(double since)
    {
        double sum = 0;
        var n = 0;
        for (var i = _raw.Count - 1; i >= 0 && _raw[i].T >= since; i--)
        {
            sum += _raw[i].Output;
            n++;
        }
        return n > 0 ? sum / n : null;
    }

    public bool Add(Reading r) =>
        r.Soc is { } soc && Add(r.Updated.ToUnixTimeMilliseconds() / 1000.0, r.TotalIn, r.TotalOut, soc);

    void Flush()
    {
        if (_bucket is not { } b) return;
        _bucket = null;
        _minutes.Add(b.Point);
        _minutes.RemoveAll(p => p.T < b.Minute - MinutesKeep);
    }

    /// <summary>Points of the last <paramref name="range"/> seconds, oldest first.</summary>
    public List<HistoryPoint> Points(double range, double now)
    {
        var from = now - range;
        if (range <= RawKeep) return _raw.Where(p => p.T >= from).ToList();
        var pts = _minutes.Where(p => p.T >= from).ToList();
        if (_bucket is { N: > 0 } b) pts.Add(b.Point);
        return pts;
    }

    /// <summary>Drops points that fell out of the kept windows (after loading from disk).</summary>
    public void Trim(double now)
    {
        _raw.RemoveAll(p => p.T < now - RawKeep);
        _minutes.RemoveAll(p => p.T < now - MinutesKeep);
        _last = _raw.Count > 0 ? _raw[^1].T : 0;
    }

    // MARK: file

    internal sealed record FileBucket(double Minute, int N, double Input, double Output, double Soc);
    internal sealed record FileData(int Version, string Device, List<HistoryPoint> Raw, List<HistoryPoint> Minutes, FileBucket? Bucket);

    public string ToJson() => JsonSerializer.Serialize(
        new FileData(1, Device, _raw, _minutes,
            _bucket is { } b ? new FileBucket(b.Minute, b.N, b.Input, b.Output, b.Soc) : null),
        CoreJson.Default.FileData);

    /// <summary>Reads a saved history; null if the text is not one.</summary>
    public static History? FromJson(string json, double now)
    {
        FileData? d;
        try
        {
            d = JsonSerializer.Deserialize(json, CoreJson.Default.FileData);
        }
        catch (JsonException)
        {
            return null;
        }
        if (d is not { Version: 1 }) return null;
        var h = new History { Device = d.Device ?? "", _raw = d.Raw ?? [], _minutes = d.Minutes ?? [] };
        if (d.Bucket is { N: > 0 } fb) h._bucket = new Bucket(fb.Minute) { N = fb.N, Input = fb.Input, Output = fb.Output, Soc = fb.Soc };
        h._raw.Sort((a, b) => a.T.CompareTo(b.T));
        h._minutes.Sort((a, b) => a.T.CompareTo(b.T));
        h.Trim(now);
        return h;
    }

    /// <summary>Loads the history saved at <paramref name="path"/>, or an empty one.</summary>
    public static History Load(string path, DateTimeOffset now)
    {
        try
        {
            if (File.Exists(path) && FromJson(File.ReadAllText(path), now.ToUnixTimeMilliseconds() / 1000.0) is { } h) return h;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return new History();
    }

    /// <summary>Saves atomically: a crash mid-write leaves the previous file.</summary>
    public void Save(string path) => Files.WriteAtomic(path, ToJson());
}

public static class HistoryMath
{
    /// <summary>Splits points into runs without gaps (the station was off or out of range).</summary>
    public static List<List<HistoryPoint>> Runs(IReadOnlyList<HistoryPoint> pts)
    {
        if (pts.Count <= 1) return pts.Count == 0 ? [] : [[.. pts]];
        var dts = pts.Skip(1).Zip(pts, (p, prev) => p.T - prev.T).Order().ToList();
        var gap = Math.Max(90, 3 * dts[dts.Count / 2]);
        var output = new List<List<HistoryPoint>> { new() { pts[0] } };
        for (var i = 1; i < pts.Count; i++)
        {
            if (pts[i].T - pts[i - 1].T > gap) output.Add([]);
            output[^1].Add(pts[i]);
        }
        return output;
    }

    /// <summary>A round axis maximum (W) above <paramref name="v"/>.</summary>
    public static double NiceMax(double v)
    {
        var m = Math.Max(v, 50) * 1.1;
        var p = Math.Pow(10, Math.Floor(Math.Log10(m)));
        foreach (var f in new[] { 1, 2, 2.5, 5, 10 })
            if (f * p >= m) return f * p;
        return 10 * p;
    }

    /// <summary>Averages consecutive points so a chart draws at most about <paramref name="maxPoints"/>.</summary>
    public static List<HistoryPoint> Downsample(IReadOnlyList<HistoryPoint> pts, int maxPoints)
    {
        if (pts.Count <= maxPoints || maxPoints <= 0) return [.. pts];
        var size = (int)Math.Ceiling((double)pts.Count / maxPoints);
        var output = new List<HistoryPoint>();
        for (var start = 0; start < pts.Count; start += size)
        {
            var chunk = pts.Skip(start).Take(size).ToList();
            output.Add(new HistoryPoint(chunk.Average(p => p.T), chunk.Average(p => p.Input),
                chunk.Average(p => p.Output), chunk[^1].Soc));
        }
        return output;
    }
}

/// <summary>
/// Where the app keeps its files: %LOCALAPPDATA%\PowerMonitor. Earlier builds used
/// %LOCALAPPDATA%\PowerStationMonitor, ChargingStationMonitor and BluettiMonitor; the
/// first use copies settings.json and history.json from the newest of those that has them,
/// when the new folder doesn't have them yet. It copies rather than moves, so an older
/// bluetti-probe that is still running keeps working.
/// </summary>
public static class Files
{
    public const string FolderName = "PowerMonitor";
    /// <summary>Folders of earlier builds, newest first.</summary>
    public static readonly string[] OldFolderNames = ["PowerStationMonitor", "ChargingStationMonitor", "BluettiMonitor"];
    public static readonly string[] Names = ["settings.json", "history.json"];

    static readonly Lazy<string> _folder = new(() =>
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var folder = Path.Combine(local, FolderName);
        foreach (var old in OldFolderNames)
        {
            try { CopyOldFiles(Path.Combine(local, old), folder); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return folder;
    });

    public static string Folder => _folder.Value;

    /// <summary>Copies each of <see cref="Names"/> from the old folder when the new one lacks it. Returns the names copied.</summary>
    public static IReadOnlyList<string> CopyOldFiles(string oldFolder, string newFolder)
    {
        var copied = new List<string>();
        if (!Directory.Exists(oldFolder)) return copied;
        foreach (var name in Names)
        {
            var from = Path.Combine(oldFolder, name);
            var to = Path.Combine(newFolder, name);
            if (!File.Exists(from) || File.Exists(to)) continue;
            Directory.CreateDirectory(newFolder);
            File.Copy(from, to);
            copied.Add(name);
        }
        return copied;
    }

    public static string SettingsPath => Path.Combine(Folder, "settings.json");
    public static string HistoryPath => Path.Combine(Folder, "history.json");

    public static void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, overwrite: true);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(History.FileData))]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class CoreJson : JsonSerializerContext;
