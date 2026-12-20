// SPDX-License-Identifier: GPL-2.0-or-later
// Text for values, as the Mac app shows them. Translated from the formatting
// functions in the Mac app's Station.swift. Words and units go through Loc;
// numbers keep the dot, as the Mac app's do.

using System.Globalization;

namespace Bluetti.Core;

public static partial class Format
{
    static readonly CultureInfo C = CultureInfo.InvariantCulture;

    /// <summary>"546 W", "1.8 kW", "12 kW", or "—" when unknown.</summary>
    public static string Power(double? w)
    {
        if (w is not { } v) return "—";
        if (Math.Abs(v) >= 1000) return (v / 1000).ToString(Math.Abs(v) >= 10000 ? "0" : "0.0", C) + " " + Loc.T("kW");
        return ((long)Math.Round(v, MidpointRounding.AwayFromZero)).ToString(C) + " " + Loc.T("W");
    }

    public static string Voltage(double v) => v.ToString("0", C) + " " + Loc.T("V");

    /// <summary>A battery pack's voltage, to a tenth: "53.2 V".</summary>
    public static string PackVoltage(double v) => v.ToString("0.0", C) + " " + Loc.T("V");

    /// <summary>"12.5 A".</summary>
    public static string Current(double a) => a.ToString("0.0", C) + " " + Loc.T("A");

    /// <summary>"45 min", "3 h", "3 h 20 min".</summary>
    public static string Minutes(int minutes)
    {
        if (minutes < 60) return Loc.F("{0} min", minutes);
        int h = minutes / 60, m = minutes % 60;
        return m > 0 ? Loc.F("{0} h {1} min", h, m) : Loc.F("{0} h", h);
    }

    /// <summary>
    /// How long ago the last reading came, beside Refresh: "12s ago", "3m ago", "2h ago";
    /// null for 10 seconds or less, when it's fresh and needs no word.
    /// </summary>
    public static string? Ago(TimeSpan age)
    {
        var s = (int)age.TotalSeconds;
        if (s <= 10) return null;
        if (s < 60) return Loc.F("{0}s ago", s);
        if (s < 3600) return Loc.F("{0}m ago", s / 60);
        return Loc.F("{0}h ago", s / 3600);
    }

    /// <summary>How long a connection usually takes, for the text shown while connecting.</summary>
    public static readonly TimeSpan ConnectEstimate = TimeSpan.FromSeconds(15);

    /// <summary>"Connecting... estimate: 12 seconds", counting down, then "Connecting... taking longer than usual".</summary>
    public static string Connecting(TimeSpan elapsed)
    {
        var left = (int)Math.Ceiling((ConnectEstimate - elapsed).TotalSeconds);
        if (left <= 0) return Loc.T("Connecting... taking longer than usual");
        return left == 1 ? Loc.T("Connecting... estimate: 1 second") : Loc.F("Connecting... estimate: {0} seconds", left);
    }

    /// <summary>Hours and minutes like a clock, "3:20", for the taskbar strip.</summary>
    public static string Clock(int minutes) => $"{minutes / 60}:{minutes % 60:00}";

    /// <summary>"empty in 3 h 20 min", "full in 45 min", "charged", or null.</summary>
    public static string? Eta(Eta? eta) => eta switch
    {
        Core.Eta.ToFull f => Loc.F("full in {0}", Minutes(f.Minutes)),
        Core.Eta.ToEmpty e => Loc.F("empty in {0}", Minutes(e.Minutes)),
        Core.Eta.Charged => Loc.T("charged"),
        _ => null,
    };

    /// <summary>Bluetooth AC output modes, as the Mac app names them.</summary>
    public static readonly IReadOnlyDictionary<string, string> AcModeNames = new Dictionary<string, string>
    {
        ["STOP"] = Loc.Key("Off"),
        ["INVERTER_OUTPUT"] = Loc.Key("Inverter (from battery)"),
        ["BYPASS_OUTPUT_C"] = Loc.Key("Grid passthrough"),
        ["BYPASS_OUTPUT_D"] = Loc.Key("Grid passthrough"),
        ["LOAD_MATCHING"] = Loc.Key("Load matching"),
    };

    public static string? AcMode(string? mode) =>
        mode is null ? null : AcModeNames.TryGetValue(mode, out var name) ? Loc.T(name) : mode;
    // Known connection errors and the few words for them beside Refresh. The whole
    // message stays in the tooltip.
    static readonly (string Contains, string Short)[] Problems =
    [
        ("encryption key exchange", Loc.Key("Bluetooth handshake timed out")),
        ("Service FF00 not found", Loc.Key("Station busy or out of reach")),
        ("Bluetooth service is missing", Loc.Key("Station busy or out of reach")),
        ("Bluetooth characteristics are missing", Loc.Key("Unknown Bluetooth layout")),
        ("No Bluetooth adapter", Loc.Key("No Bluetooth adapter")),
        ("Bluetooth is turned off", Loc.Key("Bluetooth is off")),
        ("does not support Bluetooth LE", Loc.Key("Adapter has no Bluetooth LE")),
        ("not found", Loc.Key("Station not found")),
        ("no answer from", Loc.Key("No answer over Wi-Fi")),
        ("timed out", Loc.Key("No answer from the station")),
        ("connection closed", Loc.Key("Station closed the connection")),
        ("refused", Loc.Key("Station refused the request")),
        ("Unsupported model", Loc.Key("Unsupported model")),
    ];

    /// <summary>
    /// An error short enough for the line beside Refresh: "Bluetooth handshake timed out"
    /// for the known ones, else its first sentence, which wraps to a second line when long
    /// and is cut only past 80 characters.
    /// </summary>
    public static string Problem(string message)
    {
        foreach (var (contains, text) in Problems)
            if (message.Contains(contains, StringComparison.OrdinalIgnoreCase)) return Loc.T(text);
        var first = Loc.T(message.Trim());
        var stop = first.IndexOf(". ", StringComparison.Ordinal);
        if (stop > 0) first = first[..stop];
        first = first.TrimEnd('.');
        if (first.Length > 80)
        {
            var space = first.LastIndexOf(' ', 79);
            first = first[..(space > 40 ? space : 79)] + "…";
        }
        return first.Length > 0 ? char.ToUpper(first[0], Loc.Culture) + first[1..] : first;
    }

    /// <summary>The whole error for the tooltip, one sentence a line.</summary>
    public static string ProblemLines(string message)
    {
        var text = Loc.T(message.Trim());
        text = SentenceBreak().Replace(text, "\n");
        return text.Length > 0 ? char.ToUpper(text[0], Loc.Culture) + text[1..] : text;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<=[.!?;])\s+(?=\S)")]
    private static partial System.Text.RegularExpressions.Regex SentenceBreak();
}
