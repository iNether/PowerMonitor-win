// SPDX-License-Identifier: GPL-2.0-or-later
// Keeps the planned outage schedule for the region and sub-queue chosen in
// Settings: loads the saved copy at once, downloads today and tomorrow every
// 15 minutes (3 after a failure) and saves what it got, so the schedule stays
// known when an outage takes the internet down too. Ukrainian build only.

using Bluetti.Core;
using Microsoft.UI.Dispatching;

namespace PowerMonitor;

sealed class OutageService : IDisposable
{
    readonly DispatcherQueue _ui;
    CancellationTokenSource? _cts;
    string? _region;
    // Looks the saved address up again every 1 to 5 hours, when Settings keeps it.
    CancellationTokenSource? _addressCts;
    string? _address;
    static readonly TimeSpan AddressRetry = TimeSpan.FromHours(1);

    /// <summary>A new random wait of 1 to 5 hours before each look-up, as the user asked.</summary>
    static TimeSpan AddressEvery() => TimeSpan.FromMinutes(Random.Shared.Next(60, 5 * 60 + 1));

    public OutageService(DispatcherQueue ui) => _ui = ui;

    /// <summary>The schedule, the queue, a download or the error changed. Raised on the UI thread.</summary>
    public event Action? Changed;

    public bool On { get; private set; }
    public string Queue { get; private set; } = "1.1";
    public OutageRegion Region { get; private set; } = OutageSources.Region(OutageSources.DefaultRegion)!;
    public IReadOnlyList<DaySchedule> Days { get; private set; } = [];

    /// <summary>
    /// The plans of past days as well as today's and tomorrow's, for the history chart: each day's
    /// last published plan, kept as long as Settings' "Keep every minute for".
    /// </summary>
    public IReadOnlyList<DaySchedule> PlanDays { get; private set; } = [];
    /// <summary>
    /// The whole plans are kept as long as Settings' "Keep every minute for" (and a day), for the
    /// guess at tomorrow and the chart; older days are in the history's 15-minute steps, which keep
    /// the queue's plan for two years and more.
    /// </summary>
    TimeSpan _keep = TimeSpan.FromDays(AppSettings.DefaultKeepMinutes / 1440 + 1);

    /// <summary>The days of whole plans kept for a "Keep every minute for" of so many minutes.</summary>
    public static TimeSpan PlanKeep(int keepMinutes) => TimeSpan.FromDays(Math.Max(1, Math.Ceiling(keepMinutes / 1440.0)) + 1);
    public IReadOnlyList<OffPeriod> Periods { get; private set; } = [];
    public DateTimeOffset? Updated { get; private set; }
    public string? Error { get; private set; }
    public string? Emergency { get; private set; }

    /// <summary>The sub-queues the operator publishes, or the usual 1.1–6.2 before anything is loaded.</summary>
    public IReadOnlyList<string> Queues => OutageSchedule.QueuesIn(Days);

    public string Status => Moved is { } m && DateTimeOffset.Now - m.At < TimeSpan.FromDays(1)
        ? $"{m.Text}\n{OutageText.Status(Days, Updated, Error, DateTimeOffset.Now)}"
        : OutageText.Status(Days, Updated, Error, DateTimeOffset.Now);

    /// <summary>The operator moved the saved address to another queue: shown under the schedule for a day.</summary>
    public (string Text, DateTimeOffset At)? Moved { get; private set; }

    /// <summary>The saved address is now in this queue, not the one in Settings. Raised on the UI thread.</summary>
    public event Action<string>? QueueFound;

    public void NoteMove(string from, string to) =>
        Moved = (Loc.F("The operator moved your address from queue {0} to {1}.", from, to), DateTimeOffset.Now);

    /// <summary>Follows the settings: starts, stops, or switches region or queue.</summary>
    public void Apply(AppSettings s)
    {
        var region = OutageSources.Region(s.OutageRegion) ?? OutageSources.Region(OutageSources.DefaultRegion)!;
        var restart = s.OutagesOn != On || region.Id != _region;
        On = s.OutagesOn;
        Queue = s.OutageQueue;
        if (region.Id != _region)
        {
            _region = region.Id;
            Region = region;
            Days = OutageSchedule.Load(OutageSchedule.PathFor(region.Id));
            PlanDays = OutageSchedule.Load(OutageSchedule.HistoryPathFor(region.Id));
            Updated = null;
            Error = null;
            Emergency = null;
        }
        Periods = Outages.OffPeriods(Days, Queue);
        _keep = PlanKeep(s.HistoryKeepMinutes);
        RememberPlans(region);
        WatchAddress(region, s);
        if (restart)
        {
            Stop();
            if (On)
            {
                _cts = new CancellationTokenSource();
                _ = LoopAsync(region, _cts.Token);
            }
        }
        Changed?.Invoke();
    }

    /// <summary>Adds the current days to the kept plans and drops those older than the minutes are kept; saves when that changes them.</summary>
    void RememberPlans(OutageRegion region)
    {
        var plans = OutageSchedule.Remember(PlanDays, Days, DateTimeOffset.Now, _keep);
        if (plans.SequenceEqual(PlanDays)) return;
        PlanDays = plans;
        try { OutageSchedule.Save(OutageSchedule.HistoryPathFor(region.Id), plans); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Downloads now, as after a change of region (from the flyout's Refresh).</summary>
    public void Refresh()
    {
        if (!On) return;
        Stop();
        _cts = new CancellationTokenSource();
        _ = LoopAsync(Region, _cts.Token);
    }

    async Task LoopAsync(OutageRegion region, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var ok = true;
            try
            {
                var fetched = await Task.Run(() => OutageFetcher.FetchAsync(region, ct), ct);
                _ui.TryEnqueue(() => Got(region, fetched));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                ok = false;
                var message = e switch
                {
                    TaskCanceledException => Loc.T("no answer in 25 seconds"),
                    HttpRequestException { StatusCode: { } code } => Loc.F("the server answered {0}", (int)code),
                    HttpRequestException => Loc.T("no connection to the server"),
                    _ => e.Message,
                };
                _ui.TryEnqueue(() => Failed(region, message));
            }
            try { await Task.Delay(ok ? OutageSchedule.RefreshEvery : OutageSchedule.RetryEvery, ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    void Got(OutageRegion region, ScheduleFetch fetched)
    {
        // The region was changed while this was loading.
        if (region.Id != _region || !On) return;
        var days = OutageSchedule.Merge(Days, fetched.Days, DateTimeOffset.Now);
        if (!days.SequenceEqual(Days))
        {
            Days = days;
            try { OutageSchedule.Save(OutageSchedule.PathFor(region.Id), days); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        RememberPlans(region);
        Emergency = fetched.Emergency;
        Updated = DateTimeOffset.Now;
        Error = null;
        Periods = Outages.OffPeriods(Days, Queue);
        Changed?.Invoke();
    }

    void Failed(OutageRegion region, string message)
    {
        if (region.Id != _region || !On) return;
        Error = message;
        Changed?.Invoke();
    }

    /// <summary>Starts or stops the daily look-up of the saved address.</summary>
    void WatchAddress(OutageRegion region, AppSettings s)
    {
        var address = On && s.KeepOutageAddress && s.OutageAddress is { } a && a.Region == region.Id
            && region.Address is not null && a.Items.Count > 0 ? a : null;
        var key = address is null ? null : $"{region.Id}|{string.Join("|", address.Items.Select(i => i.Id))}";
        if (key == _address) return;
        _address = key;
        _addressCts?.Cancel();
        _addressCts?.Dispose();
        _addressCts = null;
        if (address is null) return;
        _addressCts = new CancellationTokenSource();
        _ = AddressLoopAsync(region, address, _addressCts.Token);
    }

    async Task AddressLoopAsync(OutageRegion region, SavedAddress address, CancellationToken ct)
    {
        var wait = AddressEvery();
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(wait, ct); }
            catch (OperationCanceledException) { return; }
            try
            {
                var lookup = AddressLookup.For(region.Address!);
                var found = await Task.Run(() => lookup.QueueAsync(address.Items, ct), ct);
                wait = found.Queue is null ? AddressRetry : AddressEvery();
                if (found.Queue is { } queue)
                    _ui.TryEnqueue(() =>
                    {
                        if (!ct.IsCancellationRequested && queue != Queue) QueueFound?.Invoke(queue);
                    });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception) { wait = AddressRetry; } // offline or the service is down: try again later
        }
    }

    void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose()
    {
        Stop();
        _addressCts?.Cancel();
    }
}
