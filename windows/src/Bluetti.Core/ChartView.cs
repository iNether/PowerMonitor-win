// SPDX-License-Identifier: GPL-2.0-or-later
// The span the full history window shows, and how it moves: drag across the chart
// to zoom into that stretch, the mouse wheel to zoom in or out around the pointer,
// Shift with the wheel (or a sideways wheel) to move along, and buttons for the last
// 15 minutes, 3 hours, 24 hours, 7 days, 30 days, a year or everything kept. The window keeps following new
// readings while its right edge is at now.

namespace Bluetti.Core;

/// <param name="From">Left edge, Unix seconds.</param>
/// <param name="To">Right edge, Unix seconds.</param>
public readonly record struct ChartView(double From, double To)
{
    /// <summary>The narrowest span a zoom goes to: 2 minutes.</summary>
    public const double MinSpan = 120;
    /// <summary>Each wheel notch zooms by this much.</summary>
    public const double WheelFactor = 1.25;
    /// <summary>The window's buttons: 15 minutes, 3 hours, 24 hours, 7 days, 30 days, a year (each shown once there's more history than that).</summary>
    public static readonly double[] Spans = [15 * 60, 3 * 3600, 24 * 3600, 7 * 86400, 30 * 86400, 365 * 86400];

    /// <summary>A button's label: "15 min", "3 h", "24 h", "7 d", "30 d", "1 y".</summary>
    public static string Label(double seconds) =>
        seconds < 3600 ? Loc.F("{0} min", Math.Round(seconds / 60))
        : seconds < 2 * 86400 ? Loc.F("{0} h", Math.Round(seconds / 3600))
        : seconds < 365 * 86400 ? Loc.F("{0} d", Math.Round(seconds / 86400))
        : Loc.F("{0} y", Math.Round(seconds / (365 * 86400)));

    public double Span => To - From;

    /// <summary>The right edge is at now (within a few seconds), so new readings move it along.</summary>
    public bool Follows(double now) => now - To <= Math.Max(5, Span * 0.002);

    /// <summary>The last <paramref name="span"/> seconds up to now, no further back than <paramref name="earliest"/>.</summary>
    public static ChartView Last(double span, double now, double earliest) =>
        new ChartView(now - span, now).Clamp(earliest, now);

    /// <summary>Keeps the view between the oldest reading kept and now, and no narrower than <see cref="MinSpan"/>.</summary>
    public ChartView Clamp(double earliest, double now)
    {
        var lo = Math.Min(earliest, now - MinSpan);
        var span = Math.Clamp(Span, MinSpan, now - lo);
        var from = Math.Clamp(From, lo, now - span);
        return new ChartView(from, from + span);
    }

    /// <summary>Zooms around <paramref name="at"/>, which stays where it is: a factor above 1 zooms out.</summary>
    public ChartView Zoom(double at, double factor, double earliest, double now)
    {
        at = Math.Clamp(at, From, To);
        return new ChartView(at - (at - From) * factor, at + (To - at) * factor).Clamp(earliest, now);
    }

    /// <summary>Moves along by a share of the span: positive is later.</summary>
    public ChartView Pan(double share, double earliest, double now)
    {
        var by = Span * share;
        return new ChartView(From + by, To + by).Clamp(earliest, now);
    }

    /// <summary>The stretch dragged across, from one time to the other in either order.</summary>
    public static ChartView Between(double a, double b, double earliest, double now) =>
        new ChartView(Math.Min(a, b), Math.Max(a, b)).Clamp(earliest, now);

    /// <summary>The points inside the view, with one on each side so the lines reach the edges.</summary>
    public List<HistoryPoint> Inside(IReadOnlyList<HistoryPoint> points)
    {
        var output = new List<HistoryPoint>();
        for (var i = 0; i < points.Count; i++)
        {
            var t = points[i].T;
            if (t >= From && t <= To
                || t < From && i + 1 < points.Count && points[i + 1].T >= From
                || t > To && i > 0 && points[i - 1].T <= To)
                output.Add(points[i]);
        }
        return output;
    }
}
