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
        var direction = net > IdleWatts ? 1 : net < -IdleWatts ? -1 : 0;
        if (direction != 0 && _direction != 0 && direction != _direction) Clear();
        if (direction != 0) _direction = direction;

        _points.Enqueue((r.Updated, r.TotalIn, r.TotalOut, net));
        _sumIn += r.TotalIn;
        _sumOut += r.TotalOut;
        _sumNet += net;
        while (_points.Count > 0 && _points.Peek().T < r.Updated - Window)
        {
            var old = _points.Dequeue();
            _sumIn -= old.In;
            _sumOut -= old.Out;
            _sumNet -= old.Net;
        }
    }

    /// <summary>The time to full or empty for <paramref name="latest"/>'s battery level at the average power.</summary>
    public Eta? Estimate(Reading latest) => latest.ReportedEta ?? (Net is { } net ? latest.EtaFor(net) : latest.Eta);

    public void Clear()
    {
        _points.Clear();
        _sumIn = _sumOut = _sumNet = 0;
        _direction = 0;
    }
}
