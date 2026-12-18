// SPDX-License-Identifier: GPL-2.0-or-later
// Finds the outage queue of an address on the operator's own service: picks the
// city, street and house step by step (some operators start with a district) and
// shows the queue. Ukrainian build only. Follows the Mac app's AddressLookupSheet
// (Sources/BluettiMonitor/SettingsView.swift on the ukraine branch).

using Bluetti.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace PowerMonitor;

sealed class AddressLookupDialog
{
    readonly OutageRegion _region;
    readonly AddressLookup _lookup;
    readonly ContentDialog _dialog;
    readonly List<LookupItem> _chosen = [];
    readonly StackPanel _chosenRows = new() { Spacing = 4 };
    // Ukrainian, so spelling and text prediction follow the operators' names.
    readonly TextBox _query = new() { Language = AddressLookup.AddressLanguage };
    readonly ListView _options = new() { Height = 220, SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true };
    readonly TextBlock _message = new()
    {
        TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12), Style = Style("CaptionTextBlockStyle"),
    };
    readonly ProgressRing _loading = new() { IsActive = false, Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Center };
    readonly Grid _list = new();
    readonly TextBlock _result = new() { Style = Style("SubtitleTextBlockStyle") };
    readonly TextBlock _resultMessage = new() { TextWrapping = TextWrapping.Wrap };
    readonly StackPanel _resultPanel = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    readonly TextBlock _resultLoading = new() { Text = Loc.T("Looking up the queue..."), VerticalAlignment = VerticalAlignment.Center };
    CancellationTokenSource? _cts;
    nint? _keyboard;
    string? _queue;

    public AddressLookupDialog(XamlRoot root, OutageRegion region)
    {
        _region = region;
        _lookup = AddressLookup.For(region.Address!);
        _query.TextChanged += (_, _) => Refresh();
        // Typing starts in Ukrainian: while the box has the focus, the keyboard switches to a
        // Ukrainian layout if Windows has one, and back to the one before when it loses it.
        _query.GotFocus += (_, _) => _keyboard ??= Native.UseUkrainianKeyboard();
        _query.LostFocus += (_, _) => { if (_keyboard is { } k) Native.RestoreKeyboard(k); _keyboard = null; };
        _options.ItemClick += (_, e) =>
        {
            // For a ListViewItem added as is, WinUI reports its Content as the clicked
            // item, not the ListViewItem, so find the row that holds it.
            var row = e.ClickedItem as ListViewItem
                ?? _options.Items.OfType<ListViewItem>().FirstOrDefault(i => ReferenceEquals(i.Content, e.ClickedItem));
            if (row?.Tag is LookupItem item) Choose(item);
        };
        _list.Children.Add(_options);
        _list.Children.Add(_message);
        _list.Children.Add(_loading);
        _loading.VerticalAlignment = VerticalAlignment.Center;
        _resultPanel.Children.Add(new ProgressRing { IsActive = true, Width = 16, Height = 16 });
        _resultPanel.Children.Add(_resultLoading);

        var panel = new StackPanel { Spacing = 12, Width = 400 };
        panel.Children.Add(new TextBlock { Text = Loc.T(region.OperatorName), Style = Style("CaptionTextBlockStyle"), Opacity = 0.75 });
        panel.Children.Add(_chosenRows);
        panel.Children.Add(_query);
        panel.Children.Add(_list);
        panel.Children.Add(_resultPanel);
        panel.Children.Add(_result);
        panel.Children.Add(_resultMessage);

        _dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = Loc.T("Find your queue"),
            Content = panel,
            PrimaryButtonText = Loc.T("Use this queue"),
            CloseButtonText = Loc.T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        _dialog.Closed += (_, _) => { if (_keyboard is { } k) Native.RestoreKeyboard(k); _keyboard = null; };
        Show();
    }

    /// <summary>The address as picked, a place per step, once <see cref="PickAsync"/> returned a queue.</summary>
    public IReadOnlyList<LookupItem> Chosen => _chosen.ToList();

    /// <summary>The queue the person picked, or null.</summary>
    public async Task<string?> PickAsync()
    {
        var answer = await _dialog.ShowAsync();
        _cts?.Cancel();
        return answer == ContentDialogResult.Primary ? _queue : null;
    }

    void Choose(LookupItem item)
    {
        _chosen.Add(item);
        _query.Text = "";
        Show();
    }

    void Back(int step)
    {
        _chosen.RemoveRange(step, _chosen.Count - step);
        _query.Text = "";
        Show();
    }

    /// <summary>The steps chosen so far, with Change, and the next step's search box.</summary>
    void Show()
    {
        var steps = _lookup.Steps;
        _chosenRows.Children.Clear();
        for (var i = 0; i < _chosen.Count; i++)
        {
            var step = i;
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = Loc.T(steps[i]), Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center });
            var name = new TextBlock { Text = _chosen[i].Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
            var change = new HyperlinkButton { Content = Loc.T("Change"), Padding = new Thickness(4, 0, 4, 0) };
            change.Click += (_, _) => Back(step);
            Grid.SetColumn(change, 2);
            row.Children.Add(change);
            _chosenRows.Children.Add(row);
        }
        var picking = _chosen.Count < steps.Count;
        _query.Visibility = _list.Visibility = picking ? Visibility.Visible : Visibility.Collapsed;
        if (picking)
        {
            _query.Header = Loc.T(steps[_chosen.Count]);
            _query.PlaceholderText = _lookup.ListsAll(_chosen.Count) ? Loc.T("Filter") : Loc.T("Start typing");
            _query.Focus(FocusState.Programmatic);
        }
        _queue = null;
        _dialog?.IsPrimaryButtonEnabled = false;
        Refresh();
    }

    async void Refresh()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var ct = cts.Token;
        _message.Text = "";
        var steps = _lookup.Steps;
        _resultPanel.Visibility = Visibility.Collapsed;
        _result.Text = _resultMessage.Text = "";

        if (_chosen.Count == steps.Count)
        {
            _resultPanel.Visibility = Visibility.Visible;
            try
            {
                var r = await _lookup.QueueAsync(_chosen.ToList(), ct);
                if (ct.IsCancellationRequested) return;
                _queue = r.Queue;
                _result.Text = r.Queue is { } q ? Loc.F("Queue {0}", q) : "";
                _resultMessage.Text = r.Message ?? "";
                _dialog.IsPrimaryButtonEnabled = _queue is not null;
            }
            catch (Exception e)
            {
                // A newer refresh or closing the dialog cancelled this one: nothing to show.
                // Letting it escape this async void would take the whole app down.
                if (ct.IsCancellationRequested) return;
                _resultMessage.Text = Describe(e);
            }
            finally
            {
                if (!ct.IsCancellationRequested) _resultPanel.Visibility = Visibility.Collapsed;
            }
            return;
        }

        var step = _chosen.Count;
        var query = _query.Text;
        if (!_lookup.ListsAll(step))
        {
            // Searching as you type: wait for a pause.
            try { await Task.Delay(350, ct); }
            catch (OperationCanceledException) { return; }
        }
        _loading.IsActive = true;
        _options.Items.Clear();
        try
        {
            var options = await _lookup.OptionsAsync(step, _chosen.ToList(), query, ct);
            if (ct.IsCancellationRequested) return;
            foreach (var o in options) _options.Items.Add(new ListViewItem { Content = o.Name, Tag = o });
            if (options.Count == 0)
                _message.Text = query.Length == 0 && !_lookup.ListsAll(step) ? Loc.T("Type a few letters") : Loc.T("Nothing found");
        }
        catch (Exception e)
        {
            if (ct.IsCancellationRequested) return; // see above
            _message.Text = Describe(e);
        }
        finally
        {
            if (!ct.IsCancellationRequested) _loading.IsActive = false;
        }
    }

    static string Describe(Exception e) => e switch
    {
        LookupNotFoundException => Loc.T("Not found"),
        TaskCanceledException => Loc.T("No answer in 25 seconds"),
        HttpRequestException { StatusCode: { } code } => Loc.F("The server answered {0}", (int)code),
        HttpRequestException => Loc.T("No connection to the server"),
        _ => e.Message,
    };

    static Style? Style(string key) =>
        Application.Current.Resources.TryGetValue(key, out var s) ? s as Style : null;
}
