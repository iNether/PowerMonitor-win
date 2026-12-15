# Bluetti Monitor for Windows (work in progress)

The Windows port of the Mac app in this repository, in C# on .NET 10. The Swift
sources stay untouched as the specification, so merges from
[boglab33/bluetti-mac](https://github.com/boglab33/bluetti-mac) stay clean.
Windows 11 only.

This is milestone 1 of the port plan: the protocol core and a console tool,
`bluetti-probe`, that reads a station once over Bluetooth or Wi-Fi. There is no
tray app yet.

## Layout

| Path | What it is |
|---|---|
| `src/Bluetti.Core` | Modbus framing and CRC, register maps, field parsing, readings, Modbus TCP client. No Windows dependencies; translated from `Sources/BluettiCore`. |
| `src/Bluetti.Core/Data` | Register maps from [bluetti-registers](https://github.com/bluetti-community/bluetti-registers) 0.0.83 (MIT), embedded. No Python, no generator. |
| `src/Bluetti.Probe` | `bluetti-probe.exe`: Bluetooth LE through `Windows.Devices.Bluetooth`, plus the Wi-Fi read. |
| `tests/Bluetti.Core.Tests` | The Swift `ProtocolTests` vectors, Modbus TCP against a fake station, and a check of the JSON maps against `Devices.swift`. |

## Getting bluetti-probe

Each push builds it on GitHub Actions (workflow **Windows**). Open the run, scroll
to **Artifacts** and download `bluetti-probe-win-x64` (or `-win-arm64` on an ARM
PC). It is one self-contained `.exe`; nothing to install. It is not signed yet,
so Windows SmartScreen may warn: **More info**, then **Run anyway**.

To build it yourself: install the .NET 10 SDK, then from this folder

```
dotnet test tests/Bluetti.Core.Tests
dotnet run --project src/Bluetti.Probe -- scan
```

## Using bluetti-probe

Run it from a terminal (Windows Terminal or PowerShell) in the folder with the exe.
It only reads; it never switches anything on the station.

Close the BLUETTI phone app (or turn off Bluetooth on the phone) first: the
station accepts one Bluetooth connection at a time. Do not pair the station in
Windows Settings; the probe needs no pairing.

```
.\bluetti-probe.exe scan
.\bluetti-probe.exe read --all --count 3
.\bluetti-probe.exe tcp <station IP> --all
```

- `scan` lists the stations in range for 10 seconds.
- `read` connects over Bluetooth to the strongest station it finds (or
  `--address AA:BB:CC:DD:EE:FF`, `--name AC300...`), prints a reading, and with
  `--all` every other register in the station's map. `--trace` prints every
  frame. `--count 3` takes three readings 3 seconds apart.
- `tcp` reads over Wi-Fi with Modbus TCP (turn it on first on the station's
  web page: Settings, Modbus TCP, Enable, port 502). Unit id 1, one connection,
  one register per request, about 3 requests a second.

`read` handles stations that encrypt their Bluetooth traffic (the AC500 and
newer models) as the Mac app does: it answers the station's key exchange with
the keys bluetti-bt-lib found in BLUETTI's apps, then encrypts every request.
Over an encrypted link the probe only reads, as the Mac app does.

The AC300 and AC500 have no battery of their own, so the time estimate uses the
pack count the station reports over Wi-Fi (3072 Wh per B300 or B300S pack).
Over Bluetooth the pack count is not read yet, so the estimate assumes one
pack for the AC300 and 5120 Wh for the AC500, as the Mac app does.

To save the output to a file: `.\bluetti-probe.exe read --all > probe-ble.txt`.

## Register maps

The maps come from bluetti-registers instead of the Mac app's `Devices.swift`.
`RegisterMapTests` compares the two for every field the app shows; where
bluetti-registers 0.0.83 differs, `RegisterMaps.Overrides` corrects it (the AC200
family's DC switch and grid voltage, the grid voltage scale) and the test lists
the gaps that remain (none for the AC300). See `src/Bluetti.Core/Data/README.md`
to update them.

Two values are decoded differently over Bluetooth and Modbus TCP, following
bluetti-bt-lib and bluetti-modbus respectively: text fields (`string` and
`string_swapped` swap their meaning), and version numbers.

## Licence

GPL-2.0-or-later, like the Mac app. The register maps are MIT
(`src/Bluetti.Core/Data/LICENSE-bluetti-registers.txt`).
