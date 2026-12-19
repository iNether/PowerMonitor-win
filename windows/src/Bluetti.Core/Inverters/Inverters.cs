// SPDX-License-Identifier: GPL-2.0-or-later
// Inverters of other brands on the home network or a cable, read without their
// cloud. New in the Windows port. Each one is experimental and read only: nothing is written to
// the inverter, and none has been tried on a real one by this port.

using Bluetti.Core.Brands;

namespace Bluetti.Core.Inverters;

/// <summary>The inverters the app can read, and the model family where the user picks one.</summary>
/// <remarks>Saved in settings.json by name, so new kinds go anywhere in the list.</remarks>
public enum InverterKind
{
    /// <summary>A Deye hybrid through its Solarman logger; the model family is read from the inverter.</summary>
    DeyeAuto,
    DeyeSinglePhase,
    DeyeThreePhase,
    /// <summary>Sofar HYD-EP and HYD-KTL hybrids (G3 protocol), through a Solarman logger.</summary>
    SofarG3,
    /// <summary>Solis RHI hybrids, through a Solarman logger.</summary>
    SolisHybrid,
    /// <summary>A Victron GX device (Cerbo GX, Venus GX, Ekrano) over Modbus TCP.</summary>
    VictronGx,
    /// <summary>A Huawei SUN2000 with a LUNA2000 battery, over Modbus TCP through the SDongle.</summary>
    HuaweiSun2000,
    /// <summary>A Zendure SolarFlow over its local HTTP API (zenSDK).</summary>
    Zendure,
    /// <summary>A Voltronic-made inverter (Axpert, MUST, EASun) on a COM port: RS232, or a USB adapter.</summary>
    VoltronicSerial,
    /// <summary>A Voltronic-made inverter on its own USB port, which Windows sees as a HID device.</summary>
    VoltronicUsb,
    /// <summary>A Growatt SPF off-grid inverter on a COM port, over Modbus RTU.</summary>
    GrowattSpf,
}

/// <summary>How the app talks to an inverter.</summary>
public enum InverterLink { Solarman, ModbusTcp, Http, Serial, UsbHid }

public static class InverterKinds
{
    public static IReadOnlyList<InverterKind> All { get; } = Enum.GetValues<InverterKind>();

    public static Brand Brand(this InverterKind kind) => kind switch
    {
        InverterKind.SofarG3 => Brands.Brand.Sofar,
        InverterKind.SolisHybrid => Brands.Brand.Solis,
        InverterKind.VictronGx => Brands.Brand.Victron,
        InverterKind.HuaweiSun2000 => Brands.Brand.Huawei,
        InverterKind.Zendure => Brands.Brand.Zendure,
        InverterKind.VoltronicSerial or InverterKind.VoltronicUsb => Brands.Brand.Voltronic,
        InverterKind.GrowattSpf => Brands.Brand.Growatt,
        _ => Brands.Brand.Deye,
    };

    public static string DisplayName(this InverterKind kind) => kind switch
    {
        InverterKind.DeyeAuto => Loc.T("Deye hybrid, model found automatically"),
        InverterKind.DeyeSinglePhase => Loc.T("Deye single-phase hybrid"),
        InverterKind.DeyeThreePhase => Loc.T("Deye three-phase hybrid"),
        InverterKind.SofarG3 => Loc.T("Sofar HYD hybrid"),
        InverterKind.SolisHybrid => Loc.T("Solis RHI hybrid"),
        InverterKind.VictronGx => Loc.T("Victron GX device"),
        InverterKind.HuaweiSun2000 => Loc.T("Huawei SUN2000 with a battery"),
        InverterKind.VoltronicSerial => Loc.T("Axpert, MUST or EASun on a COM port"),
        InverterKind.VoltronicUsb => Loc.T("Axpert, MUST or EASun on USB"),
        InverterKind.GrowattSpf => Loc.T("Growatt SPF on a COM port"),
        _ => Loc.T("Zendure SolarFlow"),
    };

    /// <summary>What has to be set up on the inverter's side, shown under the picker in Settings.</summary>
    public static string Help(this InverterKind kind) => kind switch
    {
        InverterKind.SofarG3 => Loc.T("HYD-EP and HYD-KTL models, through the Solarman Wi-Fi stick."),
        InverterKind.SolisHybrid => Loc.T("RHI models, through a Solarman-made Wi-Fi stick. Solis's newer S3 sticks don't answer on the home network."),
        InverterKind.VictronGx => Loc.T("Cerbo GX, Venus GX or Ekrano. Turn on Modbus TCP on it first: Settings, Services, Modbus TCP."),
        InverterKind.HuaweiSun2000 => Loc.T("Through the SDongle. Turn on its Modbus TCP access in the FusionSolar app first. Port 502 is tried, then 6607."),
        InverterKind.Zendure => Loc.T("SolarFlow 800, 1600 AC+ and 2400 AC models. Turn on the local API first by adding HEMS in the Zendure app."),
        InverterKind.VoltronicSerial => Loc.T("Voltronic-made inverters (Axpert, MUST, EASun, MPP Solar) with the RS232 cable, or a USB-to-serial adapter. PI30 protocol, 2400 baud."),
        InverterKind.VoltronicUsb => Loc.T("Voltronic-made inverters (Axpert, MUST, EASun, MPP Solar) with a plain USB cable to the inverter's own USB port. No driver is needed."),
        InverterKind.GrowattSpf => Loc.T("SPF off-grid models, with a USB cable or an RS485 adapter on the inverter's port, at 9600 baud. Growatt's Wi-Fi stick talks only to Growatt's cloud."),
        _ => Loc.T("Deye SUN hybrids with a battery, through the Solarman Wi-Fi stick."),
    };

    public static InverterLink Link(this InverterKind kind) => kind switch
    {
        InverterKind.VictronGx or InverterKind.HuaweiSun2000 => InverterLink.ModbusTcp,
        InverterKind.Zendure => InverterLink.Http,
        InverterKind.VoltronicSerial or InverterKind.GrowattSpf => InverterLink.Serial,
        InverterKind.VoltronicUsb => InverterLink.UsbHid,
        _ => InverterLink.Solarman,
    };

    /// <summary>The TCP port the inverter or its logger answers on; on a COM port, the baud rate.</summary>
    public static int DefaultPort(this InverterKind kind) => kind switch
    {
        InverterKind.VoltronicSerial or InverterKind.VoltronicUsb => VoltronicFrame.Baud,
        InverterKind.GrowattSpf => Growatt.Baud,
        _ => kind.Link() switch
        {
            InverterLink.ModbusTcp => 502,
            InverterLink.Http => 80,
            _ => SolarmanFrame.DefaultPort,
        },
    };

    /// <summary>On a cable: the host is a COM port name (or <see cref="UsbHost"/>), not a network address.</summary>
    public static bool IsCabled(this InverterKind kind) => kind.Link() is InverterLink.Serial or InverterLink.UsbHid;

    /// <summary>What a USB inverter keeps in place of a host: the app finds it by its USB ids.</summary>
    public const string UsbHost = "USB";

    /// <summary>A Solarman logger answers only requests that carry its serial number.</summary>
    public static bool NeedsLoggerSerial(this InverterKind kind) => kind.Link() == InverterLink.Solarman;
}

/// <summary>An inverter known after connecting: what it is and how to read it.</summary>
public interface IInverter
{
    StationInfo Station { get; }
    Task<Reading> ReadAsync(IRegisterBus bus, CancellationToken ct);
}

/// <summary>A connected inverter, whatever the link.</summary>
public interface IInverterLink : IAsyncDisposable
{
    bool IsBroken { get; }
    StationInfo Station { get; }
    Task<Reading> ReadAsync(CancellationToken ct);
}

/// <summary>An inverter read through Modbus registers.</summary>
public sealed class RegisterLink(IRegisterBus bus, IInverter inverter) : IInverterLink
{
    public bool IsBroken => bus.IsBroken;
    public StationInfo Station => inverter.Station;
    public IInverter Inverter => inverter;
    public Task<Reading> ReadAsync(CancellationToken ct) => inverter.ReadAsync(bus, ct);
    public ValueTask DisposeAsync() => bus.DisposeAsync();
}

/// <summary>Where the inverter is and which one it is, from Settings.</summary>
public sealed record InverterAddress(InverterKind Kind, string Host, int Port, uint LoggerSerial = 0);

/// <summary>Reads an inverter on the home network (<see cref="IStationSource"/> for the monitor).</summary>
/// <param name="connect">For tests: opens the register link instead of the network.</param>
/// <param name="http">For tests: the HTTP client a Zendure is read with.</param>
/// <param name="cable">For tests: opens the serial or USB link instead of the port.</param>
public sealed class InverterSource(InverterAddress address, Action<string>? log = null,
    Func<InverterAddress, CancellationToken, Task<IRegisterBus>>? connect = null, HttpClient? http = null,
    Func<InverterAddress, Stream>? cable = null) : IStationSource
{
    /// <summary>Loggers answer slowly, and some stop answering when asked more often.</summary>
    public static readonly TimeSpan PollFloor = TimeSpan.FromSeconds(10);

    /// <summary>Newer Huawei firmware and the inverter's own Wi-Fi answer here, not on 502.</summary>
    public const int HuaweiAltPort = 6607;

    IInverterLink? _link;

    public string Description => address.Kind.Link() == InverterLink.UsbHid
        ? $"{address.Kind.Brand().DisplayName()} USB"
        : $"{address.Kind.Brand().DisplayName()} {address.Host}";
    public TimeSpan MinInterval => PollFloor;
    public bool IsConnected => _link is { IsBroken: false };
    public StationInfo? Station => _link?.Station;

    public async Task ConnectAsync(CancellationToken ct)
    {
        await CloseAsync();
        _link = address.Kind.Link() switch
        {
            InverterLink.Http => await ZendureClient.ConnectAsync(address.Host, address.Port, http, log, ct),
            InverterLink.Serial or InverterLink.UsbHid => await OpenCableAsync(ct),
            _ => await OpenRegistersAsync(ct),
        };
    }

    async Task<IInverterLink> OpenCableAsync(CancellationToken ct)
    {
        // Opening a port can block for a moment; keep it off the caller's thread.
        var stream = await Task.Run(() => cable?.Invoke(address) ?? OpenPort(), ct);
        if (address.Kind == InverterKind.GrowattSpf)
        {
            var bus = new ModbusRtuStreamBus(stream, Growatt.Slave);
            return await IdentifyAsync(bus, ct);
        }
        return await VoltronicClient.ConnectAsync(stream, log, ct);
    }

    Stream OpenPort()
    {
        if (address.Kind.Link() == InverterLink.Serial) return SerialPortStream.Open(address.Host, address.Port);
        return OperatingSystem.IsWindows() ? VoltronicHidStream.Open() : throw new PlatformNotSupportedException("USB inverters need Windows");
    }

    async Task<IInverterLink> OpenRegistersAsync(CancellationToken ct)
    {
        if (connect is not null) return await IdentifyAsync(await connect(address, ct), ct);
        if (address.Kind == InverterKind.HuaweiSun2000) return await OpenHuaweiAsync(ct);
        IRegisterBus bus = address.Kind == InverterKind.VictronGx
            ? await ModbusTcpBus.ConnectAsync(address.Host, address.Port, Victron.Unit, ct: ct)
            : await SolarmanClient.ConnectAsync(address.Host, address.LoggerSerial, address.Port, ct: ct);
        return await IdentifyAsync(bus, ct);
    }

    /// <summary>The SDongle answers as unit 1 on most setups and 0 on some; the port depends on the firmware.</summary>
    async Task<IInverterLink> OpenHuaweiAsync(CancellationToken ct)
    {
        Exception? last = null;
        foreach (var port in new[] { address.Port, HuaweiAltPort }.Distinct())
        foreach (var unit in new byte[] { 1, 0 })
        {
            try
            {
                var bus = await ModbusTcpBus.ConnectAsync(address.Host, port, unit, Huawei.Settle, ct);
                return await IdentifyAsync(bus, ct);
            }
            catch (Exception e) when (e is ModbusException or System.Net.Sockets.SocketException or IOException && !ct.IsCancellationRequested)
            {
                log?.Invoke($"Huawei at {address.Host}:{port}, unit {unit}: {e.Message}");
                last = e;
                // Nothing listens on this port: the other unit won't help.
                if (e is System.Net.Sockets.SocketException || e.Message.StartsWith("no answer", StringComparison.Ordinal)) break;
            }
        }
        throw last ?? new ModbusException("no answer");
    }

    async Task<IInverterLink> IdentifyAsync(IRegisterBus bus, CancellationToken ct)
    {
        try
        {
            IInverter inverter = address.Kind switch
            {
                InverterKind.SofarG3 => await Sofar.IdentifyAsync(bus, log, ct),
                InverterKind.SolisHybrid => await Solis.IdentifyAsync(bus, log, ct),
                InverterKind.VictronGx => await Victron.IdentifyAsync(bus, log, ct),
                InverterKind.HuaweiSun2000 => await Huawei.IdentifyAsync(bus, log, ct),
                InverterKind.GrowattSpf => await Growatt.IdentifyAsync(bus, log, ct),
                _ => await Deye.IdentifyAsync(bus, address.Kind, log, ct),
            };
            return new RegisterLink(bus, inverter);
        }
        catch
        {
            await bus.DisposeAsync();
            throw;
        }
    }

    public Task<Reading> ReadAsync(CancellationToken ct) =>
        _link is { } link ? link.ReadAsync(ct) : throw new ModbusException("not connected");

    public string? CannotSwitch(Output output) => Loc.T("The app only reads inverters; it doesn't switch them.");

    public Task SetOutputAsync(Output output, bool on, CancellationToken ct) =>
        throw new InvalidOperationException(CannotSwitch(output));

    public async Task CloseAsync()
    {
        if (_link is { } l)
        {
            _link = null;
            await l.DisposeAsync();
        }
    }

    public ValueTask DisposeAsync() => new(CloseAsync());
}

/// <summary>Helpers the register maps share.</summary>
static class InverterRead
{
    /// <summary>
    /// A block, or null where the device refuses it (a meter or battery that isn't fitted).
    /// A broken link still throws, so the monitor reconnects.
    /// </summary>
    public static async Task<RegisterBlock?> TryReadAsync(IRegisterBus bus, byte function, int start, int count, CancellationToken ct)
    {
        try
        {
            return await RegisterBlock.ReadAsync(bus, function, start, count, ct);
        }
        catch (ModbusException) when (!bus.IsBroken)
        {
            return null;
        }
    }

    public static Reading Inverter(Brand brand, StationInfo station, DateTimeOffset now) => new()
    {
        Brand = brand,
        Model = station.Model,
        Updated = now,
        IsInverter = true,
    };

    public static double? Percent(double v) => v is >= 0 and <= 100 ? v : null;
}
