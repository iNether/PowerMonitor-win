// SPDX-License-Identifier: GPL-2.0-or-later
// Finds which battery packs an AC300 or AC500 has attached.
//
// The stations show one pack at a time: writing n to register 3006 selects pack n,
// and registers 91..99 then describe it. Layout from bluetti_mqtt (MIT,
// bluetti_mqtt/core/devices/ac300.py and ac500.py):
//   91 pack_num_max, 92 total battery voltage (0.1 V), 96 pack_num (the selected pack),
//   97 pack_status (0 standby, 1 charge, 2 discharge), 98 pack voltage (0.01 V),
//   99 pack battery percent.
// The register that counts packs (d_num_battery_packs) always reads 6 on the AC500, and
// the BLUETTI app shows an empty slot's status as "--", so a slot counts as attached
// when the station answers for that slot with a real pack voltage. This is only
// available over Bluetooth: the AC500 has no pack registers over Modbus TCP.

namespace Bluetti.Core;

/// <summary>What the station reported for one pack slot.</summary>
public sealed record PackSlot(int Slot, int? ReportedSlot, int? Status, double? Voltage, int? Percent, string Raw)
{
    /// <summary>A pack voltage below this means the slot is empty (a B300 pack sits around 50 V).</summary>
    public const double MinVoltage = 20;

    /// <summary>The station answered for this slot (not for the previously selected one).</summary>
    public bool Answered => ReportedSlot == Slot;

    public bool Attached => Answered && Voltage >= MinVoltage;

    /// <summary>The station reports an empty slot as standby; the BLUETTI app shows "--".</summary>
    public string StatusText => Answered && !Attached ? "--" : Status switch
    {
        null => "?",
        0 => "standby",
        1 => "charge",
        2 => "discharge",
        _ => $"code {Status}",
    };

    /// <summary>Decodes a read of registers 91..99 (<see cref="Packs.ReadCount"/> registers).</summary>
    public static PackSlot Decode(int slot, byte[] payload)
    {
        int? Reg(int addr)
        {
            var i = 2 * (addr - Packs.ReadAddress);
            return i + 1 < payload.Length ? (payload[i] << 8) | payload[i + 1] : null;
        }
        return new PackSlot(slot, Reg(96), Reg(97), Reg(98) / 100.0, Reg(99), Convert.ToHexString(payload));
    }
}

public sealed record PackScanResult(IReadOnlyList<PackSlot> Slots, int? OriginalSelection, bool Restored)
{
    public int Attached => Slots.Count(s => s.Attached);
    public bool AllAnswered => Slots.Count > 0 && Slots.All(s => s.Answered);
}

public static class Packs
{
    public const int SelectRegister = 3006;
    public const int ReadAddress = 91;
    public const int ReadCount = 9; // 91..99
    public const int Slots = 6;

    /// <summary>
    /// Selects each slot in turn, reads it, then selects the slot that was selected before.
    /// <paramref name="read"/>(addr, count) returns register data; <paramref name="write"/>(addr, value)
    /// writes one register. After each selection the slot is read every
    /// <paramref name="poll"/> until the station answers for it, for at most
    /// <paramref name="settle"/>, then read once more after <paramref name="poll"/> so the
    /// values belong to that pack and not to the one shown before.
    /// </summary>
    public static async Task<PackScanResult> ScanAsync(
        Func<int, int, Task<byte[]>> read, Func<int, int, Task> write, Action<string> log,
        TimeSpan settle, TimeSpan poll, CancellationToken ct = default)
    {
        int? original = null;
        try
        {
            var sel = await read(SelectRegister, 1);
            if (sel.Length >= 2) original = (sel[0] << 8) | sel[1];
            log($"Pack selected now (register {SelectRegister}): {original?.ToString() ?? "?"}");
        }
        catch (ModbusException e)
        {
            log($"Pack selected now (register {SelectRegister}): {e.Message}");
        }

        var slots = new List<PackSlot>();
        var restored = false;
        try
        {
            for (var n = 1; n <= Slots; n++)
            {
                ct.ThrowIfCancellationRequested();
                await write(SelectRegister, n);
                var started = DateTime.UtcNow;
                PackSlot slot;
                while (true)
                {
                    await Task.Delay(poll, ct);
                    slot = PackSlot.Decode(n, await read(ReadAddress, ReadCount));
                    if (slot.Answered || DateTime.UtcNow - started >= settle) break;
                }
                if (slot.Answered)
                {
                    // The selection register can move before the values do; read once more.
                    await Task.Delay(poll, ct);
                    slot = PackSlot.Decode(n, await read(ReadAddress, ReadCount));
                }
                log($"  slot {n}: read {ReadAddress} x{ReadCount}: {slot.Raw} " +
                    $"(after {(DateTime.UtcNow - started).TotalSeconds:0.0} s)");
                slots.Add(slot);
            }
        }
        finally
        {
            if (original is >= 1 and <= Slots)
            {
                try
                {
                    await write(SelectRegister, original.Value);
                    restored = true;
                    log($"Selected pack {original} again, as before.");
                }
                catch (Exception e) when (e is ModbusException or TimeoutException or InvalidOperationException)
                {
                    log($"Could not select pack {original} again: {e.Message}");
                }
            }
            else if (slots.Count > 0)
            {
                log($"Pack {slots.Count} stays selected (the earlier selection could not be read).");
            }
        }
        return new PackScanResult(slots, original, restored);
    }
}
