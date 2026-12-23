// SPDX-License-Identifier: GPL-2.0-or-later
// The rows under the battery in the window, as label and value: what comes in and goes
// out, the grid, the outputs. Shared by the window and the web page (1.4), so both say
// the same thing in the same words.

namespace Bluetti.Core;

/// <param name="Level">The grid voltage's colour: normal, or yellow or red outside the limits in Settings.</param>
/// <param name="Output">The output this row switches, if it is an output's row.</param>
/// <param name="On">The output's state, null when the station doesn't send it.</param>
/// <param name="CanSwitch">The station sends the state and the model can switch it.</param>
public sealed record WindowRow(string Label, string Value, VoltageLevel Level = VoltageLevel.Normal, Output? Output = null, bool? On = null, bool CanSwitch = false);

public static class WindowRows
{
    /// <summary>Shown where the device sends no value.</summary>
    public const string NoData = "--";

    public static string Watts(double? w) => w is null ? NoData : Format.Power(w);

    public static string OnOff(bool? on) => on switch { true => Loc.T("On"), false => Loc.T("Off"), null => NoData };

    /// <summary>The rows for a reading: a home inverter's, a battery's own BMS's, or a power station's.</summary>
    public static List<WindowRow> For(Reading r, GridRange range) =>
        r.IsInverter ? Inverter(r, range) : r.IsBattery ? Battery(r) : Station(r, range);

    static List<WindowRow> Station(Reading r, GridRange range)
    {
        // "--" means the station sent no value. Whatever it does send is shown, so a
        // newer firmware or another model that sends more fills these in by itself.
        var rows = new List<WindowRow>
        {
            new(Loc.T("Input"), $"{Watts(r.TotalIn)}   ({Loc.F("AC {0}, DC {1}", Watts(r.AcIn), Watts(r.DcIn))})"),
            new(Loc.T("Output"), $"{Watts(r.TotalOut)}   ({Loc.F("AC {0}, DC {1}", Watts(r.AcOut), Watts(r.DcOut))})"),
        };
        // No row at all when the station is on the grid but reports 0 V (an AC500 over Wi-Fi).
        if (!r.GridVoltageHidden)
            rows.Add(new(Loc.T("Grid"), r.GridVoltage is { } v ? Format.Voltage(v) : NoData, Level(r, range)));
        var mode = Format.AcMode(r.AcMode);
        rows.Add(new(Loc.T("AC output"), OnOff(r.AcOn) + (mode is { } m ? $", {m}" : ""), Output: Output.Ac, On: r.AcOn, CanSwitch: r.CanSwitch.Contains(Output.Ac)));
        rows.Add(new(Loc.T("DC output"), OnOff(r.DcOn), Output: Output.Dc, On: r.DcOn, CanSwitch: r.CanSwitch.Contains(Output.Dc)));
        return rows;
    }

    /// <summary>
    /// A home inverter: where the power comes from and goes, as its own app shows it. It has
    /// no outputs to switch, and the app only reads it.
    /// </summary>
    static List<WindowRow> Inverter(Reading r, GridRange range)
    {
        var flow = r.GridWatts switch
        {
            > PowerAverage.IdleWatts and var w => Loc.F("buying {0}", Format.Power(w)),
            < -PowerAverage.IdleWatts and var w => Loc.F("selling {0}", Format.Power(-w)),
            null => null,
            _ => Loc.T("idle"),
        };
        var volts = r.GridVoltage is { } v ? Format.Voltage(v) : null;
        return
        [
            new(Loc.T("Solar"), Watts(r.DcIn)),
            new(Loc.T("Grid"), volts is null && flow is null ? NoData : string.Join(", ", new[] { volts, flow }.Where(x => x is not null)), Level(r, range)),
            new(Loc.T("Home"), Watts(r.AcOut)),
            new(Loc.T("Battery"), BatteryFlow(r)),
        ];
    }

    /// <summary>A battery's own BMS: which way the power flows, and the pack's voltage and current.</summary>
    static List<WindowRow> Battery(Reading r) =>
    [
        new(Loc.T("Battery"), BatteryFlow(r)),
        new(Loc.T("Voltage"), r.BatteryVolts is { } v ? Format.PackVoltage(v) : NoData),
        new(Loc.T("Current"), r.BatteryAmps is { } a ? Format.Current(a) : NoData),
    ];

    static string BatteryFlow(Reading r) => r.BatteryWatts switch
    {
        > PowerAverage.IdleWatts and var w => Loc.F("charging {0}", Format.Power(w)),
        < -PowerAverage.IdleWatts and var w => Loc.F("discharging {0}", Format.Power(-w)),
        null => NoData,
        _ => Loc.T("idle"),
    };

    static VoltageLevel Level(Reading r, GridRange range) => r.GridVoltage is { } gv ? range.Level(gv) : VoltageLevel.Normal;

    /// <summary>
    /// What turning an output off asks first, as in the window: a title and what loses power, or null
    /// when nothing is plugged in (the station says it gives nothing).
    /// </summary>
    public static (string Title, string Text)? OffQuestion(Reading? r, Output output)
    {
        var watts = output == Output.Ac ? r?.AcOut : r?.DcOut;
        if (watts is { } w && w < 1) return null;
        var now = Watts(watts);
        return output == Output.Ac
            ? (Loc.T("Turn off AC output?"), Loc.F("Everything plugged into the AC sockets loses power (now {0}).", now))
            : (Loc.T("Turn off DC output?"), Loc.F("Everything plugged into the 12 V and USB ports loses power (now {0}).", now));
    }
}
