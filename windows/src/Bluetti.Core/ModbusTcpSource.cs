// SPDX-License-Identifier: GPL-2.0-or-later
// The Wi-Fi data source: Modbus TCP to the station's Wi-Fi module. New in the
// Windows port (the Mac app reads over Bluetooth only). Rules from the plan:
// unit id 1, one connection, one request at a time, one field per request,
// a short pause between requests, and a reading no more often than every 15 s.

namespace Bluetti.Core;

public sealed class ModbusTcpSource(string host, int port = ModbusTcpClient.DefaultPort, string? model = null,
    Action<string>? log = null) : IStationSource
{
    /// <summary>Home Assistant found the interface stops answering when polled faster.</summary>
    public static readonly TimeSpan PollFloor = TimeSpan.FromSeconds(15);

    /// <summary>The Wi-Fi module dislikes requests back to back.</summary>
    public static TimeSpan RequestGap { get; set; } = TimeSpan.FromMilliseconds(300);

    ModbusTcpClient? _client;
    ProfileReader? _reader;

    public string Description => port == ModbusTcpClient.DefaultPort ? $"Wi-Fi {host}" : $"Wi-Fi {host}:{port}";
    public TimeSpan MinInterval => PollFloor;
    public bool IsConnected => _client is { IsBroken: false } && _reader is { NeedsReopen: false };
    public StationInfo? Station { get; private set; }

    public async Task ConnectAsync(CancellationToken ct)
    {
        _client = await ModbusTcpClient.ConnectAsync(host, port, ct);
        var detected = model;
        // Every Modbus TCP map with a device type has it at 50200 and the serial at 50206.
        var any = RegisterMaps.ModbusTcp[detected is not null && RegisterMaps.ModbusTcp.ContainsKey(detected) ? detected : "AC300"];
        if (detected is null)
        {
            var type = (await ReadField(any.Field(AppFields.DeviceType), ct))?.Trim();
            if (type is not null && RegisterMaps.ModbusTcp.ContainsKey(type)) detected = type;
            else log?.Invoke($"Model {(type is null ? "not reported" : $"\"{type}\" not known")}; using the AC300 map.");
        }
        detected ??= "AC300";
        var profile = DeviceProfile.For(detected, Transport.ModbusTcp)
            ?? throw new InvalidOperationException($"No Wi-Fi register map for the {detected}.");
        var serial = (await ReadField(RegisterMaps.ModbusTcp[profile.Model].Field(AppFields.Serial), ct))?.Trim();
        _reader = new ProfileReader(profile, log);
        Station = new StationInfo(profile.Model, string.IsNullOrEmpty(serial) ? null : serial);
    }

    async Task<string?> ReadField(FieldSpec? f, CancellationToken ct)
    {
        if (f is null) return null;
        try
        {
            var payload = await Request(f.Address, f.Size, ct);
            return FieldDecoder.Parse(f, payload, f.Address, Transport.ModbusTcp)?.ToString();
        }
        catch (ModbusException e)
        {
            log?.Invoke($"{f.Name} ({f.Address}): {e.Message}");
            return null;
        }
    }

    async Task<byte[]> Request(int addr, int count, CancellationToken ct)
    {
        var client = _client ?? throw new ModbusException("not connected");
        await Task.Delay(RequestGap, ct);
        return await client.ReadAsync(addr, count, ct);
    }

    public async Task<Reading> ReadAsync(CancellationToken ct)
    {
        var reader = _reader ?? throw new ModbusException("not connected");
        var values = await reader.ReadAsync(Request, ct);
        return Reading.From(reader.Profile, values);
    }

    public string? CannotSwitch(Output output) =>
        _reader?.Profile.Switches.ContainsKey(output) == true ? null
        : $"The {output.ToString().ToUpperInvariant()} output cannot be switched on this model over Wi-Fi.";

    public async Task SetOutputAsync(Output output, bool on, CancellationToken ct)
    {
        if (CannotSwitch(output) is { } reason) throw new InvalidOperationException(reason);
        var field = _reader!.Profile.Switches[output];
        var client = _client ?? throw new ModbusException("not connected");
        await Task.Delay(RequestGap, ct);
        await client.WriteAsync(field.Address, on ? 1 : 0, ct);
    }

    public async Task CloseAsync()
    {
        if (_client is { } c)
        {
            _client = null;
            await c.DisposeAsync();
        }
    }

    public ValueTask DisposeAsync() => new(CloseAsync());
}
