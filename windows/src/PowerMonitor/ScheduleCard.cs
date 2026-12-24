// SPDX-License-Identifier: GPL-2.0-or-later
// The planned outage card in the window, after the Mac app's ScheduleView: a 24-hour
// ring (midnight at the top, one segment per half hour) for today or tomorrow, or
// strips for both days; what the schedule means for the battery; and the day's
// outages. The texts and the ring's data come from Bluetti.Core's OutageCard.

using Bluetti.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace PowerMonitor;

sealed class ScheduleCard
{
    const double RingSize = 210, RingWidth = 18, MiniSize = 84, MiniWidth = 10, StripHeight = 38;
    // The Mac app's colours: blue for the "now" hand, orange for the half hours that may go either way.
    static readonly Color Blue = Color.FromArgb(255, 0x0A, 0x84, 0xFF);
    static readonly Color Orange = Color.FromArgb(255, 0xFF, 0x95, 0x00);

    readonly Func<ScheduleStyle> _style;
    readonly Action<ScheduleStyle> _setStyle;
    readonly Func<bool> _collapsed;
    readonly Action<bool> _setCollapsed;
    readonly StackPanel _stack = new() { Spacing = 10 };
    OutageInfo? _info;
    string _status = "";
    bool _tomorrow;
    // What the card was last drawn from: redrawing on every reading would replace the
    // part under the mouse, and its hover label with it.
    string _drawn = "";
    // Where the hover label is, so a redraw (once a minute, for the "now" hand) keeps it.
    (string Key, Point At)? _hover;
    readonly Func<ScheduleColours> _colours;

    public Border View { get; } = new() { Padding = new Thickness(12), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };

    /// <summary>The countdown to the planned end of the outage, beside the title (Windows only, as the user asked).</summary>
    public OutageCountdown? Countdown { get; set; }

    /// <summary>
    /// The schedule's own timer, shown in the same place when <see cref="Countdown"/> has nothing:
    /// to the planned end of the outage on the schedule, or to the start of the next one, as on
    /// the taskbar. <see cref="TimerLine"/> is its tooltip ("Next outage 16:30–20:00 (3:20)").
    /// </summary>
    public OutageTimer? Timer { get; set; }
    public string? TimerLine { get; set; }

    /// <summary>
    /// The timer's look, from the taskbar settings: the bolt before it (null: no bolt), the
    /// bolt's colour and the timer's own (hex, null for the text colour).
    /// </summary>
    public (bool Show, string? BoltColour, string? TimerColour) BoltLook { get; set; }

    /// <summary>
    /// The battery time if the grid went off now; null for none. Hovering today's bar shows it as
    /// a blue band from now that fades out where the battery would run out, and a line under the times.
    /// </summary>
    public GridOffProjection? IfGridOffNow { get; set; }

    /// <summary>
    /// The same at the history's average load; null without enough history. Shown with the band
    /// as a thinner, lighter line through the middle of the bar or the ring, fading out the same way.
    /// </summary>
    public GridOffProjection? IfGridOffByHistory { get; set; }

    /// <summary>Tomorrow's outages guessed from the kept plans while the real plan isn't out; drawn faded.</summary>
    public OutageGuess? Guess { get; set; }

    /// <summary>The guess's faded orange.</summary>
    static readonly Color GuessOrange = Color.FromArgb(255, 0xFF, 0x96, 0x24);

    /// <summary>The guess's colour: Settings' or orange.</summary>
    Color GuessColour() => _colours().Guess is { } t && Custom(t) is { } c ? c : GuessOrange;

    /// <summary>The card got taller or shorter: collapsed, expanded, or another view.</summary>
    public event Action? HeightChanged;

    public ScheduleCard(Func<ScheduleStyle> style, Action<ScheduleStyle> setStyle, Func<bool> collapsed, Action<bool> setCollapsed,
        Func<ScheduleColours> colours)
    {
        _colours = colours;
        _style = style;
        _setStyle = setStyle;
        _collapsed = collapsed;
        _setCollapsed = setCollapsed;
        View.Child = _stack;
        View.PointerExited += (_, _) => _hover = null;
    }

    /// <summary>The countdown for a screen reader.</summary>
    public static string OutageWords(OutageCountdown c) =>
        c.Overdue ? Loc.F("{0} past the planned end of the outage", c.Text)
        : c.Early ? Loc.F("Grid back {0} before the planned end of the outage", c.Text)
        : Loc.F("{0} until the planned end of the outage", c.Text);

    public void Show(OutageInfo info, string status)
    {
        _info = info;
        _status = status;
        if (Signature() != _drawn) Draw();
        else ShowProjection();
    }

    // Today's band for IfGridOffNow on the bar or the ring; run again with each reading so
    // its end follows the battery time without a redraw.
    // The battery time if the grid went off now, as a blue band from now on today's bar or
    // ring, going on into tomorrow's when it lasts past midnight. Every bar or ring that shows
    // a part of it adds its drawing and its layer; hovering any of them shows them all.
    readonly List<Action> _bandUpdates = [];
    List<UIElement> _bandHosts = [];
    double? _bandNow; // today's now, in half-hour slots

    void ShowProjection()
    {
        foreach (var update in _bandUpdates) update();
    }

    void ShowBands(bool on)
    {
        foreach (var host in _bandHosts) host.Visibility = on || BandsAlways ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>On battery: the band stays shown, not only under the mouse.</summary>
    bool BandsAlways => IfGridOffNow is { OnBattery: true };

    Visibility BandStart => BandsAlways ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The history line's colour: a lighter blue that shows over the band on the bar and the ring.</summary>
    static readonly Color HistoryBlue = Color.FromArgb(255, 0x64, 0xD2, 0xFF);

    /// <summary>The guess as runs of half hours with the same shade (to the nearest tenth): start, end and opacity.</summary>
    /// <summary>The guess's shade in steps of 0.05, so neighbouring half hours of nearly the same share draw as one run.</summary>
    static double Shade(double opacity) => Math.Round(opacity * 20) / 20;

    static IEnumerable<(int From, int To, double Opacity)> GuessRuns(OutageGuess guess)
    {
        for (var i = 0; i < 48; i++)
        {
            var shade = Shade(guess.Opacity(i));
            if (shade <= 0) continue;
            var start = i;
            while (i + 1 < 48 && Shade(guess.Opacity(i + 1)) == shade) i++;
            yield return (start, i + 1, shade);
        }
    }

    /// <summary>The hover lines for both: the last seconds' load, then the history's.</summary>
    string? BandText()
    {
        if (_info is not { } i || IfGridOffNow is not { } now) return null;
        return GridOffProjection.Block(i.Now, now, IfGridOffByHistory);
    }

    /// <summary>A darker blue for the ring than the bars' (the ring's hand is the bars' blue).</summary>
    static readonly Color RingBlue = Color.FromArgb(255, 0x00, 0x4F, 0xC4);

    /// <summary>
    /// The band in half-hour slots from today's midnight: from now to where the battery runs
    /// out, drawn to the end of tomorrow at most (no end, as when nothing draws power, also
    /// stops there), fading over its last 1.5 hours before its real end.
    /// </summary>
    readonly record struct Band(double From, double To, double FadeFrom, double End);

    static Band BandSpan(GridOffProjection p, double now)
    {
        var end = p.Slots is { } slots ? now + slots : double.PositiveInfinity;
        return new Band(now, Math.Min(end, 96), Math.Max(now, end - 3), end);
    }

    /// <summary>The band's colour at a slot: steady, then easing out to nothing at its end.</summary>
    static Color BandColour(Band band, double at, Color blue, double strength = 150)
    {
        var e = at <= band.FadeFrom ? 0 : Math.Min(1, (at - band.FadeFrom) / Math.Max(1e-6, band.End - band.FadeFrom));
        var alpha = strength * (1 - e) * (1 - e);
        return Color.FromArgb((byte)Math.Round(Math.Clamp(alpha, 0, 255)), blue.R, blue.G, blue.B);
    }

    /// <summary>Where the colour changes along [a, b]: its ends, and close steps over the fade.</summary>
    static List<double> BandStops(Band band, double a, double b)
    {
        var stops = new List<double> { a, b };
        var fade = Math.Max(a, band.FadeFrom);
        for (var i = 0; i <= 16 && fade < b; i++) stops.Add(fade + (b - fade) * i / 16);
        stops.Sort();
        return stops.Distinct().ToList();
    }

    /// <summary>Everything Draw shows, with now to the minute.</summary>
    string Signature()
    {
        if (_info is not { } i) return "";
        static string Day(Slot[]? d) => d is null ? "-" : string.Concat(d.Select(x => (char)('0' + (int)x)));
        return string.Join("|", _style(), _collapsed(), _tomorrow, _status, i.Title, i.Text, i.Detail, i.Verdict, i.Emergency,
            Countdown?.Text, Countdown?.Overdue, Countdown?.Early, Timer?.Text, Timer?.GridOff, TimerLine, BoltLook, IfGridOffNow is null, BandsAlways, Day(i.Today), Day(i.Tomorrow), i.DayStart, Guess is null ? "" : string.Concat(Enumerable.Range(0, 48).Select(i => (char)('0' + (int)Math.Round(Guess.Opacity(i) * 20)))),
            Math.Floor(OutageCard.NowSlot(i) * 30), _stack.ActualTheme, _colours());
    }

    void Draw()
    {
        if (_info is not { } info) return;
        _drawn = Signature();
        // Here and not once at the start, so the card follows a switch to light or dark mode.
        View.Background = Brush("CardBackgroundFillColorDefaultBrush");
        View.BorderBrush = Brush("CardStrokeColorDefaultBrush");
        var style = _style();
        var slots = _tomorrow ? info.Tomorrow : info.Today;
        var now = OutageCard.NowSlot(info);
        _stack.Children.Clear();
        _bandUpdates.Clear();
        _bandHosts = [];
        _bandNow = now is >= 0 and < 48 ? now : null;

        // Title, then in the top-right corner the countdown, the view and collapse.
        var collapsed = _collapsed();
        var head = new Grid { ColumnSpacing = 6 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < 3; i++) head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock
        {
            Text = info.Title, Style = Style("BodyStrongTextBlockStyle"),
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        });
        // The outage timer, as on the taskbar: the station's countdown during an outage, or else
        // the schedule's timer, with the bolt before it (crossed out while counting to an outage).
        if (Countdown is not null || Timer is not null)
        {
            var timerBrush = BoltLook.TimerColour is { } tc && Custom(tc) is { } tcol ? new SolidColorBrush(tcol) : Brush("TextFillColorPrimaryBrush");
            var countdown = new TextBlock
            {
                Text = Countdown?.Text ?? Timer!.Text, Style = Style("SubtitleTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center,
                Foreground = Countdown is { Early: true } ? new SolidColorBrush(MaybeColour())
                    : Countdown is { Overdue: true } ? Brush("SystemFillColorCriticalBrush")
                    : timerBrush,
            };
            var timer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
            if (BoltLook.Show)
            {
                var boltBrush = BoltLook.BoltColour is { } bc && Custom(bc) is { } bcol ? new SolidColorBrush(bcol) : Brush("TextFillColorPrimaryBrush");
                var crossed = Countdown is null && Timer is { GridOff: false };
                timer.Children.Add(crossed ? PowerOffIcon(16, boltBrush)
                    : new FontIcon { Glyph = "\uE945", FontSize = 16, Foreground = boltBrush, VerticalAlignment = VerticalAlignment.Center });
            }
            timer.Children.Add(countdown);
            if (Countdown is { } c)
            {
                ToolTipService.SetToolTip(timer, Loc.T("Time to the planned end of the outage. Orange: the grid is back before it. Red: the planned end has passed and the grid is still off."));
                AutomationProperties.SetName(timer, OutageWords(c));
            }
            else
            {
                ToolTipService.SetToolTip(timer, TimerLine);
                AutomationProperties.SetName(timer, TimerLine ?? countdown.Text);
            }
            Grid.SetColumn(timer, 1);
            head.Children.Add(timer);
        }
        if (!collapsed)
        {
            var views = Segmented(Loc.T("View"), style == ScheduleStyle.Ring ? 0 : 1,
                i => { _setStyle(i == 0 ? ScheduleStyle.Ring : ScheduleStyle.Strips); Draw(); HeightChanged?.Invoke(); },
                (Glyph("\uE823"), Loc.T("24-hour ring")), (Glyph("\uE8A9"), Loc.T("Strips for today and tomorrow")));
            Grid.SetColumn(views, 2);
            head.Children.Add(views);
        }
        var fold = new Button
        {
            Content = new FontIcon { Glyph = collapsed ? "\uE70D" : "\uE70E", FontSize = 12 },
            Width = 28, Height = 28, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
        };
        var foldTip = collapsed ? Loc.T("Show the whole schedule") : Loc.T("Show only today's bar");
        ToolTipService.SetToolTip(fold, foldTip);
        AutomationProperties.SetName(fold, foldTip);
        fold.Click += (_, _) => { _setCollapsed(!collapsed); Draw(); HeightChanged?.Invoke(); };
        Grid.SetColumn(fold, 3);
        head.Children.Add(fold);
        _stack.Children.Add(head);

        // Collapsed, so the window stays small: a small clock in the ring view, today's
        // bar in the strips view.
        if (collapsed)
        {
            _tomorrow = false;
            _drawn = Signature();
            if (style == ScheduleStyle.Ring) _stack.Children.Add(MiniClock(info, now));
            else _stack.Children.Add(StripRow(Loc.T("Today"), info.Today, now, info.Emergency is not null, true, () => { }, axisStep: 6, overflow: true));
            return;
        }

        // The strips show both days; tapping one picks the day listed below.
        if (style == ScheduleStyle.Ring)
            _stack.Children.Add(Segmented(Loc.T("Day"), _tomorrow ? 1 : 0, i => { _tomorrow = i == 1; Draw(); },
                (Text(Loc.T("Today")), Loc.T("Today")), (Text(Loc.T("Tomorrow")), Loc.T("Tomorrow"))));

        var emergency = info.Emergency is not null;
        if (style == ScheduleStyle.Ring)
            _stack.Children.Add(Ring(slots, _tomorrow ? null : now, emergency, OutageCard.Center(info, _tomorrow), dayStart: _tomorrow ? 48 : 0));
        else
            _stack.Children.Add(Strips(info, now, emergency));

        if (info.Emergency is { } notice)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var red = Brush("SystemFillColorCriticalBrush");
            label.Children.Add(new FontIcon { Glyph = "\uE7BA", FontSize = 14, Foreground = red });
            label.Children.Add(new TextBlock { Text = Loc.T("Emergency outages"), Style = Style("BodyStrongTextBlockStyle"), Foreground = red });
            _stack.Children.Add(label);
            _stack.Children.Add(Caption(Loc.T(notice)));
        }

        // What the schedule means for the battery: the verdict dot, the text, the detail.
        var verdict = new StackPanel { Spacing = 3 };
        var line = new Grid { ColumnSpacing = 6 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (info.Verdict is { } v)
        {
            var dot = new Ellipse
            {
                Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 0, 0),
                Fill = Brush(v switch
                {
                    OutageVerdict.Short => "SystemFillColorCriticalBrush",
                    OutageVerdict.Tight => "SystemFillColorCautionBrush",
                    _ => "SystemFillColorSuccessBrush",
                }),
            };
            AutomationProperties.SetName(dot, v switch
            {
                OutageVerdict.Short => Loc.T("Not enough battery"),
                OutageVerdict.Tight => Loc.T("Tight"),
                _ => Loc.T("Enough battery"),
            });
            line.Children.Add(dot);
        }
        var text = new TextBlock { Text = info.Text, Style = Style("BodyTextBlockStyle"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(text, 1);
        line.Children.Add(text);
        verdict.Children.Add(line);
        if (info.Detail is { } detail)
            verdict.Children.Add(new TextBlock
            {
                Text = detail, Style = Style("BodyTextBlockStyle"), TextWrapping = TextWrapping.Wrap,
                Foreground = Brush("TextFillColorSecondaryBrush"),
            });
        _stack.Children.Add(verdict);

        _stack.Children.Add(new Rectangle { Height = 1, Fill = Brush("DividerStrokeColorDefaultBrush") });

        // The shown day's outages.
        var day = new Grid { ColumnSpacing = 8 };
        day.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        day.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        day.Children.Add(Caption(_tomorrow ? Loc.T("Tomorrow") : Loc.T("Today")));
        var summary = Caption(OutageCard.Summary(slots, _tomorrow));
        summary.HorizontalAlignment = HorizontalAlignment.Right;
        summary.TextAlignment = TextAlignment.Right;
        Grid.SetColumn(summary, 1);
        day.Children.Add(summary);
        _stack.Children.Add(day);
        var shown = OutageCard.ShownDay(info, _tomorrow);
        var stretches = OutageCard.DayStretches(slots, shown);
        if (stretches.Count > 1)
        {
            _stack.Children.Add(DayList(stretches, shown, _tomorrow ? null : info.Now));
        }

        if (_status.Length > 0) _stack.Children.Add(Caption(_status));
    }

    /// <summary>The day clockwise from midnight at the top: green with power, dark without, orange for maybe.</summary>
    FrameworkElement Ring(Slot[]? slots, double? now, bool emergency, RingCenter center, bool mini = false, double dayStart = 0)
    {
        double size = mini ? MiniSize : RingSize, width = mini ? MiniWidth : RingWidth;
        var canvas = new Canvas { Width = size, Height = size };
        double c = size / 2, r = size / 2 - width / 2 - 2, step = 360.0 / 48;
        Point At(double degrees, double radius)
        {
            var a = (degrees - 90) * Math.PI / 180;
            return new Point(c + radius * Math.Cos(a), c + radius * Math.Sin(a));
        }

        // One block per state, with a 1° gap where the state changes.
        var arcs = new List<UIElement>();
        foreach (var run in OutageCard.Runs(slots, now))
        {
            var from = run.From;
            var to = run.To;
            var gapBefore = from > 0 && slots?[(int)from - 1] != run.Slot && from == Math.Round(from) ? 1.0 : 0;
            var gapAfter = to < 48 && slots?[Math.Min(47, (int)to)] != run.Slot && to == Math.Round(to) ? 1.0 : 0;
            var start = from * step + gapBefore;
            var end = to * step - gapAfter;
            // A sliver shorter than its gaps would otherwise be drawn the long way round.
            if (end <= start) continue;
            if (end - start >= 359.99) end = start + 359.99; // a full circle needs two arcs; this is close enough
            var figure = new PathFigure { StartPoint = At(start, r), IsClosed = false };
            figure.Segments.Add(new ArcSegment
            {
                Point = At(end, r), Size = new Size(r, r),
                IsLargeArc = end - start > 180, SweepDirection = SweepDirection.Clockwise,
            });
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            var arc = new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = geometry, StrokeThickness = width, Stroke = SlotBrush(run.Slot, emergency, run.Past),
            };
            canvas.Children.Add(arc);
            arcs.Add(arc);
        }

        // Not published yet: the guess as faded arcs.
        if (slots is null && dayStart >= 48 && Guess is { } guess)
            foreach (var (gFrom, gTo, shade) in GuessRuns(guess))
            {
                var start = gFrom * step + 0.5;
                var end = gTo * step - 0.5;
                if (end <= start) continue;
                var figure = new PathFigure { StartPoint = At(start, r), IsClosed = false };
                figure.Segments.Add(new ArcSegment
                {
                    Point = At(end, r), Size = new Size(r, r),
                    IsLargeArc = end - start > 180, SweepDirection = SweepDirection.Clockwise,
                });
                var geometry = new PathGeometry();
                geometry.Figures.Add(figure);
                canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
                {
                    Data = geometry, StrokeThickness = width, Stroke = new SolidColorBrush(GuessColour()) { Opacity = shade },
                    IsHitTestVisible = false,
                });
            }

        // Hour ticks inside the ring, longer every 6 hours, with labels.
        var inner = r - width / 2 - 3;
        var ink = Brush("TextFillColorPrimaryBrush") is SolidColorBrush b ? b.Color : Colors.Gray;
        for (var h = 0; h < 24; h++)
        {
            var longTick = h % 6 == 0;
            if (mini && !longTick) continue;
            var len = longTick ? (mini ? 3 : 5) : 2.5;
            var p1 = At(h * 15, inner);
            var p2 = At(h * 15, inner - len);
            canvas.Children.Add(new Line
            {
                X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y, StrokeThickness = longTick ? 1.2 : 1,
                Stroke = new SolidColorBrush(ink) { Opacity = longTick ? 0.45 : 0.25 },
            });
            if (!longTick || mini) continue;
            var at = At(h * 15, inner - 13);
            var label = new TextBlock
            {
                Text = h.ToString("00"), FontSize = 9, FontWeight = FontWeights.Medium, Width = 20,
                TextAlignment = TextAlignment.Center, Foreground = new SolidColorBrush(ink) { Opacity = 0.45 },
            };
            Canvas.SetLeft(label, at.X - 10);
            Canvas.SetTop(label, at.Y - 7);
            canvas.Children.Add(label);
        }

        // Now: a hand across the ring.
        if (now is >= 0 and < 48)
        {
            var p1 = At(now.Value * step, r - width / 2 - (mini ? 2 : 4));
            var p2 = At(now.Value * step, r + width / 2 + (mini ? 1.5 : 2));
            canvas.Children.Add(new Line
            {
                X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y, StrokeThickness = mini ? 2.5 : 3,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Stroke = new SolidColorBrush(Blue),
            });
        }

        // How long the battery would last if the grid went off now, along the ring from the
        // hand (or from midnight on tomorrow's), shown while hovered. Steady, then short arcs
        // that ease out to nothing. On today's ring a band that runs past midnight goes on
        // round the clock as a second, thinner lap just inside the first, so the hours it
        // passes over again stay readable.
        Canvas? bandLayer = null;
        if (_bandNow is { } bandNow && IfGridOffNow is not null)
        {
            bandLayer = new Canvas { Width = size, Height = size, IsHitTestVisible = false, Visibility = BandStart };
            double lapWidth = mini ? 5 : 7, lapRadius = r - width / 2 - 1 - lapWidth / 2;
            var laps = dayStart == 0 ? 2 : 1;
            void Arc(double startSlot, double endSlot, Color colour, bool line = false)
            {
                var lap = (int)Math.Floor((startSlot - dayStart) / 48 + 1e-9);
                if (lap >= laps) return;
                // The history's line runs through the middle of the ring (or of the inner lap).
                double radius = lap == 0 ? r : lapRadius,
                    thickness = line ? (lap == 0 ? (mini ? 2 : 3) : (mini ? 1.5 : 2)) : lap == 0 ? width : lapWidth;
                double a = (startSlot - dayStart - lap * 48) * step, e = (endSlot - dayStart - lap * 48) * step;
                if (e - a < 0.05) return;
                var figure = new PathFigure { StartPoint = At(a, radius), IsClosed = false };
                figure.Segments.Add(new ArcSegment
                {
                    Point = At(Math.Min(e, a + 359.99), radius), Size = new Size(radius, radius),
                    IsLargeArc = e - a > 180, SweepDirection = SweepDirection.Clockwise,
                });
                var geometry = new PathGeometry();
                geometry.Figures.Add(figure);
                bandLayer.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
                {
                    Data = geometry, StrokeThickness = thickness, Stroke = new SolidColorBrush(colour),
                });
            }
            void Draw(GridOffProjection p, Color colour, bool line)
            {
                var band = BandSpan(p, bandNow);
                double a = Math.Max(band.From, dayStart), b = Math.Min(band.To, dayStart + 48 * laps);
                if (b <= a) return;
                // The fade in short pieces, each a step fainter (the ring can't take a gradient along it);
                // a hair of overlap so no seams show between them. Each lap ends at midnight.
                var stops = BandStops(band, a, b);
                for (var lap = 1; lap < laps; lap++)
                    if (dayStart + 48 * lap is var midnight && midnight > a && midnight < b) stops.Add(midnight);
                stops = stops.Distinct().Order().ToList();
                for (var i = 0; i + 1 < stops.Count; i++)
                {
                    var end = stops[i + 1];
                    var lapEnds = (end - dayStart) % 48 == 0;
                    Arc(stops[i], end + (i + 2 < stops.Count && !lapEnds ? 0.02 : 0),
                        BandColour(band, (stops[i] + end) / 2, colour, line ? 235 : 150), line);
                }
            }
            _bandUpdates.Add(() =>
            {
                if (IfGridOffNow is not { } p) return;
                bandLayer.Children.Clear();
                Draw(p, RingBlue, line: false);
                if (IfGridOffByHistory is { } history) Draw(history, HistoryBlue, line: true);
            });
            _bandUpdates[^1]();
            _bandHosts.Add(bandLayer);
            // Over the day's colours, under the hours and the hand.
            canvas.Children.Insert(arcs.Count, bandLayer);
        }

        var ring = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center };
        ring.Children.Add(canvas);
        AutomationProperties.SetName(ring, $"{(_tomorrow ? Loc.T("Tomorrow") : Loc.T("Today"))}: {center.Value} {center.Caption}. " +
            OutageCard.Summary(slots, _tomorrow));
        // Hovering the ring shows the exact times of the stretch under the mouse.
        if (slots is not null || bandLayer is not null)
            Hover(ring, arcs.ToArray(), (_tomorrow ? "ring tomorrow" : "ring today") + (mini ? " mini" : ""), slots, p =>
            {
                var degrees = (Math.Atan2(p.Y - c, p.X - c) * 180 / Math.PI + 90 + 360) % 360;
                return (int)(degrees / 7.5);
            },
            bandLayer is null ? null : BandText,
            bandLayer is null ? null : ShowBands,
            slots is null && dayStart >= 48 ? Guess : null);
        if (mini) return ring;

        // The centre: how long until the power changes, or the day's total.
        var middle = new StackPanel { Width = 118, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        // A symbol over the time: none while the power is on, a crossed-out bolt during an outage.
        var tint = center.Tint switch
        {
            RingTint.Green => Brush("SystemFillColorSuccessBrush"),
            RingTint.Red => Brush("SystemFillColorCriticalBrush"),
            _ => Brush("TextFillColorSecondaryBrush"),
        };
        if (center.Symbol == RingSymbol.PowerOff) middle.Children.Add(PowerOffIcon(15, tint));
        else if (center.Symbol != RingSymbol.PowerOn)
            middle.Children.Add(new FontIcon
            {
                Glyph = center.Symbol == RingSymbol.Emergency ? "\uE7BA" : "\uE787", FontSize = 15, Foreground = tint,
            });
        middle.Children.Add(new Viewbox
        {
            StretchDirection = StretchDirection.DownOnly, MaxWidth = 118,
            Child = new TextBlock { Text = center.Value, FontSize = 19, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center },
        });
        if (center.Caption.Length > 0)
            middle.Children.Add(new TextBlock
            {
                Text = center.Caption, FontSize = 10, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                MaxLines = 2, Foreground = Brush("TextFillColorSecondaryBrush"),
            });

        ring.Children.Insert(1, middle);
        return ring;
    }

    /// <summary>
    /// The collapsed card in the ring view: today's clock, small, with how long until the
    /// power changes and the day's total beside it.
    /// </summary>
    FrameworkElement MiniClock(OutageInfo info, double now)
    {
        var center = OutageCard.Center(info, false);
        var row = new Grid { ColumnSpacing = 14 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(Ring(info.Today, now, info.Emergency is not null, center, mini: true));
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = center.Value, Style = Style("BodyStrongTextBlockStyle"), TextWrapping = TextWrapping.Wrap,
            Foreground = center.Tint switch
            {
                RingTint.Green => Brush("SystemFillColorSuccessBrush"),
                RingTint.Red => Brush("SystemFillColorCriticalBrush"),
                _ => Brush("TextFillColorPrimaryBrush"),
            },
        });
        if (center.Caption.Length > 0) text.Children.Add(Caption(center.Caption));
        text.Children.Add(Caption(OutageCard.Summary(info.Today, false)));
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return row;
    }

    /// <summary>
    /// A label like a tooltip with the exact times of the stretch under the mouse, drawn
    /// in the card itself: it shows whether or not the window has the focus.
    /// </summary>
    void Hover(Panel host, UIElement[] targets, string key, Slot[]? slots, Func<Point, int?> slotAt,
        Func<string?>? extra = null, Action<bool>? hovering = null, OutageGuess? guess = null)
    {
        var text = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("ToolTipForeground", "TextFillColorPrimaryBrush") };
        var label = new Border
        {
            Child = text, Padding = new Thickness(8, 5, 8, 7), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
            Background = ThemeBrush("ToolTipBackground", "SolidBackgroundFillColorQuarternaryBrush"),
            BorderBrush = ThemeBrush("ToolTipBorderBrush", "SurfaceStrokeColorFlyoutBrush"),
            Visibility = Visibility.Collapsed,
        };
        var layer = new Canvas { IsHitTestVisible = false };
        Canvas.SetZIndex(layer, 100);
        layer.Children.Add(label);
        host.Children.Add(layer);

        bool Place(Point at)
        {
            if (slotAt(at) is not { } slot) return false;
            slot = Math.Clamp(slot, 0, 47);
            text.Text = (slots is null ? OutageCard.UnpublishedText(slot) + (guess is null ? "" : "\n" + guess.Text(slot)) : OutageCard.RangeText(slots, slot))
                + (extra?.Invoke() is { } more ? "\n" + more : "");
            label.Visibility = Visibility.Visible;
            // Never wider than the card, so it stays inside the window; long lines wrap.
            var room = host.ActualWidth > 0 ? host.ActualWidth : host.Width;
            if (room > 0 && !double.IsNaN(room)) label.MaxWidth = room;
            label.Measure(new Size(room > 0 && !double.IsNaN(room) ? room : double.PositiveInfinity, double.PositiveInfinity));
            var size = label.DesiredSize;
            // Above the mouse, kept over the bar or ring where it fits.
            Canvas.SetLeft(label, Math.Max(0, Math.Min(at.X - size.Width / 2, room - size.Width)));
            Canvas.SetTop(label, at.Y - size.Height - 14);
            return true;
        }
        void Hide() => label.Visibility = Visibility.Collapsed;

        foreach (var target in targets)
        {
            target.PointerMoved += (_, e) =>
            {
                var at = e.GetCurrentPoint(host).Position;
                if (Place(at)) { _hover = (key, at); hovering?.Invoke(true); }
                else { Hide(); _hover = null; hovering?.Invoke(false); }
            };
            target.PointerExited += (_, _) =>
            {
                Hide();
                hovering?.Invoke(false);
                if (_hover?.Key == key) _hover = null;
            };
        }
        // Redrawn while the mouse is on it: put the label back where it was.
        if (_hover is { } h && h.Key == key)
            host.Loaded += (_, _) =>
            {
                if (_hover is not { } still || still.Key != key) return;
                Place(still.At);
                hovering?.Invoke(true);
            };
    }

    /// <summary>
    /// The whole day in two columns, read down the first, then the second: each stretch's
    /// start and end on two lines and its length, outages with a crossed-out bolt, possible outages with "!", in the
    /// bar's colours. The stretch under way stands out; those past are faded.
    /// </summary>
    FrameworkElement DayList(IReadOnlyList<DayStretch> stretches, DateTimeOffset day, DateTimeOffset? now)
    {
        var grid = new Grid { ColumnSpacing = 20, RowSpacing = 2 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var rows = (stretches.Count + 1) / 2;
        for (var r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        // The bar's colours (green with power, orange for a possible outage, outages in the
        // secondary text colour), or the ones chosen in Settings.
        var green = new SolidColorBrush(OnColour());
        var orange = new SolidColorBrush(MaybeColour());
        var secondary = Brush("TextFillColorSecondaryBrush");
        var off = _colours().Off is { } o && Custom(o) is { } oc ? new SolidColorBrush(oc) : secondary;
        for (var i = 0; i < stretches.Count; i++)
        {
            var x = stretches[i];
            var cell = new Grid { ColumnSpacing = 4, Padding = new Thickness(4, 3, 4, 3), CornerRadius = new CornerRadius(4) };
            cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (x.State == Slot.Off) cell.Children.Add(PowerOffIcon(12, off));
            else if (x.State == Slot.Maybe)
            {
                var maybe = new FontIcon { Glyph = "\uEB90", FontSize = 12, Foreground = orange, VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(maybe, Loc.T("Possible outage"));
                cell.Children.Add(maybe);
            }
            // Always two lines, whatever the window's width: where the state starts, then where it ends.
            var (from, to) = OutageCard.StretchLines(x, day);
            // An outage's times in the primary text colour: the grey of the outage itself is too dim to read them by.
            var colour = x.State switch { Slot.On => green, Slot.Maybe => orange, _ => Brush("TextFillColorPrimaryBrush") };
            var range = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            foreach (var t in new[] { from, to })
                range.Children.Add(new TextBlock
                {
                    Text = t, Style = Style("BodyTextBlockStyle"), Foreground = colour, FontSize = 13,
                    TextWrapping = TextWrapping.NoWrap, LineHeight = 17,
                });
            Grid.SetColumn(range, 1);
            cell.Children.Add(range);
            var length = new TextBlock
            {
                Text = OutageCard.Length(x.End - x.Start), Style = Style("CaptionTextBlockStyle"),
                Foreground = secondary, VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(length, 2);
            cell.Children.Add(length);
            AutomationProperties.SetName(cell, (x.State switch { Slot.Off => Loc.T("Outage"), Slot.Maybe => Loc.T("Possible outage"), _ => Loc.T("Power on") })
                + $" {OutageCard.StretchText(x, day)}, {length.Text}");
            if (now is { } n)
            {
                if (x.Start <= n && n < x.End) cell.Background = Brush("SubtleFillColorSecondaryBrush");
                else if (x.End <= n) cell.Opacity = 0.45;
            }
            Grid.SetRow(cell, i % rows);
            Grid.SetColumn(cell, i / rows);
            grid.Children.Add(cell);
        }
        return grid;
    }

    static FrameworkElement PowerOffIcon(double size, Brush brush)
    {
        var icon = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        icon.Children.Add(new FontIcon { Glyph = "\uE945", FontSize = size, Foreground = brush });
        icon.Children.Add(new Line
        {
            X1 = size * 0.12, Y1 = size * 0.12, X2 = size * 0.88, Y2 = size * 0.88,
            StrokeThickness = Math.Max(1.25, size / 10), Stroke = brush,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        });
        AutomationProperties.SetName(icon, Loc.T("Outage"));
        return icon;
    }

    static Brush ThemeBrush(string key, string fallback) =>
        Application.Current.Resources.TryGetValue(key, out var b) && b is Brush brush ? brush : Brush(fallback);

    /// <summary>Today and tomorrow as two strips of half hours, like the operators' tables.</summary>
    FrameworkElement Strips(OutageInfo info, double now, bool emergency)
    {
        var panel = new StackPanel { Spacing = 10, Padding = new Thickness(0, 2, 0, 2) };
        panel.Children.Add(StripRow(Loc.T("Today"), info.Today, now, emergency, !_tomorrow, () => { _tomorrow = false; Draw(); }, axisStep: 6));
        panel.Children.Add(StripRow(Loc.T("Tomorrow"), info.Tomorrow, null, emergency, _tomorrow, () => { _tomorrow = true; Draw(); }, axisStep: 3, dayStart: 48));

        var legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        foreach (var (slot, name) in new[] { (Slot.On, Loc.T("Power on")), (Slot.Off, Loc.T("Outage")), (Slot.Maybe, Loc.T("Maybe")) })
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            item.Children.Add(new Rectangle
            {
                Width = 12, Height = 12, RadiusX = 3, RadiusY = 3, VerticalAlignment = VerticalAlignment.Center,
                Fill = SlotBrush(slot, false, false),
            });
            item.Children.Add(Caption(name));
            legend.Children.Add(item);
        }
        panel.Children.Add(legend);
        return panel;
    }

    /// <summary>The hour axis under a bar: 00 to 24 every <paramref name="step"/> hours.</summary>
    static FrameworkElement Axis(int step)
    {
        var columns = 24 / step;
        var axis = new Grid { Height = 14 };
        for (var i = 0; i < columns; i++) axis.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var h = 0; h <= 24; h += step)
        {
            var label = new TextBlock
            {
                Text = h.ToString("00"), FontSize = 10.5, FontWeight = FontWeights.Medium,
                Foreground = Brush("TextFillColorSecondaryBrush"),
                HorizontalAlignment = h == 24 ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            };
            if (h is > 0 and < 24) label.RenderTransform = new TranslateTransform { X = -7 };
            Grid.SetColumn(label, Math.Min(columns - 1, h / step));
            axis.Children.Add(label);
        }
        return axis;
    }

    /// <param name="overflow">
    /// Collapsed card, today's bar alone: the part of the band and the history's line past
    /// midnight goes round again in a thin strip under the bar, from its left edge.
    /// </param>
    FrameworkElement StripRow(string label, Slot[]? slots, double? now, bool emergency, bool selected, Action select, int axisStep = 0,
        double dayStart = 0, bool overflow = false)
    {
        var row = new StackPanel { Spacing = 3, Background = new SolidColorBrush(Colors.Transparent) };
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock
        {
            Text = label, Style = Style("BodyTextBlockStyle"),
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = Brush(selected ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush"),
        });
        var total = Caption(OutageCard.StripTotal(slots));
        Grid.SetColumn(total, 1);
        head.Children.Add(total);
        row.Children.Add(head);

        // The bar, inset 5 px top and bottom so the "now" hand sticks out.
        var bar = new Grid { Height = StripHeight - 10 };
        Grid? band = null;
        Grid? nextDay = null;
        Border? nextRoom = null;
        var clip = new Border { CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 5, 0, 5), Child = bar };
        // Not published yet: the day's empty bar, darker, with its hour lines and the band.
        if (slots is null) clip.Background = new SolidColorBrush(Ink()) { Opacity = 0.07 };
        var runs = slots is null ? Array.Empty<SlotRun>() : OutageCard.Runs(slots, now);
        var known = slots ?? [];
        foreach (var run in runs)
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(run.To - run.From, GridUnitType.Star) });
            // A 2 px gap where the state changes.
            var changeBefore = run.From > 0 && run.From == Math.Round(run.From) && known[(int)run.From - 1] != run.Slot;
            var changeAfter = run.To < 48 && run.To == Math.Round(run.To) && known[(int)run.To] != run.Slot;
            var cell = new Rectangle
            {
                Fill = SlotBrush(run.Slot, emergency, run.Past),
                Margin = new Thickness(changeBefore ? 1 : 0, 0, changeAfter ? 1 : 0, 0),
            };
            Grid.SetColumn(cell, bar.ColumnDefinitions.Count - 1);
            bar.Children.Add(cell);
        }
        if (slots is null) bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        // Not published yet: the guess as faded bars.
        if (slots is null && dayStart >= 48 && Guess is { } guess)
        {
            var guessed = new Grid { IsHitTestVisible = false };
            for (var i = 0; i < 48; i++) guessed.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foreach (var (gFrom, gTo, shade) in GuessRuns(guess))
            {
                // Darker the likelier; neighbours with the same shade join up.
                var cell = new Rectangle { Fill = new SolidColorBrush(GuessColour()) { Opacity = shade }, Margin = new Thickness(gFrom == 0 ? 1 : 0, 0, gTo == 48 ? 1 : 0, 0) };
                Grid.SetColumn(cell, gFrom);
                Grid.SetColumnSpan(cell, gTo - gFrom);
                guessed.Children.Add(cell);
            }
            bar.Children.Add(guessed);
        }
        // Faint lines every 3 hours.
        var lines = new Grid();
        for (var i = 0; i < 8; i++) lines.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 1; i < 8; i++)
        {
            if (slots is not null && slots[i * 6] != slots[i * 6 - 1]) continue; // a gap is there already
            var tick = new Rectangle
            {
                Width = 1, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-0.5, 0, 0, 0),
                Fill = new SolidColorBrush(Ink()) { Opacity = 0.18 },
            };
            Grid.SetColumn(tick, i);
            lines.Children.Add(tick);
        }
        Grid.SetColumnSpan(lines, Math.Max(1, bar.ColumnDefinitions.Count));
        bar.Children.Add(lines);

        // How long the battery would last if the grid went off now, shown while hovered; on battery, all the time.
        if (_bandNow is { } bandNow && IfGridOffNow is not null)
        {
            band = new Grid { IsHitTestVisible = false, Visibility = BandStart };
            for (var i = 0; i < 3; i++) band.ColumnDefinitions.Add(new ColumnDefinition());
            var fill = new Rectangle();
            Grid.SetColumn(fill, 1);
            band.Children.Add(fill);
            // The history's line, through the middle of the bar, with its own span.
            var historyRow = new Grid();
            for (var i = 0; i < 3; i++) historyRow.ColumnDefinitions.Add(new ColumnDefinition());
            var historyLine = new Rectangle { Height = 3, RadiusX = 1.5, RadiusY = 1.5, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(historyLine, 1);
            historyRow.Children.Add(historyLine);
            Grid.SetColumnSpan(historyRow, 3);
            band.Children.Add(historyRow);
            Grid.SetColumnSpan(band, Math.Max(1, bar.ColumnDefinitions.Count));
            bar.Children.Add(band);
            // The next day's part, for the collapsed card: the same band and line, thinner.
            Rectangle? nextFill = null, nextLine = null;
            Grid? nextLineRow = null;
            if (overflow)
            {
                nextDay = new Grid { Height = 8, IsHitTestVisible = false, Visibility = BandStart };
                for (var i = 0; i < 3; i++) nextDay.ColumnDefinitions.Add(new ColumnDefinition());
                nextFill = new Rectangle { RadiusX = 3, RadiusY = 3 };
                Grid.SetColumn(nextFill, 1);
                nextDay.Children.Add(nextFill);
                nextLineRow = new Grid();
                for (var i = 0; i < 3; i++) nextLineRow.ColumnDefinitions.Add(new ColumnDefinition());
                nextLine = new Rectangle { Height = 2, RadiusX = 1, RadiusY = 1, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(nextLine, 1);
                nextLineRow.Children.Add(nextLine);
                Grid.SetColumnSpan(nextLineRow, 3);
                nextDay.Children.Add(nextLineRow);
                _bandHosts.Add(nextDay);
                // Room under the bar only while the band or the line runs past midnight.
                nextRoom = new Border { Height = nextDay.Height, Child = nextDay, Margin = new Thickness(0, -2, 0, 0), Visibility = Visibility.Collapsed };
            }
            void Place(GridOffProjection? p, ColumnDefinitionCollection columns, Rectangle shape, Color colour, double strength, double day)
            {
                var span = p is null ? default : BandSpan(p, bandNow);
                double a = Math.Max(span.From, day), b = Math.Min(span.To, day + 48);
                if (p is null || b <= a)
                {
                    shape.Fill = null;
                    return;
                }
                columns[0].Width = new GridLength(Math.Max(a - day, 0.001), GridUnitType.Star);
                columns[1].Width = new GridLength(b - a, GridUnitType.Star);
                columns[2].Width = new GridLength(Math.Max(day + 48 - b, 0.001), GridUnitType.Star);
                var brush = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
                foreach (var at in BandStops(span, a, b))
                    brush.GradientStops.Add(new GradientStop { Color = BandColour(span, at, colour, strength), Offset = (at - a) / (b - a) });
                shape.Fill = brush;
            }
            _bandUpdates.Add(() =>
            {
                if (IfGridOffNow is not { } p) return;
                Place(p, band.ColumnDefinitions, fill, Blue, 150, dayStart);
                Place(IfGridOffByHistory, historyRow.ColumnDefinitions, historyLine, HistoryBlue, 235, dayStart);
                if (nextDay is not null && nextRoom is not null)
                {
                    var past = BandSpan(p, bandNow).To > dayStart + 48
                        || IfGridOffByHistory is { } h && BandSpan(h, bandNow).To > dayStart + 48;
                    var shown = past ? Visibility.Visible : Visibility.Collapsed;
                    if (nextRoom.Visibility != shown)
                    {
                        nextRoom.Visibility = shown;
                        // The window fits itself to the card a moment later.
                        HeightChanged?.Invoke();
                    }
                    Place(p, nextDay.ColumnDefinitions, nextFill!, Blue, 150, dayStart + 48);
                    Place(IfGridOffByHistory, nextLineRow!.ColumnDefinitions, nextLine!, HistoryBlue, 235, dayStart + 48);
                }
            });
            _bandUpdates[^1]();
            _bandHosts.Add(band);
        }
        if (slots is null)
            bar.Children.Add(new TextBlock
            {
                Text = Loc.T("Not published yet"), FontSize = 11, Foreground = Brush("TextFillColorSecondaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });

        var strip = new Grid { Height = StripHeight, Opacity = selected ? 1 : 0.85 };
        strip.Children.Add(clip);
        // Hovering the bar shows the exact times of the stretch under the mouse.
        bar.Background = new SolidColorBrush(Colors.Transparent);
        Hover(strip, [bar], "bar " + label, slots,
            p => strip.ActualWidth > 0 ? (int)(p.X / strip.ActualWidth * 48) : null,
            band is null ? null : BandText,
            band is null ? null : ShowBands,
            slots is null && dayStart >= 48 ? Guess : null);
        if (now is >= 0 and < 48)
        {
            // A hand across the strip, sticking out above and below.
            var hand = new Grid();
            hand.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(now.Value, GridUnitType.Star) });
            hand.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48 - now.Value, GridUnitType.Star) });
            hand.Children.Add(new Rectangle
            {
                Width = 3, RadiusX = 1.5, RadiusY = 1.5, Margin = new Thickness(0, 1.5, -1.5, 1.5),
                HorizontalAlignment = HorizontalAlignment.Right, Fill = new SolidColorBrush(Blue),
            });
            strip.Children.Add(hand);
        }
        row.Children.Add(strip);
        // Its room is kept while the band is hidden, so hovering doesn't move the hours below.
        if (nextRoom is not null) row.Children.Add(nextRoom);
        if (axisStep > 0) row.Children.Add(Axis(axisStep));

        row.Tapped += (_, _) => select();
        AutomationProperties.SetName(row, $"{label}: {OutageCard.StripTotal(slots)}");
        return row;
    }

    /// <summary>
    /// Green with power, the text colour at half strength without, orange for maybe, or the
    /// colours chosen in Settings; faded when past.
    /// </summary>
    Brush SlotBrush(Slot? slot, bool emergency, bool past)
    {
        var ink = Ink();
        var offColour = _colours().Off is { } o ? Custom(o) : null;
        (Color color, double opacity) = emergency && slot is not null
            ? (Colour("SystemFillColorCriticalBrush"), 0.45)
            : slot switch
            {
                Slot.On => (OnColour(), 1.0),
                Slot.Off => offColour is { } c ? (c, 1.0) : (ink, 0.5),
                Slot.Maybe => (MaybeColour(), 1.0),
                _ => (ink, 0.08),
            };
        return new SolidColorBrush(color) { Opacity = past ? opacity * 0.35 : opacity };
    }

    static Color Ink() => Colour("TextFillColorPrimaryBrush");

    Color OnColour() => _colours().On is { } t && Custom(t) is { } c ? c : Colour("SystemFillColorSuccessBrush");

    Color MaybeColour() => _colours().Maybe is { } t && Custom(t) is { } c ? c : Orange;

    static Color? Custom(string text) => OutageColour.Parse(text) is { } c ? Color.FromArgb(255, c.R, c.G, c.B) : null;

    static Color Colour(string key) => Brush(key) is SolidColorBrush b ? b.Color : Colors.Gray;

    /// <summary>A small segmented control: toggle buttons side by side, one of them on.</summary>
    static FrameworkElement Segmented(string name, int selected, Action<int> pick, params (object Content, string Tip)[] items)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        AutomationProperties.SetName(panel, name);
        for (var i = 0; i < items.Length; i++)
        {
            var index = i;
            var button = new ToggleButton
            {
                Content = items[i].Content, IsChecked = i == selected, MinHeight = 28, MinWidth = 32,
                Padding = new Thickness(8, 2, 8, 4), VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTipService.SetToolTip(button, items[i].Tip);
            AutomationProperties.SetName(button, items[i].Tip);
            button.Click += (_, _) =>
            {
                if (index == selected) button.IsChecked = true; // stays on, like a segment
                else pick(index);
            };
            panel.Children.Add(button);
        }
        return panel;
    }

    static TextBlock Text(string text) => new() { Text = text, Style = Style("CaptionTextBlockStyle") };

    static FontIcon Glyph(string glyph) => new() { Glyph = glyph, FontSize = 14 };

    static TextBlock Caption(string text) => new()
    {
        Text = text, Style = Style("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap,
        Foreground = Brush("TextFillColorSecondaryBrush"),
    };

    static Style? Style(string key) =>
        Application.Current.Resources.TryGetValue(key, out var s) ? s as Style : null;

    static Brush Brush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var b) && b is Brush brush ? brush : new SolidColorBrush(Colors.Gray);
}
