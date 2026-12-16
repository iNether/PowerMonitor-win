// SPDX-License-Identifier: GPL-2.0-or-later
// Keeps the planned outage schedule for the region and sub-queue chosen in
// Settings: loads the saved copy at once, downloads today and tomorrow every
// 15 minutes (3 after a failure) and saves what it got, so the schedule stays
// known when an outage takes the internet down too. Ukrainian build only.

using Bluetti.Core;
using Microsoft.UI.Dispatching;

namespace PowerStationMonitor;

sealed class OutageService : IDisposable
{
    readonly DispatcherQueue _ui;
    CancellationTokenSource? _cts;
    string? _region;

    public OutageService(DispatcherQueue ui) => _ui = ui;

    /// <summary>The schedule, the queue, a download or the error changed. Raised on the UI thread.</summary>
    public event Action? Changed;

    public bool On { get; private set; }
    public string Queue { get; private set; } = "1.1";
    public OutageRegion Region { get; private set; } = OutageSources.Region(OutageSources.DefaultRegion)!;
    public IReadOnlyList<DaySchedule> Days { get; private set; } = [];
    public IReadOnlyList<OffPeriod> Periods { get; private set; } = [];
    public DateTimeOffset? Updated { get; private set; }
    public string? Error { get; private set; }
    public string? Emergency { get; private set; }

    /// <summary>The sub-queues the operator publishes, or the usual 1.1–6.2 before anything is loaded.</summary>
    public IReadOnlyList<string> Queues => OutageSchedule.QueuesIn(Days);

    public string Status => OutageText.Status(Days, Updated, Error, DateTimeOffset.Now);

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
            Updated = null;
            Error = null;
            Emergency = null;
        }
        Periods = Outages.OffPeriods(Days, Queue);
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
                    TaskCanceledException => "no answer in 25 seconds",
                    HttpRequestException { StatusCode: { } code } => $"the server answered {(int)code}",
                    HttpRequestException => "no connection to the server",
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

    void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose() => Stop();
}
