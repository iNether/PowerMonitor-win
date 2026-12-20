// SPDX-License-Identifier: GPL-2.0-or-later
// The countdown before Power Monitor shuts the PC down for a low battery (Settings, off by
// default; open apps are closed, see SystemShutdown): a small window on top of the others with the seconds left, Cancel, and Shut
// down now. It stops by itself if the battery starts charging or the option is turned off.

using Bluetti.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace PowerMonitor;

sealed class ShutdownWindow : Window
{
    const double WidthDip = 400, HeightDip = 210;
    readonly TextBlock _title = new() { FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap };
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Func<bool> _stillLow;
    DateTimeOffset _until;
    bool _done;

    /// <summary>Raised once with true when it's time to shut down, or false when cancelled (by the user or because the battery is charging).</summary>
    public event Action<bool>? Finished;

    public ShutdownWindow(double soc, Func<bool> stillLow)
    {
        _stillLow = stillLow;
        Title = "Power Monitor";
        AppIcon.Apply(AppWindow);
        SystemBackdrop = new MicaBackdrop();
        _detail.Text = Loc.F("The station's battery is at {0}%.", Math.Round(soc)) + " " + Loc.T("Open apps will be closed, and unsaved work will be lost.");
        _detail.Foreground = ThemeBrushes.Brush("TextFillColorSecondaryBrush");
        var cancel = new Button { Content = Loc.T("Cancel"), Style = Application.Current.Resources["AccentButtonStyle"] as Style, MinWidth = 110 };
        var now = new Button { Content = Loc.T("Shut down now"), MinWidth = 110 };
        cancel.Click += (_, _) => End(false);
        now.Click += (_, _) => End(true);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(now);
        buttons.Children.Add(cancel);
        var root = new StackPanel { Padding = new Thickness(20, 16, 20, 16), Spacing = 10 };
        root.Children.Add(_title);
        root.Children.Add(_detail);
        root.Children.Add(buttons);
        Content = root;

        var presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        // Closing the window is a Cancel.
        AppWindow.Closing += (_, _) => End(false);
        _tick.Tick += (_, _) => Update();
    }

    public void Start()
    {
        _until = DateTimeOffset.Now + AutoShutdown.Countdown;
        Update();
        var area = DisplayArea.Primary.WorkArea;
        var scale = Native.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        if (scale <= 0) scale = 1;
        int w = (int)(WidthDip * scale), h = (int)(HeightDip * scale);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
        Activate();
        _tick.Start();
    }

    void Update()
    {
        if (_done) return;
        if (!_stillLow())
        {
            End(false);
            return;
        }
        var left = (int)Math.Ceiling((_until - DateTimeOffset.Now).TotalSeconds);
        if (left <= 0)
        {
            End(true);
            return;
        }
        _title.Text = Loc.F("Shutting down this PC in {0} s", left);
    }

    void End(bool shutDown)
    {
        if (_done) return;
        _done = true;
        _tick.Stop();
        Finished?.Invoke(shutDown);
        Close();
    }
}
