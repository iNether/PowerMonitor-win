// SPDX-License-Identifier: GPL-2.0-or-later
// Draws the tray icon: a battery outline filled as far as the charge, green from
// 50%, yellow from 20%, red below, with a bolt while charging. No numbers: the
// percentage is in the tooltip, the flyout and the taskbar text.

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Bluetti.Core;
using Microsoft.Win32;

namespace PowerMonitor;

static class IconArt
{
    /// <summary>True when the taskbar is light, so the icon draws in black instead of white.</summary>
    public static bool LightTaskbar()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int v && v != 0;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>Returns an HICON the caller owns (TrayIcon destroys it when replaced).</summary>
    /// <param name="verdict">
    /// Ukrainian build: during a planned outage, or in the hour before one, the fill takes
    /// the forecast's colour (enough, tight, short) instead of the charge's, as in the Mac app.
    /// </param>
    public static IntPtr Draw(TrayIconState state, int size, bool light, OutageVerdict? verdict = null)
    {
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            var alpha = state.Stale ? 120 : 255;
            var ink = light ? Color.FromArgb(alpha, 0, 0, 0) : Color.FromArgb(alpha, 255, 255, 255);

            // A battery lying on its side, like the one in Windows' quick settings, in
            // whole pixels so the outline stays sharp at 16 pixels.
            var pen = Math.Max(1, (int)Math.Round(size / 16.0));
            var gap = pen;
            var nubW = Math.Max(1, (int)Math.Round(size * 0.12));
            var bodyW = size - nubW;
            var bodyH = Math.Max(6, (int)Math.Round(size * 0.6));
            var top = (size - bodyH) / 2;
            var nubH = Math.Max(2, (int)Math.Round(bodyH * 0.45));

            using (var outline = new SolidBrush(ink))
            {
                g.FillRectangle(outline, 0, top, bodyW, pen);                 // top
                g.FillRectangle(outline, 0, top + bodyH - pen, bodyW, pen);   // bottom
                g.FillRectangle(outline, 0, top, pen, bodyH);                 // left
                g.FillRectangle(outline, bodyW - pen, top, pen, bodyH);       // right
                g.FillRectangle(outline, bodyW, top + (bodyH - nubH) / 2, nubW, nubH);
            }

            // The fill, as wide as the charge, in the charge's colour.
            if (state.Percent is { } pct)
            {
                var inset = pen + gap;
                var innerW = bodyW - 2 * inset;
                var innerH = bodyH - 2 * inset;
                var fillW = pct <= 0 ? 0 : Math.Max(1, (int)Math.Round(innerW * pct / 100.0));
                if (fillW > 0 && innerH > 0)
                {
                    using var fill = new SolidBrush(Color.FromArgb(alpha, LevelColor(verdict switch
                    {
                        OutageVerdict.Short => ChargeLevel.Low,
                        OutageVerdict.Tight => ChargeLevel.Medium,
                        OutageVerdict.Enough => ChargeLevel.High,
                        _ => state.Level,
                    }, light)));
                    g.FillRectangle(fill, inset, top + inset, fillW, innerH);
                }
            }

            if (state.Charging)
            {
                // A bolt across the middle, edged in the taskbar's colour so it reads over the fill.
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float cx = bodyW / 2f, cy = size / 2f, h = bodyH + 2f * pen, w = h * 0.55f;
                PointF[] bolt =
                [
                    new(cx + w * 0.15f, cy - h / 2), new(cx - w * 0.45f, cy + h * 0.06f), new(cx - w * 0.02f, cy + h * 0.06f),
                    new(cx - w * 0.15f, cy + h / 2), new(cx + w * 0.45f, cy - h * 0.06f), new(cx + w * 0.02f, cy - h * 0.06f),
                ];
                var edge = light ? Color.FromArgb(alpha, 255, 255, 255) : Color.FromArgb(alpha, 32, 32, 32);
                using var edgePen = new Pen(edge, pen) { LineJoin = LineJoin.Round };
                using var boltBrush = new SolidBrush(ink);
                g.DrawPolygon(edgePen, bolt);
                g.FillPolygon(boltBrush, bolt);
            }
        }
        return bmp.GetHicon();
    }

    /// <summary>
    /// Outage-only mode's tray icon: a lightning bolt, crossed out while counting to the
    /// next outage, plain while counting to power back, in <paramref name="colour"/> or,
    /// when that's null, the taskbar's ink. Returns an HICON the caller owns.
    /// </summary>
    public static IntPtr DrawBolt(int size, bool light, bool crossed, (byte R, byte G, byte B)? colour)
    {
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var ink = colour is { } c ? Color.FromArgb(c.R, c.G, c.B) : light ? Color.Black : Color.White;
            float h = size * 0.94f, w = h * 0.6f, l = (size - w) / 2, t = (size - h) / 2;
            PointF At(float x, float y) => new(l + x * w, t + y * h);
            using (var fill = new SolidBrush(ink))
                g.FillPolygon(fill, [At(0.62f, 0), At(0.08f, 0.58f), At(0.45f, 0.58f), At(0.36f, 1), At(0.92f, 0.40f), At(0.55f, 0.40f)]);
            if (crossed)
            {
                // A gap cleared round the slash, then the slash, as Windows crosses out icons.
                PointF a = new(size * 0.1f, size * 0.1f), b = new(size * 0.9f, size * 0.9f);
                var stroke = Math.Max(1.5f, size / 12f);
                g.CompositingMode = CompositingMode.SourceCopy;
                using (var gap = new Pen(Color.Transparent, stroke * 2.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawLine(gap, a, b);
                g.CompositingMode = CompositingMode.SourceOver;
                using var slash = new Pen(ink, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(slash, a, b);
            }
        }
        return bmp.GetHicon();
    }

    /// <summary>Windows 11's success, caution and critical colours, in the taskbar's light or dark tone.</summary>
    static Color LevelColor(ChargeLevel level, bool light) => level switch
    {
        ChargeLevel.Low => light ? Color.FromArgb(0xC4, 0x2B, 0x1C) : Color.FromArgb(0xFF, 0x99, 0xA4),
        ChargeLevel.Medium => light ? Color.FromArgb(0x9D, 0x5D, 0x00) : Color.FromArgb(0xFC, 0xE1, 0x00),
        _ => light ? Color.FromArgb(0x0F, 0x7B, 0x0F) : Color.FromArgb(0x6C, 0xCB, 0x5F),
    };
}
