// SPDX-License-Identifier: GPL-2.0-or-later
// bluetti-probe watch: runs the station monitor (the tray app's polling loop) in
// the console, one line per reading, until Ctrl+C. Read-only.

using Bluetti.Ble;
using Bluetti.Core;

namespace Bluetti.Probe;

static class Watch
{
    static readonly object Out = new();

    static void Line(string s)
    {
        lock (Out) Console.WriteLine(s);
    }

    static string Now => DateTimeOffset.Now.ToString("HH:mm:ss");

    public static async Task<int> RunAsync(string? host, int port, string? address, string? name, string? model,
        double? interval, bool perReading, int? minutes, int? packs, bool trace)
    {
        var settings = AppSettings.Load();
        IStationSource source;
        if (host is not null)
        {
            source = new ModbusTcpSource(host, port, model, s => Line($"{Now}  {s}"));
            if (settings.WifiHost != host || settings.WifiPort != port)
            {
                // Saved so the tray app can offer "Connect over Wi-Fi" with this address.
                settings = settings with { WifiHost = host, WifiPort = port };
                Save(settings);
                Line($"Wi-Fi address {host} saved for the tray app.");
            }
        }
        else
        {
            ulong? addr = null;
            if (address is not null)
                addr = Found.ParseAddress(address) ?? throw new ArgumentException($"Not a Bluetooth address: {address}");
            else if (name is null)
                (addr, name) = (settings.BluetoothAddress, settings.BluetoothName);
            if (addr is not null) Line($"Station: {(name is null ? "" : name + " at ")}{Found.FormatAddress(addr.Value)}" +
                $"{(address is null && settings.BluetoothAddress == addr ? " (saved)" : "")}");
            var ble = new BleSource(addr, name, model, s => Line($"{Now}  {s}"), trace ? s => Line($"{Now}  {s}") : null);
            ble.StationFound += f =>
            {
                Line($"{Now}  found {f.Name} at {f.AddressText}; saved, so the next start needs no scan");
                settings = settings with { BluetoothAddress = f.Address, BluetoothName = f.Name };
                Save(settings);
            };
            source = ble;
        }

        var options = new MonitorOptions
        {
            Interval = interval ?? (host is null ? 3 : ModbusTcpSource.PollFloor.TotalSeconds),
            KeepConnected = !perReading,
            PacksFor = serial => packs ?? settings.PacksFor(serial),
            InverterEfficiency = settings.EffectiveEfficiency / 100.0,
            ModelFor = settings.ModelFor,
            CapacityFor = settings.CapacityFor,
        };
        await using var monitor = new StationMonitor(source, options);

        var history = History.Load(Files.HistoryPath, DateTimeOffset.Now);
        Line($"{Now}  history: {history.Raw.Count} readings from the last hour and {history.Minutes.Count} one-minute points " +
             $"loaded from {Files.HistoryPath}{(history.Device.Length > 0 ? $" (station {history.Device})" : "")}");
        var savedAt = DateTimeOffset.Now;
        int readings = 0, failures = 0, connects = 0;

        monitor.Connected += station =>
        {
            connects++;
            var previous = history.Device;
            if (history.SetDevice($"{station.Model}/{station.Serial}"))
                Line($"{Now}  history: the saved history came from {previous}; it's kept, and what comes next is this station's");
            var n = packs ?? settings.PacksFor(station.Serial);
            var packText = Reading.PackModels.Contains(station.Model)
                ? $", battery {(n ?? 1) * Reading.PackWh:0} Wh ({n ?? 1} pack{(n is > 1 ? "s" : "")}, " +
                  $"{(packs is not null ? "--packs" : n is not null ? "saved by the packs command" : "assumed; run packs to check")})"
                : "";
            Line($"{Now}  connected over {source.Description}: {station.Model}, serial {station.Serial ?? "unknown"}{packText}");
        };
        monitor.ReadingReceived += r =>
        {
            readings++;
            history.Add(r);
            Line(Describe(r, monitor));
            if (DateTimeOffset.Now - savedAt > TimeSpan.FromMinutes(5))
            {
                SaveHistory(history);
                savedAt = DateTimeOffset.Now;
            }
        };
        monitor.Failed += e =>
        {
            failures++;
            Line($"{Now}  error: {e} (next try in {monitor.CurrentInterval.TotalSeconds:0} s)");
        };

        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCtrlC = (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        Console.CancelKeyPress += onCtrlC;
        try
        {
            Line($"Watching {(host is null ? "over Bluetooth" : $"over {source.Description}")} every " +
                 $"{Math.Max(options.Interval, source.MinInterval.TotalSeconds):0} s, " +
                 $"{(perReading ? "connecting for each reading" : "staying connected")}. Ctrl+C stops.");
            Line("  time      battery  in        out       (AC / DC)        grid    5-min average   estimate              strip");
            monitor.Start();
            try
            {
                await Task.Delay(minutes is { } m ? TimeSpan.FromMinutes(m) : Timeout.InfiniteTimeSpan, stop.Token);
            }
            catch (OperationCanceledException) { }
            Line($"{Now}  stopping...");
            await monitor.StopAsync();
        }
        finally
        {
            Console.CancelKeyPress -= onCtrlC;
            SaveHistory(history);
        }

        Line("");
        Line($"{readings} readings, {failures} failed polls, {connects} connection(s).");
        Line($"History saved to {Files.HistoryPath} ({history.Raw.Count} readings in the last hour, " +
             $"{history.Minutes.Count} one-minute points).");
        return readings > 0 ? 0 : 1;
    }

    static string Describe(Reading r, StationMonitor m)
    {
        static string W(double? w) => w is { } x ? $"{x:0} W" : "?";
        var avg = m.Average;
        var avgText = avg.Net is { } net ? $"{net:+0;-0} W / {avg.Span.TotalMinutes:0.0} min" : "?";
        var estimate = m.Estimate;
        var instant = r.Eta;
        var etaText = Format.Eta(estimate) ?? "none";
        if (Format.Eta(instant) is { } now && !Equals(instant, estimate)) etaText += $" (now: {now})";
        return $"  {r.Updated:HH:mm:ss}  {(r.Soc is { } s ? $"{s:0} %" : "?"),7}  {W(r.TotalIn),-8}  {W(r.TotalOut),-8}  " +
               $"({W(r.AcOut)} / {W(r.DcOut)}){"",-2}  {(r.GridVoltage is { } v ? Format.Voltage(v) : "?"),-6}  {avgText,-14}  " +
               $"{etaText,-20}  {TrayText.Strip(r, estimate)}";
    }

    static void Save(AppSettings s)
    {
        try { s.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Line($"could not save settings: {e.Message}"); }
    }

    static void SaveHistory(History h)
    {
        try { h.Save(Files.HistoryPath, final: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Line($"could not save history: {e.Message}"); }
    }
}
