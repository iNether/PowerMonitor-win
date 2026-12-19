// SPDX-License-Identifier: GPL-2.0-or-later
// Power stations of other brands, spoken to directly over Bluetooth LE.
// Translated from Sources/BluettiCore/Brands.swift.
//
// Bluetti keeps its own path (Protocol, Encryption and the Bluetooth source).
// Every other brand is an IStationDriver: a state machine with no I/O of its own.
// The app connects, subscribes to the notify characteristic, writes what the
// driver returns and feeds it every notification. None of these brands has been
// tried on a real station by this port; they are experimental, as on the Mac.

namespace Bluetti.Core.Brands;

public enum Brand { Bluetti, EcoFlow, Anker, Fossibot, Allpowers, Dji, Jackery, Deye, Sofar, Solis, Victron, Huawei, Zendure, Jbd, Daly, Jk, Voltronic, Growatt }

public static class BrandNames
{
    public static string DisplayName(this Brand brand) => brand switch
    {
        Brand.Bluetti => "Bluetti",
        Brand.EcoFlow => "EcoFlow",
        Brand.Anker => "Anker SOLIX",
        Brand.Fossibot => "FOSSiBOT",
        Brand.Allpowers => "ALLPOWERS",
        Brand.Dji => "DJI Power",
        Brand.Jackery => "Jackery",
        Brand.Deye => "Deye",
        Brand.Sofar => "Sofar",
        Brand.Solis => "Solis",
        Brand.Victron => "Victron",
        Brand.Huawei => "Huawei",
        Brand.Zendure => "Zendure",
        Brand.Jbd => "JBD",
        Brand.Daly => "Daly",
        Brand.Jk => "JK BMS",
        Brand.Voltronic => "Voltronic",
        Brand.Growatt => "Growatt",
        _ => brand.ToString(),
    };

    /// <summary>Every brand but Bluetti is experimental: none has been tried on a real station.</summary>
    public static bool IsExperimental(this Brand brand) => brand != Brand.Bluetti;
}

/// <summary>
/// What a scan saw. Manufacturer data includes the 2-byte company ID first
/// (little-endian), as CoreBluetooth reports it.
/// </summary>
/// <param name="ServiceUuids">Advertised service UUIDs, upper case, as CoreBluetooth prints them ("FF09", "0000BDEE-...").</param>
/// <param name="ServiceData">Service data by service UUID (same spelling as <paramref name="ServiceUuids"/>).</param>
public sealed record Advertisement(string? Name = null, byte[]? ManufacturerData = null,
    IReadOnlyList<string>? ServiceUuids = null, IReadOnlyDictionary<string, byte[]>? ServiceData = null)
{
    public IReadOnlyList<string> Services => ServiceUuids ?? [];
    public IReadOnlyDictionary<string, byte[]> Data => ServiceData ?? new Dictionary<string, byte[]>();

    /// <summary>
    /// This packet on top of what the same device sent before. CoreBluetooth gives the Mac
    /// app the advertisement and its scan response as one; Windows reports each packet
    /// alone, so a scan response with only the name would hide the manufacturer record and
    /// service data the drivers detect by (Anker's outer and MAC, Jackery's serial and key).
    /// What this packet carries wins; services and service data add up.
    /// </summary>
    public Advertisement Over(Advertisement? earlier)
    {
        if (earlier is null) return this;
        var data = new Dictionary<string, byte[]>(earlier.Data);
        foreach (var (uuid, bytes) in Data) data[uuid] = bytes;
        return new Advertisement(Name ?? earlier.Name, ManufacturerData ?? earlier.ManufacturerData,
            Services.Concat(earlier.Services).Distinct().ToList(), data);
    }
}

/// <summary>A secret some brands need for every connection, entered once in Settings.</summary>
public enum SecretKind
{
    /// <summary>EcoFlow account user ID (a number), or found by signing in once.</summary>
    EcoFlowUserId,
    /// <summary>DJI 32-character pair key from the DJI Home account.</summary>
    DjiPairKey,
    /// <summary>Jackery per-device Bluetooth key, when it cannot be derived from the advertisement.</summary>
    JackeryKey,
}

public static class SecretKinds
{
    /// <summary>Jackery usually works with a key derived from the advertisement.</summary>
    public static bool IsRequired(this SecretKind kind) => kind != SecretKind.JackeryKey;

    public static string Label(this SecretKind kind) => kind switch
    {
        SecretKind.EcoFlowUserId => Loc.T("EcoFlow user ID"),
        SecretKind.DjiPairKey => Loc.T("DJI pair key"),
        _ => Loc.T("Jackery Bluetooth key"),
    };
}

/// <summary>A station recognised in a scan, enough to make its driver later.</summary>
/// <param name="Model">Shown to the user and used for the capacity table, e.g. "River 3", "C1000".</param>
/// <param name="Info">Driver-specific facts from the advertisement (e.g. EcoFlow "encryptType": "7").</param>
/// <param name="Secret">The secret this station needs, if any.</param>
public sealed record DetectedStation(Brand Brand, string Model, string? Serial = null,
    IReadOnlyDictionary<string, string>? Info = null, SecretKind? Secret = null)
{
    public IReadOnlyDictionary<string, string> Facts => Info ?? new Dictionary<string, string>();

    public bool Equals(DetectedStation? other) =>
        other is not null && Brand == other.Brand && Model == other.Model && Serial == other.Serial && Secret == other.Secret
        && Facts.Count == other.Facts.Count && Facts.All(kv => other.Facts.TryGetValue(kv.Key, out var v) && v == kv.Value);

    public override int GetHashCode() => HashCode.Combine(Brand, Model, Serial, Secret, Facts.Count);
}

/// <summary>GATT characteristics to use. The first layout whose service exists wins.</summary>
public sealed record GattLayout(string Service, string Notify, string Write);

public abstract record DriverEvent
{
    /// <summary>Write these bytes (one GATT write; the app splits nothing).</summary>
    public sealed record Send(byte[] Data, bool WithResponse) : DriverEvent
    {
        public bool Equals(Send? other) => other is not null && WithResponse == other.WithResponse && Data.AsSpan().SequenceEqual(other.Data);
        public override int GetHashCode() => HashCode.Combine(WithResponse, Data.Length);
        public override string ToString() => $"Send({Convert.ToHexString(Data)}, {WithResponse})";
    }

    /// <summary>The handshake is done; readings and commands can follow.</summary>
    public sealed record Ready : DriverEvent;

    /// <summary>New values. Drivers that get partial updates keep their state and emit the whole reading.</summary>
    public sealed record NewReading(Reading Reading) : DriverEvent;

    /// <summary>The station refused us (wrong key, needs pairing...). The app shows the text and disconnects.</summary>
    public sealed record Failed(string Message) : DriverEvent;
}

public sealed class DriverException(string message) : Exception(message);

/// <summary>One connection's worth of protocol state for one brand.</summary>
public interface IStationDriver
{
    /// <summary>After subscribing to notifications: the first writes (handshake or first request).</summary>
    IReadOnlyList<DriverEvent> Start(DateTimeOffset now);
    /// <summary>Every notification, as received (frames may be split or joined).</summary>
    IReadOnlyList<DriverEvent> Receive(byte[] data, DateTimeOffset now);
    /// <summary>Called on the app's poll timer. Brands that push data return nothing.</summary>
    IReadOnlyList<DriverEvent> Poll(DateTimeOffset now);
    /// <summary>Switches an output. Throws <see cref="DriverException"/> if the model cannot.</summary>
    IReadOnlyList<DriverEvent> SetOutput(Output output, bool on, DateTimeOffset now);
}

/// <summary>What the app needs to know about a brand before it connects (Swift's static members of StationDriver).</summary>
/// <param name="Detect">Recognises this brand's stations in a scan.</param>
/// <param name="Capacities">Usable battery capacity in Wh by <see cref="DetectedStation.Model"/>, for the time estimate.</param>
/// <param name="Gatt">GATT layouts to try, in order.</param>
/// <param name="Create">Makes the driver; the secret is the user's entry for the station's secret, null if none. Throws <see cref="DriverException"/>.</param>
public sealed record DriverInfo(Brand Brand, Func<Advertisement, DetectedStation?> Detect,
    IReadOnlyDictionary<string, double> Capacities, IReadOnlyList<GattLayout> Gatt,
    Func<DetectedStation, string?, IStationDriver> Create);

public static class Drivers
{
    /// <summary>All brands but Bluetti, in the order scans try them.</summary>
    public static IReadOnlyList<DriverInfo> All { get; } =
    [
        EcoFlowDriver.Info, AnkerDriver.Info, FossibotDriver.Info, AllpowersDriver.Info, DjiDriver.Info, JackeryDriver.Info,
        JbdDriver.Info, DalyDriver.Info, JkDriver.Info,
    ];

    public static DriverInfo? For(Brand brand) => All.FirstOrDefault(d => d.Brand == brand);

    /// <summary>The first brand that recognises the advertisement.</summary>
    public static DetectedStation? Detect(Advertisement ad)
    {
        foreach (var d in All)
            if (d.Detect(ad) is { } s) return s;
        return null;
    }

    /// <summary>
    /// A station of a brand the app knows whose model it doesn't, as "EcoFlow R331" (the start of
    /// its serial), so a scan can say what it saw; null otherwise. EcoFlow only for now, the one
    /// brand whose advertisement names the model without a name.
    /// </summary>
    public static string? Unrecognised(Advertisement ad) =>
        EcoFlowDriver.Unrecognised(ad) is { } start ? $"{Brand.EcoFlow.DisplayName()} {start}" : null;

    /// <summary>Capacity of another brand's model in Wh.</summary>
    public static double? Capacity(string model)
    {
        foreach (var d in All)
            if (d.Capacities.TryGetValue(model, out var c)) return c;
        return null;
    }
}
