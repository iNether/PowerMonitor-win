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
It only reads; it never switches anything on the station. The one exception is
`packs`, which selects each battery pack in turn, as tapping a pack in the
BLUETTI app does, and then selects the pack that was selected before.

Close the BLUETTI phone app (or turn off Bluetooth on the phone) first: the
station accepts one Bluetooth connection at a time. Do not pair the station in
Windows Settings; the probe needs no pairing.

```
.\bluetti-probe.exe scan
.\bluetti-probe.exe read --all --count 3
.\bluetti-probe.exe packs
.\bluetti-probe.exe tcp <station IP> --all
```

- `scan` lists the stations in range for 10 seconds.
- `read` connects over Bluetooth to the strongest station it finds (or
  `--address AA:BB:CC:DD:EE:FF`, `--name AC300...`), prints a reading, and with
  `--all` every other register in the station's map. `--trace` prints every
  frame. `--count 3` takes three readings 3 seconds apart.
- `packs` (AC300 and AC500, Bluetooth only) finds the attached battery packs.
  It selects slots 1 to 6 one at a time (register 3006), reads each slot's
  status, voltage and charge (registers 91 to 99), counts the slots that show a
  pack voltage, and prints a reading with that battery size. About half a minute.
- `tcp` reads over Wi-Fi with Modbus TCP (turn it on first on the station's
  web page: Settings, Modbus TCP, Enable, port 502). Unit id 1, one connection,
  one register per request, about 3 requests a second.

`read` handles stations that encrypt their Bluetooth traffic (the AC500 and
newer models) as the Mac app does: it answers the station's key exchange with
the keys bluetti-bt-lib found in BLUETTI's apps, then encrypts every request.
Over an encrypted link the probe only reads, as the Mac app does, apart from
the pack selection in `packs`.

The AC300 and AC500 have no battery of their own, and they don't report how
many are attached (the AC500 always reports 6 packs, in every app). `read` and
`tcp` assume one B300 or B300S pack (3072 Wh); pass `--packs N` for more, or
run `packs` to find out over Bluetooth. Over Wi-Fi the AC500 has no pack
registers, so `packs` needs Bluetooth.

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
