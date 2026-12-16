// SPDX-License-Identifier: GPL-2.0-or-later
// Theme brushes that follow light and dark mode. A brush looked up in code is the
// one for the theme at that moment: switch Windows to light mode and text set up
// earlier stays white. Brushes set through here are looked up again when the theme
// changes.

using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace PowerMonitor;

sealed class ThemeBrushes
{
    readonly List<(DependencyObject Target, DependencyProperty Property, string Key)> _set = [];

    /// <summary>Sets the property to the theme brush now and again on every theme change.</summary>
    public void Set(DependencyObject target, DependencyProperty property, string key)
    {
        _set.Add((target, property, key));
        target.SetValue(property, Brush(key));
    }

    /// <summary>Calls Apply whenever the element's theme changes (it reaches the whole window).</summary>
    public void Watch(FrameworkElement root) =>
        // Later, so the app's resources have switched to the new theme first.
        root.ActualThemeChanged += (_, _) => root.DispatcherQueue.TryEnqueue(Apply);

    /// <summary>Looks every brush up again, for the theme now.</summary>
    public void Apply()
    {
        foreach (var (target, property, key) in _set) target.SetValue(property, Brush(key));
        Changed?.Invoke();
    }

    /// <summary>The theme changed: for the parts drawn in code.</summary>
    public event Action? Changed;

    public static Brush Brush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var b) && b is Brush brush ? brush : new SolidColorBrush(Colors.Gray);
}
