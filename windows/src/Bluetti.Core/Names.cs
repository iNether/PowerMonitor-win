// SPDX-License-Identifier: GPL-2.0-or-later
// Recognising a station from its Bluetooth advertisement.
// Translated from modelFromName and isEncrypted in Sources/BluettiCore/Protocol.swift.

using System.Text.RegularExpressions;

namespace Bluetti.Core;

public enum FormFactor { Compact, Portable, Modular, Tower, Home }

public static class Names
{
    /// <summary>
    /// "AC300" + serial number, for every model in the Bluetooth maps. Longer names
    /// come first so "AC180T123" is an AC180T, not an AC180 with a stray letter.
    /// </summary>
    static readonly Regex NamePattern = new(
        "^(" + string.Join("|", RegisterMaps.Bluetooth.Keys
            .OrderByDescending(k => k.Length)
            .Select(k => Regex.Escape(k).Replace("\\ ", "\\s"))) + @")(\d+)$",
        RegexOptions.CultureInvariant);

    /// <summary>Model prefix from a BLE name such as "AC300 2235000123456" without the space, or null.</summary>
    public static string? ModelFromName(string? name)
    {
        if (name is null) return null;
        var m = NamePattern.Match(name);
        if (!m.Success) return null;
        var model = Regex.Replace(m.Groups[1].Value, @"\s", " ");
        return RegisterMaps.Bluetooth.ContainsKey(model) ? model : null;
    }

    /// <summary>
    /// true / false / null (unknown) from the advertised manufacturer data. Bluetti
    /// advertises "BLUETTI" (plain) or "BLUETTE"/"BLUETTF" (encrypted). Pass the data
    /// in CoreBluetooth's layout (2-byte company id first, see <see cref="WithCompanyId"/>);
    /// the marker is searched for anywhere.
    /// </summary>
    public static bool? IsEncrypted(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<byte> marker = "BLUETT"u8;
        if (data.Length <= marker.Length) return null;
        for (var i = 0; i + marker.Length < data.Length; i++)
        {
            if (!data.Slice(i, marker.Length).SequenceEqual(marker)) continue;
            switch (data[i + marker.Length])
            {
                case (byte)'I': return false;
                case (byte)'E' or (byte)'F': return true;
            }
        }
        return null;
    }

    /// <summary>
    /// Windows hands over the company id apart from the data; rebuild the
    /// CoreBluetooth layout (company id little endian, then the data) so the
    /// detection stays identical to the Mac app's.
    /// </summary>
    public static byte[] WithCompanyId(ushort companyId, ReadOnlySpan<byte> data)
    {
        var bytes = new byte[data.Length + 2];
        bytes[0] = (byte)(companyId & 0xff);
        bytes[1] = (byte)(companyId >> 8);
        data.CopyTo(bytes.AsSpan(2));
        return bytes;
    }

    public static FormFactor FormFactorOf(string? model) => model switch
    {
        "AC200L" or "AC200M" or "AC200PL" => FormFactor.Portable,
        "AC300" or "AC500" => FormFactor.Modular,
        "EP500" or "EP500P" => FormFactor.Tower,
        "EP600" or "EP760" or "EP800" or "EP2000" or "AP300" => FormFactor.Home,
        _ => FormFactor.Compact,
    };
}
