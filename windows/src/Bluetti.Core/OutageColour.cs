// SPDX-License-Identifier: GPL-2.0-or-later
// The two colours of outage-only mode's lightning bolt, kept in settings.json as
// "#RRGGBB" so they can also be typed there.

using System.Globalization;

namespace Bluetti.Core;

public static class OutageColour
{
    /// <summary>The crossed-out bolt, counting down to the next outage.</summary>
    public const string SoonDefault = "#FF180B";
    /// <summary>The plain bolt, counting down to the power coming back.</summary>
    public const string BackDefault = "#FF9624";

    /// <summary>"#FF180B" or "FF180B" as red, green and blue; null if it isn't a colour.</summary>
    public static (byte R, byte G, byte B)? Parse(string? text)
    {
        var t = text?.Trim().TrimStart('#');
        if (t is not { Length: 6 } || !uint.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return null;
        return ((byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    /// <summary>"#FF180B".</summary>
    public static string Text(byte r, byte g, byte b) => $"#{r:X2}{g:X2}{b:X2}";
}

/// <summary>
/// The schedule's colours, shared by the ring, the bars and the day list. Null keeps the
/// default: the theme's green with power, the secondary text colour for an outage, orange
/// (#FF9500) for a possible outage.
/// </summary>
public sealed record ScheduleColours(string? On = null, string? Off = null, string? Maybe = null);
