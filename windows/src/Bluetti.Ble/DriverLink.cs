// SPDX-License-Identifier: GPL-2.0-or-later
// One GATT connection to another brand's power station, driven by its
// IStationDriver (Bluetti.Core/Brands): the link connects, subscribes and moves
// bytes; the driver does the protocol. The Windows counterpart of
// Sources/BluettiMonitor/DriverLink.swift.

using Bluetti.Core;
using Bluetti.Core.Brands;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace Bluetti.Ble;

public sealed class DriverLink : IAsyncDisposable
{
    readonly BluetoothLEDevice _device;
    readonly GattSession? _session;
    readonly IStationDriver _driver;
    readonly Brand _brand;
    readonly Action<string> _log;
    readonly object _gate = new();
    readonly List<GattDeviceService> _services = [];
    GattCharacteristic? _notify;
    GattCharacteristic? _write;
    TaskCompletionSource? _started;
    readonly List<TaskCompletionSource> _firstReading = [];
    // Writes go out one after another, in the order the driver asked for them.
    Task _writes = Task.CompletedTask;
    bool _connected;

    /// <summary>The newest full state the driver reported.</summary>
    public Reading? Latest { get { lock (_gate) return _latest; } }
    Reading? _latest;

    /// <summary>When the station last sent anything: some brands only send on change.</summary>
    public DateTimeOffset? LastHeard { get { lock (_gate) return _lastHeard; } }
    DateTimeOffset? _lastHeard;

    /// <summary>The station's refusal (wrong key...), shown instead of a generic error.</summary>
    public string? Failure { get { lock (_gate) return _failure; } }
    string? _failure;

    public bool IsConnected { get { lock (_gate) return _connected; } }

    DriverLink(BluetoothLEDevice device, GattSession? session, IStationDriver driver, Brand brand, Action<string> log)
    {
        _device = device;
        _session = session;
        _driver = driver;
        _brand = brand;
        _log = log;
    }

    public static readonly TimeSpan SetupTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(30);
    /// <summary>The longest value one GATT write may carry.</summary>
    const int MaxAttributeLength = 512;

    /// <summary>Connects, finds the driver's characteristics, subscribes and runs the handshake.</summary>
    public static async Task<DriverLink> OpenAsync(ulong address, DriverInfo info, IStationDriver driver, Action<string> log,
        CancellationToken ct)
    {
        var device = await BluetoothLEDevice.FromBluetoothAddressAsync(address)
            ?? throw new InvalidOperationException($"Station {Found.FormatAddress(address)} not found. Is it in range and switched on?");
        GattSession? session = null;
        log($"Device: {device.Name}, {info.Brand.DisplayName()}, {device.ConnectionStatus}");
        await BleLink.Try(log, "GATT session", async () =>
        {
            session = await GattSession.FromDeviceIdAsync(device.BluetoothDeviceId);
            session.MaintainConnection = true;
        });
        var link = new DriverLink(device, session, driver, info.Brand, log);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(SetupTimeout);
            await link.SetUpAsync(info.Gatt, timeout.Token);
            await link.HandshakeAsync(ct);
            return link;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await link.DisposeAsync();
            throw new InvalidOperationException("The station's Bluetooth service is missing");
        }
        catch
        {
            await link.DisposeAsync();
            throw;
        }
    }

    async Task SetUpAsync(IReadOnlyList<GattLayout> layouts, CancellationToken ct)
    {
        // All services: some brands' characteristics are known but their service is not.
        // The first GATT call makes Windows connect, which can take a few tries.
        IReadOnlyList<GattDeviceService> services = [];
        for (var attempt = 1; services.Count == 0 && attempt <= 3; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (attempt > 1) await Task.Delay(TimeSpan.FromSeconds(2), ct);
            foreach (var mode in new[] { BluetoothCacheMode.Uncached, BluetoothCacheMode.Cached })
            {
                if (services.Count > 0) break;
                await BleLink.Try(_log, $"services ({mode})", async () =>
                {
                    var r = await _device.GetGattServicesAsync(mode);
                    _log($"  services ({mode}): {r.Status}, {string.Join(" ", r.Services.Select(x => BleUuid.Text(x.Uuid)))}");
                    if (r.Status == GattCommunicationStatus.Success) services = r.Services;
                });
            }
        }
        _services.AddRange(services);
        if (services.Count == 0) throw new InvalidOperationException("The station's Bluetooth service is missing");

        // The first layout whose service exists, else the first whose two characteristics turn up anywhere.
        var all = new List<GattCharacteristic>();
        async Task<IReadOnlyList<GattCharacteristic>> Characteristics(GattDeviceService service)
        {
            IReadOnlyList<GattCharacteristic> found = [];
            foreach (var mode in new[] { BluetoothCacheMode.Uncached, BluetoothCacheMode.Cached })
            {
                if (found.Count > 0) break;
                await BleLink.Try(_log, $"characteristics of {BleUuid.Text(service.Uuid)} ({mode})", async () =>
                {
                    var r = await service.GetCharacteristicsAsync(mode);
                    if (r.Status == GattCommunicationStatus.Success) found = r.Characteristics;
                });
            }
            return found;
        }
        foreach (var layout in layouts)
        {
            var service = services.FirstOrDefault(s => s.Uuid == BleUuid.Parse(layout.Service));
            if (service is null) continue;
            var chars = await Characteristics(service);
            _notify = chars.FirstOrDefault(c => c.Uuid == BleUuid.Parse(layout.Notify));
            _write = chars.FirstOrDefault(c => c.Uuid == BleUuid.Parse(layout.Write));
            if (_notify is not null && _write is not null) break;
        }
        if (_notify is null || _write is null)
        {
            foreach (var service in services) all.AddRange(await Characteristics(service));
            foreach (var layout in layouts)
            {
                var n = all.FirstOrDefault(c => c.Uuid == BleUuid.Parse(layout.Notify));
                var w = all.FirstOrDefault(c => c.Uuid == BleUuid.Parse(layout.Write));
                if (n is null || w is null) continue;
                (_notify, _write) = (n, w);
                break;
            }
        }
        if (_notify is null || _write is null)
            throw new InvalidOperationException("The station's Bluetooth characteristics are missing");
        _log($"  notify {BleUuid.Text(_notify.Uuid)} ({_notify.CharacteristicProperties}), " +
             $"write {BleUuid.Text(_write.Uuid)} ({_write.CharacteristicProperties})");

        // The handler goes on before notifications do, so the station's first bytes are not missed.
        _notify.ValueChanged += OnValue;
        _device.ConnectionStatusChanged += OnStatus;
        var kind = _notify.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Notify)
            ? GattClientCharacteristicConfigurationDescriptorValue.Notify
            : GattClientCharacteristicConfigurationDescriptorValue.Indicate;
        GattCommunicationStatus status;
        try
        {
            status = await _notify.WriteClientCharacteristicConfigurationDescriptorAsync(kind).AsTask(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new InvalidOperationException($"Cannot subscribe: {BleLink.Describe(e)}");
        }
        if (status != GattCommunicationStatus.Success) throw new InvalidOperationException($"Cannot subscribe: {status}");
        _log("  notifications on");
    }

    /// <summary>The handshake: done when the driver says so or sends the first values.</summary>
    async Task HandshakeAsync(CancellationToken ct)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _started = started;
            _connected = true;
        }
        Handle(() => _driver.Start(DateTimeOffset.Now));
        try
        {
            await started.Task.WaitAsync(HandshakeTimeout, ct);
        }
        catch (TimeoutException)
        {
            lock (_gate) _connected = false;
            throw new InvalidOperationException(Failure ?? "The power station did not answer the handshake");
        }
        catch (Exception) when (Failure is { } failure && !ct.IsCancellationRequested)
        {
            throw new InvalidOperationException(failure);
        }
        finally
        {
            lock (_gate) _started = null;
        }
    }

    public void Poll() => Handle(() => _driver.Poll(DateTimeOffset.Now));

    /// <summary>Waits up to <paramref name="timeout"/> for the first values after connecting.</summary>
    public async Task WaitForReadingAsync(TimeSpan timeout, CancellationToken ct)
    {
        TaskCompletionSource waiter;
        lock (_gate)
        {
            if (_latest is not null) return;
            if (!_connected) throw new InvalidOperationException(_failure ?? "Not connected");
            waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _firstReading.Add(waiter);
        }
        try
        {
            await waiter.Task.WaitAsync(timeout, ct);
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException(Failure ?? "No data from the power station");
        }
        finally
        {
            lock (_gate) _firstReading.Remove(waiter);
        }
    }

    public void SetOutput(Output output, bool on)
    {
        if (!IsConnected) throw new InvalidOperationException("Not connected");
        IReadOnlyList<DriverEvent> events;
        lock (_gate) events = _driver.SetOutput(output, on, DateTimeOffset.Now);
        Handle(() => events);
    }

    void OnValue(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var bytes = Ble.Read(args.CharacteristicValue);
        lock (_gate)
        {
            if (!_connected) return;
            _lastHeard = DateTimeOffset.Now;
        }
        Handle(() => _driver.Receive(bytes, DateTimeOffset.Now));
    }

    void OnStatus(BluetoothLEDevice sender, object args)
    {
        if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected && IsConnected) Lost("Connection lost");
    }

    /// <summary>Runs the driver (one call at a time) and acts on what it asks for.</summary>
    void Handle(Func<IReadOnlyList<DriverEvent>> produce)
    {
        IReadOnlyList<DriverEvent> events;
        try
        {
            lock (_gate) events = produce();
        }
        catch (Exception e)
        {
            Fail(e.Message);
            return;
        }
        foreach (var e in events)
        {
            switch (e)
            {
                case DriverEvent.Send send:
                    Write(send.Data, send.WithResponse);
                    break;
                case DriverEvent.Ready:
                    lock (_gate) _started?.TrySetResult();
                    break;
                case DriverEvent.NewReading r:
                    List<TaskCompletionSource> waiters;
                    lock (_gate)
                    {
                        _latest = r.Reading;
                        _started?.TrySetResult();
                        waiters = [.. _firstReading];
                        _firstReading.Clear();
                    }
                    foreach (var w in waiters) w.TrySetResult();
                    break;
                case DriverEvent.Failed f:
                    Fail(f.Message);
                    break;
            }
        }
    }

    void Fail(string text)
    {
        _log($"{_brand.DisplayName()}: {text}");
        lock (_gate) _failure = text;
        Lost(text);
    }

    void Lost(string text)
    {
        List<TaskCompletionSource> waiters;
        lock (_gate)
        {
            _connected = false;
            _started?.TrySetException(new InvalidOperationException(text));
            waiters = [.. _firstReading];
            _firstReading.Clear();
        }
        foreach (var w in waiters) w.TrySetException(new InvalidOperationException(text));
    }

    void Write(byte[] bytes, bool withResponse)
    {
        var write = _write;
        if (write is null) return;
        var props = write.CharacteristicProperties;
        // Use what the characteristic offers when it offers only one kind.
        if (withResponse && !props.HasFlag(GattCharacteristicProperties.Write)) withResponse = false;
        if (!withResponse && !props.HasFlag(GattCharacteristicProperties.WriteWithoutResponse)) withResponse = true;
        var option = withResponse ? GattWriteOption.WriteWithResponse : GattWriteOption.WriteWithoutResponse;
        // As on the Mac (CoreBluetooth's maximumWriteValueLength), a write with response goes
        // out whole, up to the 512-byte attribute limit: Windows sends a long write when it
        // does not fit one packet, so the station gets one value. Cutting it into separate
        // writes would hand a DJI station its handshake in pieces on a small MTU. Only writes
        // without response are cut to the packet size.
        var limit = withResponse ? MaxAttributeLength : Math.Max(20, (_session?.MaxPduSize ?? 23) - 3);
        lock (_gate)
            _writes = _writes.ContinueWith(async _ =>
            {
                for (var start = 0; start < bytes.Length; start += limit)
                {
                    var chunk = bytes.AsSpan(start, Math.Min(limit, bytes.Length - start)).ToArray();
                    try
                    {
                        using var writer = new DataWriter();
                        writer.WriteBytes(chunk);
                        var r = await write.WriteValueWithResultAsync(writer.DetachBuffer(), option);
                        if (r.Status != GattCommunicationStatus.Success)
                        {
                            Fail($"Write failed: {r.Status}");
                            return;
                        }
                    }
                    catch (Exception e)
                    {
                        if (IsConnected) Fail($"Write failed: {e.Message.Trim()}");
                        return;
                    }
                }
            }, TaskScheduler.Default).Unwrap();
    }

    public async ValueTask DisposeAsync()
    {
        var wasConnected = IsConnected;
        Lost("Closed");
        if (_notify is { } notify)
        {
            notify.ValueChanged -= OnValue;
            if (wasConnected)
                await BleLink.Try(_log, "notifications off", async () =>
                    await notify.WriteClientCharacteristicConfigurationDescriptorAsync(
                        GattClientCharacteristicConfigurationDescriptorValue.None));
        }
        _device.ConnectionStatusChanged -= OnStatus;
        foreach (var s in _services) s.Dispose();
        _session?.Dispose();
        _device.Dispose();
    }
}
