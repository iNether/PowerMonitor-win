// SPDX-License-Identifier: GPL-2.0-or-later
// The Bluetooth data source for StationMonitor. The Windows counterpart of the
// Bluetti path in Sources/BluettiMonitor/StationMonitor.swift (connect, readNow,
// setOutput): open by saved address, or scan and take the first Bluetti
// station, learn the model from the name or the device type register, read the
// profile's fields, and write an output switch only on unencrypted stations.
// Another brand's station goes through its driver and a DriverLink instead.

using Bluetti.Core;
using Bluetti.Core.Brands;

namespace Bluetti.Ble;

/// <param name="station">Another brand's station, as saved from a scan; null for Bluetti.</param>
/// <param name="secret">That station's secret (EcoFlow user ID...), looked up when needed.</param>
public sealed class BleSource(ulong? address, string? name = null, string? model = null, Action<string>? log = null,
    Action<string>? trace = null, DetectedStation? station = null, Func<SecretKind, string?>? secret = null) : IStationSource
{
    public static readonly TimeSpan ScanTime = TimeSpan.FromSeconds(12);

    BleLink? _link;
    ProfileReader? _reader;
    bool? _encrypted;
    // The last connection failed: the next one first waits for Windows to drop it.
    bool _failed;
    DetectedStation? _station = station;
    DriverLink? _driver;

    /// <summary>The station was picked by a scan; save it so the next start needs none.</summary>
    public event Action<Found>? StationFound;

    public ulong? Address { get; private set; } = address;
    public string? Name { get; private set; } = name;

    public string Description => "Bluetooth";
    public TimeSpan MinInterval => TimeSpan.FromSeconds(2);

    /// <summary>Seconds between reads, so another brand's quiet station isn't called silent too soon.</summary>
    public double PollSeconds { get; init; } = 3;
    public bool IsConnected => _station is null
        ? _link is { IsLost: false } && _reader is { NeedsReopen: false }
        : _driver is { IsConnected: true };
    public StationInfo? Station { get; private set; }
    public bool IsEncrypted => _link?.IsEncrypted ?? _encrypted == true;
    public bool StaysConnected => _station is not null;

    void Log(string s) => log?.Invoke(s);

    public async Task ConnectAsync(CancellationToken ct)
    {
        if (await Ble.CheckAdapterAsync(_ => { }) is { } problem) throw new InvalidOperationException(problem);

        if (Address is null)
        {
            // Picked automatically: the first station whose name starts with the saved name
            // (if any), or else any supported station of any brand, Bluetti first, then the
            // closest. One that needs a user ID or key is kept, and connecting asks for it.
            bool Fits(Found f) => Name is null
                ? f.Model is not null
                : f.Name?.StartsWith(Name, StringComparison.OrdinalIgnoreCase) == true;
            // Ready to connect: no secret needed, or one already in Settings.
            bool Ready(Found f) => f.Other?.Secret is not { } kind || !kind.IsRequired() || secret?.Invoke(kind) is not null;
            Log($"Looking for {(Name is null ? "a power station of any supported brand" : Name)}...");
            var found = await Ble.ScanAsync(ScanTime, _ => { }, ct, Fits,
                unrecognised: what => Log($"Scan: {what} isn't a supported model."), log: Log);
            // Found is closest first.
            var pick = found.FirstOrDefault(Fits)
                ?? (Name is null ? found.FirstOrDefault(f => f.Other is not null && Ready(f)) ?? found.FirstOrDefault(f => f.Other is not null) : null)
                ?? throw new InvalidOperationException(Name is null
                    ? "No supported power station found nearby"
                    : "Power station not found nearby");
            Address = pick.Address;
            Name = pick.Name;
            _encrypted = pick.Encrypted;
            _station = pick.Other;
            model ??= pick.Model;
            StationFound?.Invoke(pick);
        }
        if (_station is { } other)
        {
            await ConnectDriverAsync(other, ct);
            return;
        }
        model ??= Names.ModelFromName(Name);

        BleLink link;
        try
        {
            link = await BleLink.OpenAsync(Address.Value, _encrypted, Log, trace ?? (_ => { }), waitForDrop: _failed);
        }
        catch
        {
            _failed = true;
            throw;
        }
        try
        {
            ct.ThrowIfCancellationRequested();
            var any = DeviceProfile.For(model ?? "AC300")!;
            if (model is null && any.DeviceType is { } typeField)
            {
                var type = (await ReadText(link, typeField, any.ProtocolVersion))?.Trim();
                if (type is not null && RegisterMaps.Bluetooth.ContainsKey(type)) model = type;
            }
            var profile = DeviceProfile.For(model ?? "")
                ?? throw new InvalidOperationException($"Unsupported model: {model ?? "unknown"}");
            var serial = RegisterMaps.Bluetooth[profile.Model].Field(AppFields.Serial) is { } serialField
                ? (await ReadText(link, serialField, profile.ProtocolVersion))?.Trim()
                : null;
            // The name is the model followed by the serial number.
            if (string.IsNullOrEmpty(serial) && Name is not null && Name.StartsWith(profile.Model, StringComparison.Ordinal))
                serial = Name[profile.Model.Length..].Trim();
            if (_reader?.Profile.Model != profile.Model) _reader = new ProfileReader(profile, Log);
            Station = new StationInfo(profile.Model, string.IsNullOrEmpty(serial) ? null : serial, Name);
            _link = link;
        }
        catch
        {
            _failed = true;
            await link.DisposeAsync();
            throw;
        }
    }

    async Task ConnectDriverAsync(DetectedStation station, CancellationToken ct)
    {
        var info = Drivers.For(station.Brand) ?? throw new InvalidOperationException("Unsupported brand");
        var key = station.Secret is { } kind ? secret?.Invoke(kind) : null;
        if (station.Secret is { } needed && needed.IsRequired() && string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException(Loc.F("Enter the {0} in Settings", needed.Label()));
        IStationDriver driver;
        try
        {
            driver = info.Create(station, string.IsNullOrWhiteSpace(key) ? null : key.Trim());
        }
        catch (DriverException e)
        {
            throw new InvalidOperationException(e.Message);
        }
        try
        {
            _driver = await DriverLink.OpenAsync(Address!.Value, info, driver, Log, ct);
            _failed = false;
        }
        catch
        {
            _failed = true;
            throw;
        }
        Station = new StationInfo(station.Model, station.Serial, Name ?? $"{station.Brand.DisplayName()} {station.Model}");
    }

    /// <summary>
    /// The driver's newest state. Stations that send only on change are current as long as
    /// they are still talking.
    /// </summary>
    async Task<Reading> DriverReadingAsync(CancellationToken ct)
    {
        var link = _driver ?? throw new InvalidOperationException("Not connected");
        link.Poll();
        await link.WaitForReadingAsync(TimeSpan.FromSeconds(10), ct);
        // As on the Mac: quiet for longer than a minute, or five reads at a long interval.
        var quiet = TimeSpan.FromSeconds(Math.Max(60, 5 * PollSeconds));
        if (link.Latest is not { } reading || link.LastHeard is not { } heard || DateTimeOffset.Now - heard > quiet)
            throw new InvalidOperationException(link.Failure ?? "No data from the power station");
        return reading with { Updated = DateTimeOffset.Now };
    }

    static async Task<string?> ReadText(BleLink link, FieldSpec f, int protocolVersion)
    {
        try
        {
            var payload = await link.RequestAsync(Command.Read(f.Address, f.Size));
            return FieldDecoder.Parse(f, payload, f.Address, Transport.Bluetooth, protocolVersion)?.ToString();
        }
        catch (ModbusException)
        {
            return null;
        }
    }

    public async Task<Reading> ReadAsync(CancellationToken ct)
    {
        if (_station is not null) return await DriverReadingAsync(ct);
        var link = _link ?? throw new ModbusException("not connected");
        var reader = _reader!;
        Dictionary<string, FieldValue?> values;
        try
        {
            values = await reader.ReadAsync((addr, count, _) => link.RequestAsync(Command.Read(addr, count)), ct);
        }
        catch
        {
            _failed = true;
            throw;
        }
        _failed = false;
        var reading = Reading.From(reader.Profile, values);
        if (link.IsEncrypted) _encrypted = true; // the next connect expects the key exchange
        // Unlike the Mac app, outputs switch on encrypted stations too: the write goes
        // through the same encrypted link that the pack selection uses on the AC500.
        return reading;
    }

    public string? CannotSwitch(Output output)
    {
        if (_station is not null)
            return _driver?.Latest?.CanSwitch.Contains(output) == true ? null
                : $"{output.ToString().ToUpperInvariant()} output cannot be switched on this model";
        return _reader?.Profile.Switches.ContainsKey(output) == true ? null
            : $"{output.ToString().ToUpperInvariant()} output cannot be switched on this model";
    }

    public async Task SetOutputAsync(Output output, bool on, CancellationToken ct)
    {
        if (CannotSwitch(output) is { } reason) throw new InvalidOperationException(reason);
        if (_driver is { } driver)
        {
            driver.SetOutput(output, on);
            // The new state arrives with the next update.
            for (var i = 0; i < 10 && driver.Latest?.IsOn(output) != on; i++)
            {
                await Task.Delay(500, ct);
                driver.Poll();
            }
            return;
        }
        var link = _link ?? throw new ModbusException("not connected");
        var field = _reader!.Profile.Switches[output];
        link.WritableRegisters = new HashSet<int> { field.Address };
        try
        {
            await link.RequestAsync(Command.Write(field.Address, on ? 1 : 0));
        }
        finally
        {
            link.WritableRegisters = new HashSet<int>();
        }
    }

    public async Task CloseAsync()
    {
        if (_driver is { } driver)
        {
            _driver = null;
            await driver.DisposeAsync();
        }
        if (_link is { } link)
        {
            _link = null;
            await link.DisposeAsync();
        }
    }

    public ValueTask DisposeAsync() => new(CloseAsync());
}
