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
    /// <summary>An outage in the schedule, unless Settings has another colour for it.</summary>
    public const string OffDefault = "#595959";
    /// <summary>The schedule's power on, from 1.4 (the theme's green before).</summary>
    public const string OnDefault = "#4F9445";
    /// <summary>The schedule's possible outage, from 1.4 (orange, #FF9500, before).</summary>
    public const string MaybeDefault = "#C47300";
    /// <summary>Tomorrow's guessed outage hours, unless Settings has another colour for them.</summary>
    public const string GuessDefault = "#FF9624";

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
/// The schedule's colours, shared by the ring, the bars, the day list, the charts and the web page.
/// Null keeps the default: #FF9624 for tomorrow's guess. <see cref="AppSettings.ScheduleColours"/> fills in
/// #4F9445 for power on, #595959 for an outage and #C47300 for a possible outage.
/// </summary>
public sealed record ScheduleColours(string? On = null, string? Off = null, string? Maybe = null, string? Guess = null);
