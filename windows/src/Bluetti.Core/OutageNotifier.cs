// SPDX-License-Identifier: GPL-2.0-or-later
// The outages build's notifications: about 10 minutes before a planned outage (off by
// default), and when the forecast says the battery won't last one. Each comes once per
// outage, however often the forecast changes its mind.

namespace Bluetti.Core;

public sealed class OutageNotifier(Func<AppSettings> settings)
{
    /// <summary>How long before the start the warning comes.</summary>
    public static readonly TimeSpan Ahead = TimeSpan.FromMinutes(10);

    // The outages already told about, by their start.
    readonly HashSet<DateTimeOffset> _warned = [];
    readonly HashSet<DateTimeOffset> _short = [];

    public List<Notice> Check(OutageInput i, string? station)
    {
        var s = settings();
        var notices = new List<Notice>();
        var text = station ?? "Power Monitor";
        // Forget outages long past, so the sets stay small.
        _warned.RemoveWhere(t => t < i.Now.AddDays(-2));
        _short.RemoveWhere(t => t < i.Now.AddDays(-2));

        var next = i.Periods.Where(p => p.Start > i.Now).OrderBy(p => p.Start).FirstOrDefault();
        if (next is not null && next.Start - i.Now <= Ahead && _warned.Add(next.Start) && s.NotifyOutageSoon)
        {
            var minutes = Math.Max(1, (int)Math.Round((next.Start - i.Now).TotalMinutes));
            notices.Add(new(NoticeKind.OutageSoon,
                Loc.F("Planned outage in {0} min: {1}–{2}", minutes, Outages.Clock(next.Start), Outages.Clock(next.PlannedEnd)),
                Loc.F("Queue {0}", i.Queue)));
        }

        if (!i.StationOff && OutageText.Forecast(i) is { Verdict: OutageVerdict.Short, Period: { } period } forecast
            && _short.Add(period.Start) && s.NotifyWontLast)
            notices.Add(new(NoticeKind.WontLast, Loc.T("The battery may not last the outage"),
                forecast.Runtime is { } m
                    ? Loc.F("Outage {0}–{1}; the battery lasts about {2}.", Outages.Clock(period.Start), Outages.Clock(period.PlannedEnd), Format.Minutes(m))
                    : text));
        return notices;
    }
}
