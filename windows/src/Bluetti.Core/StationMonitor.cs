// SPDX-License-Identifier: GPL-2.0-or-later
// Polls a power station at a fixed period through a data source (Bluetooth or
// Wi-Fi), and switches its outputs. Translated from the Bluetti path of
// Sources/BluettiMonitor/StationMonitor.swift, keeping its rules (see
// docs/DEVELOPMENT.md section 5): one request at a time, a fixed period measured
// from the start of each poll, backoff after failures, a monitor stopped while
// connecting drops the link it opened, and no writes outside SetOutputAsync.

namespace Bluetti.Core;

/// <summary>The station a source is talking to, learned while connecting.</summary>
public sealed record StationInfo(string Model, string? Serial, string? Name = null);

/// <summary>
/// One way of reading a station: Bluetooth LE or Wi-Fi (Modbus TCP). Both produce
/// the same <see cref="Reading"/>; values a source lacks stay null. Not thread safe:
/// the monitor makes one call at a time.
/// </summary>
public interface IStationSource : IAsyncDisposable
{
    /// <summary>"Bluetooth" or "Wi-Fi 192.168.1.20", for messages.</summary>
    string Description { get; }

    /// <summary>The shortest period this source can be polled at.</summary>
    TimeSpan MinInterval { get; }

    /// <summary>True while the link is open and usable; false sends the monitor through <see cref="ConnectAsync"/>.</summary>
    bool IsConnected { get; }

    /// <summary>Set by <see cref="ConnectAsync"/>.</summary>
    StationInfo? Station { get; }

    /// <summary>Opens the link and learns the station's model.</summary>
    Task ConnectAsync(CancellationToken ct);

    Task<Reading> ReadAsync(CancellationToken ct);

    /// <summary>Null if <paramref name="output"/> can be switched now, else the reason it cannot.</summary>
    string? CannotSwitch(Output output);

    /// <summary>Writes the output switch. The caller reads back to confirm.</summary>
    Task SetOutputAsync(Output output, bool on, CancellationToken ct);

    /// <summary>
    /// Stays connected between readings whatever the settings say: other brands' handshakes
    /// are long and most of them send values unasked.
    /// </summary>
    bool StaysConnected => false;

    /// <summary>Closes the link (a no-op when closed). The station takes one connection, so close promptly.</summary>
    Task CloseAsync();
}

public sealed record MonitorOptions
{
    /// <summary>Seconds between the starts of two polls; never below the source's <see cref="IStationSource.MinInterval"/>.</summary>
    public double Interval { get; init; } = 3;

    /// <summary>Keep the link open between readings (false: connect for each reading, as the Mac app's option).</summary>
    public bool KeepConnected { get; init; } = true;

    /// <summary>The saved battery pack count for a serial number (AC300/AC500), or null for one pack.</summary>
    public Func<string?, int?> PacksFor { get; init; } = _ => null;

    /// <summary>The inverter's efficiency, 0 to 1, for the time until empty (<see cref="Reading.Efficiency"/>).</summary>
    public double InverterEfficiency { get; init; } = 1;

    /// <summary>The model picked in Settings for a serial number (or Custom); null: as detected.</summary>
    public Func<string?, string?> ModelFor { get; init; } = _ => null;

    /// <summary>The battery size typed in Settings for a serial number whose model is Custom, in Wh.</summary>
    public Func<string?, double?> CapacityFor { get; init; } = _ => null;

    /// <summary>How far back the time until empty averages the power.</summary>
    public TimeSpan AverageWindow { get; init; } = PowerAverage.DefaultWindow;
}

public sealed class StationMonitor : IAsyncDisposable
{
    readonly IStationSource _source;
    readonly TimeProvider _time;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly CancellationTokenSource _stop = new();
    CancellationTokenSource? _sleep;
    Task? _loop;
    volatile bool _wake;
    volatile bool _dropLink;
    string? _stationKey;

    public StationMonitor(IStationSource source, MonitorOptions options, TimeProvider? time = null)
    {
        _source = source;
        Options = options;
        _time = time ?? TimeProvider.System;
        Average = new PowerAverage(options.AverageWindow);
        InverterEfficiency = options.InverterEfficiency;
    }

    public MonitorOptions Options { get; }

    /// <summary>The efficiency put on each reading; starts as the options', and can change while running (a learned one).</summary>
    public double InverterEfficiency { get; set; }

    /// <summary>A new reading. Called on a background thread.</summary>
    public event Action<Reading>? ReadingReceived;

    /// <summary>A poll failed; the text is short enough for a tooltip. Called on a background thread.</summary>
    public event Action<string>? Failed;

    /// <summary>The source connected to a station (first time, or another one).</summary>
    public event Action<StationInfo>? Connected;

    public Reading? Latest { get; private set; }

    /// <summary>Power averaged over the last minutes, for the time until empty or full.</summary>
    public PowerAverage Average { get; }

    /// <summary>The time until empty or full at the averaged power, for <see cref="Latest"/>.</summary>
    public Eta? Estimate => Latest is { } r ? Average.Estimate(r) : null;

    /// <summary>Polls that failed in a row; each one lengthens the wait, up to 6 periods.</summary>
    public int Failures { get; private set; }

    public bool IsRunning => _loop is { IsCompleted: false };

    /// <summary>Waiting for the next poll (its timer is set). For tests that drive a fake clock.</summary>
    internal bool IsSleeping { get => _sleeping; private set => _sleeping = value; }
    volatile bool _sleeping;

    /// <summary>The period between polls right now, backoff included.</summary>
    public TimeSpan CurrentInterval =>
        TimeSpan.FromSeconds(Math.Max(Math.Max(2, Options.Interval), _source.MinInterval.TotalSeconds) * Math.Min(1 + Failures, 6));

    public void Start() => _loop ??= Task.Run(LoopAsync);

    /// <summary>Stops polling, waits for a poll in progress, and closes the link.</summary>
    public async Task StopAsync()
    {
        if (!_stop.IsCancellationRequested) _stop.Cancel();
        _sleep?.Cancel();
        if (_loop is not null)
        {
            try { await _loop; } catch (OperationCanceledException) { }
        }
        await _gate.WaitAsync();
        try { await _source.CloseAsync(); }
        finally { _gate.Release(); }
    }

    /// <summary>Polls now instead of at the next period.</summary>
    public void Refresh()
    {
        _wake = true;
        _sleep?.Cancel();
    }

    /// <summary>Drops the link and polls now: after the PC wakes from sleep, or the user picked another station.</summary>
    public void Reconnect()
    {
        _dropLink = true;
        Refresh();
    }

    async Task LoopAsync()
    {
        var ct = _stop.Token;
        while (!ct.IsCancellationRequested)
        {
            var started = _time.GetUtcNow();
            await _gate.WaitAsync(ct);
            try
            {
                await PollAsync(ct);
            }
            finally
            {
                _gate.Release();
            }
            var deadline = Max(started + CurrentInterval, _time.GetUtcNow() + TimeSpan.FromMilliseconds(500));
            var delay = deadline - _time.GetUtcNow();
            if (!_wake && delay > TimeSpan.Zero && !ct.IsCancellationRequested)
            {
                using var sleep = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _sleep = sleep;
                if (_wake) sleep.Cancel(); // Refresh() came in between
                var wait = Task.Delay(delay, _time, sleep.Token);
                IsSleeping = true;
                try { await wait; }
                catch (OperationCanceledException) { }
                IsSleeping = false;
                _sleep = null;
            }
            _wake = false;
        }
    }

    static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    async Task EnsureConnectedAsync(CancellationToken ct)
    {
        if (_dropLink)
        {
            _dropLink = false;
            await _source.CloseAsync();
        }
        if (_source.IsConnected) return;
        await _source.CloseAsync();
        await _source.ConnectAsync(ct);
        if (_source.Station is { } station)
        {
            var key = $"{station.Model}/{station.Serial}";
            if (_stationKey is not null && key != _stationKey) Average.Clear(); // another station
            _stationKey = key;
            Connected?.Invoke(station);
        }
    }

    async Task<Reading> ReadAsync(CancellationToken ct)
    {
        var reading = await _source.ReadAsync(ct);
        var serial = _source.Station?.Serial;
        var chosen = Options.ModelFor(serial);
        reading = reading with
        {
            Packs = Options.PacksFor(serial) ?? reading.Packs, Efficiency = InverterEfficiency,
            ChosenModel = chosen is null or AppSettings.CustomModel ? null : chosen,
            CustomCapacityWh = chosen == AppSettings.CustomModel ? Options.CapacityFor(serial) : null,
        };
        Failures = 0;
        Latest = reading;
        Average.Add(reading);
        ReadingReceived?.Invoke(reading);
        return reading;
    }

    async Task PollAsync(CancellationToken ct)
    {
        try
        {
            await EnsureConnectedAsync(ct);
            if (ct.IsCancellationRequested) return; // stopped while connecting
            await ReadAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception e)
        {
            await _source.CloseAsync();
            Failures++;
            if (!ct.IsCancellationRequested) Failed?.Invoke(ShortMessage(e));
            return;
        }
        if (ct.IsCancellationRequested || !Options.KeepConnected && !_source.StaysConnected) await _source.CloseAsync();
    }

    /// <summary>
    /// Switches an output and reads it back a second later. True once the station
    /// reports the new state. Ask the user before turning an output off.
    /// </summary>
    public async Task<bool> SetOutputAsync(Output output, bool on, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var fresh = !_source.IsConnected;
            await EnsureConnectedAsync(ct);
            // A link opened by saved address learns that the station encrypts only
            // from its challenge: read first, so no plain write reaches an encrypted station.
            if (fresh) await ReadAsync(ct);
            if (_source.CannotSwitch(output) is { } reason) throw new InvalidOperationException(reason);
            await _source.SetOutputAsync(output, on, ct);
            await Task.Delay(TimeSpan.FromSeconds(1), _time, ct);
            var reading = await ReadAsync(ct);
            if (!Options.KeepConnected && !_source.StaysConnected) await _source.CloseAsync();
            return reading.IsOn(output) == on;
        }
        catch
        {
            await _source.CloseAsync();
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>One line, no stack trace or error codes, as the Mac app shows errors.</summary>
    public static string ShortMessage(Exception e)
    {
        var text = e.Message.Trim();
        var cut = text.IndexOfAny(['\r', '\n']);
        if (cut > 0) text = text[..cut];
        return text.Length > 300 ? text[..297] + "..." : text;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _stop.Dispose();
    }
}

/// <summary>Reads a profile's fields through any request function; shared by the sources.</summary>
public sealed class ProfileReader(DeviceProfile profile, Action<string>? log = null)
{
    readonly HashSet<int> _skipped = [];

    public DeviceProfile Profile { get; } = profile;

    /// <summary>
    /// An optional read failed during the last <see cref="ReadAsync"/>. Its answer may still
    /// arrive late and be taken for the next one, so the link should be reopened.
    /// </summary>
    public bool NeedsReopen { get; private set; }

    /// <summary>Reads every group; an optional group that fails is skipped from then on.</summary>
    public async Task<Dictionary<string, FieldValue?>> ReadAsync(Func<int, int, CancellationToken, Task<byte[]>> read, CancellationToken ct)
    {
        NeedsReopen = false;
        var values = new Dictionary<string, FieldValue?>();
        foreach (var group in Profile.Reads)
        {
            if (_skipped.Contains(group.Addr)) continue;
            byte[] payload;
            try
            {
                payload = await read(group.Addr, group.Count, ct);
            }
            catch (Exception e) when (group.IsOptional && e is not OperationCanceledException)
            {
                log?.Invoke($"skipping registers {group.Addr}+ from now on: {e.Message}");
                _skipped.Add(group.Addr);
                NeedsReopen = true;
                continue;
            }
            foreach (var f in group.Fields)
                values[f.Name] = FieldDecoder.Parse(f, payload, group.Addr, Profile.Transport, Profile.ProtocolVersion);
        }
        return values;
    }
}
