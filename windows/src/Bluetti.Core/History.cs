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
/// <param name="Volts">The grid voltage, averaged; not a number when the station didn't send one (0: the grid was off).</param>
public readonly record struct HistoryPoint(double T, double Input, double Output, double Soc, double Volts = double.NaN);

/// <summary>From <paramref name="From"/> on (Unix seconds; 0: from the start) the history came from station <paramref name="Id"/> ("AC500/serial").</summary>
public readonly record struct StationSpan(double From, string Id);

public sealed class History
{
    public const double RawKeep = 3600;
    /// <summary>A day: the chart's longest span.</summary>
    public const double DayKeep = 24 * 3600;
    /// <summary>Two weeks: minute by minute up to this, in history.csv.</summary>
    public const double MinutesKeep = 14 * DayKeep;
    /// <summary>Three years of 15-minute buckets, one file a month (history-2026-12.bin), whatever <see cref="Keep"/> says, so earlier years' same days are there.</summary>
    public const double MaxKeep = 1095 * DayKeep;

    /// <summary>
    /// How far back to keep every minute, in seconds (Settings: 1 to 14 days, 7 by default). Raw
    /// readings stay for an hour at most and minutes for two weeks at most, both cut to this; older
    /// minutes are compacted into 15-minute buckets (<see cref="Quarter"/>), kept for three years.
    /// </summary>
    public double Keep { get; set; } = MinutesKeep;
    double RawWindow => Math.Min(RawKeep, Keep);
    double MinutesWindow => Math.Min(MinutesKeep, Keep);

    List<HistoryPoint> _raw = [];
    List<HistoryPoint> _minutes = [];
    // What's older than two weeks, in 15-minute buckets, oldest first.
    List<Quarter> _quarters = [];
    // Months ("2026-12") whose buckets changed since the last save, and whether every month file goes.
    HashSet<string> _changedMonths = [];
    bool _wipeMonths;
    // Which station each stretch came from, oldest first; none: all of it from Device.
    List<StationSpan> _stations = [];
    // The latest time the buckets were trimmed to; month files wholly before three years of it go.
    double _rolledAt;

    /// <summary>The planned state at a time (outages build): 1 on, 2 off, 3 maybe, 0 not known. Kept in each bucket.</summary>
    public Func<double, byte>? PlanAt { get; set; }
    Bucket? _bucket;
    double _last;

    /// <summary>The station connected now (or last); earlier history may be another's, see <see cref="StationAt"/>.</summary>
    public string Device { get; private set; } = "";
    public IReadOnlyList<StationSpan> Stations => _stations;

    /// <summary>The station the history at <paramref name="t"/> came from.</summary>
    public string StationAt(double t)
    {
        for (var i = _stations.Count - 1; i >= 0; i--)
            if (_stations[i].From <= t) return _stations[i].Id;
        return _stations.Count > 0 ? _stations[0].Id : Device;
    }

    /// <summary>The history at <paramref name="t"/> came from another station than the one connected: its battery level is only history.</summary>
    public bool FromOtherStation(double t) => Device.Length > 0 && StationAt(t) is { Length: > 0 } id && StationKey(id) != StationKey(Device);

    /// <summary>
    /// What a station is known by wherever it's read from: the API's device id (a hash of the serial)
    /// for "AC500/serial", the same for "AC500/pm-id" read from another Power Monitor.
    /// </summary>
    public static string StationKey(string id)
    {
        var slash = id.IndexOf('/');
        var serial = slash < 0 ? "" : id[(slash + 1)..];
        return serial.StartsWith("pm-", StringComparison.Ordinal) ? serial[3..]
            : serial.Length > 0 ? LocalApi.ApiJson.DeviceId(serial) : id;
    }

    /// <summary>The 15-minute buckets that start from <paramref name="from"/> up to <paramref name="to"/>, and the stations they came from.</summary>
    public (List<Quarter> Steps, List<StationSpan> Stations) QuartersIn(double from, double to) =>
        (_quarters.Where(q => q.Start >= from && q.Start < to).ToList(), SpansIn(from, to));

    /// <summary>How many 15-minute buckets each month ("2026-12") holds, oldest first.</summary>
    public List<(string Month, int Steps)> QuarterMonths() =>
        _quarters.GroupBy(q => MonthOf(q.Start)).Select(g => (g.Key, g.Count())).ToList();

    /// <summary>
    /// Adds 15-minute buckets from elsewhere (another Power Monitor) for stretches that have none here
    /// and are older than the minutes kept, with the stations they came from. Returns how many were added.
    /// </summary>
    public int ImportQuarters(IEnumerable<Quarter> quarters, IEnumerable<StationSpan> stations, double now)
    {
        var mine = Earliest ?? double.PositiveInfinity;
        var firstMinute = _minutes.Count > 0 ? _minutes[0].T - 30 : _raw.Count > 0 ? _raw[0].T : _bucket?.Minute ?? double.PositiveInfinity;
        var starts = _quarters.Select(q => q.Start).ToHashSet();
        var added = quarters
            .Where(q => q.Start + Quarter.Seconds <= firstMinute && q.Start + Quarter.Seconds >= now - MaxKeep
                && float.IsFinite(q.Input) && float.IsFinite(q.Output) && starts.Add(q.Start))
            .ToList();
        if (added.Count == 0) return 0;
        _quarters.AddRange(added);
        _quarters.Sort((a, b) => a.Start.CompareTo(b.Start));
        foreach (var q in added) _changedMonths.Add(MonthOf(q.Start));
        // Their stations name what came before anything here; from then on this history says.
        var before = stations.Where(s => s.From < mine).ToList();
        if (before.Count > 0)
        {
            var then = double.IsFinite(mine) ? new StationSpan(mine, StationAt(mine)) : (StationSpan?)null;
            if (_stations.Count == 0 && Device.Length > 0) _stations.Add(new StationSpan(0, Device));
            _stations.RemoveAll(s => s.From < mine);
            AddSpans(then is { } t ? [.. before, t] : before);
        }
        return added.Count;
    }
    public IReadOnlyList<HistoryPoint> Raw => _raw;
    public IReadOnlyList<HistoryPoint> Minutes => _minutes;
    public IReadOnlyList<Quarter> Quarters => _quarters;

    /// <summary>The time of the oldest point kept, Unix seconds; null when there are none.</summary>
    public double? Earliest =>
        _quarters.Count > 0 ? _quarters[0].Start
        : _minutes.Count > 0 ? Math.Min(_minutes[0].T - 30, _raw.Count > 0 ? _raw[0].T : double.MaxValue)
        : _raw.Count > 0 ? _raw[0].T : null;

    sealed class Bucket(double minute)
    {
        public double Minute { get; } = minute;
        public int N, VoltsN;
        public double Input, Output, Soc, Volts;
        public HistoryPoint Point => new(Minute + 30, Input / N, Output / N, Soc, VoltsN > 0 ? Volts / VoltsN : double.NaN);
    }

    /// <summary>
    /// Another station: the history so far is kept, marked as the earlier station's, and what comes
    /// next is this one's, from the next whole minute. True if it changed (the file is written afresh).
    /// </summary>
    public bool SetDevice(string id)
    {
        if (id.Length == 0 || id == Device) return false;
        if (Device.Length == 0)
        {
            Device = id;
            return false;
        }
        double start;
        if (_bucket is { } open)
        {
            Flush();
            start = open.Minute + 60;
        }
        else
        {
            var latest = Math.Max(_last, _minutes.Count > 0 ? _minutes[^1].T + 30 : 0);
            start = Math.Ceiling(latest / 60) * 60;
        }
        // A reading from the rest of that minute would be counted as the new station's.
        _last = Math.Max(_last, start);
        if (_stations.Count == 0) _stations.Add(new StationSpan(0, Device));
        _stations.RemoveAll(s => s.From >= start && s.From > 0);
        if (_stations[^1].Id != id) _stations.Add(new StationSpan(start, id));
        Device = id;
        foreach (var month in _quarters.Select(q => MonthOf(q.Start)).Distinct()) _changedMonths.Add(month);
        return true;
    }

    /// <summary>
    /// The 15-minute buckets around the same date in earlier years (up to three): <paramref name="days"/>
    /// either side of the day a year, two and three years before <paramref name="now"/>, oldest first.
    /// For guesses that go by the season, such as last year's outages.
    /// </summary>
    public List<Quarter> SameDaysEarlierYears(double now, double days = 7)
    {
        var found = new List<Quarter>();
        var at = DateTimeOffset.FromUnixTimeMilliseconds((long)(now * 1000));
        for (var years = 3; years >= 1; years--)
        {
            var mid = at.AddYears(-years).ToUnixTimeMilliseconds() / 1000.0;
            found.AddRange(_quarters.Where(q => q.Start >= mid - days * DayKeep && q.Start < mid + days * DayKeep));
        }
        return found;
    }

    /// <summary>The minutes of the last <paramref name="range"/> seconds and the minute under way, without the 15-minute steps.</summary>
    public List<HistoryPoint> MinutePoints(double range, double now)
    {
        var pts = _minutes.Where(p => p.T >= now - range).ToList();
        if (_bucket is { N: > 0 } b) pts.Add(b.Point);
        return pts;
    }

    /// <summary>Points of the last <paramref name="range"/> seconds that came from the station connected now (for its battery's numbers).</summary>
    public List<HistoryPoint> PointsOfThisStation(double range, double now) =>
        Points(range, now).Where(p => !FromOtherStation(p.T)).ToList();

    /// <summary>Takes over another history's points (one loaded from disk).</summary>
    public void Replace(History other)
    {
        Device = other.Device;
        _raw = other._raw;
        _minutes = other._minutes;
        _quarters = other._quarters;
        _changedMonths = other._changedMonths;
        _stations = other._stations;
        _wipeMonths = other._wipeMonths;
        _rolledAt = other._rolledAt;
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
        _quarters = [];
        _changedMonths = [];
        _wipeMonths = true;
        _stations = [];
        _bucket = null;
        _last = 0;
    }

    /// <summary>Adds a reading; false if it is not newer than the last one.</summary>
    /// <param name="volts">The grid voltage; not a number when the station sends none, and then none is kept.</param>
    public bool Add(double t, double input, double output, double soc, double volts = double.NaN)
    {
        if (t <= _last) return false;
        _last = t;
        _raw.Add(new HistoryPoint(t, input, output, soc, volts));
        _raw.RemoveAll(p => p.T < t - RawWindow);

        var minute = Math.Floor(t / 60) * 60;
        if (_bucket is { } b && b.Minute != minute) Flush();
        _bucket ??= new Bucket(minute);
        _bucket.N++;
        _bucket.Input += input;
        _bucket.Output += output;
        _bucket.Soc = soc;
        if (double.IsFinite(volts))
        {
            _bucket.VoltsN++;
            _bucket.Volts += volts;
        }
        return true;
    }

    /// <summary>Adds a reading, with its grid voltage when the station sends one (not when it hides a 0 V it can't mean).</summary>
    public bool Add(Reading r) =>
        r.Soc is { } soc && Add(r.Updated.ToUnixTimeMilliseconds() / 1000.0, r.TotalIn, r.TotalOut, soc, r.GridVoltage ?? double.NaN);

    void Flush()
    {
        if (_bucket is not { } b) return;
        _bucket = null;
        _minutes.Add(b.Point);
        Roll(b.Minute);
    }

    /// <summary>
    /// Minutes older than <see cref="Keep"/> (two weeks at most) leave the minute list and are
    /// compacted into 15-minute buckets, and buckets older than three years go.
    /// </summary>
    void Roll(double now)
    {
        // Whole quarters of an hour only, so each is compacted once.
        var cut = Math.Floor((now - MinutesWindow) / Quarter.Seconds) * Quarter.Seconds;
        if (_minutes.Count > 0 && _minutes[0].T < cut)
        {
            var old = _minutes.TakeWhile(p => p.T < cut).ToList();
            _minutes.RemoveRange(0, old.Count);
            var lastStart = _quarters.Count > 0 ? _quarters[^1].Start : double.NegativeInfinity;
            // Usually all newer than the last bucket; minutes brought in from elsewhere may fill a gap.
            HashSet<double>? starts = null;
            var sorted = true;
            foreach (var group in old.GroupBy(p => Math.Floor(p.T / Quarter.Seconds) * Quarter.Seconds).OrderBy(g => g.Key))
            {
                if (group.Key + Quarter.Seconds < now - MaxKeep) continue;
                if (group.Key <= lastStart)
                {
                    starts ??= _quarters.Select(q => q.Start).ToHashSet();
                    if (!starts.Add(group.Key)) continue;
                    sorted = false;
                }
                _quarters.Add(Quarter.From(group.Key, group.ToList(), PlanAt?.Invoke(group.Key + Quarter.Seconds / 2) ?? 0));
                _changedMonths.Add(MonthOf(group.Key));
            }
            if (!sorted) _quarters.Sort((a, b) => a.Start.CompareTo(b.Start));
        }
        // Only memory: the oldest month's file is left as it is until all of it is past three years.
        _quarters.RemoveAll(q => q.Start + Quarter.Seconds < now - MaxKeep);
        _rolledAt = Math.Max(_rolledAt, now);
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
        var pts = _quarters.Where(q => q.Start + Quarter.Seconds / 2 >= from).Select(q => q.Point).ToList();
        pts.AddRange(_minutes.Where(p => p.T >= from));
        if (_bucket is { N: > 0 } b) pts.Add(b.Point);
        return pts;
    }

    /// <summary>
    /// Adds minutes from elsewhere (another Power Monitor's history) where none are kept here, so the
    /// chart has them too; those older than <see cref="Keep"/> are compacted into 15-minute buckets.
    /// Returns how many were added; the file is then written afresh.
    /// </summary>
    public int Import(IEnumerable<HistoryPoint> minutes, double now)
    {
        var have = _minutes.Select(p => Math.Floor(p.T / 60)).ToHashSet();
        foreach (var p in _raw) have.Add(Math.Floor(p.T / 60));
        if (_bucket is { } open) have.Add(open.Minute / 60);
        var quarters = _quarters.Select(q => q.Start).ToHashSet();
        var added = minutes
            .Where(p => double.IsFinite(p.T) && double.IsFinite(p.Input) && double.IsFinite(p.Output)
                && p.T >= now - MaxKeep && p.T < now - 60
                && !quarters.Contains(Math.Floor(p.T / Quarter.Seconds) * Quarter.Seconds) && have.Add(Math.Floor(p.T / 60)))
            .ToList();
        if (added.Count == 0) return 0;
        _minutes.AddRange(added);
        _minutes.Sort((a, b) => a.T.CompareTo(b.T));
        _savedDevice = null;
        Roll(now);
        return added.Count;
    }

    /// <summary>Drops points that fell out of the kept windows (after loading from disk).</summary>
    public void Trim(double now)
    {
        _raw.RemoveAll(p => p.T < now - RawWindow);
        Roll(now);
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
        // After that last minute, which may have closed a quarter of an hour.
        SaveMonths(path);
        var inFile = 0;
        foreach (var p in _minutes) if (p.T <= _savedUpTo) inFile++;
        if (_savedDevice != Device || _fileLines - inFile > StaleLimit || !File.Exists(path))
        {
            var text = new StringBuilder(Header).Append(Device).Append('\n');
            foreach (var span in SpansFrom(_minutes.Count > 0 ? _minutes[0].T : double.PositiveInfinity))
                text.Append(CultureInfo.InvariantCulture, $"{StationLine}{span.From:0},{span.Id}\n");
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

    /// <summary>A line of history.csv saying which station the minutes from a time on came from.</summary>
    const string StationLine = "station,";

    /// <summary>The stations from <paramref name="t"/> on: the one at that time and every later one.</summary>
    IEnumerable<StationSpan> SpansFrom(double t)
    {
        for (var i = 0; i < _stations.Count; i++)
            if (i == _stations.Count - 1 || _stations[i + 1].From > t) yield return _stations[i];
    }

    /// <summary>The stations a month's buckets came from; none known: <see cref="Device"/>.</summary>
    public List<StationSpan> SpansIn(double from, double to)
    {
        if (_stations.Count == 0) return [new StationSpan(0, Device)];
        return SpansFrom(from).Where(s => s.From < to).ToList();
    }

    /// <summary>Puts the stations read from the files with the ones known, oldest first, without repeats.</summary>
    void AddSpans(IEnumerable<StationSpan> spans)
    {
        var all = _stations.Concat(spans).Distinct().OrderBy(s => s.From).ToList();
        _stations = [];
        foreach (var s in all)
            if (_stations.Count == 0 || _stations[^1].Id != s.Id) _stations.Add(s);
        // One station all along needs no marks.
        if (_stations.Count == 1 && _stations[0].Id == Device) _stations.Clear();
    }

    static double MonthStart(string month) =>
        new DateTimeOffset(DateTime.ParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture), TimeSpan.Zero).ToUnixTimeSeconds();

    /// <summary>The month a time falls in, UTC: "2026-12".</summary>
    static string MonthOf(double t) =>
        DateTimeOffset.FromUnixTimeSeconds((long)Math.Floor(t)).UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>A month's file of 15-minute buckets beside history.csv: history-2026-12.bin.</summary>
    public static string MonthPathFor(string path, string month) =>
        Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path) + "-" + month + ".bin");

    /// <summary>The month files beside <paramref name="path"/>, with the start of the month after each (UTC, Unix seconds).</summary>
    static List<(string File, string Month, double End)> MonthFiles(string path)
    {
        var dir = Path.GetDirectoryName(path);
        var name = Path.GetFileNameWithoutExtension(path) + "-";
        var found = new List<(string, string, double)>();
        if (!Directory.Exists(string.IsNullOrEmpty(dir) ? "." : dir)) return found;
        foreach (var file in Directory.EnumerateFiles(string.IsNullOrEmpty(dir) ? "." : dir, name + "????-??.bin"))
        {
            var month = Path.GetFileNameWithoutExtension(file)[name.Length..];
            if (DateTime.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var start))
                found.Add((file, month, new DateTimeOffset(start.AddMonths(1), TimeSpan.Zero).ToUnixTimeSeconds()));
        }
        return found;
    }

    /// <summary>
    /// Writes each month whose buckets changed, whole and atomically (a temporary file, then swapped
    /// in), and deletes month files that are all older than three years. Other months aren't touched.
    /// </summary>
    void SaveMonths(string path)
    {
        if (_wipeMonths)
        {
            foreach (var (file, _, _) in MonthFiles(path)) File.Delete(file);
            _wipeMonths = false;
        }
        foreach (var month in _changedMonths)
        {
            var file = MonthPathFor(path, month);
            var rows = _quarters.Where(q => MonthOf(q.Start) == month).ToList();
            if (rows.Count == 0)
            {
                if (File.Exists(file)) File.Delete(file);
                continue;
            }
            var start = MonthStart(month);
            var spans = SpansIn(start, DateTimeOffset.FromUnixTimeSeconds((long)start).AddMonths(1).ToUnixTimeSeconds());
            var temp = file + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            File.WriteAllBytes(temp, Quarter.Pack(Device, rows, spans));
            File.Move(temp, file, overwrite: true);
        }
        _changedMonths.Clear();
        if (_rolledAt > 0)
            foreach (var (file, _, end) in MonthFiles(path))
                if (end < _rolledAt - MaxKeep) File.Delete(file);
    }

    /// <summary>Reads the month files newer than three years, with the stations they came from; a damaged file is skipped.</summary>
    static (List<Quarter> Quarters, List<StationSpan> Stations) LoadMonths(string path, double now)
    {
        var all = new List<Quarter>();
        var stations = new List<StationSpan>();
        foreach (var (file, _, end) in MonthFiles(path))
        {
            if (end < now - MaxKeep) continue;
            if (Quarter.Unpack(File.ReadAllBytes(file)) is not { } a) continue;
            all.AddRange(a.Quarters);
            stations.AddRange(a.Stations);
        }
        all.Sort((x, y) => x.Start.CompareTo(y.Start));
        return (all, stations);
    }

    /// <summary>A minute: time, in, out, battery, and the grid voltage when there was one (older files have none).</summary>
    static void AppendLine(StringBuilder text, HistoryPoint p)
    {
        text.Append(CultureInfo.InvariantCulture, $"{p.T:0},{p.Input:0.#},{p.Output:0.#},{p.Soc:0.#}");
        if (double.IsFinite(p.Volts)) text.Append(CultureInfo.InvariantCulture, $",{p.Volts:0.#}");
        text.Append('\n');
    }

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
            if (lines[i].StartsWith(StationLine, StringComparison.Ordinal))
            {
                var f = lines[i].TrimEnd('\r')[StationLine.Length..].Split(',', 2);
                if (f.Length == 2 && double.TryParse(f[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var from) && f[1].Length > 0)
                    h._stations.Add(new StationSpan(from, f[1]));
                else sound = false;
                continue;
            }
            if (ParseLine(lines[i]) is { } p) h._minutes.Add(p);
            else sound = false;
        }
        h._minutes.Sort((a, b) => a.T.CompareTo(b.T));
        h.AddSpans([]);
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
        if (f.Length is not (4 or 5)) return null;
        var v = new double[f.Length];
        for (var i = 0; i < f.Length; i++)
            if (!double.TryParse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || !double.IsFinite(v[i])) return null;
        return new HistoryPoint(v[0], v[1], v[2], v[3], f.Length == 5 ? v[4] : double.NaN);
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
            if (File.Exists(path) && FromCsv(File.ReadAllText(path), t, keep) is { } h)
            {
                var (saved, stations) = LoadMonths(path, t);
                h.AddSpans(stations);
                var firstMinute = h._minutes.Count > 0 ? h._minutes[0].T - 30 : double.PositiveInfinity;
                // Buckets made while loading come first; the file's go before them.
                var before = h._quarters.Count > 0 ? h._quarters[0].Start : firstMinute;
                var kept = saved.Where(q => q.Start + Quarter.Seconds <= before && q.Start + Quarter.Seconds >= t - MaxKeep).ToList();
                h._quarters.InsertRange(0, kept);
                return h;
            }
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

/// <summary>
/// 15 minutes of history older than two weeks, compacted: average power in and out, the highest
/// minute out (so a kettle isn't averaged away), how many minutes had power coming in (the grid,
/// or anything else charging), the battery at the start and the end, the planned state, and the
/// average grid voltage (not a number when the station sent none).
/// </summary>
public readonly record struct Quarter(double Start, float Input, float Output, float Peak, byte InMinutes, byte SocStart, byte SocEnd, byte Plan,
    float Volts = float.NaN)
{
    public const double Seconds = 15 * 60;
    /// <summary>The battery wasn't known.</summary>
    public const byte NoSoc = 255;

    /// <summary>For the chart and the averages: a point in the middle of the 15 minutes.</summary>
    public HistoryPoint Point => new(Start + Seconds / 2, Input, Output, SocEnd == NoSoc ? double.NaN : SocEnd, Volts);

    public static Quarter From(double start, IReadOnlyList<HistoryPoint> minutes, byte plan)
    {
        static byte Soc(double s) => double.IsFinite(s) && s is >= 0 and <= 100 ? (byte)Math.Round(s) : NoSoc;
        var volts = minutes.Where(p => double.IsFinite(p.Volts)).Select(p => p.Volts).ToList();
        return new Quarter(start, (float)minutes.Average(p => p.Input), (float)minutes.Average(p => p.Output), (float)minutes.Max(p => p.Output),
            (byte)Math.Min(15, minutes.Count(p => p.Input > PowerAverage.IdleWatts)), Soc(minutes[0].Soc), Soc(minutes[^1].Soc), plan,
            volts.Count > 0 ? (float)volts.Average() : float.NaN);
    }

    const uint Magic = 0x41484d50; // "PMHA"
    /// <summary>2 added the grid voltage; earlier builds skip it and still read the rest.</summary>
    const int Version = 2;
    /// <summary>Bytes in each field of a row, by name: new fields go at the end, with a new version.</summary>
    static readonly (string Name, byte Size)[] Fields =
        [("minute", 4), ("input", 4), ("output", 4), ("peak", 4), ("inMinutes", 1), ("socStart", 1), ("socEnd", 1), ("plan", 1), ("volts", 4)];
    /// <summary>A byte field that a file doesn't have.</summary>
    public const byte Unknown = 255;

    /// <summary>
    /// A month file: a gzip of a header (magic, format version, the station connected when it was
    /// written, the stations the rows came from and when each began, the fields with their sizes,
    /// the size of a row, how many rows) and then the rows, 20 bytes each in version 1 and 24 in version 2.
    /// </summary>
    public static byte[] Pack(string device, IReadOnlyList<Quarter> quarters, IReadOnlyList<StationSpan>? stations = null)
    {
        using var output = new MemoryStream();
        using (var zip = new System.IO.Compression.GZipStream(output, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
        using (var w = new BinaryWriter(zip, Encoding.UTF8))
        {
            w.Write(Magic);
            w.Write(Version);
            w.Write(device);
            stations ??= [new StationSpan(0, device)];
            w.Write(stations.Count);
            foreach (var s in stations)
            {
                w.Write(s.From);
                w.Write(s.Id);
            }
            w.Write((byte)Fields.Length);
            foreach (var (name, size) in Fields)
            {
                w.Write(name);
                w.Write(size);
            }
            w.Write(Fields.Sum(f => f.Size));
            w.Write(quarters.Count);
            foreach (var q in quarters)
            {
                w.Write((int)(q.Start / 60)); // whole minutes since 1970 fit an int until 6053
                w.Write(q.Input);
                w.Write(q.Output);
                w.Write(q.Peak);
                w.Write(q.InMinutes);
                w.Write(q.SocStart);
                w.Write(q.SocEnd);
                w.Write(q.Plan);
                w.Write(q.Volts);
            }
        }
        return output.ToArray();
    }

    /// <summary>
    /// Reads <see cref="Pack"/>'s bytes, from this or any later version: fields it doesn't know are
    /// skipped, and fields a file doesn't have read as empty (not a number, or <see cref="Unknown"/>).
    /// Null if they aren't a month file.
    /// </summary>
    public static (string Device, List<Quarter> Quarters, List<StationSpan> Stations)? Unpack(byte[] bytes)
    {
        try
        {
            using var zip = new System.IO.Compression.GZipStream(new MemoryStream(bytes), System.IO.Compression.CompressionMode.Decompress);
            using var r = new BinaryReader(zip, Encoding.UTF8);
            if (r.ReadUInt32() != Magic || r.ReadInt32() < 1) return null;
            var device = r.ReadString();
            var stationCount = r.ReadInt32();
            if (stationCount is < 0 or > 1000) return null;
            var stations = new List<StationSpan>(stationCount);
            for (var i = 0; i < stationCount; i++) stations.Add(new StationSpan(r.ReadDouble(), r.ReadString()));
            var fieldCount = r.ReadByte();
            var at = new Dictionary<string, int>();
            var offset = 0;
            for (var i = 0; i < fieldCount; i++)
            {
                var name = r.ReadString();
                var size = r.ReadByte();
                // A known name of another size is a field this build can't read.
                if (Array.Find(Fields, f => f.Name == name) is { Name: not null } known && known.Size == size) at.TryAdd(name, offset);
                offset += size;
            }
            var rowSize = r.ReadInt32();
            var count = r.ReadInt32();
            if (rowSize < offset || rowSize > 4096 || count is < 0 or > 200_000 || !at.TryGetValue("minute", out var minuteAt)) return null;
            var row = new byte[rowSize];
            float Float(string name) => at.TryGetValue(name, out var o) ? BitConverter.ToSingle(row, o) : float.NaN;
            byte Byte(string name) => at.TryGetValue(name, out var o) ? row[o] : Unknown;
            var list = new List<Quarter>(count);
            for (var i = 0; i < count; i++)
            {
                r.BaseStream.ReadExactly(row);
                var start = BitConverter.ToInt32(row, minuteAt) * 60.0;
                list.Add(new Quarter(start, Float("input"), Float("output"), Float("peak"),
                    Byte("inMinutes"), Byte("socStart"), Byte("socEnd"), at.ContainsKey("plan") ? row[at["plan"]] : (byte)0, Float("volts")));
            }
            list.Sort((a, b) => a.Start.CompareTo(b.Start));
            return (device, list, stations);
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException or IOException)
        {
            return null;
        }
    }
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
            var volts = chunk.Where(p => double.IsFinite(p.Volts)).ToList();
            output.Add(new HistoryPoint(chunk.Average(p => p.T), chunk.Average(p => p.Input),
                chunk.Average(p => p.Output), chunk[^1].Soc, volts.Count > 0 ? volts.Average(p => p.Volts) : double.NaN));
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
        try { MoveHistory(folder, Path.Combine(folder, HistoryFolderName)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return folder;
    });

    public static string Folder => _folder.Value;

    /// <summary>The history files have a folder of their own (1.2 on), so the data folder stays tidy.</summary>
    public const string HistoryFolderName = "History";
    public static string HistoryFolder => Path.Combine(Folder, HistoryFolderName);
    /// <summary>History files that earlier builds kept in the data folder itself.</summary>
    public static readonly List<string> HistoryPatterns = ["history.csv", "history.json", "history-????-??.bin", "schedule-history-*.json"];

    /// <summary>Moves the history files of earlier builds into the history folder; one already there is left as it is. Returns the names moved.</summary>
    public static IReadOnlyList<string> MoveHistory(string folder, string historyFolder)
    {
        var moved = new List<string>();
        if (!Directory.Exists(folder)) return moved;
        foreach (var pattern in HistoryPatterns)
            foreach (var from in Directory.EnumerateFiles(folder, pattern).ToList())
            {
                var name = Path.GetFileName(from);
                var to = Path.Combine(historyFolder, name);
                if (File.Exists(to)) continue;
                Directory.CreateDirectory(historyFolder);
                File.Move(from, to);
                moved.Add(name);
            }
        return moved;
    }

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
    public static string HistoryPath => Path.Combine(HistoryFolder, "history.csv");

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

/// <summary>history.json of earlier builds, read once to carry it over (a point without a grid voltage holds NaN).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals)]
[JsonSerializable(typeof(History.FileData))]
internal sealed partial class HistoryJson : JsonSerializerContext;
