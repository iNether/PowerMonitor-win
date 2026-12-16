// SPDX-License-Identifier: GPL-2.0-or-later
// Text for values, as the Mac app shows them. Translated from the formatting
// functions in Sources/BluettiCore/Station.swift. English only for now; the
// translations come with the UI (milestone 7).

using System.Globalization;

namespace Bluetti.Core;

public static class Format
{
    static readonly CultureInfo C = CultureInfo.InvariantCulture;

    /// <summary>"546 W", "1.8 kW", "12 kW", or "—" when unknown.</summary>
    public static string Power(double? w)
    {
        if (w is not { } v) return "—";
        if (Math.Abs(v) >= 1000) return (v / 1000).ToString(Math.Abs(v) >= 10000 ? "0" : "0.0", C) + " kW";
        return ((long)Math.Round(v, MidpointRounding.AwayFromZero)).ToString(C) + " W";
    }

    public static string Voltage(double v) => v.ToString("0", C) + " V";

    /// <summary>"45 min", "3 h", "3 h 20 min".</summary>
    public static string Minutes(int minutes)
    {
        if (minutes < 60) return $"{minutes} min";
        int h = minutes / 60, m = minutes % 60;
        return m > 0 ? $"{h} h {m} min" : $"{h} h";
    }

    /// <summary>
    /// How long ago the last reading came, beside Refresh: "12s ago", "3m ago", "2h ago";
    /// null for 10 seconds or less, when it's fresh and needs no word.
    /// </summary>
    public static string? Ago(TimeSpan age)
    {
        var s = (int)age.TotalSeconds;
        if (s <= 10) return null;
        if (s < 60) return $"{s}s ago";
        if (s < 3600) return $"{s / 60}m ago";
        return $"{s / 3600}h ago";
    }

    /// <summary>How long a connection usually takes, for the text shown while connecting.</summary>
    public static readonly TimeSpan ConnectEstimate = TimeSpan.FromSeconds(15);

    /// <summary>"Connecting... estimate: 12 seconds", counting down, then "Connecting... taking longer than usual".</summary>
    public static string Connecting(TimeSpan elapsed)
    {
        var left = (int)Math.Ceiling((ConnectEstimate - elapsed).TotalSeconds);
        if (left <= 0) return "Connecting... taking longer than usual";
        return $"Connecting... estimate: {left} {(left == 1 ? "second" : "seconds")}";
    }

    /// <summary>Hours and minutes like a clock, "3:20", for the taskbar strip.</summary>
    public static string Clock(int minutes) => $"{minutes / 60}:{minutes % 60:00}";

    /// <summary>"empty in 3 h 20 min", "full in 45 min", "charged", or null.</summary>
    public static string? Eta(Eta? eta) => eta switch
    {
        Core.Eta.ToFull f => $"full in {Minutes(f.Minutes)}",
        Core.Eta.ToEmpty e => $"empty in {Minutes(e.Minutes)}",
        Core.Eta.Charged => "charged",
        _ => null,
    };

    /// <summary>Bluetooth AC output modes, as the Mac app names them.</summary>
    public static readonly IReadOnlyDictionary<string, string> AcModeNames = new Dictionary<string, string>
    {
        ["STOP"] = "Off",
        ["INVERTER_OUTPUT"] = "Inverter (from battery)",
        ["BYPASS_OUTPUT_C"] = "Grid passthrough",
        ["BYPASS_OUTPUT_D"] = "Grid passthrough",
        ["LOAD_MATCHING"] = "Load matching",
    };

    public static string? AcMode(string? mode) =>
        mode is null ? null : AcModeNames.TryGetValue(mode, out var name) ? name : mode;
    // Known connection errors and the few words for them beside Refresh. The whole
    // message stays in the tooltip.
    static readonly (string Contains, string Short)[] Problems =
    [
        ("encryption key exchange", "Bluetooth handshake timed out"),
        ("Service FF00 not found", "Station busy or out of reach"),
        ("No Bluetooth adapter", "No Bluetooth adapter"),
        ("Bluetooth is turned off", "Bluetooth is off"),
        ("does not support Bluetooth LE", "Adapter has no Bluetooth LE"),
        ("not found", "Station not found"),
        ("no answer from", "No answer over Wi-Fi"),
        ("timed out", "No answer from the station"),
        ("connection closed", "Station closed the connection"),
        ("refused", "Station refused the request"),
        ("Unsupported model", "Unsupported model"),
    ];

    /// <summary>
    /// An error short enough for the line beside Refresh: "Bluetooth handshake timed out"
    /// for the known ones, else its first sentence cut to about 40 characters.
    /// </summary>
    public static string Problem(string message)
    {
        foreach (var (contains, text) in Problems)
            if (message.Contains(contains, StringComparison.OrdinalIgnoreCase)) return text;
        var first = message.Trim();
        var stop = first.IndexOf(". ", StringComparison.Ordinal);
        if (stop > 0) first = first[..stop];
        first = first.TrimEnd('.');
        if (first.Length > 40)
        {
            var space = first.LastIndexOf(' ', 39);
            first = first[..(space > 20 ? space : 39)] + "…";
        }
        return first.Length > 0 ? char.ToUpperInvariant(first[0]) + first[1..] : first;
    }
}
