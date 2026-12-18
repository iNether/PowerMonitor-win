// SPDX-License-Identifier: GPL-2.0-or-later
// Which registers the app polls for a model, and how they merge into requests.
// Translated from DeviceProfile and planReads in Sources/BluettiCore/Protocol.swift.

namespace Bluetti.Core;

public enum Output { Ac, Dc }

/// <summary>Registers read in one request.</summary>
public sealed record ReadGroup(int Addr, int Count, IReadOnlyList<FieldSpec> Fields)
{
    /// <summary>
    /// Only extra fields (grid voltage): a failed read must not lose the core
    /// reading, since some stations may not answer these registers.
    /// </summary>
    public bool IsOptional => Fields.All(f => AppFields.Optional.Contains(f.Name));
}

/// <summary>The bluetti-registers field names behind each value the app shows.</summary>
public static class AppFields
{
    public const string Soc = "b_soc_total";
    public const string AcIn = "ac_i_p_total";
    public const string DcIn = "dc_i_p_total";
    public const string AcOut = "ac_o_p_total";
    public const string DcOut = "dc_o_p_total";
    public const string AcMode = "ac_o_mode";
    public const string GridVoltage = "ac_i_v";
    public const string AcSwitch = "ac_o_switch";
    public const string DcSwitch = "dc_o_switch";
    public const string DeviceType = "d_inverter_type";
    public const string Serial = "d_serial";

    // Modbus TCP names (AC300/AC500 family): grid power is signed and solar is the DC input.
    public const string GridPower = "g_i_p_total";
    public const string SolarIn = "pv_i_p_total";
    public const string InverterStatus = "d_inverter_status";
    /// <summary>Grid voltage over Modbus TCP, on the newer models' maps (EP2000, AC240, PA030).</summary>
    public const string TcpGridVoltage = "g_1_i_v";

    /// <summary>Fields the app polls over Bluetooth, as in the Mac app.</summary>
    public static readonly string[] Bluetooth = [Soc, AcIn, DcIn, AcOut, DcOut, AcMode, GridVoltage, AcSwitch, DcSwitch];

    /// <summary>Fields the app polls over Modbus TCP.</summary>
    public static readonly string[] ModbusTcp = [Soc, GridPower, SolarIn, AcOut, InverterStatus, AcSwitch, DcSwitch, TcpGridVoltage];

    /// <summary>Nice to have but not needed for a reading.</summary>
    public static readonly IReadOnlySet<string> Optional = new HashSet<string> { GridVoltage, TcpGridVoltage };
}

public sealed class DeviceProfile
{
    public string Model { get; }
    public Transport Transport { get; }
    public int ProtocolVersion { get; }
    public IReadOnlyList<ReadGroup> Reads { get; }
    public IReadOnlyDictionary<Output, FieldSpec> Switches { get; }
    public FieldSpec? DeviceType { get; }

    DeviceProfile(DeviceMap map)
    {
        Model = map.Model;
        Transport = map.Transport;
        ProtocolVersion = map.ProtocolVersion;
        var names = map.Transport == Transport.Bluetooth ? AppFields.Bluetooth : AppFields.ModbusTcp;
        var fields = names.Select(map.Field).OfType<FieldSpec>().ToList();
        var switches = new Dictionary<Output, FieldSpec>();
        if (map.Field(AppFields.AcSwitch) is { Content: "bool", Writeable: true } ac) switches[Output.Ac] = ac;
        if (map.Field(AppFields.DcSwitch) is { Content: "bool", Writeable: true } dc) switches[Output.Dc] = dc;
        Switches = switches;
        DeviceType = map.Field(AppFields.DeviceType);
        // Modbus TCP: one field per request. A block that touches an address the
        // station does not serve gets no answer until the timeout.
        Reads = map.Transport == Transport.Bluetooth
            ? Planner.PlanReads(fields)
            : fields.OrderBy(f => f.Address).Select(f => new ReadGroup(f.Address, f.Size, [f])).ToList();
    }

    public static DeviceProfile? For(string model, Transport transport = Transport.Bluetooth) =>
        RegisterMaps.For(transport).TryGetValue(model, out var map) ? new DeviceProfile(map) : null;
}

public static class Planner
{
    /// <summary>Merges nearby fields into as few read requests as possible.</summary>
    public static List<ReadGroup> PlanReads(IEnumerable<FieldSpec> fields, int maxGap = 8, int maxCount = 32)
    {
        var groups = new List<ReadGroup>();
        foreach (var f in fields.OrderBy(f => f.Address))
        {
            var end = f.Address + f.Size;
            if (groups.Count > 0)
            {
                var last = groups[^1];
                if (f.Address - (last.Addr + last.Count) <= maxGap && end - last.Addr <= maxCount)
                {
                    groups[^1] = last with { Count = Math.Max(last.Count, end - last.Addr), Fields = [.. last.Fields, f] };
                    continue;
                }
            }
            groups.Add(new ReadGroup(f.Address, f.Size, [f]));
        }
        return groups;
    }
}
