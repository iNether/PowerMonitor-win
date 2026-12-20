// SPDX-License-Identifier: GPL-2.0-or-later
// Bluetooth LE access through the Windows Runtime API (Windows.Devices.Bluetooth).
// The Windows counterpart of BLELink in Sources/BluettiMonitor/Bluetooth.swift:
// scan, open, one request at a time, close. Used by bluetti-probe and BleSource.

using Bluetti.Core;
using Bluetti.Core.Brands;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Radios;
using Windows.Storage.Streams;

namespace Bluetti.Ble;

/// <summary>A station seen while scanning: a Bluetti one, or another brand's (<paramref name="Other"/>).</summary>
public sealed record Found(ulong Address, string? Name, short Rssi, string? Model, bool? Encrypted, bool HasService,
    DetectedStation? Other = null)
{
    public Brand Brand => Other?.Brand ?? Brand.Bluetti;

    /// <summary>The brand and model, e.g. "BLUETTI AC500" or "EcoFlow River 3".</summary>
    public string Title => Other is { } o ? $"{o.Brand.DisplayName()} {o.Model}" : $"BLUETTI {Model ?? Name ?? "station"}";

    public string AddressText => FormatAddress(Address);

    public static string FormatAddress(ulong a) =>
        string.Join(":", Enumerable.Range(0, 6).Select(i => ((a >> (8 * (5 - i))) & 0xff).ToString("X2")));

    public static ulong? ParseAddress(string text)
    {
        var hex = text.Replace(":", "").Replace("-", "");
        return hex.Length == 12 && ulong.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : null;
    }
}

public static class Ble
{
    /// <summary>Null when Bluetooth LE is usable, else a short reason for the user.</summary>
    public static async Task<string?> CheckAdapterAsync(Action<string> log)
    {
        var adapter = await BluetoothAdapter.GetDefaultAsync();
        if (adapter is null) return Loc.Key("No Bluetooth adapter found. A USB Bluetooth 5 adapter works if the PC has none.");
        log($"Adapter: {Found.FormatAddress(adapter.BluetoothAddress)}, LE {(adapter.IsLowEnergySupported ? "yes" : "no")}, " +
            $"central {(adapter.IsCentralRoleSupported ? "yes" : "no")}");
        if (!adapter.IsLowEnergySupported) return Loc.Key("This Bluetooth adapter does not support Bluetooth LE.");
        var radio = await adapter.GetRadioAsync();
        if (radio is not null && radio.State != RadioState.On)
        {
            log($"Radio state: {radio.State}");
            return Loc.Key("Bluetooth is turned off.");
        }
        return null;
    }

    /// <summary>Scans for Bluetti and other brands' stations for <paramref name="duration"/>, reporting each one when first seen and again when its name arrives.</summary>
    /// <param name="stopWhen">Ends the scan early once a station it accepts has been seen with its name.</param>
    /// <param name="unrecognised">
    /// Told once per device of a known brand whose model isn't supported ("EcoFlow R331"), so the
    /// scan can say what it saw instead of nothing.
    /// </param>
    /// <param name="log">
    /// Gets one line at the end: how many devices were heard and their manufacturer IDs, never
    /// their names or addresses, so a debug log shows whether the station was heard at all.
    /// </param>
    public static async Task<List<Found>> ScanAsync(TimeSpan duration, Action<Found> onFound, CancellationToken ct = default,
        Func<Found, bool>? stopWhen = null, Action<string>? unrecognised = null, Action<string>? log = null)
    {
        var told = new HashSet<ulong>();
        // Each device's manufacturer ID (null: it sent none), for the line in the log.
        var companies = new Dictionary<ulong, ushort?>();
        using var early = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var seen = new Dictionary<ulong, Found>();
        // Each device's packets so far, merged as CoreBluetooth merges them on the Mac.
        var heard = new Dictionary<ulong, Advertisement>();
        var reported = new HashSet<ulong>();
        var gate = new object();
        BluetoothLEAdvertisementWatcherStoppedEventArgs? stopped = null;

        // Active scanning, so names that only come in scan responses arrive too.
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        watcher.Received += (_, a) =>
        {
            AddressTypes[a.BluetoothAddress] = a.BluetoothAddressType;
            var adv = a.Advertisement;
            lock (gate)
                if (!companies.TryGetValue(a.BluetoothAddress, out var known) || known is null)
                    companies[a.BluetoothAddress] = adv.ManufacturerData.Count > 0 ? adv.ManufacturerData[0].CompanyId : null;
            bool? encrypted = null;
            byte[]? manufacturer = null;
            foreach (var m in adv.ManufacturerData)
            {
                var data = Names.WithCompanyId(m.CompanyId, Read(m.Data));
                manufacturer ??= data;
                encrypted ??= Names.IsEncrypted(data);
            }
            var hasService = adv.ServiceUuids.Contains(BluettiUuid.Service);
            var name = string.IsNullOrEmpty(adv.LocalName) ? null : adv.LocalName;
            var services = adv.ServiceUuids.Select(BleUuid.Text).ToList();
            var serviceData = ServiceData(adv);
            lock (gate)
            {
                var old = seen.GetValueOrDefault(a.BluetoothAddress);
                name ??= old?.Name;
                var model = Names.ModelFromName(name);
                var ad = new Advertisement(name, manufacturer, services, serviceData).Over(heard.GetValueOrDefault(a.BluetoothAddress));
                heard[a.BluetoothAddress] = ad;
                // Another brand: only when the name is not a Bluetti one, as on the Mac.
                var other = model is null ? Drivers.Detect(ad) ?? old?.Other : null;
                if (model is null && other is null && unrecognised is not null && Drivers.Unrecognised(ad) is { } what && told.Add(a.BluetoothAddress))
                    unrecognised(what);
                var found = new Found(a.BluetoothAddress, name, a.RawSignalStrengthInDBm, model,
                    other is null ? encrypted ?? old?.Encrypted : null, other is null && (hasService || old?.HasService == true), other);
                seen[a.BluetoothAddress] = found;
                // The name often comes in a later scan response, so report again once it does.
                if (IsStation(found) && (reported.Add(found.Address) || old?.Name is null && name is not null
                                         || old?.Other is null && other is not null))
                {
                    onFound(found);
                    if (stopWhen?.Invoke(found) == true) early.Cancel();
                }
            }
        };
        watcher.Stopped += (_, e) => stopped = e;
        watcher.Start();
        try
        {
            await Task.Delay(duration, early.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // stopWhen found the station
        }
        finally
        {
            watcher.Stop();
        }
        if (stopped is { Error: not BluetoothError.Success } s)
            throw new InvalidOperationException($"Bluetooth scan stopped: {s.Error}");
        lock (gate)
        {
            var stations = seen.Values.Where(IsStation).OrderByDescending(f => f.Rssi).ToList();
            log?.Invoke(ScanSummary(companies.Values, stations));
            return stations;
        }
    }

    /// <summary>
    /// Whether each address heard in a scan this session is public or random. Windows opens
    /// an address as public unless told, and a station with a random address then shows up
    /// as "Bluetooth" plus its address and can't be reached.
    /// </summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<ulong, BluetoothAddressType> AddressTypes = new();

    /// <summary>The address type a scan heard for this address, if any.</summary>
    public static BluetoothAddressType? AddressTypeOf(ulong address) =>
        AddressTypes.TryGetValue(address, out var t) ? t : null;

    /// <summary>
    /// "Heard 14 devices (manufacturer IDs: 0x004C x9, 0xB5B5 x1, none x4); stations: EcoFlow Delta 2."
    /// 0xB5B5 is EcoFlow's; Bluetti stations are found by name or service.
    /// </summary>
    public static string ScanSummary(IEnumerable<ushort?> companies, IReadOnlyList<Found> stations)
    {
        var all = companies.ToList();
        var ids = all.GroupBy(c => c).OrderByDescending(g => g.Count()).ThenBy(g => g.Key ?? ushort.MaxValue)
            .Select(g => $"{(g.Key is { } id ? $"0x{id:X4}" : "none")} x{g.Count()}");
        var found = stations.Count == 0 ? "none" : string.Join(", ", stations.Select(f => f.Title));
        return $"Heard {all.Count} devices (manufacturer IDs: {(all.Count == 0 ? "-" : string.Join(", ", ids))}); stations: {found}.";
    }

    static bool IsBluetti(Found f) => f.Other is null && (f.Model is not null || f.Encrypted is not null || f.HasService);

    static bool IsStation(Found f) => f.Other is not null || IsBluetti(f);

    /// <summary>Service data by UUID ("BDEE"), from the 16-, 32- and 128-bit service data sections.</summary>
    static Dictionary<string, byte[]> ServiceData(BluetoothLEAdvertisement adv)
    {
        var result = new Dictionary<string, byte[]>();
        foreach (var section in adv.DataSections)
        {
            var size = section.DataType switch { 0x16 => 2, 0x20 => 4, 0x21 => 16, _ => 0 };
            if (size == 0) continue;
            var bytes = Read(section.Data);
            if (bytes.Length < size) continue;
            var uuid = size switch
            {
                2 => BleUuid.Parse(((bytes[1] << 8) | bytes[0]).ToString("X4")),
                4 => BleUuid.Parse(BitConverter.ToUInt32(bytes, 0).ToString("X8")),
                _ => Reverse(bytes.AsSpan(0, 16)),
            };
            result[BleUuid.Text(uuid)] = bytes[size..];
        }
        return result;
    }

    /// <summary>A 128-bit UUID sent least significant byte first.</summary>
    static Guid Reverse(ReadOnlySpan<byte> littleEndian)
    {
        var big = littleEndian.ToArray();
        Array.Reverse(big);
        return new Guid(big, bigEndian: true);
    }

    public static byte[] Read(IBuffer buffer)
    {
        var bytes = new byte[buffer.Length];
        using var reader = DataReader.FromBuffer(buffer);
        reader.ReadBytes(bytes);
        return bytes;
    }
}

/// <summary>
/// An open GATT link to a station: service FF00, requests written to FF02,
/// responses from FF01 notifications (a response may span several). Stations that
/// encrypt their traffic start a key exchange once notifications are on; the link
/// answers it and then encrypts every request (see <see cref="EncryptedSession"/>).
/// One request in flight at a time; dispose to release the station, which accepts
/// only one connection.
/// </summary>
public sealed class BleLink : IAsyncDisposable
{
    /// <summary>The station started the key exchange while a plain request was in flight.</summary>
    sealed class KeyExchangeStarted() : Exception("the station started the key exchange");

    readonly BluetoothLEDevice _device;
    readonly GattSession? _session;
    readonly GattDeviceService _service;
    readonly GattCharacteristic _notify;
    readonly GattCharacteristic _write;
    readonly Action<string> _log;
    readonly Action<string> _trace;
    readonly bool? _encrypted;
    readonly object _gate = new();
    readonly SemaphoreSlim _writes = new(1, 1);
    readonly List<byte> _buffer = [];
    readonly TaskCompletionSource _handshake = new(TaskCreationOptions.RunContinuationsAsynchronously);
    EncryptedSession? _crypto;
    Command? _command;
    TaskCompletionSource<byte[]>? _pending;

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);
    /// <summary>Registers this link may write; empty, so read-only, unless the caller opts in.</summary>
    public IReadOnlySet<int> WritableRegisters { get; set; } = new HashSet<int>();
    public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(15);

    /// <summary>True once the station has started the key exchange (or its advertisement says it encrypts).</summary>
    public bool IsEncrypted { get { lock (_gate) return _crypto is not null; } }

    /// <summary>Windows reported the connection gone (the station went out of range or was switched off).</summary>
    public bool IsLost { get { lock (_gate) return _lost; } }
    bool _lost;

    BleLink(BluetoothLEDevice device, GattSession? session, GattDeviceService service, GattCharacteristic notify,
        GattCharacteristic write, bool? encrypted, Action<string> log, Action<string> trace)
    {
        (_device, _session, _service, _notify, _write, _encrypted, _log, _trace) =
            (device, session, service, notify, write, encrypted, log, trace);
        if (encrypted == true) _crypto = new EncryptedSession();
        _notify.ValueChanged += OnValueChanged;
        // With MaintainConnection on, a closed session means the link is gone for good;
        // without a session Windows reconnects on the next request by itself.
        if (_session is not null) _session.SessionStatusChanged += OnSessionStatusChanged;
    }

    void OnSessionStatusChanged(GattSession sender, GattSessionStatusChangedEventArgs args)
    {
        if (args.Status != GattSessionStatus.Closed) return;
        _log($"Connection lost ({args.Error}).");
        lock (_gate)
        {
            _lost = true;
            _pending?.TrySetException(new ModbusException("connection lost"));
        }
    }

    /// <param name="encrypted">The scan's encryption marker; null if unknown (then the station's challenge decides).</param>
    /// <param name="waitForDrop">The last connection failed or was closed just now: give Windows time to drop it first.</param>
    public static async Task<BleLink> OpenAsync(ulong address, bool? encrypted, Action<string> log, Action<string> trace,
        bool waitForDrop = false)
    {
        var device = await BluetoothLEDevice.FromBluetoothAddressAsync(address)
            ?? throw new InvalidOperationException($"Station {Found.FormatAddress(address)} not found. Is it in range and switched on?");
        // Windows drops a link a few seconds after its last handle goes. Reopened before
        // that, the station sees no new connection and may send no key-exchange challenge.
        if (waitForDrop && device.ConnectionStatus == BluetoothConnectionStatus.Connected)
        {
            log("Windows still holds the last connection; waiting up to 10 s for it to drop...");
            for (var i = 0; i < 20 && device.ConnectionStatus == BluetoothConnectionStatus.Connected; i++)
                await Task.Delay(500);
            log($"  now {device.ConnectionStatus}");
        }
        GattSession? session = null;
        GattDeviceService? service = null;
        try
        {
            log($"Device: {device.Name}, id {device.BluetoothDeviceId.Id}, {device.ConnectionStatus}");
            await Try(log, "access check", async () => log($"  access: {await device.RequestAccessAsync()}"));

            // Keep the link up between requests; disposing the session releases it. Some
            // adapters refuse this, and the link works without it, so it is optional.
            await Try(log, "GATT session", async () =>
            {
                session = await GattSession.FromDeviceIdAsync(device.BluetoothDeviceId);
                session.MaintainConnection = true;
                log($"  GATT session: keeping the connection, max PDU {session.MaxPduSize} bytes");
            });

            // The first GATT call makes Windows connect, which can take a few tries.
            for (var attempt = 1; service is null && attempt <= 3; attempt++)
            {
                if (attempt > 1)
                {
                    log($"  retrying in 2 s (attempt {attempt} of 3)...");
                    await Task.Delay(TimeSpan.FromSeconds(2));
                }
                service = await FindService(device, log);
            }
            if (service is null)
                throw new InvalidOperationException(
                    "Service FF00 not found. Another device (the station's phone app?) may be connected to the station, " +
                    "or this Bluetooth adapter cannot open the connection; see the steps above.");
            log($"Device now {device.ConnectionStatus}.");

            var notify = await Characteristic(service, BluettiUuid.Notify, log);
            var write = await Characteristic(service, BluettiUuid.Write, log);
            log($"FF01 properties: {notify.CharacteristicProperties}; FF02 properties: {write.CharacteristicProperties}");

            // The handler is attached before notifications go on, so the key-exchange challenge is not missed.
            var link = new BleLink(device, session, service, notify, write, encrypted, log, trace);
            GattCommunicationStatus cccd;
            try
            {
                cccd = await notify.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.Notify);
            }
            catch (Exception e)
            {
                await link.DisposeAsync();
                throw new InvalidOperationException($"Could not turn on notifications: {Describe(e)}");
            }
            if (cccd != GattCommunicationStatus.Success)
            {
                await link.DisposeAsync();
                throw new InvalidOperationException($"Could not turn on notifications ({cccd}).");
            }
            log("  notifications on");
            if (link.IsEncrypted)
            {
                try
                {
                    try
                    {
                        await link.WaitForHandshakeAsync();
                    }
                    catch (ModbusException) when (!link.HeardAnything)
                    {
                        // Not a byte from the station: it may not have noticed notifications
                        // going on, as when Windows kept the last connection. Ask once more.
                        log("  no challenge from the station; turning notifications off and on to ask again");
                        await link.RenotifyAsync();
                        await link.WaitForHandshakeAsync();
                    }
                }
                catch
                {
                    await link.DisposeAsync();
                    throw;
                }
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

    internal static string Describe(Exception e) => $"{e.Message.Trim()} ({e.GetType().Name}, 0x{e.HResult:X8})";

    /// <summary>Runs an optional step, logging instead of failing when Windows refuses it.</summary>
    internal static async Task<bool> Try(Action<string> log, string step, Func<Task> action)
    {
        try
        {
            await action();
            return true;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException
                                      or InvalidOperationException or ArgumentException)
        {
            log($"  {step}: {Describe(e)}");
            return false;
        }
    }

    /// <summary>Looks for service FF00 three ways, from the most to the least specific.</summary>
    static async Task<GattDeviceService?> FindService(BluetoothLEDevice device, Action<string> log)
    {
        foreach (var mode in new[] { BluetoothCacheMode.Uncached, BluetoothCacheMode.Cached })
        {
            GattDeviceService? found = null;
            await Try(log, $"service FF00 ({mode})", async () =>
            {
                var r = await device.GetGattServicesForUuidAsync(BluettiUuid.Service, mode);
                log($"  service FF00 ({mode}): {r.Status}, {r.Services.Count} found{Protocol(r.ProtocolError)}");
                if (r.Status == GattCommunicationStatus.Success && r.Services.Count > 0) found = r.Services[0];
                // Every service handle left open keeps the station connected.
                foreach (var other in r.Services.Skip(1)) other.Dispose();
            });
            if (found is not null) return found;
        }
        GattDeviceService? any = null;
        await Try(log, "all services", async () =>
        {
            var r = await device.GetGattServicesAsync(BluetoothCacheMode.Uncached);
            log($"  all services: {r.Status}, {string.Join(" ", r.Services.Select(x => x.Uuid.ToString()[4..8].ToUpperInvariant()))}{Protocol(r.ProtocolError)}");
            any = r.Services.FirstOrDefault(x => x.Uuid == BluettiUuid.Service);
            foreach (var other in r.Services.Where(x => !ReferenceEquals(x, any))) other.Dispose();
        });
        return any;
    }

    static string Protocol(byte? error) => error is { } e ? $", protocol error {e}" : "";

    static async Task<GattCharacteristic> Characteristic(GattDeviceService service, Guid uuid, Action<string> log)
    {
        var name = uuid.ToString()[4..8].ToUpperInvariant();
        foreach (var mode in new[] { BluetoothCacheMode.Uncached, BluetoothCacheMode.Cached })
        {
            GattCharacteristic? found = null;
            await Try(log, $"characteristic {name} ({mode})", async () =>
            {
                var r = await service.GetCharacteristicsForUuidAsync(uuid, mode);
                if (r.Status == GattCommunicationStatus.Success && r.Characteristics.Count > 0) found = r.Characteristics[0];
                else log($"  characteristic {name} ({mode}): {r.Status}, {r.Characteristics.Count} found{Protocol(r.ProtocolError)}");
            });
            if (found is not null) return found;
        }
        throw new InvalidOperationException($"Characteristic {name} not found.");
    }

    /// <summary>The station has sent at least one notification since the link opened.</summary>
    public bool HeardAnything { get { lock (_gate) return _heard; } }
    bool _heard;

    /// <summary>Turns notifications off and on again, which makes the station start the key exchange anew.</summary>
    public async Task RenotifyAsync()
    {
        try
        {
            await _notify.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.None);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidOperationException)
        {
            _log($"  notifications off: {Describe(e)}");
        }
        await Task.Delay(TimeSpan.FromSeconds(1));
        var status = await _notify.WriteClientCharacteristicConfigurationDescriptorAsync(
            GattClientCharacteristicConfigurationDescriptorValue.Notify);
        _log($"  notifications on again: {status}");
    }

    internal async Task WaitForHandshakeAsync()
    {
        if (_handshake.Task.IsCompleted) { await _handshake.Task; return; }
        _log("The station encrypts its Bluetooth traffic; doing the key exchange...");
        var started = DateTime.UtcNow;
        try
        {
            await _handshake.Task.WaitAsync(HandshakeTimeout);
        }
        catch (TimeoutException)
        {
            throw new ModbusException("the encryption key exchange did not finish in " +
                $"{HandshakeTimeout.TotalSeconds:0} s. The station may not have sent its challenge, " +
                "another device (the station's phone app?) may hold it, or it may need keys this version does not have.");
        }
        _log($"Key exchange done in {(DateTime.UtcNow - started).TotalSeconds:0.0} s.");
    }

    /// <summary>Sends <paramref name="command"/> and returns the validated payload of its response.</summary>
    public async Task<byte[]> RequestAsync(Command command)
    {
        // Read-only, except for the registers the caller allowed (the pack selector, an output switch).
        if (command.Function != Command.ReadFunction &&
            !(command.Function == Command.WriteFunction && WritableRegisters.Contains((command.Bytes[2] << 8) | command.Bytes[3])))
            throw new InvalidOperationException("this link only reads; the register is not in WritableRegisters");
        if (IsEncrypted) await WaitForHandshakeAsync();
        try
        {
            return await ExchangeAsync(command);
        }
        catch (KeyExchangeStarted)
        {
            // The plain request went out just before the station started the key
            // exchange: send it again, encrypted.
            await WaitForHandshakeAsync();
            return await ExchangeAsync(command);
        }
    }

    async Task<byte[]> ExchangeAsync(Command command)
    {
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[] bytes;
        lock (_gate)
        {
            if (_pending is not null) throw new InvalidOperationException("a request is already in flight");
            bytes = _crypto is { } c ? c.Encrypt(command.Bytes) : command.Bytes;
            _buffer.Clear();
            _command = command;
            _pending = tcs;
        }
        try
        {
            _trace($"tx {Convert.ToHexString(command.Bytes)}{(bytes != command.Bytes ? $" (encrypted {Convert.ToHexString(bytes)})" : "")}");
            await WriteAsync(bytes);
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

    async Task WriteAsync(byte[] bytes)
    {
        await _writes.WaitAsync();
        try
        {
            using var writer = new DataWriter();
            writer.WriteBytes(bytes);
            var option = _write.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Write)
                ? GattWriteOption.WriteWithResponse
                : GattWriteOption.WriteWithoutResponse;
            var result = await _write.WriteValueWithResultAsync(writer.DetachBuffer(), option);
            if (result.Status != GattCommunicationStatus.Success)
                throw new ModbusException($"write of {bytes.Length} bytes failed ({result.Status}" +
                    $"{(result.ProtocolError is { } e ? $", error {e}" : "")})");
        }
        finally
        {
            _writes.Release();
        }
    }

    void OnValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var bytes = Ble.Read(args.CharacteristicValue);
        _trace($"rx {Convert.ToHexString(bytes)}");
        List<byte[]> sends = [];
        lock (_gate)
        {
            _heard = true;
            var partialReply = _command is not null && _buffer.Count > 0;
            if (_crypto is null && _encrypted != false && EncryptedSession.IsChallenge(bytes, partialReply))
            {
                _crypto = new EncryptedSession();
                _trace("station sent a key-exchange challenge");
                _pending?.TrySetException(new KeyExchangeStarted());
            }
            if (_crypto is null)
            {
                Deliver(bytes);
                return;
            }
            try
            {
                foreach (var e in _crypto.Receive(bytes))
                {
                    switch (e)
                    {
                        case EncryptionEvent.Send send:
                            sends.Add(send.Bytes);
                            break;
                        case EncryptionEvent.Ready:
                            _handshake.TrySetResult();
                            break;
                        case EncryptionEvent.Message m:
                            _trace($"rx decrypted {Convert.ToHexString(m.Bytes)}");
                            Deliver(m.Bytes);
                            break;
                    }
                }
            }
            catch (Exception e) when (e is EncryptionException or System.Security.Cryptography.CryptographicException)
            {
                Fail(new ModbusException($"encryption key exchange failed: {e.Message}"));
                return;
            }
        }
        foreach (var send in sends) _ = SendKeyExchangeAsync(send);
    }

    async Task SendKeyExchangeAsync(byte[] bytes)
    {
        try
        {
            _trace($"tx key exchange {Convert.ToHexString(bytes)}");
            await WriteAsync(bytes);
        }
        catch (Exception e)
        {
            lock (_gate) Fail(new ModbusException($"encryption key exchange failed: {e.Message}"));
        }
    }

    /// <summary>Under <see cref="_gate"/>.</summary>
    void Fail(Exception e)
    {
        _handshake.TrySetException(e);
        _pending?.TrySetException(e);
    }

    /// <summary>Collects a Modbus response from (decrypted) notifications. Under <see cref="_gate"/>.</summary>
    void Deliver(byte[] bytes)
    {
        if (_pending is null || _command is null) return; // late or unsolicited
        _buffer.AddRange(bytes);
        var size = _command.ExpectedSize(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_buffer));
        if (_buffer.Count >= size) _pending.TrySetResult(_buffer.GetRange(0, size).ToArray());
    }

    public async ValueTask DisposeAsync()
    {
        _notify.ValueChanged -= OnValueChanged;
        if (_session is not null) _session.SessionStatusChanged -= OnSessionStatusChanged;
        try
        {
            await _notify.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.None);
        }
        catch
        {
            // The link may already be gone; releasing the handles below is what matters.
        }
        lock (_gate) _crypto?.Dispose();
        // Windows only drops the link once every handle is released, and the
        // station accepts one connection, so release them all.
        _service.Dispose();
        _session?.Dispose();
        _device.Dispose();
    }
}
