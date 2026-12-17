// SPDX-License-Identifier: GPL-2.0-or-later
// Timing for the window's open and close, like the taskbar's own flyouts (the hidden
// icons, the input language): a short slide from the taskbar edge with a fade.

namespace Bluetti.Core;

public static class Motion
{
    /// <summary>Open: Windows' normal control animation, 250 ms, slowing to a stop.</summary>
    public const double OpenMs = 250;
    /// <summary>Close: Windows' fast control animation, 167 ms, speeding up as it goes.</summary>
    public const double CloseMs = 167;
    /// <summary>How far the window slides, in DIPs.</summary>
    public const double SlideDip = 40;

    /// <summary>Open curve: Fluent's fast-out, slow-in (cubic-bezier 0, 0, 0, 1).</summary>
    public static double Decelerate(double t) => CubicBezier(0, 0, 0, 1, t);

    /// <summary>Close curve: slow at first, fast at the end (cubic-bezier 0.7, 0, 1, 0.5).</summary>
    public static double Accelerate(double t) => CubicBezier(0.7, 0, 1, 0.5, t);

    /// <summary>A CSS-style cubic-bezier easing from (0,0) to (1,1): the curve's y at x = t.</summary>
    public static double CubicBezier(double x1, double y1, double x2, double y2, double t)
    {
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        static double At(double a, double b, double s) => 3 * a * (1 - s) * (1 - s) * s + 3 * b * (1 - s) * s * s + s * s * s;
        // x(s) only grows, so halving the interval finds s for this x.
        double lo = 0, hi = 1, s = t;
        for (var i = 0; i < 40; i++)
        {
            s = (lo + hi) / 2;
            if (At(x1, x2, s) < t) lo = s; else hi = s;
        }
        return At(y1, y2, s);
    }
}
