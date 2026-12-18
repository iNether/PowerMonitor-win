// SPDX-License-Identifier: GPL-2.0-or-later
// Register maps for every Bluetti model, loaded from the bluetti-registers
// release files embedded in this assembly (Data/bluetooth.json and
// Data/modbus-tcp.json, MIT, see Data/README.md). The Mac app generates
// Devices.swift from bluetti-bt-lib instead; RegisterMapTests keeps the two
// in step for the fields the app shows.

using System.Collections.Frozen;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bluetti.Core;

/// <summary>How the app talks to the station. Some content types decode differently per transport.</summary>
public enum Transport { Bluetooth, ModbusTcp }

/// <summary>One register field, as bluetti-registers describes it.</summary>
public sealed record FieldSpec
{
    [JsonPropertyName("name")] public required string Name { get; init; }
    [JsonPropertyName("address")] public required int Address { get; init; }
    /// <summary>bool, enum, serial, string, string_swapped, swstring, uint, int, uint16, int16, uint32, float32, version, version2.</summary>
    [JsonPropertyName("content")] public required string Content { get; init; }
    [JsonPropertyName("length")] public int? Length { get; init; }
    [JsonPropertyName("scale")] public double? Scale { get; init; }
    [JsonPropertyName("num_min")] public double? Min { get; init; }
    [JsonPropertyName("num_max")] public double? Max { get; init; }
    [JsonPropertyName("options")] public string? Options { get; init; }
    [JsonPropertyName("writeable")] public bool Writeable { get; init; }
    [JsonPropertyName("unit")] public string? Unit { get; init; }
    [JsonPropertyName("category")] public string? Category { get; init; }

    /// <summary>Number of 16-bit registers the field spans.</summary>
    public int Size => Content switch
    {
        "serial" => 4,
        "version" or "version2" or "uint32" or "float32" => 2,
        _ => Math.Max(1, Length ?? 1),
    };
}

public sealed record DeviceMap(string Model, Transport Transport, IReadOnlyList<FieldSpec> Fields)
{
    /// <summary>
    /// Bluetooth protocol version: 1 for the older layout (battery at register 43),
    /// 2 for the newer one (battery at 102). The JSON does not carry it; the Mac
    /// app's Devices.swift does, and RegisterMapTests checks this rule against it.
    /// </summary>
    public int ProtocolVersion => Field("b_soc_total")?.Address == 102 ? 2 : 1;

    public FieldSpec? Field(string name) => Fields.FirstOrDefault(f => f.Name == name);
}

public static class RegisterMaps
{
    sealed record DeviceJson(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("fields")] List<FieldSpec> Fields);

    public static FrozenDictionary<string, DeviceMap> For(Transport t) => t == Transport.Bluetooth ? Bluetooth : ModbusTcp;

    /// <summary>
    /// Corrections the bluetti-registers JSON does not carry yet. A field here
    /// replaces the JSON field of the same name, or is added if the JSON has none.
    /// </summary>
    public static readonly IReadOnlyDictionary<(Transport, string), FieldSpec[]> Overrides =
        new Dictionary<(Transport, string), FieldSpec[]>
        {
            // DC output switch: in bluetti-bt-lib (and so in Devices.swift) for the
            // AC200 family, checked on a real AC200PL (docs/DEVELOPMENT.md §3);
            // bluetti-registers 0.0.83 leaves it out.
            [(Transport.Bluetooth, "AC200PL")] = [DcSwitch, V1GridVoltage],
            [(Transport.Bluetooth, "AC200M")] = [DcSwitch, V1GridVoltage],
            // Grid voltage at 77 for the AC200 family: ExtraDevices.swift.
            [(Transport.Bluetooth, "AC200L")] = [V1GridVoltage],
            // Grid voltage over Wi-Fi: the newer models' maps have it at 50236 in 0.1 V;
            // the AC300 and AC500 maps leave it out. Tried as an optional read, so a
            // station that doesn't answer it is skipped from then on after one timeout.
            // An AC500 answers 0 there even on the grid (16 December 2026); Reading leaves that out.
            [(Transport.ModbusTcp, "AC300")] = [TcpGridVoltage],
            [(Transport.ModbusTcp, "AC500")] = [TcpGridVoltage],
        };

    static FieldSpec DcSwitch => new() { Name = "dc_o_switch", Address = 3008, Content = "bool", Writeable = true };

    static FieldSpec TcpGridVoltage => new() { Name = "g_1_i_v", Address = 50236, Content = "uint", Unit = "V", Scale = 0.1 };

    static FieldSpec V1GridVoltage => new() { Name = "ac_i_v", Address = 77, Content = "uint", Unit = "V", Scale = 0.1 };

    static FrozenDictionary<string, DeviceMap> Load(string file, Transport transport)
    {
        using var stream = typeof(RegisterMaps).Assembly.GetManifestResourceStream($"Bluetti.Core.Data.{file}")
            ?? throw new InvalidOperationException($"missing embedded register map {file}");
        var list = JsonSerializer.Deserialize<List<DeviceJson>>(stream)
            ?? throw new InvalidOperationException($"empty register map {file}");
        return list.ToFrozenDictionary(d => d.Name, d => new DeviceMap(d.Name, transport, Fix(transport, d.Name, d.Fields)));
    }

    static List<FieldSpec> Fix(Transport transport, string model, List<FieldSpec> fields)
    {
        var result = fields.Select(f => FixField(transport, model, f)).ToList();
        if (!Overrides.TryGetValue((transport, model), out var extra)) return result;
        foreach (var e in extra)
        {
            var i = result.FindIndex(f => f.Name == e.Name);
            if (i >= 0) result[i] = e; else result.Add(e);
        }
        return result;
    }

    /// <summary>Models whose Bluetooth grid voltage register is in whole volts (bluetti-bt-lib UIntField).</summary>
    static readonly HashSet<string> WholeVoltModels = ["AC60", "AC60P"];

    static FieldSpec FixField(Transport transport, string model, FieldSpec f)
    {
        // Grid voltage over Bluetooth is in 0.1 V on the other models bluetti-bt-lib
        // maps (DecimalField scale 1; 2290 = 229.0 V on a real AC200PL), but
        // bluetti-registers 0.0.83 gives no scale for ac_i_v.
        if (transport == Transport.Bluetooth && f.Name == "ac_i_v" && f.Scale is null && !WholeVoltModels.Contains(model))
            return f with { Scale = 0.1 };
        return f;
    }

    /// <summary>
    /// Value names for enum fields. The JSON names the enum but not its values.
    /// output_mode: bluetti-bt-lib's OutputMode (Devices.swift). inverter_status:
    /// bluetti-modbus's InverterStatus (MIT). Unknown values decode to nil.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<int, string>> Enums =
        new Dictionary<string, IReadOnlyDictionary<int, string>>
        {
            ["output_mode"] = new Dictionary<int, string>
            {
                [0] = "STOP", [1] = "INVERTER_OUTPUT", [2] = "BYPASS_OUTPUT_C", [3] = "BYPASS_OUTPUT_D", [4] = "LOAD_MATCHING",
            },
            ["inverter_status"] = new Dictionary<int, string>
            {
                [0] = "Stop", [1] = "OffGrid", [2] = "GridConnectedLoad", [3] = "GridConnectedOperation",
                [4] = "GridConnectedCharging", [5] = "GridConnectedDischarging", [6] = "InverterFault", [7] = "AbnormalOffGrid",
            },
        };

    // Declared last: static initializers run in source order, and Load needs Overrides.
    public static FrozenDictionary<string, DeviceMap> Bluetooth { get; } = Load("bluetooth.json", Transport.Bluetooth);
    public static FrozenDictionary<string, DeviceMap> ModbusTcp { get; } = Load("modbus-tcp.json", Transport.ModbusTcp);
}
