// SPDX-License-Identifier: GPL-2.0-or-later
// What the tray icon, its tooltip and the taskbar strip show for a reading.
// Windows can't put text next to a tray icon the way the macOS menu bar does
// (the Mac shows "90%  +1797 −546 W"), so the same facts are split between a
// drawn icon (percentage, charging bolt), the tooltip and the optional strip.

namespace Bluetti.Core;

/// <summary>What the drawn tray icon shows.</summary>
public sealed record TrayIconState(int? Percent, bool Charging, bool Stale)
{
    /// <summary>No reading yet, or the station is out of reach: an outline with "?".</summary>
    public static readonly TrayIconState Unknown = new(null, false, true);

    /// <summary>The number drawn inside the battery: "62", "100", or "?".</summary>
    public string Text => Percent is { } p ? p.ToString(System.Globalization.CultureInfo.InvariantCulture) : "?";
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

    /// <summary>The taskbar strip: "62% · 3:20" draining, "62% · ↑0:45" charging, or "62%".</summary>
    public static string Strip(Reading? r, Eta? eta)
    {
        if (r is null) return "—";
        var soc = r.Soc is { } s ? $"{s:0}%" : "?";
        return eta switch
        {
            Eta.ToEmpty e => $"{soc} · {Format.Clock(e.Minutes)}",
            Eta.ToFull f => $"{soc} · ↑{Format.Clock(f.Minutes)}",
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
    /// The grid voltage for the strip, "229 V", while the station charges from the grid
    /// (AC input above the idle threshold); null otherwise or when it isn't known.
    /// </summary>
    public static string? StripGrid(Reading? r) =>
        r is { GridVoltage: { } v, AcIn: > PowerAverage.IdleWatts } ? Format.Voltage(v) : null;

    /// <summary>
    /// The tooltip, three short lines: station and battery, power in and out,
    /// and the estimate or what's wrong. Kept under Windows' 127-character limit.
    /// </summary>
    public static string Tooltip(Reading? r, Eta? eta, string? problem, string? stationName = null)
    {
        var lines = new List<string>();
        var name = stationName ?? r?.Model ?? "Charging station";
        lines.Add(r?.Soc is { } s ? $"{name} · {s:0}%" : name);
        if (r is not null)
            lines.Add($"In {Format.Power(r.TotalIn)} · Out {Format.Power(r.TotalOut)}");
        if (problem is not null)
            lines.Add(problem);
        else if (Format.Eta(eta) is { } e)
            lines.Add(char.ToUpperInvariant(e[0]) + e[1..]);
        else if (r is null)
            lines.Add("Connecting...");
        var text = string.Join("\n", lines);
        return text.Length <= TooltipMax ? text : text[..(TooltipMax - 1)] + "…";
    }
}
