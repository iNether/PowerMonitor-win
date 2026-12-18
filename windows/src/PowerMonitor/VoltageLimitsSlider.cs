// SPDX-License-Identifier: GPL-2.0-or-later
// One slider for the four grid voltage limits: yellow handles above the track,
// red ones below, on a track in hard colour steps: red at both ends, then yellow,
// then green between the yellow limits. Each handle takes keyboard focus, moves with the arrow keys
// (Page Up/Down by 10, Home/End to the next limit), reads to screen readers as a
// slider with its name and value, and opens a box to type the value on a double
// click, Enter or F2.

using Bluetti.Core;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace PowerMonitor;

sealed class VoltageLimitsSlider : Grid
{
    public const double Min = 150, Max = 290;
    const double Pad = 24;          // room at the ends for a label centred on a handle
    const double TrackY = 38, TrackHeight = 4;
    const double HandleWidth = 24, HandleHeight = 18;

    readonly Canvas _canvas = new();
    readonly Rectangle _track = new() { Height = TrackHeight, RadiusX = 2, RadiusY = 2 };
    readonly LinearGradientBrush _gradient = new() { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
    readonly LimitHandle[] _handles;
    readonly TextBlock[] _labels;
    Color _red, _yellow, _green;
    double _redLow, _yellowLow, _yellowHigh, _redHigh;

    /// <summary>A limit moved.</summary>
    public event Action? Changed;

    public VoltageLimitsSlider()
    {
        Height = 84;
        // A Canvas asks for no width, so the slider takes the width it's given;
        // left-aligned it would shrink to nothing.
        HorizontalAlignment = HorizontalAlignment.Stretch;
        MinWidth = 280;
        TakeColours();
        _track.Fill = _gradient;
        _canvas.Children.Add(_track);

        _handles =
        [
            new LimitHandle(this, 0, Loc.T("Yellow below"), above: true, _yellow),
            new LimitHandle(this, 1, Loc.T("Yellow above"), above: true, _yellow),
            new LimitHandle(this, 2, Loc.T("Red below"), above: false, _red),
            new LimitHandle(this, 3, Loc.T("Red above"), above: false, _red),
        ];
        _labels = new TextBlock[_handles.Length];
        for (var i = 0; i < _handles.Length; i++)
        {
            _labels[i] = new TextBlock
            {
                Style = Application.Current.Resources.TryGetValue("CaptionTextBlockStyle", out var s) ? s as Style : null,
                Width = Pad * 2,
                TextAlignment = TextAlignment.Center,
            };
            AutomationProperties.SetAccessibilityView(_labels[i], AccessibilityView.Raw); // the handle reads its own value
            _canvas.Children.Add(_labels[i]);
            _canvas.Children.Add(_handles[i]);
        }
        Children.Add(_canvas);
        SizeChanged += (_, _) => Arrange();
        Range = GridRange.Default;
    }

    public GridRange Range
    {
        get => new() { RedLow = _redLow, YellowLow = _yellowLow, YellowHigh = _yellowHigh, RedHigh = _redHigh };
        set
        {
            _redLow = Math.Clamp(Math.Round(value.RedLow), Min, Max);
            _yellowLow = Math.Clamp(Math.Round(value.YellowLow), _redLow, Max);
            _yellowHigh = Math.Clamp(Math.Round(value.YellowHigh), _yellowLow, Max);
            _redHigh = Math.Clamp(Math.Round(value.RedHigh), _yellowHigh, Max);
            Arrange();
        }
    }

    double Get(int i) => i switch { 0 => _yellowLow, 1 => _yellowHigh, 2 => _redLow, _ => _redHigh };

    /// <summary>The lowest and highest value handle <paramref name="i"/> can take: limits keep their order.</summary>
    (double Low, double High) Bounds(int i) => i switch
    {
        0 => (_redLow, _yellowHigh - 1),
        1 => (_yellowLow + 1, _redHigh),
        2 => (Min, _yellowLow),
        _ => (_yellowHigh, Max),
    };

    void Set(int i, double v)
    {
        var (low, high) = Bounds(i);
        v = Math.Clamp(Math.Round(v), low, high);
        var old = Get(i);
        if (v == old) return;
        switch (i)
        {
            case 0: _yellowLow = v; break;
            case 1: _yellowHigh = v; break;
            case 2: _redLow = v; break;
            default: _redHigh = v; break;
        }
        Arrange();
        _handles[i].ValueChanged(old, v);
        Changed?.Invoke();
    }

    protected override Size MeasureOverride(Size available)
    {
        base.MeasureOverride(available);
        var width = double.IsInfinity(available.Width) ? 400 : available.Width;
        return new Size(Math.Max(MinWidth, width), Height);
    }

    double Width0 => Math.Max(1, ActualWidth - 2 * Pad);
    double XOf(double v) => Pad + (v - Min) / (Max - Min) * Width0;
    double ValueAt(double x) => Min + (x - Pad) / Width0 * (Max - Min);
    double Offset(double v) => Math.Clamp((v - Min) / (Max - Min), 0, 1);

    void Arrange()
    {
        _track.Width = Width0;
        Canvas.SetLeft(_track, Pad);
        Canvas.SetTop(_track, TrackY);

        // Red below the red limits, fading through yellow to green in the middle and back.
        _gradient.GradientStops.Clear();
        void Stop(double offset, Color c) => _gradient.GradientStops.Add(new GradientStop { Offset = offset, Color = c });
        // Hard steps, no fades: two stops at each limit, so every change of colour sits
        // exactly on its limit. Green is the band between the yellow limits; with the
        // defaults that is 207-253 V, the EN 50160 band of 230 V +-10%.
        void Band(double from, double to, Color c)
        {
            Stop(Offset(from), c);
            Stop(Offset(to), c);
        }
        Band(Min, _redLow, _red);
        Band(_redLow, _yellowLow, _yellow);
        Band(_yellowLow, _yellowHigh, _green);
        Band(_yellowHigh, _redHigh, _yellow);
        Band(_redHigh, Max, _red);

        for (var i = 0; i < _handles.Length; i++)
        {
            var x = XOf(Get(i));
            var above = _handles[i].Above;
            Canvas.SetLeft(_handles[i], x - HandleWidth / 2);
            Canvas.SetTop(_handles[i], above ? TrackY - HandleHeight : TrackY + TrackHeight);
            _labels[i].Text = $"{Get(i):0} {Loc.T("V")}";
            Canvas.SetLeft(_labels[i], x - Pad);
            Canvas.SetTop(_labels[i], above ? 0 : TrackY + TrackHeight + HandleHeight + 2);
        }
    }

    void TakeColours()
    {
        _red = ColorOf("SystemFillColorCriticalBrush", Color.FromArgb(255, 0xC4, 0x2B, 0x1C));
        _yellow = ColorOf("SystemFillColorCautionBrush", Color.FromArgb(255, 0x9D, 0x5D, 0x00));
        _green = ColorOf("SystemFillColorSuccessBrush", Color.FromArgb(255, 0x0F, 0x7B, 0x0F));
    }

    /// <summary>Light or dark mode switched: the theme's red, yellow and green differ.</summary>
    public void Recolour()
    {
        TakeColours();
        for (var i = 0; i < _handles.Length; i++) _handles[i].Paint(i < 2 ? _yellow : _red);
        Arrange();
    }

    static Color ColorOf(string key, Color fallback) =>
        Application.Current.Resources.TryGetValue(key, out var b) && b is SolidColorBrush brush ? brush.Color : fallback;

    /// <summary>Opens a box on the handle to type its value.</summary>
    void Edit(int i)
    {
        var (low, high) = Bounds(i);
        var box = new NumberBox
        {
            Header = $"{_handles[i].Label} ({Loc.T("V")})",
            Value = Get(i),
            Minimum = low,
            Maximum = high,
            Width = 160,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        };
        var flyout = new Flyout { Content = box };
        box.KeyDown += (_, e) =>
        {
            if (e.Key is VirtualKey.Enter or VirtualKey.Escape)
            {
                if (e.Key == VirtualKey.Escape) box.Value = Get(i);
                flyout.Hide();
                e.Handled = true;
            }
        };
        flyout.Opened += (_, _) => box.Focus(FocusState.Programmatic);
        flyout.Closed += (_, _) =>
        {
            if (!double.IsNaN(box.Value)) Set(i, box.Value);
            _handles[i].Focus(FocusState.Programmatic);
        };
        flyout.ShowAt(_handles[i]);
    }

    /// <summary>One limit: a small triangle pointing at the track, focusable and draggable.</summary>
    sealed class LimitHandle : ContentControl
    {
        readonly VoltageLimitsSlider _owner;
        readonly int _index;
        bool _dragging;

        public string Label { get; }
        public bool Above { get; }

        Polygon _triangle = null!;

        public void Paint(Color color)
        {
            _triangle.Fill = new SolidColorBrush(color);
            _triangle.Stroke = Application.Current.Resources.TryGetValue("ControlStrokeColorDefaultBrush", out var b) ? b as Brush : null;
        }

        public LimitHandle(VoltageLimitsSlider owner, int index, string name, bool above, Color color)
        {
            _owner = owner;
            _index = index;
            Label = name;
            Above = above;
            Width = HandleWidth;
            Height = HandleHeight;
            Padding = new Thickness(0);
            IsTabStop = true;
            UseSystemFocusVisuals = true;
            HorizontalContentAlignment = HorizontalAlignment.Center;
            VerticalContentAlignment = above ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            var triangle = new Polygon { StrokeThickness = 1 };
            _triangle = triangle;
            Paint(color);
            // Pointing at the track: down from above, up from below.
            foreach (var p in above ? new[] { (0.0, 0.0), (14.0, 0.0), (7.0, 12.0) } : [(7.0, 0.0), (14.0, 12.0), (0.0, 12.0)])
                triangle.Points.Add(new Point(p.Item1, p.Item2));
            Content = triangle;
            AutomationProperties.SetName(this, name);
            ToolTipService.SetToolTip(this, Loc.F("{0}. Double-click to type a value.", name));
            ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);

            PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                _dragging = CapturePointer(e.Pointer);
                Focus(FocusState.Pointer);
                e.Handled = true;
            };
            PointerMoved += (_, e) =>
            {
                if (!_dragging) return;
                _owner.Set(_index, _owner.ValueAt(e.GetCurrentPoint(_owner).Position.X));
                e.Handled = true;
            };
            PointerReleased += (_, e) =>
            {
                _dragging = false;
                ReleasePointerCapture(e.Pointer);
            };
            PointerCaptureLost += (_, _) => _dragging = false;
            DoubleTapped += (_, e) =>
            {
                _owner.Edit(_index);
                e.Handled = true;
            };
        }

        public double Value => _owner.Get(_index);

        public void SetValue(double v) => _owner.Set(_index, v);

        public (double Low, double High) Bounds => _owner.Bounds(_index);

        public void ValueChanged(double old, double now)
        {
            if (FrameworkElementAutomationPeer.FromElement(this) is { } peer)
                peer.RaisePropertyChangedEvent(RangeValuePatternIdentifiers.ValueProperty, old, now);
        }

        protected override void OnKeyDown(KeyRoutedEventArgs e)
        {
            var v = Value;
            var (low, high) = Bounds;
            double? to = e.Key switch
            {
                VirtualKey.Left or VirtualKey.Down => v - 1,
                VirtualKey.Right or VirtualKey.Up => v + 1,
                VirtualKey.PageDown => v - 10,
                VirtualKey.PageUp => v + 10,
                VirtualKey.Home => low,
                VirtualKey.End => high,
                _ => null,
            };
            if (to is { } t)
            {
                SetValue(t);
                e.Handled = true;
            }
            else if (e.Key is VirtualKey.Enter or VirtualKey.F2)
            {
                _owner.Edit(_index);
                e.Handled = true;
            }
            else base.OnKeyDown(e);
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        /// <summary>Reads to screen readers as a slider with a value, like the built-in one.</summary>
        sealed class Peer(LimitHandle handle) : FrameworkElementAutomationPeer(handle), IRangeValueProvider
        {
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
            protected override string GetClassNameCore() => "Slider";
            protected override string GetNameCore() => handle.Label;
            protected override object? GetPatternCore(PatternInterface pattern) =>
                pattern == PatternInterface.RangeValue ? this : base.GetPatternCore(pattern);

            public bool IsReadOnly => false;
            public double LargeChange => 10;
            public double SmallChange => 1;
            public double Maximum => handle.Bounds.High;
            public double Minimum => handle.Bounds.Low;
            public double Value => handle.Value;
            public void SetValue(double value) => handle.SetValue(value);
        }
    }
}
