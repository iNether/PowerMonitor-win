// SPDX-License-Identifier: GPL-2.0-or-later
// The app's settings, saved as JSON in %LOCALAPPDATA%\ChargingStationMonitor\settings.json.
// Shared by bluetti-probe and, later, the tray app.

using System.Text.Json;

namespace Bluetti.Core;

public enum Connection { Bluetooth, Wifi }

/// <summary>Where the battery text goes on the taskbar, besides the tray icon.</summary>
public enum TaskbarText { Off, Left, Right }

public sealed record AppSettings
{
    public Connection Connection { get; init; } = Connection.Bluetooth;

    /// <summary>The station's Bluetooth address, saved once found, so later connects need no scan.</summary>
    public ulong? BluetoothAddress { get; init; }
    public string? BluetoothName { get; init; }

    /// <summary>The station's IP address or host name for Wi-Fi (Modbus TCP).</summary>
    public string? WifiHost { get; init; }
    public int WifiPort { get; init; } = ModbusTcpClient.DefaultPort;

    /// <summary>Seconds between readings. Bluetooth default 3, as in the Mac app; Wi-Fi never faster than 15.</summary>
    public double Interval { get; init; } = 3;
    public bool KeepConnected { get; init; } = true;

    /// <summary>The taskbar text strip: off, on the left (where the weather goes), or next to the tray icons.</summary>
    public TaskbarText TaskbarText { get; init; } = TaskbarText.Off;

    /// <summary>
    /// Battery packs attached to an AC300 or AC500, by the station's serial number: found
    /// by the pack scan over Bluetooth or set by the user, so a Wi-Fi connection,
    /// which cannot scan packs, keeps it.
    /// </summary>
    public Dictionary<string, int> Packs { get; init; } = [];

    public int? PacksFor(string? serial) =>
        serial is not null && Packs.TryGetValue(serial, out var n) && n is >= 1 and <= 6 ? n : null;

    public AppSettings WithPacks(string serial, int packs) =>
        this with { Packs = new Dictionary<string, int>(Packs) { [serial] = packs } };

    public string ToJson() => JsonSerializer.Serialize(this, CoreJson.Default.AppSettings);

    public static AppSettings? FromJson(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, CoreJson.Default.AppSettings);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The saved settings, or the defaults if there are none (or they cannot be read).</summary>
    public static AppSettings Load(string? path = null)
    {
        path ??= Files.SettingsPath;
        try
        {
            if (File.Exists(path) && FromJson(File.ReadAllText(path)) is { } s) return s;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return new AppSettings();
    }

    public void Save(string? path = null) => Files.WriteAtomic(path ?? Files.SettingsPath, ToJson());
}
