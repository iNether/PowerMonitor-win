// SPDX-License-Identifier: GPL-2.0-or-later
using Bluetti.Core;
using Xunit;

namespace Bluetti.Core.Tests;

public class PackDetection
{
    /// <summary>
    /// A station with one pack in slot 1, like the user's AC500: empty slots answer with
    /// zeros. After a selection the station keeps showing the old slot for
    /// <paramref name="lag"/> reads.
    /// </summary>
    sealed class Station(int lag, int selected = 1)
    {
        public int Selected = selected, Shown = selected, ReadsSinceSelect;
        public readonly List<(int Addr, int Value)> Writes = [];

        public Task<byte[]> Read(int addr, int count)
        {
            if (addr == Packs.SelectRegister) return Task.FromResult(Regs(Selected));
            Assert.Equal((Packs.ReadAddress, Packs.ReadCount), (addr, count));
            if (++ReadsSinceSelect > lag) Shown = Selected;
            var regs = new int[count];
            regs[0] = 6;                        // 91 pack_num_max
            regs[1] = 518;                      // 92 total voltage 51.8 V
            regs[96 - 91] = Shown;              // 96 pack_num
            if (Shown == 1)
            {
                regs[97 - 91] = 2;              // discharge
                regs[98 - 91] = 5180;           // 51.80 V
                regs[99 - 91] = 35;             // 35 %
            }
            return Task.FromResult(Regs(regs));
        }

        public Task Write(int addr, int value)
        {
            Writes.Add((addr, value));
            Selected = value;
            ReadsSinceSelect = 0;
            return Task.CompletedTask;
        }

        static byte[] Regs(params int[] regs) => regs.SelectMany(r => new[] { (byte)(r >> 8), (byte)r }).ToArray();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task FindsTheOneAttachedPackAndRestoresTheSelection(int lag)
    {
        var station = new Station(lag);
        var r = await Packs.ScanAsync(station.Read, station.Write, _ => { }, TimeSpan.FromSeconds(5), TimeSpan.Zero);

        Assert.Equal(6, r.Slots.Count);
        Assert.True(r.AllAnswered);
        Assert.Equal(1, r.Attached);
        var one = r.Slots[0];
        Assert.True(one.Attached);
        Assert.Equal(("discharge", 51.8, 35), (one.StatusText, one.Voltage, one.Percent));
        Assert.All(r.Slots.Skip(1), s => Assert.Equal((false, "--"), (s.Attached, s.StatusText)));
        Assert.Equal([(3006, 1), (3006, 2), (3006, 3), (3006, 4), (3006, 5), (3006, 6), (3006, 1)], station.Writes);
        Assert.Equal((1, true), (r.OriginalSelection, r.Restored));
    }

    [Fact]
    public async Task ASlotThatNeverAnswersIsNotCounted()
    {
        // The station ignores the selection: every slot shows pack 1's values.
        var station = new Station(lag: int.MaxValue);
        var r = await Packs.ScanAsync(station.Read, station.Write, _ => { }, TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(5));

        Assert.False(r.AllAnswered);
        Assert.Equal(1, r.Attached); // only slot 1, which really is pack 1
        Assert.All(r.Slots.Skip(1), s => Assert.Equal((false, 1), (s.Answered, s.ReportedSlot)));
    }

    [Fact]
    public async Task SelectionIsRestoredWhenAReadFails()
    {
        var station = new Station(lag: 0, selected: 3);
        var reads = 0;
        Task<byte[]> Read(int a, int c) =>
            a == Packs.ReadAddress && ++reads == 4 ? throw new ModbusException("timeout") : station.Read(a, c);

        await Assert.ThrowsAsync<ModbusException>(() =>
            Packs.ScanAsync(Read, station.Write, _ => { }, TimeSpan.FromSeconds(5), TimeSpan.Zero));
        Assert.Equal((3006, 3), station.Writes[^1]);
    }
}
