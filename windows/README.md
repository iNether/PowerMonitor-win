# Power Monitor for Windows

See your power station from the Windows taskbar: how full the battery is, how much
power comes in and goes out, and how long until it is full or empty. Power Monitor
talks to the station directly, over Bluetooth or, for Bluetti stations that offer
it, over Wi-Fi on your own network. No cloud, no account. Windows 11 only.

It is the Windows port of the Mac app in this repository, in C# on .NET 10. The
Swift sources stay untouched as the specification, so merges from
[boglab33/bluetti-mac](https://github.com/boglab33/bluetti-mac) stay clean.

## Download

Get the newest zip from [Releases](https://github.com/iNether/PowerMonitor-win/releases):

- `PowerMonitor-<version>-win-x64.zip` for most PCs, `-win-arm64.zip` for ARM PCs.
- The outages build, with Ukraine's planned outage schedules, ends in `-ua`
  (`PowerMonitor-<version>-ua-win-x64.zip`). It comes from the `ukraine` branch,
  like the Mac app's Ukrainian release.

Unzip it anywhere (Documents, for example) and run `PowerMonitor.exe` in the
`PowerMonitor` folder. Keep the `Resource` folder beside it: it holds the app
itself. Nothing is installed; delete the folder to remove the app. The app isn't
signed yet, so SmartScreen asks once: **More info**, then **Run anyway**.

Between releases, every push builds the app on GitHub Actions (workflow
**Windows**): open a run and download `PowerMonitor-<version>-win-x64` under
**Artifacts**.

Close the station's phone app first (or turn off Bluetooth on the phone): most
stations accept one Bluetooth connection at a time. Don't pair the station in
Windows Settings; the app needs no pairing.

## What it does

- **Taskbar:** battery level, time left and power in or out as a line of text
  beside the weather or the tray icons, plus a tray icon. The grid voltage shows
  there while charging, yellow or red outside the limits set in Settings.
- **Window** (click the tray icon or the text): the battery ring, power in and
  out, time until empty or full from the last 5 minutes (until empty counts the
  inverter's losses: 90% efficiency by default, BLUETTI's figure for the AC500,
  changeable in Settings), the AC and DC output
  switches, and the station's name or model. The icon in the top-left corner
  opens this repository. The window can be detached from the taskbar.
- **Chart:** power and battery over the last 15 minutes, hour or 24 hours. Its
  top is the station's capacity (the AC300 and AC500 with the packs set in
  Settings), or a top you choose with **Fit graph: Custom**. With
  **Gather Data (Local)** off there is no chart and nothing is recorded.
- **Outputs:** the AC and DC switches send a command only when you flip them,
  and ask first when you turn off an output that is powering something.
- **Settings:** the station and how to connect, update interval, battery packs
  (AC300 and AC500), a name for the station, taskbar options, grid voltage
  limits, chart and history options, Start with Windows.
- Light and dark mode follow Windows.

## Stations

**Bluetti** stations are the main goal, read over Bluetooth with the register maps
of [bluetti-registers](https://github.com/bluetti-community/bluetti-registers),
including the stations that encrypt their Bluetooth link (the AC500 and newer).
It has been used on an AC500 with a B300 pack. The AC300 and AC500 don't report
their packs: set the number in Settings (`bluetti-probe packs` can count them
over Bluetooth).

**Other brands, experimental:** EcoFlow, Anker SOLIX, FOSSiBOT (SYDPOWER,
AFERIY), ALLPOWERS, DJI Power and Jackery, over Bluetooth. The drivers are ported
from the Mac app with its tests, but not yet tried on real stations. A scan tries
Bluetti first. EcoFlow needs the account's user ID (Settings can sign in once to
find it; the password is sent to EcoFlow once and not kept), DJI the pair key
from the DJI Home app, and some Jackery stations a Bluetooth key.

## Wi-Fi

Over Wi-Fi the app reads Bluetti stations that have **Modbus TCP**: turn it on in
the station's web page (Settings, Modbus TCP, Enable, port 502), then in the
app's Settings choose **Connect over: Wi-Fi** and enter the station's IP address.
Readings come every 15 seconds at the fastest. The AC300 and AC500 don't send
the grid voltage or the DC output power over Wi-Fi.

The other brands have no way to read them on the local network: their Wi-Fi goes
through the maker's cloud and needs your account there (EcoFlow, Anker SOLIX,
Jackery and FOSSiBOT through the makers' cloud services, DJI Power through DJI
Home, ALLPOWERS through Tuya's cloud). Power Monitor reads them over Bluetooth
only, so it keeps working without the internet and without an account.

## Planned outages (this build)

This is the outages build (`ukraine` branch, downloads ending in `-ua`). Like the
Mac app's Ukrainian release, it adds the hourly outage schedules (ГПВ) of
Ukraine's grid operators. In Settings, under Planned outages, turn on the
schedule, pick the region (Dnipro, DTEK, to start with) and queue, or use **Find by address**. With
**Keep my address to update the queue** on, the app checks the address's queue
again every few hours (off by default; turning it off forgets the address). The
app downloads today and tomorrow every 15 minutes from the same sources as the
Mac app (YASNO, Poltavaoblenergo, Mykolaivoblenergo, and the OE_OUTAGE_DATA and
outage-data-ua mirrors for the other regions), and nothing while outages are off.

- **Window:** today's and tomorrow's schedule as bars (the default) or a 24-hour ring, with a
  list of the whole day underneath, and whether the battery lasts through the
  current or next outage. Hover over today's schedule to see, as a blue band, how
  long the battery would last if the grid went off now, from the last 5 seconds
  of output. The schedule colours (power on, outage, possible outage) can be
  changed in Settings.
- **Countdown:** the time to the next outage, or to the planned end of the
  current one, in the window, the tray tooltip and the taskbar text, with a bolt
  icon before it (crossed out while counting to an outage). During an outage it
  turns orange when the grid comes back before the end, and red once the end has
  passed and the grid is still off, with no sign either way.
- **Outage-only mode:** turn off **Power station** in Settings to use the app
  without a station: the taskbar shows just the bolt and the countdown, and the
  window just the schedule.

The planned end is where the operator's table ends the outage; the half hour
after it, while the grid is switched back, already counts as past it. Over
Bluetooth the grid voltage says whether the grid is off. Over Wi-Fi the AC300 and
AC500 don't send it, so no power coming in from the grid during the scheduled
outage, and after it until power comes in again, counts as the grid being off.

The code is in `Outages.cs`, `OutageSources.cs`, `OutageSchedule.cs` and
`OutageText.cs` in `Bluetti.Core`, translated from `Outages.swift`,
`OutageSources.swift` and `OutageSchedule.swift`.

## For developers

Where it stands: milestones 1 to 7 of the port plan. The protocol core, history,
the station monitor (the polling loop the tray app runs, over Bluetooth or
Wi-Fi), a console tool, `bluetti-probe`, that reads a station once or keeps
watching it, the tray app, Power Monitor, and the other brands' drivers. The
Bluetti libraries and `bluetti-probe` keep their names.

To build the app: install the .NET 10 SDK, then from this folder

```
dotnet test tests/Bluetti.Core.Tests
dotnet run --project src/PowerMonitor
```

A tag such as `win-v0.1.0` (or `win-v0.1.0-ua` on the `ukraine` branch) makes a
draft release with the zips; it stays hidden until it is published on GitHub. The
tag has to match the version in `Directory.Build.props`.

## Layout

| Path | What it is |
|---|---|
| `src/Bluetti.Core` | Modbus framing and CRC, register maps, field parsing, readings, history, settings, the station monitor and the Wi-Fi (Modbus TCP) source. No Windows API dependencies; translated from `Sources/BluettiCore` and the Bluetti part of `StationMonitor.swift`. |
| `src/Bluetti.Ble` | Bluetooth LE through `Windows.Devices.Bluetooth`: scan, the GATT link with the encryption handshake, the link for other brands' drivers, and the Bluetooth source for the monitor. |
| `src/Bluetti.Core/Brands` | Other brands' drivers, translated from `Sources/BluettiCore` (EcoFlow, Anker, FOSSiBOT, ALLPOWERS, DJI, Jackery): each a protocol state machine without I/O, with the upstream notices in each file. |
| `src/Bluetti.Core/Data` | Register maps from [bluetti-registers](https://github.com/bluetti-community/bluetti-registers) 0.0.83 (MIT), embedded. No Python, no generator. |
| `src/Bluetti.Probe` | `bluetti-probe.exe`, the console tool. |
| `src/PowerMonitor` | `PowerMonitor.exe`, the tray app (WinUI 3): tray icon, taskbar text, window, chart, settings and the output switches. |
| `src/Launcher` | The `PowerMonitor.exe` at the top of the download: a small native launcher that starts `Resource\PowerMonitor.exe`, so the download holds just that `.exe` and the `Resource` folder. |
| `tests/Bluetti.Core.Tests` | The Swift `ProtocolTests` vectors, Modbus TCP against a fake station, a check of the JSON maps against `Devices.swift`, and the monitor (polling, backoff, reconnects, switching) against a fake source and a fake clock. |

## Getting bluetti-probe

Each push builds it on GitHub Actions (workflow **Windows**). Open the run, scroll
to **Artifacts** and download `bluetti-probe-win-x64` (or `-win-arm64` on an ARM
PC). It isn't part of the release zips. It is one self-contained `.exe`; nothing to install. It is not signed yet,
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
- `watch` runs the station monitor, the same loop the tray app runs, and
  prints one line per reading until Ctrl+C (or `--minutes N`): battery, power
  in and out, grid voltage, the 5-minute power average, the time until empty
  (or full) from that average, and what the taskbar text shows. Without an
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
