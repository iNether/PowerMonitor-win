// SPDX-License-Identifier: GPL-2.0-or-later
// Keeps the embedded bluetti-registers maps in step with the Mac app's
// Devices.swift (generated from bluetti-bt-lib, kept in Spec/) for every
// field the app shows. A difference fails here unless it is listed below.

using System.Text.RegularExpressions;
using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class RegisterMapTests
{
    /// <summary>Devices.swift field names to bluetti-registers names.</summary>
    static readonly Dictionary<string, string> SwiftToJson = new()
    {
        ["dc_input_power"] = "dc_i_p_total", ["ac_input_power"] = "ac_i_p_total",
        ["ac_output_power"] = "ac_o_p_total", ["dc_output_power"] = "dc_o_p_total",
        ["total_battery_percent"] = "b_soc_total", ["ac_output_mode"] = "ac_o_mode",
        ["ac_input_voltage"] = "ac_i_v", ["grid_p1_voltage"] = "ac_i_v",
        ["ctrl_ac"] = "ac_o_switch", ["ctrl_dc"] = "dc_o_switch",
        ["ac_output_on"] = "ac_o_switch", ["dc_output_on"] = "dc_o_switch",
        ["device_type"] = "d_inverter_type",
    };

    /// <summary>
    /// Known gaps in bluetti-registers 0.0.83 against bluetti-bt-lib 0.1.8. None
    /// affects the AC300. Fill them with an override in RegisterMaps before the app
    /// supports these models over Bluetooth.
    /// </summary>
    static readonly HashSet<string> KnownGaps =
    [
        "EL10", "PR100V2", // models missing from the JSON
        "AC2A ac_output_on", "AC2A dc_output_on",
        "AC2P ac_output_on", "AC2P dc_output_on", "AC2P ctrl_ac", "AC2P ctrl_dc",
        "EL100V2 ctrl_ac", "EL100V2 ctrl_dc",
        "EP600 grid_p1_voltage", "EP760 grid_p1_voltage", "EP2000 grid_p1_voltage",
        "EP760 ctrl_ac",
    ];

    static string RepoFile(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, relative);
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException($"{relative} not found above {AppContext.BaseDirectory}");
    }

    sealed record SwiftField(string Name, string Type, int Addr, int Size, double? Scale);

    static Dictionary<string, (int Version, List<SwiftField> Fields)> SwiftDevices()
    {
        var src = File.ReadAllText(RepoFile("tests/Bluetti.Core.Tests/Spec/Devices.swift"));
        var result = new Dictionary<string, (int, List<SwiftField>)>();
        foreach (Match m in Regex.Matches(src, @"""([^""]+)"": DeviceSpec\(protocolVersion: (\d), fields: \[(.*?)\]\)", RegexOptions.Singleline))
        {
            var fields = Regex.Matches(m.Groups[3].Value, @"Field\(name: ""(\w+)"", type: \.(\w+), addr: (\d+), size: (\d+)(.*?)\)")
                .Select(f => new SwiftField(f.Groups[1].Value, f.Groups[2].Value, int.Parse(f.Groups[3].Value), int.Parse(f.Groups[4].Value),
                    Regex.IsMatch(f.Groups[5].Value, @"mul: 0\.1|scale: 1\b") ? 0.1 : null))
                .ToList();
            result[m.Groups[1].Value] = (int.Parse(m.Groups[2].Value), fields);
        }
        return result;
    }

    [Fact]
    public void MatchesDevicesSwift()
    {
        var swift = SwiftDevices();
        Assert.Equal(29, swift.Count);
        var problems = new List<string>();
        foreach (var (model, (version, fields)) in swift)
        {
            if (!RegisterMaps.Bluetooth.TryGetValue(model, out var map))
            {
                if (!KnownGaps.Contains(model)) problems.Add($"{model}: missing");
                continue;
            }
            if (map.ProtocolVersion != version) problems.Add($"{model}: protocol V{map.ProtocolVersion}, Swift V{version}");
            foreach (var f in fields)
            {
                var j = map.Field(SwiftToJson[f.Name]);
                if (j is null)
                {
                    if (!KnownGaps.Contains($"{model} {f.Name}")) problems.Add($"{model} {f.Name}: missing");
                    continue;
                }
                if (KnownGaps.Contains($"{model} {f.Name}")) problems.Add($"{model} {f.Name}: no longer a gap, remove it from KnownGaps");
                if (j.Address != f.Addr) problems.Add($"{model} {f.Name}: address {j.Address}, Swift {f.Addr}");
                if (j.Size != f.Size) problems.Add($"{model} {f.Name}: size {j.Size}, Swift {f.Size}");
                if (j.Scale != f.Scale) problems.Add($"{model} {f.Name}: scale {j.Scale}, Swift {f.Scale}");
                if (f.Type == "toggle" && !(j.Content == "bool" && j.Writeable)) problems.Add($"{model} {f.Name}: not a switch");
            }
        }
        Assert.Empty(problems);
    }

    [Fact]
    public void EveryContentTypeIsKnown()
    {
        string[] known = ["bool", "enum", "serial", "string", "string_swapped", "swstring", "uint", "int",
            "uint16", "int16", "uint32", "float32", "version", "version2"];
        var used = RegisterMaps.Bluetooth.Values.Concat(RegisterMaps.ModbusTcp.Values)
            .SelectMany(d => d.Fields).Select(f => f.Content).Distinct();
        Assert.Empty(used.Except(known));
    }

    [Fact]
    public void AppEnumsHaveNames()
    {
        foreach (var map in RegisterMaps.Bluetooth.Values.Concat(RegisterMaps.ModbusTcp.Values))
            foreach (var name in new[] { AppFields.AcMode, AppFields.InverterStatus })
                if (map.Field(name) is { Options: { } options })
                    Assert.True(RegisterMaps.Enums.ContainsKey(options), $"{map.Model} {name}: no names for {options}");
    }

    [Fact]
    public void Ac300WifiMap()
    {
        // The registers the plan lists for the AC300 over Wi-Fi (bluetti-modbus 0.76.0).
        var m = RegisterMaps.ModbusTcp["AC300"];
        Assert.Equal(51004, m.Field("b_soc_total")!.Address);
        Assert.Equal(50002, m.Field("ac_o_p_total")!.Address);
        Assert.Equal(50004, m.Field("pv_i_p_total")!.Address);
        Assert.Equal(50006, m.Field("g_i_p_total")!.Address);
        Assert.Equal("int16", m.Field("g_i_p_total")!.Content);
        Assert.Equal(57001, m.Field("ac_o_switch")!.Address);
        Assert.Equal(57005, m.Field("dc_o_switch")!.Address);
        Assert.Equal(0.01, m.Field("g_i_f")!.Scale);
        Assert.Null(m.Field("dc_o_p_total")); // DC/USB output is Bluetooth only
    }
}
