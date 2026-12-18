// SPDX-License-Identifier: GPL-2.0-or-later
// Bluetooth UUIDs as the drivers write them: "FF00" for a 16-bit UUID,
// "0159F5DA" for a 32-bit one, the full form otherwise, as CoreBluetooth's
// CBUUID.uuidString prints them on the Mac.

namespace Bluetti.Core.Brands;

public static class BleUuid
{
    const string BaseTail = "-0000-1000-8000-00805F9B34FB";

    /// <summary>"FF00", "0159F5DA" or a full UUID, as a Guid.</summary>
    public static Guid Parse(string text) => text.Length switch
    {
        4 => Guid.Parse("0000" + text + BaseTail),
        8 => Guid.Parse(text + BaseTail),
        _ => Guid.Parse(text),
    };

    /// <summary>The short form where the UUID is on the Bluetooth base, else the full one, upper case.</summary>
    public static string Text(Guid uuid)
    {
        var full = uuid.ToString().ToUpperInvariant();
        if (!full.EndsWith(BaseTail, StringComparison.Ordinal)) return full;
        return full.StartsWith("0000", StringComparison.Ordinal) ? full[4..8] : full[..8];
    }
}
