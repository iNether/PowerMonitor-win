// SPDX-License-Identifier: GPL-2.0-or-later
// Inverters of other brands on the home network, read without their cloud. New in
// the Windows port. Each one is experimental and read only: nothing is written to
// the inverter, and it has not been tried on a real one by this port.

using Bluetti.Core.Brands;

namespace Bluetti.Core.Inverters;

/// <summary>The inverters the app can read, and the model family where the user picks one.</summary>
public enum InverterKind
{
    /// <summary>A Deye hybrid through its Solarman logger; the model family is read from the inverter.</summary>
    DeyeAuto,
    DeyeSinglePhase,
    DeyeThreePhase,
}

public static class InverterKinds
{
    public static IReadOnlyList<InverterKind> All { get; } = Enum.GetValues<InverterKind>();

    public static Brand Brand(this InverterKind kind) => kind switch
    {
        _ => Brands.Brand.Deye,
    };

    public static string DisplayName(this InverterKind kind) => kind switch
    {
        InverterKind.DeyeAuto => Loc.T("Deye hybrid, model found automatically"),
        InverterKind.DeyeSinglePhase => Loc.T("Deye single-phase hybrid"),
        _ => Loc.T("Deye three-phase hybrid"),
    };

    /// <summary>The TCP port the inverter or its logger answers on.</summary>
    public static int DefaultPort(this InverterKind kind) => SolarmanFrame.DefaultPort;

    /// <summary>A Solarman logger answers only requests that carry its serial number.</summary>
    public static bool NeedsLoggerSerial(this InverterKind kind) => kind.Brand() == Brands.Brand.Deye;
}

/// <summary>An inverter known after connecting: what it is and how to read it.</summary>
public interface IInverter
{
    StationInfo Station { get; }
    Task<Reading> ReadAsync(IRegisterBus bus, CancellationToken ct);
}

/// <summary>Where the inverter is and which one it is, from Settings.</summary>
public sealed record InverterAddress(InverterKind Kind, string Host, int Port, uint LoggerSerial = 0);

/// <summary>Reads an inverter on the home network (<see cref="IStationSource"/> for the monitor).</summary>
public sealed class InverterSource(InverterAddress address, Action<string>? log = null,
    Func<InverterAddress, CancellationToken, Task<IRegisterBus>>? connect = null) : IStationSource
{
    /// <summary>Loggers answer slowly, and some stop answering when asked more often.</summary>
    public static readonly TimeSpan PollFloor = TimeSpan.FromSeconds(10);

    IRegisterBus? _bus;
    IInverter? _inverter;

    public string Description => $"{address.Kind.Brand().DisplayName()} {address.Host}";
    public TimeSpan MinInterval => PollFloor;
    public bool IsConnected => _bus is { IsBroken: false } && _inverter is not null;
    public StationInfo? Station => _inverter?.Station;

    public async Task ConnectAsync(CancellationToken ct)
    {
        await CloseAsync();
        _bus = await (connect ?? Open)(address, ct);
        _inverter = await Deye.IdentifyAsync(_bus, address.Kind, log, ct);
    }

    static async Task<IRegisterBus> Open(InverterAddress a, CancellationToken ct) =>
        await SolarmanClient.ConnectAsync(a.Host, a.LoggerSerial, a.Port, ct: ct);

    public Task<Reading> ReadAsync(CancellationToken ct) =>
        _bus is { } bus && _inverter is { } inverter ? inverter.ReadAsync(bus, ct) : throw new ModbusException("not connected");

    public string? CannotSwitch(Output output) => Loc.T("The app only reads inverters; it doesn't switch them.");

    public Task SetOutputAsync(Output output, bool on, CancellationToken ct) =>
        throw new InvalidOperationException(CannotSwitch(output));

    public async Task CloseAsync()
    {
        _inverter = null;
        if (_bus is { } b)
        {
            _bus = null;
            await b.DisposeAsync();
        }
    }

    public ValueTask DisposeAsync() => new(CloseAsync());
}
