// SPDX-License-Identifier: GPL-2.0-or-later
// The power average behind the time until empty (or full). New in the Windows
// port; the Mac app estimates from each reading on its own, so its time jumps
// with every reading. See the plan's "Battery time estimates".

namespace Bluetti.Core;

/// <summary>
/// Input and output power averaged over the last few minutes (5 by default).
/// When the battery switches between charging and draining (the grid goes off,
/// the sun comes out, a big load starts or stops), the older readings no longer
/// say anything about the new state, so the average starts over.
/// </summary>
public sealed class PowerAverage(TimeSpan window)
{
    /// <summary>Net power below this, either way, counts as idle (noise or grid passthrough).</summary>
    public const double IdleWatts = 30;

    /// <summary>
    /// With nothing coming in (input at or below <see cref="IdleWatts"/>), a load above this still
    /// drains the battery and gets a time until empty: a 20 W router runs the battery down too.
    /// </summary>
    public const double SmallLoadWatts = 5;

    /// <summary>How far back the charge's own fall is looked at when the station reports no load.</summary>
    public static readonly TimeSpan DropWindow = TimeSpan.FromHours(1);
    /// <summary>The charge has to fall this many points, over at least half of <see cref="DropWindow"/>.</summary>
    public const double MinDrop = 2;

    readonly Queue<(DateTimeOffset T, double Soc)> _soc = new();

    public static readonly TimeSpan DefaultWindow = TimeSpan.FromMinutes(5);

    readonly Queue<(DateTimeOffset T, double In, double Out, double Net)> _points = new();
    double _sumIn, _sumOut, _sumNet;
    int _direction; // +1 charging, -1 draining, 0 idle or unknown

    public PowerAverage() : this(DefaultWindow) { }

    public TimeSpan Window { get; } = window;

    /// <summary>Readings in the average.</summary>
    public int Count => _points.Count;

    /// <summary>How much time the average covers so far.</summary>
    public TimeSpan Span => _points.Count < 2 ? TimeSpan.Zero : _points.Last().T - _points.Peek().T;

    public double? Input => _points.Count == 0 ? null : _sumIn / _points.Count;
    public double? Output => _points.Count == 0 ? null : _sumOut / _points.Count;

    /// <summary>Average power into the battery (<see cref="Reading.Net"/>), in W; null before the first reading.</summary>
    public double? Net => _points.Count == 0 ? null : _sumNet / _points.Count;

    /// <summary>Adds a reading. Readings without input or output power are skipped.</summary>
    public void Add(Reading r)
    {
        if (r.AcIn is null || r.AcOut is null) return;
        if (_points.Count > 0 && r.Updated <= _points.Last().T) return; // out of order or repeated
        var net = r.Net;
        var direction = net > IdleWatts ? 1 : Draining(net, r.TotalIn) ? -1 : 0;
        if (direction != 0 && _direction != 0 && direction != _direction) Clear();
        if (direction != 0) _direction = direction;

        _points.Enqueue((r.Updated, r.TotalIn, r.TotalOut, net));
        _sumIn += r.TotalIn;
        _sumOut += r.TotalOut;
        _sumNet += net;
        // The charge, for stations that report no load while the battery still runs down.
        if (r.TotalIn > IdleWatts) _soc.Clear();
        else if (r.Soc is { } soc) _soc.Enqueue((r.Updated, soc));
        while (_soc.Count > 0 && _soc.Peek().T < r.Updated - DropWindow) _soc.Dequeue();
        while (_points.Count > 0 && _points.Peek().T < r.Updated - Window)
        {
            var old = _points.Dequeue();
            _sumIn -= old.In;
            _sumOut -= old.Out;
            _sumNet -= old.Net;
        }
    }

    /// <summary>The time to full or empty for <paramref name="latest"/>'s battery level at the average power.</summary>
    public Eta? Estimate(Reading latest) =>
        latest.ReportedEta ?? (Net is { } net ? latest.EtaFor(net) : latest.Eta) ?? FromDrop(latest);

    /// <summary>Discharging: more than <see cref="IdleWatts"/> going out, or more than <see cref="SmallLoadWatts"/> with nothing coming in.</summary>
    public static bool Draining(double net, double input) =>
        net < -(input <= IdleWatts ? SmallLoadWatts : IdleWatts);

    /// <summary>
    /// The time until empty from how fast the charge fell over the last hour, for a station
    /// that shows no load while its battery still runs down; null without such a fall.
    /// </summary>
    Eta? FromDrop(Reading latest)
    {
        if (latest.TotalIn > IdleWatts || latest.Soc is not { } soc || soc <= 0 || _soc.Count < 2) return null;
        var (t0, first) = _soc.Peek();
        var hours = (latest.Updated - t0).TotalHours;
        var drop = first - soc;
        if (hours < DropWindow.TotalHours / 2 || drop < MinDrop) return null;
        var minutes = soc / (drop / hours) * 60;
        return minutes > Reading.MaxEtaMinutes ? null : new Eta.ToEmpty((int)Math.Round(minutes, MidpointRounding.AwayFromZero));
    }

    public void Clear()
    {
        _points.Clear();
        _sumIn = _sumOut = _sumNet = 0;
        _direction = 0;
        _soc.Clear();
    }
}
