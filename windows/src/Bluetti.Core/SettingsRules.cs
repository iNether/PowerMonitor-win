// SPDX-License-Identifier: GPL-2.0-or-later
// Checks for what the Settings window lets the user type.

using System.Net;
using System.Text.RegularExpressions;

namespace Bluetti.Core;

public static partial class SettingsRules
{
    /// <summary>Models whose battery is counted in 3072 Wh packs (B300/B300S).</summary>
    public static bool HasPacks(string model) => model is "AC300" or "AC500";

    /// <summary>null if <paramref name="host"/> is an IP address or host name, otherwise what's wrong.</summary>
    public static string? CheckHost(string host)
    {
        host = host.Trim();
        if (host.Length == 0) return Loc.T("Enter the station's IP address, such as 192.168.1.20.");
        if (IPAddress.TryParse(host, out var ip))
            return host.Contains('.') && host.Split('.').Length != 4 && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                ? Loc.F("\"{0}\" isn't a full IP address; it needs four numbers, such as 192.168.1.20.", host)
                : null;
        return HostName().IsMatch(host) && !host.All(c => char.IsDigit(c) || c == '.')
            ? null
            : Loc.F("\"{0}\" isn't an IP address or host name.", host);
    }

    /// <summary>The COM port, written as Windows writes it, or what's wrong with what was typed.</summary>
    public static (string? Port, string? Error) CheckSerialPort(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return (null, Loc.T("Enter the COM port the cable is on, such as COM3."));
        return Inverters.SerialPortStream.IsPortName(text)
            ? (text.ToUpperInvariant(), null)
            : (null, Loc.F("\"{0}\" isn't a COM port; it's COM and a number, such as COM3.", text));
    }

    /// <summary>The logger serial number, or what's wrong with what was typed.</summary>
    public static (uint? Serial, string? Error) CheckLoggerSerial(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return (null, Loc.T("Enter the logger's serial number, from the sticker on the Wi-Fi stick."));
        return uint.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0
            ? (n, null)
            : (null, Loc.F("\"{0}\" isn't a logger serial number; it's digits only, such as 2700000001.", text));
    }

    [GeneratedRegex(@"^(?=.{1,253}$)([A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)(\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*\.?$")]
    private static partial Regex HostName();
}
