// SPDX-License-Identifier: GPL-2.0-or-later
// "Shut down this PC when the battery is low": off by default. Once the station's charge is
// at or below the level set in Settings (10% by default) while nothing charges it, the app
// counts down a minute with a Cancel button and then shuts Windows down. After a Cancel it
// waits until the charge has risen 5 points above the level before it can ask again.

namespace Bluetti.Core;

public sealed class AutoShutdown(Func<AppSettings> settings)
{
    /// <summary>How long the countdown runs before Windows shuts down.</summary>
    public static readonly TimeSpan Countdown = TimeSpan.FromSeconds(60);
    /// <summary>Points above the level before it can start again.</summary>
    public const double Rearm = 5;

    bool _armed = true;

    /// <summary>
    /// True once when the countdown should start: the option is on, the reading is fresh and
    /// the battery, at or below the level, is running the outlets with nothing charging it.
    /// </summary>
    public bool Check(Reading? r, bool connected)
    {
        var s = settings();
        if (!connected || r?.Soc is not { } soc) return false;
        if (soc >= s.ShutdownPercent + Rearm) _armed = true;
        if (!s.ShutdownOnLow || !_armed || !Low(r, s)) return false;
        _armed = false;
        return true;
    }

    /// <summary>Whether the countdown should go on: still on, still at or below the level, still with nothing charging it.</summary>
    public bool StillLow(Reading? r, bool connected) => connected && r is not null && settings().ShutdownOnLow && Low(r, settings());

    static bool Low(Reading r, AppSettings s) => r.Soc is { } soc && soc <= s.ShutdownPercent && !Charging(r);

    /// <summary>Grid, solar or anything else feeding the station: it's no longer running down.</summary>
    public static bool Charging(Reading r) => r.TotalIn > PowerAverage.IdleWatts;
}
