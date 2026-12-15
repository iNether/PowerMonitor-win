// SPDX-License-Identifier: GPL-2.0-or-later
// Bluetooth LE access through the Windows Runtime API (Windows.Devices.Bluetooth).
// The Windows counterpart of BLELink in Sources/BluettiMonitor/Bluetooth.swift,
// reduced to what the probe needs: scan, open, one request at a time, close.

using Bluetti.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Radios;
using Windows.Storage.Streams;

namespace Bluetti.Probe;

/// <summary>A station seen while scanning.</summary>
sealed record Found(ulong Address, string? Name, short Rssi, string? Model, bool? Encrypted, bool HasService)
{
    public string AddressText => FormatAddress(Address);

    public static string FormatAddress(ulong a) =>
        string.Join(":", Enumerable.Range(0, 6).Select(i => ((a >> (8 * (5 - i))) & 0xff).ToString("X2")));

    public static ulong? ParseAddress(string text)
    {
        var hex = text.Replace(":", "").Replace("-", "");
        return hex.Length == 12 && ulong.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : null;
    }
}

static class Ble
{
    /// <summary>Null when Bluetooth LE is usable, else a short reason for the user.</summary>
    public static async Task<string?> CheckAdapterAsync(Action<string> log)
    {
        var adapter = await BluetoothAdapter.GetDefaultAsync();
        if (adapter is null) return "No Bluetooth adapter found. A USB Bluetooth 5 adapter works if the PC has none.";
        log($"Adapter: {Found.FormatAddress(adapter.BluetoothAddress)}, LE {(adapter.IsLowEnergySupported ? "yes" : "no")}, " +
            $"central {(adapter.IsCentralRoleSupported ? "yes" : "no")}");
        if (!adapter.IsLowEnergySupported) return "This Bluetooth adapter does not support Bluetooth LE.";
        var radio = await adapter.GetRadioAsync();
        if (radio is not null && radio.State != RadioState.On) return $"Bluetooth is turned off (radio state: {radio.State}).";
        return null;
    }

    /// <summary>Scans for Bluetti stations for <paramref name="duration"/>, reporting each one when first seen and again when its name arrives.</summary>
    public static async Task<List<Found>> ScanAsync(TimeSpan duration, Action<Found> onFound, CancellationToken ct = default)
    {
        var seen = new Dictionary<ulong, Found>();
        var reported = new HashSet<ulong>();
        var gate = new object();
        BluetoothLEAdvertisementWatcherStoppedEventArgs? stopped = null;

        // Active scanning, so names that only come in scan responses arrive too.
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        watcher.Received += (_, a) =>
        {
            var adv = a.Advertisement;
            bool? encrypted = null;
            foreach (var m in adv.ManufacturerData)
            {
                var data = Read(m.Data);
                encrypted ??= Names.IsEncrypted(Names.WithCompanyId(m.CompanyId, data));
            }
            var hasService = adv.ServiceUuids.Contains(BluettiUuid.Service);
            var name = string.IsNullOrEmpty(adv.LocalName) ? null : adv.LocalName;
            lock (gate)
            {
                var old = seen.GetValueOrDefault(a.BluetoothAddress);
                name ??= old?.Name;
                var found = new Found(a.BluetoothAddress, name, a.RawSignalStrengthInDBm, Names.ModelFromName(name),
                    encrypted ?? old?.Encrypted, hasService || old?.HasService == true);
                seen[a.BluetoothAddress] = found;
                // The name often comes in a later scan response, so report again once it does.
                if (IsBluetti(found) && (reported.Add(found.Address) || old?.Name is null && name is not null)) onFound(found);
            }
        };
        watcher.Stopped += (_, e) => stopped = e;
        watcher.Start();
        try
        {
            await Task.Delay(duration, ct);
        }
        finally
        {
            watcher.Stop();
        }
        if (stopped is { Error: not BluetoothError.Success } s)
            throw new InvalidOperationException($"Bluetooth scan stopped: {s.Error}");
        lock (gate) return seen.Values.Where(IsBluetti).OrderByDescending(f => f.Rssi).ToList();
    }

    static bool IsBluetti(Found f) => f.Model is not null || f.Encrypted is not null || f.HasService;

    public static byte[] Read(IBuffer buffer)
    {
        var bytes = new byte[buffer.Length];
        using var reader = DataReader.FromBuffer(buffer);
        reader.ReadBytes(bytes);
        return bytes;
    }
}

/// <summary>
/// An open GATT link to an unencrypted station: service FF00, requests written to
/// FF02, responses from FF01 notifications (a response may span several). One
/// request in flight at a time; dispose to release the station, which accepts
/// only one connection.
/// </summary>
sealed class BleLink : IAsyncDisposable
{
    readonly BluetoothLEDevice _device;
    readonly GattSession? _session;
    readonly GattDeviceService _service;
    readonly GattCharacteristic _notify;
    readonly GattCharacteristic _write;
    readonly Action<string> _trace;
    readonly object _gate = new();
    readonly List<byte> _buffer = [];
    Command? _command;
    TaskCompletionSource<byte[]>? _pending;

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);

    BleLink(BluetoothLEDevice device, GattSession? session, GattDeviceService service, GattCharacteristic notify,
        GattCharacteristic write, Action<string> trace)
    {
        (_device, _session, _service, _notify, _write, _trace) = (device, session, service, notify, write, trace);
        _notify.ValueChanged += OnValueChanged;
    }

    public static async Task<BleLink> OpenAsync(ulong address, Action<string> log, Action<string> trace)
    {
        var device = await BluetoothLEDevice.FromBluetoothAddressAsync(address)
            ?? throw new InvalidOperationException($"Station {Found.FormatAddress(address)} not found. Is it in range and switched on?");
        GattSession? session = null;
        GattDeviceService? service = null;
        try
        {
            log($"Device: {device.Name}, id {device.BluetoothDeviceId.Id}");
            // Keep the link up between requests; disposing the session releases it.
            session = await GattSession.FromDeviceIdAsync(device.BluetoothDeviceId);
            session.MaintainConnection = true;

            // Uncached on first connect, so stale handles from an older firmware are not used.
            var services = await device.GetGattServicesForUuidAsync(BluettiUuid.Service, BluetoothCacheMode.Uncached);
            if (services.Status != GattCommunicationStatus.Success || services.Services.Count == 0)
                throw new InvalidOperationException(
                    $"Service FF00 not found ({services.Status}). Another device (the BLUETTI app?) may be connected to the station.");
            service = services.Services[0];

            var notify = await Characteristic(service, BluettiUuid.Notify);
            var write = await Characteristic(service, BluettiUuid.Write);
            log($"FF01 properties: {notify.CharacteristicProperties}; FF02 properties: {write.CharacteristicProperties}");

            var link = new BleLink(device, session, service, notify, write, trace);
            var cccd = await notify.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify);
            if (cccd != GattCommunicationStatus.Success)
            {
                await link.DisposeAsync();
                throw new InvalidOperationException($"Could not turn on notifications ({cccd}).");
            }
            return link;
        }
        catch
        {
            service?.Dispose();
            session?.Dispose();
            device.Dispose();
            throw;
        }
    }

    static async Task<GattCharacteristic> Characteristic(GattDeviceService service, Guid uuid)
    {
        var r = await service.GetCharacteristicsForUuidAsync(uuid, BluetoothCacheMode.Uncached);
        if (r.Status != GattCommunicationStatus.Success || r.Characteristics.Count == 0)
            throw new InvalidOperationException($"Characteristic {uuid.ToString()[4..8].ToUpperInvariant()} not found ({r.Status}).");
        return r.Characteristics[0];
    }

    /// <summary>Sends <paramref name="command"/> and returns the validated payload of its response.</summary>
    public async Task<byte[]> RequestAsync(Command command)
    {
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_pending is not null) throw new InvalidOperationException("a request is already in flight");
            _buffer.Clear();
            _command = command;
            _pending = tcs;
        }
        try
        {
            _trace($"tx {Convert.ToHexString(command.Bytes)}");
            using var writer = new DataWriter();
            writer.WriteBytes(command.Bytes);
            var option = _write.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Write)
                ? GattWriteOption.WriteWithResponse
                : GattWriteOption.WriteWithoutResponse;
            var result = await _write.WriteValueWithResultAsync(writer.DetachBuffer(), option);
            if (result.Status != GattCommunicationStatus.Success)
                throw new ModbusException($"write failed ({result.Status}{(result.ProtocolError is { } e ? $", error {e}" : "")})");
            byte[] resp;
            try
            {
                resp = await tcs.Task.WaitAsync(Timeout);
            }
            catch (TimeoutException)
            {
                byte[] partial;
                lock (_gate) partial = [.. _buffer];
                throw new ModbusException($"timed out{(partial.Length > 0 ? $" after {partial.Length} bytes: {Convert.ToHexString(partial)}" : "")}");
            }
            return command.Payload(resp);
        }
        finally
        {
            lock (_gate)
            {
                _pending = null;
                _command = null;
            }
        }
    }

    void OnValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var bytes = Ble.Read(args.CharacteristicValue);
        _trace($"rx {Convert.ToHexString(bytes)}");
        lock (_gate)
        {
            if (_pending is null || _command is null) return; // late or unsolicited
            _buffer.AddRange(bytes);
            var size = _command.ExpectedSize(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_buffer));
            if (_buffer.Count >= size) _pending.TrySetResult(_buffer.GetRange(0, size).ToArray());
        }
    }

    public async ValueTask DisposeAsync()
    {
        _notify.ValueChanged -= OnValueChanged;
        try
        {
            await _notify.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.None);
        }
        catch
        {
            // The link may already be gone; releasing the handles below is what matters.
        }
        // Windows only drops the link once every handle is released, and the
        // station accepts one connection, so release them all.
        _service.Dispose();
        _session?.Dispose();
        _device.Dispose();
    }
}
