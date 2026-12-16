// SPDX-License-Identifier: GPL-2.0-or-later
// The Bluetooth data source for StationMonitor. The Windows counterpart of the
// Bluetti path in Sources/BluettiMonitor/StationMonitor.swift (connect, readNow,
// setOutput): open by saved address, or scan and take the first Bluetti
// station, learn the model from the name or the device type register, read the
// profile's fields, and write an output switch only on unencrypted stations.

using Bluetti.Core;

namespace Bluetti.Ble;

public sealed class BleSource(ulong? address, string? name = null, string? model = null, Action<string>? log = null,
    Action<string>? trace = null) : IStationSource
{
    public static readonly TimeSpan ScanTime = TimeSpan.FromSeconds(12);

    BleLink? _link;
    ProfileReader? _reader;
    bool? _encrypted;
    // The last connection failed: the next one first waits for Windows to drop it.
    bool _failed;

    /// <summary>The station was picked by a scan; save it so the next start needs none.</summary>
    public event Action<Found>? StationFound;

    public ulong? Address { get; private set; } = address;
    public string? Name { get; private set; } = name;

    public string Description => "Bluetooth";
    public TimeSpan MinInterval => TimeSpan.FromSeconds(2);
    public bool IsConnected => _link is { IsLost: false } && _reader is { NeedsReopen: false };
    public StationInfo? Station { get; private set; }
    public bool IsEncrypted => _link?.IsEncrypted ?? _encrypted == true;

    void Log(string s) => log?.Invoke(s);

    public async Task ConnectAsync(CancellationToken ct)
    {
        if (await Ble.CheckAdapterAsync(_ => { }) is { } problem) throw new InvalidOperationException(problem);

        if (Address is null)
        {
            // Picked automatically: the first station whose name starts with the saved
            // name (if any) or any Bluetti station, as the Mac app does.
            bool Fits(Found f) => Name is null
                ? f.Model is not null
                : f.Name?.StartsWith(Name, StringComparison.OrdinalIgnoreCase) == true;
            Log($"Looking for {(Name is null ? "a Bluetti station" : Name)}...");
            var found = await Ble.ScanAsync(ScanTime, _ => { }, ct, Fits);
            var pick = found.FirstOrDefault(Fits) ?? throw new InvalidOperationException(Name is null
                ? "No Bluetti station found nearby"
                : "Power station not found nearby");
            Address = pick.Address;
            Name = pick.Name;
            _encrypted = pick.Encrypted;
            model ??= pick.Model;
            StationFound?.Invoke(pick);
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
        return _reader?.Profile.Switches.ContainsKey(output) == true ? null
            : $"{output.ToString().ToUpperInvariant()} output cannot be switched on this model";
    }

    public async Task SetOutputAsync(Output output, bool on, CancellationToken ct)
    {
        if (CannotSwitch(output) is { } reason) throw new InvalidOperationException(reason);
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
        if (_link is { } link)
        {
            _link = null;
            await link.DisposeAsync();
        }
    }

    public ValueTask DisposeAsync() => new(CloseAsync());
}
