// SPDX-License-Identifier: GPL-2.0-or-later
// Draws the tray icon: the battery percentage as a number, a level bar along the
// bottom, and a small bolt while charging. A battery outline with three digits
// inside isn't readable at 16 pixels, so the number gets the whole width.

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using Bluetti.Core;
using Microsoft.Win32;

namespace ChargingStationMonitor;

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
    public static IntPtr Draw(TrayIconState state, int size, bool light)
    {
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // Grayscale anti-aliasing: ClearType fringes look wrong on a transparent icon.
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            var ink = light ? Color.FromArgb(state.Stale ? 120 : 255, 0, 0, 0) : Color.FromArgb(state.Stale ? 120 : 255, 255, 255, 255);
            var barHeight = Math.Max(2, size / 8);
            var textArea = new RectangleF(0, -size * 0.06f, size, size - barHeight);

            // The largest bold font that fits the number across the icon.
            var text = state.Text;
            using var format = new StringFormat(StringFormatFlags.NoWrap | StringFormatFlags.NoClip)
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
            };
            var family = "Segoe UI";
            var em = size * (text.Length >= 3 ? 0.62f : 0.82f);
            Font font;
            while (true)
            {
                font = new Font(family, em, FontStyle.Bold, GraphicsUnit.Pixel);
                var measured = g.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic);
                if (measured.Width <= size * 1.02f || em <= 6) break;
                font.Dispose();
                em -= 0.5f;
            }
            using (font)
            using (var brush = new SolidBrush(ink))
                g.DrawString(text, font, brush, textArea, format);

            // Level bar: the filled part in the battery's colour, the rest faint.
            var y = size - barHeight;
            using (var track = new SolidBrush(Color.FromArgb(70, ink.R, ink.G, ink.B)))
                g.FillRectangle(track, 0, y, size, barHeight);
            if (state.Percent is { } pct)
            {
                var level = pct <= 10 ? Color.FromArgb(255, 232, 72, 85)
                    : state.Charging ? Color.FromArgb(255, 76, 194, 96)
                    : ink;
                using var fill = new SolidBrush(level);
                g.FillRectangle(fill, 0, y, size * pct / 100f, barHeight);
            }

            if (state.Charging)
            {
                // A small bolt in the top right corner.
                var s = size / 3f;
                var x0 = size - s;
                PointF[] bolt =
                [
                    new(x0 + s * 0.60f, 0), new(x0 + s * 0.10f, s * 0.58f), new(x0 + s * 0.45f, s * 0.58f),
                    new(x0 + s * 0.30f, s * 1.05f), new(x0 + s * 0.95f, s * 0.40f), new(x0 + s * 0.58f, s * 0.40f),
                ];
                using var boltBrush = new SolidBrush(Color.FromArgb(255, 255, 200, 40));
                g.FillPolygon(boltBrush, bolt);
            }
        }
        return bmp.GetHicon();
    }
}
