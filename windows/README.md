# Power Monitor for Windows (work in progress)

The Windows port of the Mac app in this repository, in C# on .NET 10. The Swift
sources stay untouched as the specification, so merges from
[boglab33/bluetti-mac](https://github.com/boglab33/bluetti-mac) stay clean.
Windows 11 only.

Where it stands: milestones 1 to 5 of the port plan. The protocol core, history,
the station monitor (the polling loop the tray app will run, over Bluetooth or
Wi-Fi) and a console tool, `bluetti-probe`, that reads a station once or keeps
watching it, plus a first cut of the tray app, Power Monitor
(milestone 6). The app has a brand-neutral name: besides Bluetti it reads
EcoFlow, Anker SOLIX, FOSSiBOT (SYDPOWER, AFERIY), ALLPOWERS, DJI Power and
Jackery stations over Bluetooth (milestone 7). Those drivers are ported from the
Mac app with its tests and are **experimental**: not yet tried on real stations.
A scan tries Bluetti first. EcoFlow needs the account's user ID (Settings can
sign in once to find it; the password is not kept), DJI the pair key from the
DJI Home app, and some Jackery stations a Bluetooth key. The Bluetti libraries
and `bluetti-probe` keep their names.

## Layout

| Path | What it is |
|---|---|
| `src/Bluetti.Core` | Modbus framing and CRC, register maps, field parsing, readings, history, settings, the station monitor and the Wi-Fi (Modbus TCP) source. No Windows API dependencies; translated from `Sources/BluettiCore` and the Bluetti part of `StationMonitor.swift`. |
| `src/Bluetti.Ble` | Bluetooth LE through `Windows.Devices.Bluetooth`: scan, the GATT link with the encryption handshake, the link for other brands' drivers, and the Bluetooth source for the monitor. |
| `src/Bluetti.Core/Brands` | Other brands' drivers, translated from `Sources/BluettiCore` (EcoFlow, Anker, FOSSiBOT, ALLPOWERS, DJI, Jackery): each a protocol state machine without I/O, with the upstream notices in each file. |
| `src/Bluetti.Core/Data` | Register maps from [bluetti-registers](https://github.com/bluetti-community/bluetti-registers) 0.0.83 (MIT), embedded. No Python, no generator. |
| `src/Bluetti.Probe` | `bluetti-probe.exe`, the console tool. |
| `src/PowerMonitor` | `PowerMonitor.exe`, the tray app (WinUI 3): tray icon, flyout and menu. It only reads. |
| `src/Launcher` | The `PowerMonitor.exe` at the top of the download: a small native launcher that starts `Resource\PowerMonitor.exe`, so the download holds just that `.exe` and the `Resource` folder. |
| `tests/Bluetti.Core.Tests` | The Swift `ProtocolTests` vectors, Modbus TCP against a fake station, a check of the JSON maps against `Devices.swift`, and the monitor (polling, backoff, reconnects, switching) against a fake source and a fake clock. |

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
.\bluetti-probe.exe watch
.\bluetti-probe.exe watch <station IP>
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
- `watch` runs the station monitor, the same loop the tray app will run, and
  prints one line per reading until Ctrl+C (or `--minutes N`): battery, power
  in and out, grid voltage, the 5-minute power average, the time until empty
  (or full) from that average, and what the taskbar strip will show. Without an
  IP address it uses Bluetooth every 3 seconds; with one, Wi-Fi every 15
  seconds (the floor; `--interval` can only make it slower). It reconnects
  after the station goes out of range, waits longer after each failed reading
  (up to 6 periods), and with `--per-reading` connects for each reading instead
  of staying connected. It only reads.

`read` handles stations that encrypt their Bluetooth traffic (the AC500 and
newer models) as the Mac app does: it answers the station's key exchange with
the keys bluetti-bt-lib found in BLUETTI's apps, then encrypts every request.
Over an encrypted link the probe only reads, as the Mac app does, apart from
the pack selection in `packs`.

The AC300 and AC500 have no battery of their own, and they don't report how
many are attached (the AC500 always reports 6 packs, in every app). `read` and
`tcp` assume one B300 or B300S pack (3072 Wh); pass `--packs N` for more, or
run `packs` to find out over Bluetooth (it saves the count for `watch`). Over Wi-Fi the AC500 has no pack
registers, so `packs` needs Bluetooth.

To save the output to a file: `.\bluetti-probe.exe read --all > probe-ble.txt`.

### Files

`watch`, `packs` and the tray app keep their files in
`%LOCALAPPDATA%\PowerMonitor`. Earlier builds used
`%LOCALAPPDATA%\PowerStationMonitor`, `ChargingStationMonitor` or `BluettiMonitor`; the
first start of a newer build copies `settings.json` and `history.json` from the
newest of those when the new folder lacks them,
and leaves the old folder in place:

- `settings.json`: the Bluetooth station that `watch` found, so the next start
  connects without a scan, and the pack count that `packs` found, by serial
  number, so `watch` over Wi-Fi (which cannot count packs) uses it too.
- `history.json`: the last hour of readings and 24 hours of one-minute
  averages, for the tray app's chart.
- `schedule-<region>.json` (Ukrainian build): the planned outage schedule
  downloaded last, today and tomorrow, so it stays known while an outage takes
  the internet down too.

Delete the folder to start over.

## Planned outages (Ukrainian build)

This branch, like upstream's `ukraine` branch, adds the hourly outage schedules
(ГПВ) of Ukraine's grid operators. In Settings, under Planned outages, turn on
the schedule and pick the region and queue; the operator's site, linked there,
says which queue an address is in (looking it up by address in the app isn't
ported yet). The app downloads today and tomorrow every 15 minutes from the same
sources as the Mac app (YASNO, Poltavaoblenergo, Mykolaivoblenergo, and the
OE_OUTAGE_DATA and outage-data-ua mirrors for the other regions).

The window shows the queue's outages for today and tomorrow and whether the
battery lasts through the current or next one. During an outage, the time to
its planned end shows in the window, the tray tooltip and the taskbar text:
orange when the grid comes back before the end, red once the end has passed
and the grid is still off, with no sign either way. The planned end is where the operator's table ends the
outage; the half hour after it, while the grid is switched back, already counts
as past it. Over Bluetooth the grid voltage says whether the grid is off. Over
Wi-Fi the AC300 and AC500 don't send it, so no power coming in from the grid
during the scheduled outage, and after it until power comes in again, counts as
the grid being off.

The code is in `Outages.cs`, `OutageSources.cs`, `OutageSchedule.cs` and
`OutageText.cs` in `Bluetti.Core`, translated from `Outages.swift`,
`OutageSources.swift` and `OutageSchedule.swift`.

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
