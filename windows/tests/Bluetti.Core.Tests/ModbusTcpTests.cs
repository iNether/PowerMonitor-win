// SPDX-License-Identifier: GPL-2.0-or-later
// Modbus TCP framing and client, against a small in-process fake station.

using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class ModbusTcpTests
{
    [Fact]
    public void ReadRequestFrame()
    {
        // transaction 1, protocol 0, length 6, unit 1, fn 03, address 51004 (0xC73C), count 1
        Assert.Equal("000100000006" + "0103C73C0001", Convert.ToHexString(ModbusTcpFrame.ReadRequest(1, 51004, 1)));
        Assert.Equal("002A00000006" + "0106DEDD0001", Convert.ToHexString(ModbusTcpFrame.WriteRequest(42, 57053, 1)));
    }

    [Fact]
    public void ResponsePayload()
    {
        byte[] ok = Convert.FromHexString("000100000005" + "01030200" + "57");
        Assert.Equal(new byte[] { 0x00, 0x57 }, ModbusTcpFrame.Payload(ok, 1, Command.ReadFunction, 1));
        Assert.Equal("response to another request",
            Assert.Throws<ModbusException>(() => ModbusTcpFrame.Payload(ok, 2, Command.ReadFunction, 1)).Message);
        Assert.Throws<ModbusException>(() => ModbusTcpFrame.Payload(ok, 1, Command.ReadFunction, 2));
        byte[] refused = Convert.FromHexString("000100000003" + "018302");
        Assert.Equal("device refused the request (code 2)",
            Assert.Throws<ModbusException>(() => ModbusTcpFrame.Payload(refused, 1, Command.ReadFunction, 1)).Message);
        // The station echoes its internal address on a write (3008 for 57005): still success.
        byte[] write = Convert.FromHexString("000700000006" + "01060BC00001");
        Assert.Equal(new byte[] { 0, 1 }, ModbusTcpFrame.Payload(write, 7, Command.WriteFunction));
    }

    static byte[] Swapped(string text, int registers)
    {
        // Big-endian ASCII, the way an AC300 answers at 50200 ("string_swapped").
        var b = new byte[2 * registers];
        System.Text.Encoding.ASCII.GetBytes(text).CopyTo(b, 0);
        return b;
    }

    [Theory]
    // An AC500 over Wi-Fi on 16 December 2026: 293 W from the grid, 0 at 50236.
    [InlineData(293, "GridConnectedOperation", true)]
    [InlineData(0, "GridConnectedOperation", true)]
    // Off the grid, 0 V is true, so it stays.
    [InlineData(0, "OffGrid", false)]
    public void ZeroGridVoltageOnTheGridIsHidden(double gridWatts, string status, bool hidden)
    {
        var p = DeviceProfile.For("AC500", Transport.ModbusTcp)!;
        var values = new Dictionary<string, FieldValue?>
        {
            ["g_i_p_total"] = new FieldValue.Number(gridWatts),
            ["d_inverter_status"] = new FieldValue.Text(status),
            ["g_1_i_v"] = new FieldValue.Number(0),
        };
        var r = Reading.From(p, values);
        Assert.Equal(hidden, r.GridVoltageHidden);
        Assert.Equal(hidden ? null : 0, r.GridVoltage);
    }

    [Fact]
    public async Task Ac300OverWifi()
    {
        var regs = new Dictionary<int, ushort>
        {
            [50002] = 450, [50004] = 300, [50006] = unchecked((ushort)-5), [50022] = 1,
            [50236] = 2291, [51004] = 87, [57001] = 1, [57005] = 0,
        };
        var type = Swapped("AC300", 6);
        for (var i = 0; i < 6; i++) regs[50200 + i] = BinaryPrimitives.ReadUInt16BigEndian(type.AsSpan(2 * i));

        await using var station = new FakeStation(regs);
        await using var client = await ModbusTcpClient.ConnectAsync("127.0.0.1", station.Port);

        var p = DeviceProfile.For("AC300", Transport.ModbusTcp)!;
        // One field per request, never a block across addresses the station may not serve.
        Assert.All(p.Reads, g => Assert.Single(g.Fields));
        Assert.Equal([50002, 50004, 50006, 50022, 50236, 51004, 57001, 57005], p.Reads.Select(g => g.Addr));

        var values = new Dictionary<string, FieldValue?>();
        foreach (var g in p.Reads)
        {
            var payload = await client.ReadAsync(g.Addr, g.Count);
            values[g.Fields[0].Name] = FieldDecoder.Parse(g.Fields[0], payload, g.Addr, Transport.ModbusTcp);
        }
        Assert.Equal(new FieldValue.Number(-5), values["g_i_p_total"]);
        var r = Reading.From(p, values);
        Assert.Equal(87, r.Soc);
        Assert.Equal(450, r.AcOut);
        Assert.Equal(300, r.DcIn);
        Assert.Equal(0, r.AcIn); // signed grid power; only input is shown
        Assert.Null(r.DcOut); // not on the Wi-Fi register list
        Assert.Equal(229.1, r.GridVoltage!.Value, 3); // 50236, tenths of a volt
        Assert.Equal("OffGrid", r.AcMode);
        Assert.True(r.AcOn);
        Assert.False(r.DcOn);
        Assert.Null(r.Packs);
        Assert.Equal(3072, r.CapacityWhNow);

        var typeField = p.DeviceType!;
        var typePayload = await client.ReadAsync(typeField.Address, typeField.Size);
        Assert.Equal(new FieldValue.Text("AC300"), FieldDecoder.Parse(typeField, typePayload, typeField.Address, Transport.ModbusTcp));
        Assert.Equal(1, station.Connections);
    }

    [Fact]
    public async Task RefusedAndTimedOut()
    {
        await using var station = new FakeStation(new Dictionary<int, ushort> { [51004] = 50 }) { SilentAt = 50006 };
        await using var client = await ModbusTcpClient.ConnectAsync("127.0.0.1", station.Port);
        client.Timeout = TimeSpan.FromMilliseconds(300);

        var refused = await Assert.ThrowsAsync<ModbusException>(() => client.ReadAsync(40000, 1));
        Assert.Equal("device refused the request (code 2)", refused.Message);
        Assert.False(client.IsBroken); // a refusal keeps the connection usable
        Assert.Equal(new byte[] { 0, 50 }, await client.ReadAsync(51004, 1));

        var timeout = await Assert.ThrowsAsync<ModbusException>(() => client.ReadAsync(50006, 1));
        Assert.Equal("timed out", timeout.Message);
        Assert.True(client.IsBroken); // a late answer could be taken for the next one
        await Assert.ThrowsAsync<ModbusException>(() => client.ReadAsync(51004, 1));
    }

    [Fact]
    public void VersionsAndSerial()
    {
        // Two registers, low word first (bluetti-modbus word_order="little").
        var v2 = new FieldSpec { Name = "d_ver_arm", Address = 50210, Content = "version2" };
        Assert.Equal(new FieldValue.Text("40.17"), FieldDecoder.Parse(v2, [0x0F, 0xB1, 0, 0], 50210, Transport.ModbusTcp)); // 4017
        var v3 = new FieldSpec { Name = "d_ver_arm", Address = 0, Content = "version" };
        Assert.Equal(new FieldValue.Text("1.02.03"), FieldDecoder.Parse(v3, [0x27, 0xDB, 0x00, 0x00], 0, Transport.ModbusTcp)); // 10203 = 0x27DB
        var serial = new FieldSpec { Name = "d_serial", Address = 0, Content = "serial" };
        Assert.Equal(new FieldValue.Text("65537"), FieldDecoder.Parse(serial, [0, 1, 0, 1, 0, 0, 0, 0], 0, Transport.ModbusTcp));
    }
}

/// <summary>A Modbus TCP server answering function 03 from a register table, like the station's Wi-Fi module.</summary>
sealed class FakeStation : IAsyncDisposable
{
    readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource _stop = new();
    readonly Task _loop;
    readonly Dictionary<int, ushort> _regs;

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public int Connections { get; private set; }
    /// <summary>A request for this address gets no answer, as on a station that does not serve it.</summary>
    public int? SilentAt { get; set; }
    /// <summary>Writes received (address, value), in order.</summary>
    public List<(int Addr, int Value)> Writes { get; } = [];
    /// <summary>The address a write's answer echoes instead of its own.</summary>
    public Dictionary<int, int> WriteEchoes { get; } = [];

    public FakeStation(Dictionary<int, ushort> regs)
    {
        _regs = regs;
        _listener.Start();
        _loop = Task.Run(AcceptLoop);
    }

    async Task AcceptLoop()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var tcp = await _listener.AcceptTcpClientAsync(_stop.Token);
                Connections++;
                _ = Task.Run(() => Serve(tcp));
            }
        }
        catch (OperationCanceledException) { }
    }

    async Task Serve(TcpClient tcp)
    {
        using (tcp)
        {
            var s = tcp.GetStream();
            var req = new byte[12];
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    await s.ReadExactlyAsync(req, _stop.Token);
                    var addr = BinaryPrimitives.ReadUInt16BigEndian(req.AsSpan(8));
                    var count = BinaryPrimitives.ReadUInt16BigEndian(req.AsSpan(10));
                    if (addr == SilentAt) continue;
                    byte[] pdu;
                    if (req[7] == 0x06)
                    {
                        // Write single register: echo address and value, or the internal
                        // address the real station echoes (3008 for 57005).
                        Writes.Add((addr, count));
                        _regs[addr] = count;
                        var echo = WriteEchoes.GetValueOrDefault(addr, addr);
                        pdu = [0x06, (byte)(echo >> 8), (byte)echo, req[10], req[11]];
                    }
                    else if (Enumerable.Range(addr, count).All(_regs.ContainsKey))
                    {
                        pdu = new byte[2 + 2 * count];
                        pdu[0] = 0x03;
                        pdu[1] = (byte)(2 * count);
                        for (var i = 0; i < count; i++)
                            BinaryPrimitives.WriteUInt16BigEndian(pdu.AsSpan(2 + 2 * i), _regs[addr + i]);
                    }
                    else
                    {
                        pdu = [0x83, 0x02]; // illegal data address
                    }
                    var resp = new byte[7 + pdu.Length];
                    req.AsSpan(0, 4).CopyTo(resp); // transaction and protocol id
                    BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(4), (ushort)(1 + pdu.Length));
                    resp[6] = req[6];
                    pdu.CopyTo(resp, 7);
                    await s.WriteAsync(resp, _stop.Token);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or EndOfStreamException or IOException) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        await _loop;
        _stop.Dispose();
    }
}
