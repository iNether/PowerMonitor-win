// SPDX-License-Identifier: GPL-2.0-or-later
// bluetti-probe: reads a Bluetti power station once, or keeps watching it, over
// Bluetooth LE or Wi-Fi (Modbus TCP), and prints what it saw. Read-only, except that the
// packs command selects each battery pack in turn (register 3006), as tapping a
// pack in the BLUETTI app does, and selects the earlier pack again afterwards.

using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Bluetti.Core;
using Bluetti.Ble;
using Bluetti.Probe;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = System.Text.Encoding.UTF8;

var cmd = args.FirstOrDefault()?.ToLowerInvariant();
var opts = Options.Parse(args.Skip(1).ToArray());
if (cmd is null or "help" or "-h" or "--help" || opts is null)
{
    Usage();
    return cmd is null or "help" or "-h" or "--help" ? 0 : 2;
}

Header();
try
{
    return cmd switch
    {
        "scan" => await Commands.Scan(opts),
        "read" => await Commands.ReadBle(opts),
        "tcp" => await Commands.ReadTcp(opts),
        "packs" => await Commands.DetectPacks(opts),
        "watch" => await Watch.RunAsync(opts.Host, opts.Port, opts.Address, opts.Name, opts.Model,
            opts.Interval, opts.PerReading, opts.Minutes, opts.Packs, opts.Trace),
        _ => Usage(),
    };
}
catch (Exception e)
{
    Console.WriteLine();
    Console.WriteLine($"ERROR: {e.Message}");
    Console.WriteLine($"  ({e.GetType().Name}{(e.HResult != 0 ? $", 0x{e.HResult:X8}" : "")})");
    return 1;
}
finally
{
    Console.WriteLine();
    Console.WriteLine("=== end of bluetti-probe output ===");
}

static int Usage()
{
    Console.WriteLine("""
        bluetti-probe: read a Bluetti power station once and print what it reports.

          bluetti-probe scan [--seconds 10]
              List Bluetti stations in Bluetooth range.

          bluetti-probe read [--address AA:BB:CC:DD:EE:FF | --name AC300...] [--all] [--count 1] [--trace] [--packs 1]
              Connect over Bluetooth and print one reading (or --count readings, 3 s apart).
              Without --address or --name it scans and takes the strongest station.
              --all also reads every other register in the station's map, one at a time.
              --trace prints every frame sent and received.
              --packs: batteries attached to an AC300 or AC500 (3072 Wh each), for the time estimate.

          bluetti-probe packs [--address AA:BB:CC:DD:EE:FF | --name AC500...] [--trace]
              AC300/AC500 over Bluetooth: find the attached battery packs by selecting each
              of the 6 slots in turn (as tapping a pack in the BLUETTI app does), then
              print one reading with the battery size that follows. Takes about half a minute.
              This is the only command that writes to the station: just the pack selection,
              which it puts back as it was. The pack count is saved for watch (and the app).

          bluetti-probe tcp <ip address> [--port 502] [--model AC300] [--all] [--packs 1]
              Read over Wi-Fi (Modbus TCP must be enabled on the station's web page).

          bluetti-probe watch [<ip address>] [--interval 3] [--per-reading] [--minutes N] [--packs 1]
                              [--address AA:BB:CC:DD:EE:FF | --name AC500...] [--trace]
              Keep reading, one line per reading, until Ctrl+C (or for --minutes): the tray
              app's polling loop, with reconnects, the 5-minute power average and the time
              until empty. Without an IP address it uses Bluetooth: the station saved by the
              last watch, else the first one a scan finds (then saved). With an IP address it
              uses Wi-Fi, every 15 s or slower. --per-reading connects for each reading.
              Only reads. Saves the station and the history in %LOCALAPPDATA%\ChargingStationMonitor.

        Disconnect the BLUETTI phone app first: the station takes one Bluetooth connection at a time.
        """);
    return 2;
}

static void Header()
{
    var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
    Console.WriteLine($"=== bluetti-probe {version} ===");
    Console.WriteLine($"Windows: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture}), .NET {Environment.Version}");
    Console.WriteLine($"Time: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
    Console.WriteLine($"Register maps: bluetti-registers 0.0.83 ({RegisterMaps.Bluetooth.Count} Bluetooth, {RegisterMaps.ModbusTcp.Count} Modbus TCP models)");
    Console.WriteLine();
}

sealed record Options(string? Address, string? Name, string? Host, int Port, string? Model, bool All, int Count, int Seconds, bool Trace,
    int? Packs = null, double? Interval = null, bool PerReading = false, int? Minutes = null)
{
    public static Options? Parse(string[] a)
    {
        string? address = null, name = null, host = null, model = null;
        int port = ModbusTcpClient.DefaultPort, count = 1, seconds = 10;
        bool all = false, trace = false, perReading = false;
        int? packs = null, minutes = null;
        double? interval = null;
        for (var i = 0; i < a.Length; i++)
        {
            string? Next() => i + 1 < a.Length ? a[++i] : null;
            switch (a[i].ToLowerInvariant())
            {
                case "--address": address = Next(); break;
                case "--name": name = Next(); break;
                case "--model": model = Next(); break;
                case "--port": if (!int.TryParse(Next(), out port)) return null; break;
                case "--count": if (!int.TryParse(Next(), out count) || count is < 1 or > 100) return null; break;
                case "--seconds": if (!int.TryParse(Next(), out seconds) || seconds is < 1 or > 120) return null; break;
                case "--all": all = true; break;
                case "--trace": trace = true; break;
                case "--packs": if (!int.TryParse(Next(), out var p) || p is < 1 or > 6) return null; packs = p; break;
                case "--interval":
                    if (!double.TryParse(Next(), System.Globalization.NumberStyles.Float, CultureInfo.InvariantCulture, out var iv) || iv is < 2 or > 3600) return null;
                    interval = iv;
                    break;
                case "--per-reading": perReading = true; break;
                case "--minutes": if (!int.TryParse(Next(), out var mn) || mn is < 1 or > 10080) return null; minutes = mn; break;
                default:
                    if (a[i].StartsWith('-') || host is not null) return null;
                    host = a[i];
                    break;
            }
        }
        return new Options(address, name, host, port, model, all, count, seconds, trace, packs, interval, perReading, minutes);
    }
}

static class Commands
{
    static void Log(string s) => Console.WriteLine(s);

    public static async Task<int> Scan(Options o)
    {
        if (await Ble.CheckAdapterAsync(Log) is { } problem) { Log(problem); return 1; }
        Log($"Scanning for {o.Seconds} s...");
        var found = await Ble.ScanAsync(TimeSpan.FromSeconds(o.Seconds), f => Log($"  found {Describe(f)}"));
        Log("");
        Log(found.Count == 0
            ? "No Bluetti station found. Is it switched on, in range, and not connected to the BLUETTI app?"
            : $"{found.Count} station(s) found.");
        return found.Count == 0 ? 1 : 0;
    }

    static string Describe(Found f) =>
        $"{f.Name ?? "(no name)"}  address {f.AddressText}  RSSI {f.Rssi} dBm  model {f.Model ?? "?"}  " +
        $"encryption {(f.Encrypted switch { true => "yes", false => "no", null => "unknown" })}";

    /// <summary>Finds the station (scan, --name or --address), connects and works out its model.</summary>
    static async Task<(BleLink Link, DeviceProfile Profile)?> ConnectBle(Options o)
    {
        if (await Ble.CheckAdapterAsync(Log) is { } problem) { Log(problem); return null; }

        ulong address;
        string? model = null;
        bool? encrypted = null;
        if (o.Address is not null)
        {
            address = Found.ParseAddress(o.Address) ?? throw new ArgumentException($"Not a Bluetooth address: {o.Address}");
            Log($"Using address {Found.FormatAddress(address)}.");
        }
        else
        {
            Log($"Scanning for {o.Seconds} s...");
            var found = await Ble.ScanAsync(TimeSpan.FromSeconds(o.Seconds), f => Log($"  found {Describe(f)}"));
            var pick = found.FirstOrDefault(f => o.Name is null || (f.Name?.StartsWith(o.Name, StringComparison.OrdinalIgnoreCase) ?? false))
                ?? throw new InvalidOperationException(o.Name is null
                    ? "No Bluetti station found. Is it switched on, in range, and not connected to the BLUETTI app?"
                    : $"No station whose name starts with {o.Name} was found.");
            (address, model, encrypted) = (pick.Address, pick.Model, pick.Encrypted);
            Log($"Using {Describe(pick)}.");
        }
        Log("");
        Log("Connecting...");
        var started = DateTime.UtcNow;
        var link = await BleLink.OpenAsync(address, encrypted, Log, o.Trace ? Log : _ => { });
        try
        {
            Log($"Connected in {(DateTime.UtcNow - started).TotalSeconds:0.0} s{(link.IsEncrypted ? ", encrypted" : "")}.");

            // The model comes from the advertised name; with --address, ask the station.
            var any = DeviceProfile.For(model ?? "AC300")!;
            if (any.DeviceType is { } typeField)
            {
                try
                {
                    var payload = await link.RequestAsync(Command.Read(typeField.Address, typeField.Size));
                    var type = FieldDecoder.Parse(typeField, payload, typeField.Address, Transport.Bluetooth, any.ProtocolVersion)?.AsText;
                    Log($"Device type register ({typeField.Address}): \"{type}\" (raw {Convert.ToHexString(payload)})");
                    if (model is null && type is not null && RegisterMaps.Bluetooth.ContainsKey(type.Trim())) model = type.Trim();
                }
                catch (ModbusException e)
                {
                    Log($"Device type register ({typeField.Address}): {e.Message}");
                }
            }
            model ??= "AC300";
            var profile = DeviceProfile.For(model) ?? throw new InvalidOperationException($"No register map for {model}.");
            Log($"Model: {profile.Model}, protocol V{profile.ProtocolVersion}");
            return (link, profile);
        }
        catch
        {
            await link.DisposeAsync();
            throw;
        }
    }

    /// <summary>Reads the profile's fields once and prints them.</summary>
    static async Task PrintReading(BleLink link, DeviceProfile profile, string title, int? packs, string packsFrom = "set with --packs")
    {
        var values = new Dictionary<string, FieldValue?>();
        var rows = new List<Row>();
        foreach (var group in profile.Reads)
        {
            try
            {
                var payload = await link.RequestAsync(Command.Read(group.Addr, group.Count));
                Log($"read {group.Addr} x{group.Count}: {Convert.ToHexString(payload)}");
                foreach (var f in group.Fields)
                {
                    var v = FieldDecoder.Parse(f, payload, group.Addr, Transport.Bluetooth, profile.ProtocolVersion);
                    values[f.Name] = v;
                    rows.Add(Row.Of(f, payload, group.Addr, v));
                }
            }
            catch (ModbusException e)
            {
                Log($"read {group.Addr} x{group.Count}: {e.Message}{(group.IsOptional ? " (optional, skipped)" : "")}");
            }
        }
        Report.Print(title, Reading.From(profile, values, packs: packs), rows, packsFrom);
    }

    public static async Task<int> ReadBle(Options o)
    {
        if (await ConnectBle(o) is not var (link, profile)) return 1;
        await using var _ = link;

        for (var n = 0; n < o.Count; n++)
        {
            if (n > 0) await Task.Delay(TimeSpan.FromSeconds(3));
            await PrintReading(link, profile, $"Reading {n + 1} of {o.Count}", o.Packs);
        }

        if (o.All) await ReadAll(RegisterMaps.Bluetooth[profile.Model], profile, async f =>
            await link.RequestAsync(Command.Read(f.Address, f.Size)));
        return 0;
    }

    public static async Task<int> DetectPacks(Options o)
    {
        if (await ConnectBle(o) is not var (link, profile)) return 1;
        await using var _ = link;
        if (!Reading.PackModels.Contains(profile.Model))
        {
            Log($"The {profile.Model} has its battery built in; pack detection is for the AC300 and AC500.");
            return 2;
        }

        Log("");
        Log($"Selecting each of the {Packs.Slots} pack slots in turn (register {Packs.SelectRegister})...");
        link.WritableRegisters = new HashSet<int> { Packs.SelectRegister };
        PackScanResult result;
        try
        {
            result = await Packs.ScanAsync(
                (addr, count) => link.RequestAsync(Command.Read(addr, count)),
                async (addr, value) =>
                {
                    var echo = await link.RequestAsync(Command.Write(addr, value));
                    if (o.Trace) Log($"  wrote {addr} = {value}, station answered {Convert.ToHexString(echo)}");
                },
                Log, settle: TimeSpan.FromSeconds(10), poll: TimeSpan.FromSeconds(1));
        }
        finally
        {
            link.WritableRegisters = new HashSet<int>();
        }

        Log("");
        Log("--- Battery packs ---");
        Log("  slot  answered  status      voltage   charge  attached");
        foreach (var s in result.Slots)
        {
            Log($"  {s.Slot,4}  {(s.Answered ? "yes" : $"no ({s.ReportedSlot?.ToString() ?? "?"})"),-8}  {s.StatusText,-10}  " +
                $"{(s.Voltage is { } v ? $"{v:0.00} V" : "?"),8}  {(s.Percent is { } p ? $"{p} %" : "?"),6}  {(s.Attached ? "yes" : "no")}");
        }
        Log("");
        if (!result.AllAnswered)
            Log("Some slots never answered for themselves, so the count below may be low. Please send this output.");
        var packs = result.Attached;
        if (packs == 0)
        {
            Log("No pack showed a voltage, so the reading below assumes one pack. Please send this output.");
            packs = 1;
        }
        else
        {
            Log($"Attached packs: {packs} ({packs * Reading.PackWh:0} Wh).");
            if (await ReadSerial(link, profile) is { } serial)
            {
                try
                {
                    AppSettings.Load().WithPacks(serial, packs).Save();
                    Log($"Saved for serial {serial} in {Files.SettingsPath}, so watch (and the app) use it, over Wi-Fi too.");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Log($"Could not save the pack count: {e.Message}");
                }
            }
        }
        Log("");
        await PrintReading(link, profile, "Reading", packs, result.Attached > 0 ? "found over Bluetooth" : "assumed");
        return 0;
    }

    static async Task<string?> ReadSerial(BleLink link, DeviceProfile profile)
    {
        if (RegisterMaps.Bluetooth[profile.Model].Field(AppFields.Serial) is not { } f) return null;
        try
        {
            var payload = await link.RequestAsync(Command.Read(f.Address, f.Size));
            var serial = FieldDecoder.Parse(f, payload, f.Address, Transport.Bluetooth, profile.ProtocolVersion)?.ToString().Trim();
            return string.IsNullOrEmpty(serial) ? null : serial;
        }
        catch (ModbusException e)
        {
            Log($"Serial number ({f.Address}): {e.Message}");
            return null;
        }
    }

    public static async Task<int> ReadTcp(Options o)
    {
        if (o.Host is null) { Log("Give the station's IP address, e.g. bluetti-probe tcp 192.168.1.150"); return 2; }
        Log($"Connecting to {o.Host}:{o.Port} (Modbus TCP, unit 1)...");
        var conn = new TcpConnection(o.Host, o.Port, Log);
        try
        {
            string? model = o.Model;
            if (model is null)
            {
                // Every Modbus TCP map with a device type has it at 50200, as text with swapped bytes.
                var typeField = RegisterMaps.ModbusTcp["AC300"].Field(AppFields.DeviceType)!;
                try
                {
                    var payload = await conn.ReadAsync(typeField.Address, typeField.Size);
                    var type = FieldDecoder.Parse(typeField, payload, typeField.Address, Transport.ModbusTcp)?.AsText?.Trim();
                    Log($"Device type register ({typeField.Address}): \"{type}\" (raw {Convert.ToHexString(payload)})");
                    if (type is not null && RegisterMaps.ModbusTcp.ContainsKey(type)) model = type;
                }
                catch (ModbusException e)
                {
                    Log($"Device type register ({typeField.Address}): {e.Message}");
                }
                if (model is null) Log("Model not recognised; using the AC300 map. Pass --model to choose another.");
                model ??= "AC300";
            }
            var profile = DeviceProfile.For(model, Transport.ModbusTcp)
                ?? throw new InvalidOperationException($"No Modbus TCP map for {model}. Known: {string.Join(", ", RegisterMaps.ModbusTcp.Keys)}");
            Log($"Model: {profile.Model}");

            var values = new Dictionary<string, FieldValue?>();
            var rows = new List<Row>();
            foreach (var group in profile.Reads)
            {
                try
                {
                    var payload = await conn.ReadAsync(group.Addr, group.Count);
                    foreach (var f in group.Fields)
                    {
                        var v = FieldDecoder.Parse(f, payload, group.Addr, Transport.ModbusTcp);
                        values[f.Name] = v;
                        rows.Add(Row.Of(f, payload, group.Addr, v));
                    }
                }
                catch (ModbusException e)
                {
                    Log($"read {group.Addr} x{group.Count}: {e.Message}");
                }
            }
            Report.Print("Reading", Reading.From(profile, values, packs: o.Packs), rows);

            if (o.All) await ReadAll(RegisterMaps.ModbusTcp[profile.Model], profile, f => conn.ReadAsync(f.Address, f.Size));
            return 0;
        }
        finally
        {
            await conn.DisposeAsync();
        }
    }

    /// <summary>Reads every field of the map that the reading did not, one request each, slowly.</summary>
    static async Task ReadAll(DeviceMap map, DeviceProfile profile, Func<FieldSpec, Task<byte[]>> read)
    {
        var done = profile.Reads.SelectMany(g => g.Fields).Select(f => f.Name).ToHashSet();
        if (profile.DeviceType is not null) done.Add(profile.DeviceType.Name);
        var rest = map.Fields.Where(f => !done.Contains(f.Name)).OrderBy(f => f.Address).ToList();
        Console.WriteLine();
        Console.WriteLine($"--- All other registers in the {map.Model} map ({rest.Count}) ---");
        foreach (var f in rest)
        {
            await Task.Delay(300); // the Wi-Fi module in particular dislikes fast requests
            try
            {
                var payload = await read(f);
                Report.PrintRow(Row.Of(f, payload, f.Address, FieldDecoder.Parse(f, payload, f.Address, map.Transport, map.ProtocolVersion)));
            }
            catch (ModbusException e)
            {
                Console.WriteLine($"  {f.Address,5}  {f.Name,-24} {e.Message}");
            }
        }
    }
}

/// <summary>
/// One Modbus TCP connection, reopened (after a pause) when a timeout leaves it
/// out of step. The station's Wi-Fi module takes few connections, so never more.
/// </summary>
sealed class TcpConnection(string host, int port, Action<string> log) : IAsyncDisposable
{
    ModbusTcpClient? _client;
    int _reopens;

    public async Task<byte[]> ReadAsync(int addr, int count)
    {
        if (_client is { IsBroken: true })
        {
            if (++_reopens > 3) throw new ModbusException("gave up after 3 reconnects");
            await _client.DisposeAsync();
            _client = null;
            log("  (reconnecting in 2 s)");
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
        _client ??= await ModbusTcpClient.ConnectAsync(host, port);
        await Task.Delay(300);
        return await _client.ReadAsync(addr, count);
    }

    public async ValueTask DisposeAsync()
    {
        if (_client is not null) await _client.DisposeAsync();
    }
}
