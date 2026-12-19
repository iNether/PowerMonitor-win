// SPDX-License-Identifier: GPL-2.0-or-later
// What the tray icon, its tooltip and the taskbar strip show for a reading.
// Windows can't put text next to a tray icon the way the macOS menu bar does
// (the Mac shows "90%  +1797 −546 W"), so the same facts are split between a
// drawn icon (a battery coloured by charge, charging bolt), the tooltip and the optional strip.

namespace Bluetti.Core;

/// <summary>The colour band of the battery in the tray icon.</summary>
public enum ChargeLevel { Unknown, Low, Medium, High }

/// <summary>What the drawn tray icon shows: a battery filled to the charge, no numbers.</summary>
public sealed record TrayIconState(int? Percent, bool Charging, bool Stale)
{
    /// <summary>No reading yet, or the station is out of reach: an empty, dimmed outline.</summary>
    public static readonly TrayIconState Unknown = new(null, false, true);

    /// <summary>Below this the battery is red.</summary>
    public const int LowBelow = 20;
    /// <summary>Below this (and from <see cref="LowBelow"/>) it is yellow; from here on, green.</summary>
    public const int MediumBelow = 50;

    /// <summary>Red under 20%, yellow from 20% to 49%, green from 50%.</summary>
    public ChargeLevel Level => Percent switch
    {
        null => ChargeLevel.Unknown,
        < LowBelow => ChargeLevel.Low,
        < MediumBelow => ChargeLevel.Medium,
        _ => ChargeLevel.High,
    };
}

public static class TrayText
{
    /// <summary>Windows cuts a tray tooltip at 127 characters.</summary>
    public const int TooltipMax = 127;

    /// <summary>Charging means more power coming in than going out, by more than the idle threshold.</summary>
    public static TrayIconState Icon(Reading? r, bool connected)
    {
        if (r?.Soc is not { } soc) return TrayIconState.Unknown;
        var pct = (int)Math.Clamp(Math.Round(soc, MidpointRounding.AwayFromZero), 0, 100);
        return new TrayIconState(pct, r.TotalIn - r.TotalOut > PowerAverage.IdleWatts, !connected);
    }

    /// <summary>Between the numbers on the strip's first line: wider than one space, no dot.</summary>
    public const string StripGap = "   ";

    /// <summary>The taskbar strip: "62%   3:20" draining, "62%   ↑0:45" charging, or "62%".</summary>
    public static string Strip(Reading? r, Eta? eta)
    {
        if (r is null) return "—";
        var soc = r.Soc is { } s ? $"{s:0}%" : "?";
        return eta switch
        {
            Eta.ToEmpty e => $"{soc}{StripGap}{Format.Clock(e.Minutes)}",
            Eta.ToFull f => $"{soc}{StripGap}↑{Format.Clock(f.Minutes)}",
            _ => soc,
        };
    }

    /// <summary>
    /// The strip's second line: power in and out, "+1.4 kW  −317 W". With
    /// <paramref name="grid"/> (while charging from the grid) the grid voltage takes
    /// the place of power out: "+1.4 kW  229 V", the voltage last.
    /// </summary>
    public static string StripPower(Reading? r, string? grid = null) =>
        r is null ? grid ?? ""
        : grid is null ? $"+{Format.Power(r.TotalIn)}  −{Format.Power(r.TotalOut)}"
        : $"+{Format.Power(r.TotalIn)}  {grid}";

    /// <summary>
    /// The first line during a planned outage: the battery and its time left, then the
    /// countdown to the planned end of the outage, which the strip colours orange or red.
    /// </summary>
    public static string StripCountdown(string top, OutageCountdown c) => StripCountdown(top, c.Text);

    /// <summary>The first line with an outage timer after it: "80%   2:00   1:20".</summary>
    public static string StripCountdown(string top, string timer) => $"{top}{StripGap}{timer}";

    /// <summary>
    /// The grid voltage for the strip, "229 V", while the station charges from the grid
    /// (AC input above the idle threshold); null otherwise or when it isn't known.
    /// </summary>
    public static string? StripGrid(Reading? r) =>
        r is { GridVoltage: { } v, AcIn: > PowerAverage.IdleWatts } ? Format.Voltage(v) : null;

    /// <summary>
    /// The tooltip, three short lines: station and battery, power in and out,
    /// and the estimate or what's wrong. Kept under Windows' 127-character limit.
    /// </summary>
    public static string Tooltip(Reading? r, Eta? eta, string? problem, string? stationName = null, string? outage = null)
    {
        var lines = new List<string>();
        var name = stationName ?? r?.Model ?? Loc.T("Power station");
        lines.Add(r?.Soc is { } s ? $"{name} · {s:0}%" : name);
        if (r is not null)
            lines.Add(Loc.F("In {0} · Out {1}", Format.Power(r.TotalIn), Format.Power(r.TotalOut)));
        if (problem is not null)
            lines.Add(Loc.T(problem));
        else if (Format.Eta(eta) is { } e)
            lines.Add(char.ToUpper(e[0], Loc.Culture) + e[1..]);
        else if (r is null)
            lines.Add(Loc.T("Connecting..."));
        if (outage is not null)
            lines.Add(outage);
        var text = string.Join("\n", lines);
        return text.Length <= TooltipMax ? text : text[..(TooltipMax - 1)] + "…";
    }
}
