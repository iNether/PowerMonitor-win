// SPDX-License-Identifier: GPL-2.0-or-later
// Power and battery history for the chart: every reading for the last hour,
// one-minute averages for the last 24 hours. Translated from
// Sources/BluettiCore/History.swift; the file format is the Windows app's own.
// Only the minute averages go to disk, in history.csv, one line each: a save adds the
// minutes since the last one to the end of the file. The last hour's every reading
// lives in memory, and after a restart the chart shows minutes there. Earlier builds
// wrote history.json; it's read once and replaced.

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bluetti.Core;

/// <param name="T">Unix seconds.</param>
public readonly record struct HistoryPoint(double T, double Input, double Output, double Soc);

public sealed class History
{
    public const double RawKeep = 3600;
    /// <summary>A day: the chart's longest span.</summary>
    public const double DayKeep = 24 * 3600;
    /// <summary>Two weeks: the most history kept (Settings keeps a week by default).</summary>
    public const double MinutesKeep = 14 * DayKeep;

    /// <summary>
    /// How far back to keep anything, in seconds (Settings: 15 min, 1 h, 24 h, 7 or 14 days). Raw
    /// readings stay for an hour at most and minutes for two weeks at most, both cut to this.
    /// </summary>
    public double Keep { get; set; } = MinutesKeep;
    double RawWindow => Math.Min(RawKeep, Keep);
    double MinutesWindow => Math.Min(MinutesKeep, Keep);

    List<HistoryPoint> _raw = [];
    List<HistoryPoint> _minutes = [];
    Bucket? _bucket;
    double _last;

    /// <summary>The station this history belongs to.</summary>
    public string Device { get; private set; } = "";
    public IReadOnlyList<HistoryPoint> Raw => _raw;
    public IReadOnlyList<HistoryPoint> Minutes => _minutes;

    /// <summary>The time of the oldest point kept, Unix seconds; null when there are none.</summary>
    public double? Earliest =>
        _minutes.Count > 0 ? Math.Min(_minutes[0].T - 30, _raw.Count > 0 ? _raw[0].T : double.MaxValue)
        : _raw.Count > 0 ? _raw[0].T : null;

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

    /// <summary>Takes over another history's points (one loaded from disk).</summary>
    public void Replace(History other)
    {
        Device = other.Device;
        _raw = other._raw;
        _minutes = other._minutes;
        _bucket = other._bucket;
        _last = other._last;
        Keep = other.Keep;
        _savedUpTo = other._savedUpTo;
        _savedDevice = other._savedDevice;
        _fileLines = other._fileLines;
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
        _raw.RemoveAll(p => p.T < t - RawWindow);

        var minute = Math.Floor(t / 60) * 60;
        if (_bucket is { } b && b.Minute != minute) Flush();
        _bucket ??= new Bucket(minute);
        _bucket.N++;
        _bucket.Input += input;
        _bucket.Output += output;
        _bucket.Soc = soc;
        return true;
    }

    public bool Add(Reading r) =>
        r.Soc is { } soc && Add(r.Updated.ToUnixTimeMilliseconds() / 1000.0, r.TotalIn, r.TotalOut, soc);

    void Flush()
    {
        if (_bucket is not { } b) return;
        _bucket = null;
        _minutes.Add(b.Point);
        _minutes.RemoveAll(p => p.T < b.Minute - MinutesWindow);
    }

    /// <summary>Points of the last <paramref name="range"/> seconds, oldest first.</summary>
    public List<HistoryPoint> Points(double range, double now)
    {
        var from = now - range;
        if (range <= RawWindow)
        {
            // Every reading, after the minutes from before the app started (only those are saved).
            var firstRaw = _raw.Count > 0 ? _raw[0].T : double.PositiveInfinity;
            var early = _minutes.Where(p => p.T >= from && p.T + 30 <= firstRaw).ToList();
            if (_bucket is { N: > 0 } open && open.Point is var current && current.T >= from && current.T + 30 <= firstRaw) early.Add(current);
            early.AddRange(_raw.Where(p => p.T >= from));
            return early;
        }
        var pts = _minutes.Where(p => p.T >= from).ToList();
        if (_bucket is { N: > 0 } b) pts.Add(b.Point);
        return pts;
    }

    /// <summary>
    /// Adds minutes from elsewhere (another Power Monitor's history) that are older than any kept
    /// here, so the chart has the past too. Returns how many were added; the file is then written afresh.
    /// </summary>
    public int Import(IEnumerable<HistoryPoint> minutes, double now)
    {
        var before = _minutes.Count > 0 ? _minutes[0].T - 30 : _raw.Count > 0 ? _raw[0].T : _bucket?.Minute ?? double.PositiveInfinity;
        var older = minutes.Where(p => p.T + 30 <= before && p.T >= now - MinutesWindow && double.IsFinite(p.Input) && double.IsFinite(p.Output))
            .OrderBy(p => p.T).ToList();
        if (older.Count == 0) return 0;
        _minutes.InsertRange(0, older);
        _savedDevice = null;
        return older.Count;
    }

    /// <summary>Drops points that fell out of the kept windows (after loading from disk).</summary>
    public void Trim(double now)
    {
        _raw.RemoveAll(p => p.T < now - RawWindow);
        _minutes.RemoveAll(p => p.T < now - MinutesWindow);
        _last = Math.Max(_last, _raw.Count > 0 ? _raw[^1].T : 0);
    }

    // MARK: file

    /// <summary>history.csv's first line, then the station: "PowerMonitor history,2,AC500/…".</summary>
    const string Header = "PowerMonitor history,2,";
    /// <summary>Minutes the file may hold that are no longer kept before it's rewritten without them: a day's.</summary>
    const int StaleLimit = 1440;
    /// <summary>The newest minute in the file.</summary>
    double _savedUpTo = double.NegativeInfinity;
    /// <summary>The station the file is for; null when the file has to be written afresh.</summary>
    string? _savedDevice;
    /// <summary>Minute lines in the file.</summary>
    int _fileLines;

    /// <summary>There's something the file doesn't have yet: a finished minute or the minute under way.</summary>
    public bool HasUnsaved => _bucket is { N: > 0 } || (_minutes.Count > 0 && _minutes[^1].T > _savedUpTo);

    /// <summary>
    /// Adds the minutes since the last save to the end of <paramref name="path"/>. The whole file is
    /// written (atomically) only for a new or another station, a damaged file, or when it holds a
    /// day of minutes that are no longer kept. <paramref name="final"/> (on quit): the minute under
    /// way is saved too, and readings for the rest of that minute are not counted again.
    /// </summary>
    public void Save(string path, bool final = false)
    {
        if (final && _bucket is { } open)
        {
            Flush();
            _last = Math.Max(_last, open.Minute + 60);
        }
        var inFile = 0;
        foreach (var p in _minutes) if (p.T <= _savedUpTo) inFile++;
        if (_savedDevice != Device || _fileLines - inFile > StaleLimit || !File.Exists(path))
        {
            var text = new StringBuilder(Header).Append(Device).Append('\n');
            foreach (var p in _minutes) AppendLine(text, p);
            Files.WriteAtomic(path, text.ToString());
            _fileLines = _minutes.Count;
            var legacy = Path.ChangeExtension(path, ".json");
            if (!string.Equals(legacy, path, StringComparison.OrdinalIgnoreCase) && File.Exists(legacy)) File.Delete(legacy);
        }
        else
        {
            var text = new StringBuilder();
            var added = 0;
            foreach (var p in _minutes)
                if (p.T > _savedUpTo) { AppendLine(text, p); added++; }
            if (added > 0) File.AppendAllText(path, text.ToString());
            _fileLines += added;
        }
        _savedDevice = Device;
        if (_minutes.Count > 0) _savedUpTo = Math.Max(_savedUpTo, _minutes[^1].T);
    }

    static void AppendLine(StringBuilder text, HistoryPoint p) =>
        text.Append(CultureInfo.InvariantCulture, $"{p.T:0},{p.Input:0.#},{p.Output:0.#},{p.Soc:0.#}\n");

    /// <summary>Reads history.csv's text; null if it is not one.</summary>
    public static History? FromCsv(string text, double now, double keep = MinutesKeep)
    {
        if (!text.StartsWith(Header, StringComparison.Ordinal)) return null;
        var lines = text.Split('\n');
        var h = new History { Keep = keep, Device = lines[0][Header.Length..].TrimEnd('\r') };
        // A line cut short (a crash mid-write) or one that doesn't read means the file is written afresh.
        var sound = text.EndsWith('\n');
        for (var i = 1; i < lines.Length; i++)
        {
            if (lines[i].Length == 0) continue;
            if (ParseLine(lines[i]) is { } p) h._minutes.Add(p);
            else sound = false;
        }
        h._minutes.Sort((a, b) => a.T.CompareTo(b.T));
        h._fileLines = h._minutes.Count;
        h._savedDevice = sound ? h.Device : null;
        if (h._minutes.Count > 0)
        {
            h._savedUpTo = h._minutes[^1].T;
            // The last minute is done: a reading from the rest of it isn't counted twice.
            h._last = h._savedUpTo + 30;
        }
        h.Trim(now);
        return h;
    }

    static HistoryPoint? ParseLine(string line)
    {
        var f = line.TrimEnd('\r').Split(',');
        if (f.Length != 4) return null;
        var v = new double[4];
        for (var i = 0; i < 4; i++)
            if (!double.TryParse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || !double.IsFinite(v[i])) return null;
        return new HistoryPoint(v[0], v[1], v[2], v[3]);
    }

    internal sealed record FileBucket(double Minute, int N, double Input, double Output, double Soc);
    /// <param name="Last">When the last reading was taken, so one isn't counted twice after a restart.</param>
    internal sealed record FileData(int Version, string Device, List<HistoryPoint> Raw, List<HistoryPoint> Minutes, FileBucket? Bucket, double Last = 0);

    /// <summary>history.json of earlier builds: the minute averages and the minute under way, unindented.</summary>
    public string ToJson() => JsonSerializer.Serialize(
        new FileData(1, Device, [], _minutes,
            _bucket is { } b ? new FileBucket(b.Minute, b.N, b.Input, b.Output, b.Soc) : null, _last),
        HistoryJson.Default.FileData);

    /// <summary>Reads history.json of earlier builds; null if the text is not one.</summary>
    public static History? FromJson(string json, double now, double keep = MinutesKeep)
    {
        FileData? d;
        try
        {
            d = JsonSerializer.Deserialize(json, HistoryJson.Default.FileData);
        }
        catch (JsonException)
        {
            return null;
        }
        if (d is not { Version: 1 }) return null;
        var h = new History { Keep = keep, Device = d.Device ?? "", _raw = d.Raw ?? [], _minutes = d.Minutes ?? [], _last = d.Last };
        if (d.Bucket is { N: > 0 } fb) h._bucket = new Bucket(fb.Minute) { N = fb.N, Input = fb.Input, Output = fb.Output, Soc = fb.Soc };
        h._raw.Sort((a, b) => a.T.CompareTo(b.T));
        h._minutes.Sort((a, b) => a.T.CompareTo(b.T));
        h.Trim(now);
        return h;
    }

    /// <summary>
    /// Loads the history saved at <paramref name="path"/> (history.csv), or else the history.json
    /// beside it from an earlier build (the next save replaces it), or an empty one.
    /// </summary>
    public static History Load(string path, DateTimeOffset now, double keep = MinutesKeep)
    {
        var t = now.ToUnixTimeMilliseconds() / 1000.0;
        try
        {
            if (File.Exists(path) && FromCsv(File.ReadAllText(path), t, keep) is { } h) return h;
            var legacy = Path.ChangeExtension(path, ".json");
            if (!string.Equals(legacy, path, StringComparison.OrdinalIgnoreCase) && File.Exists(legacy)
                && FromJson(File.ReadAllText(legacy), t, keep) is { } old) return old;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return new History { Keep = keep };
    }
}

/// <summary>
/// The station's output over the last hour, in memory only, for the outage forecast and the
/// battery time if the grid went off now. Kept whether or not Gather Data (Local) is on.
/// </summary>
public sealed class RecentOutput
{
    public const double Keep = 3600;
    readonly List<(double T, double W)> _points = [];

    public void Add(double t, double watts)
    {
        if (_points.Count > 0 && t <= _points[^1].T) return;
        _points.Add((t, watts));
        var drop = _points.FindIndex(p => p.T >= t - Keep);
        if (drop > 0) _points.RemoveRange(0, drop);
    }

    public void Clear() => _points.Clear();

    /// <summary>Average output of the readings since <paramref name="since"/> (Unix seconds); null if there are none.</summary>
    public double? Average(double since)
    {
        double sum = 0;
        var n = 0;
        for (var i = _points.Count - 1; i >= 0 && _points[i].T >= since; i--)
        {
            sum += _points[i].W;
            n++;
        }
        return n > 0 ? sum / n : null;
    }

    /// <summary>
    /// Average output of the last <paramref name="seconds"/>; with no reading in that time
    /// (over Wi-Fi the station is read every 15 seconds at most), the latest reading's.
    /// </summary>
    public double? Last(double seconds, double now) => Average(now - seconds) ?? (_points.Count > 0 ? _points[^1].W : null);
}

public static class HistoryMath
{
    /// <summary>
    /// Five minutes of gathered history: enough to show the line soon after starting to gather
    /// (an hour kept it hidden for most of the first hour, and always with "Keep 1 hour").
    /// </summary>
    public const int MinAverageMinutes = 5;

    /// <summary>
    /// The average output over the gathered minutes (the last 24 hours at most), for the
    /// history-based battery time on the schedule; null with less than five of them.
    /// </summary>
    public static double? AverageOutput(IReadOnlyList<HistoryPoint> minutes, int minCount = MinAverageMinutes)
    {
        if (minutes.Count < minCount) return null;
        double sum = 0;
        foreach (var p in minutes) sum += Math.Max(0, p.Output);
        return sum / minutes.Count;
    }

    /// <summary>A day needs this many minutes of history to count in <see cref="MedianDailyOutput"/>.</summary>
    public const int MinDayMinutes = 60;

    /// <summary>
    /// The middle of the days' average outputs: each local day's average, then the median of those,
    /// so one unusual day doesn't pull the figure while short heavy loads still count. Days with
    /// less than an hour of history are left out; with none that has an hour, the plain average.
    /// Null with less than five minutes in all.
    /// </summary>
    /// <param name="offset">The local time's offset from UTC, in seconds, for where days begin.</param>
    public static double? MedianDailyOutput(IReadOnlyList<HistoryPoint> minutes, double offset, int minCount = MinAverageMinutes)
    {
        if (minutes.Count < minCount) return null;
        var days = minutes.GroupBy(p => Math.Floor((p.T + offset) / 86400))
            .Where(g => g.Count() >= MinDayMinutes)
            .Select(g => g.Average(p => Math.Max(0, p.Output)))
            .Order().ToList();
        if (days.Count == 0) return AverageOutput(minutes, minCount);
        var mid = days.Count / 2;
        return days.Count % 2 == 1 ? days[mid] : (days[mid - 1] + days[mid]) / 2;
    }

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
/// The history chart's scales. The watts, on the left, use a square-root scale, so 50 W
/// still shows beside 3000 W. The gridlines are at a quarter, half, three quarters and
/// all of the height: a sixteenth of the top, a quarter, nine sixteenths and the top,
/// which is picked so those come out round. The battery line has no axis of its own:
/// 100 % is the top, as in the Mac app.
/// </summary>
public static class ChartScale
{
    /// <summary>The spans the chart offers, in seconds: 15 minutes, an hour, a day.</summary>
    public static readonly double[] Ranges = [15 * 60, 3600, 24 * 3600];

    /// <summary>The gridlines, as fractions of the height.</summary>
    public static readonly double[] Lines = [0.25, 0.5, 0.75, 1];

    static readonly double[] Units = [5, 10, 20, 25, 50, 100, 200, 250, 500, 1000];

    /// <summary>The range Settings takes for a fixed top, in watts.</summary>
    public const double MinTop = 100, MaxTop = 100_000;

    /// <summary>
    /// The watt axis's top: the fixed one from Settings, else the station's capacity in Wh as
    /// watts (a 3072 Wh pack tops the chart at 3072 W), else fitted to the readings.
    /// </summary>
    public static double Top(double? custom, double? capacityWh, double highest) =>
        custom is double c && c > 0 ? c : capacityWh is double w && w > 0 ? w : WattTop(highest);

    /// <summary>
    /// The gridlines under the top, in watts: near a sixteenth, a quarter and nine sixteenths
    /// of it (evenly spaced on the square-root scale), each rounded to a round step, so a
    /// 3072 W top gets 200, 800 and 1800 W; a top from <see cref="WattTop"/> keeps its own.
    /// </summary>
    public static double[] GridWatts(double top)
    {
        if (top <= 0) return [];
        var step = Round(top / 16);
        var lines = new List<double>();
        foreach (var h in Lines[..^1])
        {
            var w = Math.Max(step, Math.Round(top * h * h / step) * step);
            if (w < top * 0.9 && (lines.Count == 0 || w > lines[^1])) lines.Add(w);
        }
        lines.Add(top);
        return lines.ToArray();
    }

    /// <summary>The nearest of 1, 2, 2.5 and 5 times a power of ten.</summary>
    static double Round(double v)
    {
        var p = Math.Pow(10, Math.Floor(Math.Log10(v)));
        return new[] { 1, 2, 2.5, 5, 10 }.Select(m => m * p).MinBy(x => Math.Abs(Math.Log(x / v)));
    }

    /// <summary>The watt axis's top: 16 round units, at or above the highest value with a little room.</summary>
    public static double WattTop(double highest)
    {
        foreach (var u in Units)
            if (16 * u >= highest * 1.05) return 16 * u;
        return 16 * Units[^1] * Math.Ceiling(highest * 1.05 / (16 * Units[^1]));
    }

    /// <summary>Height of <paramref name="watts"/> on the axis, 0 to 1.</summary>
    public static double WattHeight(double watts, double top) =>
        top <= 0 ? 0 : Math.Sqrt(Math.Clamp(watts, 0, top) / top);

    /// <summary>The watts at a height on the axis (a gridline).</summary>
    public static double WattsAt(double height, double top) => top * height * height;

    /// <summary>An axis label: "450 W", or in kW from 1000 W up, "2.25 kW".</summary>
    public static string Label(double watts) =>
        watts >= 1000 ? (watts / 1000).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " " + Loc.T("kW")
        : Math.Round(watts).ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + Loc.T("W");

    /// <summary>
    /// Time marks on round local times, from every 5 minutes for 15 minutes to every 6 hours
    /// for a day and every day or two beyond, kept away from both edges so their labels
    /// aren't cut off.
    /// </summary>
    /// <param name="offset">The local time's offset from UTC, in seconds.</param>
    public static List<double> TimeTicks(double from, double to, double offset)
    {
        var range = to - from;
        var step = range <= 15 * 60 ? 5 * 60 : range <= 3600 ? 15 * 60 : range <= 3 * 3600 ? 30 * 60
            : range <= 6 * 3600 ? 3600 : range <= 12 * 3600 ? 2 * 3600 : range <= 36 * 3600 ? 6 * 3600
            : range <= 8 * 24 * 3600 ? 24 * 3600 : 2 * 24 * 3600;
        var margin = range * 0.08;
        var ticks = new List<double>();
        for (var t = Math.Ceiling((from + margin + offset) / step) * step - offset; t <= to - margin; t += step) ticks.Add(t);
        return ticks;
    }

    /// <summary>How a time mark reads: "14:30" up to a day and a half, the day ("Mon 14") beyond.</summary>
    public static string TickFormat(double range) => range <= 36 * 3600 ? "HH:mm" : "ddd d";

    /// <summary>The time in the hover box: "14:30", with the day ("Mon 14:30") once the chart spans more than a day.</summary>
    public static string HoverFormat(double range) => range <= 24 * 3600 ? "HH:mm" : "ddd HH:mm";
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
    /// <summary>Copied from the old folders; history.json is turned into history.csv when it's next saved.</summary>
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
    public static string HistoryPath => Path.Combine(Folder, "history.csv");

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

/// <summary>history.json of earlier builds, read once to carry it over.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(History.FileData))]
internal sealed partial class HistoryJson : JsonSerializerContext;
