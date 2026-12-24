// SPDX-License-Identifier: GPL-2.0-or-later
// Windows notifications, each with its switch in Settings: low battery, charged, grid
// voltage in the red, the grid going off or coming back, the station out of reach, and
// an output switched by another app. Each fires once when its line is crossed and is
// armed again only once things are clearly back, so a value hovering at the line
// doesn't fire over and over. The app shows them; this decides when.

namespace Bluetti.Core;

public enum NoticeKind { LowBattery, Charged, GridRange, GridOff, GridBack, Disconnected, RemoteSwitch, OutageSoon, WontLast }

/// <summary>A notification to show: its title, and the line under it (the station's name).</summary>
public sealed record Notice(NoticeKind Kind, string Title, string Text);

/// <param name="Reading">The latest reading while connected; null otherwise.</param>
/// <param name="DisconnectedSince">Since when no reading comes in; null while connected.</param>
/// <param name="Station">The station's name or model, for the line under the title.</param>
public sealed record NoticeInput(DateTimeOffset Now, Reading? Reading, bool Connected, DateTimeOffset? DisconnectedSince, string? Station);

public sealed class Notifier(Func<AppSettings> settings)
{
    /// <summary>Points above the low-battery line, or below the charged one, before either fires again.</summary>
    public const double Rearm = 5;
    /// <summary>How long without a reading before the disconnected notification.</summary>
    public static readonly TimeSpan DisconnectedAfter = TimeSpan.FromMinutes(5);
    /// <summary>How long the voltage stays out of the red before that notification is armed again.</summary>
    static readonly TimeSpan RangeRearm = TimeSpan.FromMinutes(1);
    /// <summary>How long a change of the grid must hold: short with a grid voltage, longer when only AC input tells.</summary>
    static readonly TimeSpan GridHoldVoltage = TimeSpan.FromSeconds(30), GridHoldInput = TimeSpan.FromMinutes(2);

    bool _lowArmed = true;
    bool? _chargedArmed;
    bool _rangeArmed = true;
    DateTimeOffset? _rangeOkSince;
    bool? _gridOn;
    (bool On, DateTimeOffset Since)? _gridCandidate;
    bool _everConnected, _disconnectArmed = true;

    /// <summary>How long after a connection the notifications wait: the first readings can come before all of the station's values do.</summary>
    public static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(10);

    /// <summary>Whether the station connected less than <see cref="SettleTime"/> ago, when nothing it says is notified yet.</summary>
    public static bool Settling(bool connected, DateTimeOffset? connectedAt, DateTimeOffset now) =>
        connected && connectedAt is { } at && now - at < SettleTime;

    public List<Notice> Check(NoticeInput i)
    {
        var s = settings();
        var notices = new List<Notice>();
        var text = i.Station ?? "Power Monitor";
        if (i.Connected)
        {
            _everConnected = true;
            _disconnectArmed = true;
        }
        else if (_everConnected && _disconnectArmed && i.DisconnectedSince is { } since && i.Now - since >= DisconnectedAfter)
        {
            _disconnectArmed = false;
            if (s.NotifyDisconnected) notices.Add(new(NoticeKind.Disconnected, Loc.T("No connection to the station for 5 minutes"), text));
        }
        if (!i.Connected || i.Reading is not { } r) return notices;

        if (r.Soc is { } soc)
        {
            // Low: not while something charges it, since then it's on its way back up.
            var charging = r.TotalIn > r.TotalOut + PowerAverage.IdleWatts;
            if (soc >= s.LowBatteryPercent + Rearm) _lowArmed = true;
            else if (_lowArmed && soc <= s.LowBatteryPercent && !charging)
            {
                _lowArmed = false;
                if (s.NotifyLowBattery) notices.Add(new(NoticeKind.LowBattery, Loc.F("Battery low: {0}%", Round(soc)), text));
            }
            // Charged: only on the way up, not for a battery already full when the app starts.
            _chargedArmed ??= soc < s.ChargedPercent;
            if (soc <= s.ChargedPercent - Rearm) _chargedArmed = true;
            else if (_chargedArmed == true && soc >= s.ChargedPercent)
            {
                _chargedArmed = false;
                if (s.NotifyCharged) notices.Add(new(NoticeKind.Charged, Loc.F("Battery charged: {0}%", Round(soc)), text));
            }
        }

        // The red range, as on the taskbar and the slider in Settings; 0 V is the grid being off, not out of range.
        if (r.GridVoltage is { } v && v >= 1 && !r.GridVoltageHidden)
        {
            if (s.GridRange.Level(v) == VoltageLevel.Danger)
            {
                _rangeOkSince = null;
                if (_rangeArmed)
                {
                    _rangeArmed = false;
                    if (s.NotifyGridRange) notices.Add(new(NoticeKind.GridRange, Loc.F("Grid voltage out of range: {0}", Format.Voltage(v)), text));
                }
            }
            else
            {
                _rangeOkSince ??= i.Now;
                if (i.Now - _rangeOkSince >= RangeRearm) _rangeArmed = true;
            }
        }

        if (GridOn(r) is { } on)
        {
            var hold = r.GridVoltage is not null || r.GridVoltageHidden ? GridHoldVoltage : GridHoldInput;
            if (on == _gridOn) _gridCandidate = null;
            else
            {
                if (_gridCandidate is not { } c || c.On != on) _gridCandidate = (on, i.Now);
                if (i.Now - _gridCandidate.Value.Since >= hold || _gridOn is null)
                {
                    // The first state the app learns is no change: nothing to say.
                    var first = _gridOn is null;
                    _gridOn = on;
                    _gridCandidate = null;
                    if (!first && s.NotifyGrid)
                        notices.Add(on ? new(NoticeKind.GridBack, Loc.T("The grid is back"), text) : new(NoticeKind.GridOff, Loc.T("The grid is off"), text));
                }
            }
        }
        return notices;
    }

    /// <summary>
    /// Whether the grid is there: by its voltage where the station reports one, else by AC input
    /// (more than 30 W: on; under 1 W: off; between, no change, as a full battery with nothing
    /// plugged in draws next to nothing either way). Null when the reading can't tell.
    /// </summary>
    public static bool? GridOn(Reading r) =>
        r.IsBattery ? null
        : r.GridVoltageHidden ? true
        : r.GridVoltage is { } v ? v >= 1
        : r.AcIn is { } a ? a > PowerAverage.IdleWatts ? true : a < 1 ? false : null
        : null;

    /// <summary>An output switched by another app or Home Assistant; null with that notification off.</summary>
    public Notice? RemoteSwitch(string source, Output output, bool on, string? station) =>
        !settings().NotifyRemoteSwitch ? null
        : new(NoticeKind.RemoteSwitch, (output, on) switch
        {
            (Output.Ac, true) => Loc.F("{0} turned the AC output on", source),
            (Output.Ac, false) => Loc.F("{0} turned the AC output off", source),
            (_, true) => Loc.F("{0} turned the DC output on", source),
            _ => Loc.F("{0} turned the DC output off", source),
        }, station ?? "Power Monitor");

    static int Round(double soc) => (int)Math.Round(soc);
}
