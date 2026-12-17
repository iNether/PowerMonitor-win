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
                // Windows' LightningBolt glyph across the middle, the same bolt as on the taskbar,
                // edged in the taskbar's colour so it reads over the fill.
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var edge = light ? Color.FromArgb(alpha, 255, 255, 255) : Color.FromArgb(alpha, 32, 32, 32);
                using var family = new FontFamily(IconFamilyName());
                using var path = new GraphicsPath();
                using var centre = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoClip };
                path.AddString("\uE945", family, (int)FontStyle.Regular, (bodyH + 2f * pen) * 1.05f, new RectangleF(0, 0, bodyW, size), centre);
                using var edgePen = new Pen(edge, 2f * pen) { LineJoin = LineJoin.Round };
                using var boltBrush = new SolidBrush(ink);
                g.DrawPath(edgePen, path);
                g.FillPath(boltBrush, path);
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
            // Windows' own LightningBolt glyph, as on the taskbar and in the window.
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            using (var font = IconFont(size))
            using (var fill = new SolidBrush(ink))
            using (var centre = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoClip })
                g.DrawString("\uE945", font, fill, new RectangleF(0, 0, size, size), centre);
            if (crossed)
            {
                // A gap cleared round the slash, then the slash, as Windows crosses out icons.
                PointF a = new(size * 0.12f, size * 0.12f), b = new(size * 0.88f, size * 0.88f);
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

    /// <summary>Segoe Fluent Icons (Windows 11), or Segoe MDL2 Assets where it's missing, at a size that fills the icon.</summary>
    static Font IconFont(int size) => new(IconFamilyName(), size * 0.9f, FontStyle.Regular, GraphicsUnit.Pixel);

    static string? _iconFamily;

    static string IconFamilyName() => _iconFamily ??=
        FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    /// <summary>Windows 11's success, caution and critical colours, in the taskbar's light or dark tone.</summary>
    static Color LevelColor(ChargeLevel level, bool light) => level switch
    {
        ChargeLevel.Low => light ? Color.FromArgb(0xC4, 0x2B, 0x1C) : Color.FromArgb(0xFF, 0x99, 0xA4),
        ChargeLevel.Medium => light ? Color.FromArgb(0x9D, 0x5D, 0x00) : Color.FromArgb(0xFC, 0xE1, 0x00),
        _ => light ? Color.FromArgb(0x0F, 0x7B, 0x0F) : Color.FromArgb(0x6C, 0xCB, 0x5F),
    };
}
