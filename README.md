# Power Monitor for Windows

See your power station from the Windows taskbar: how full the battery is, how much
power comes in and goes out, and how long until it is full or empty. Power Monitor
talks to the station directly, over Bluetooth or, for Bluetti stations that offer
it, over Wi-Fi on your own network. No cloud, no account. Windows 11 only.

<table width="100%">  <tr> 
  <td width=50% height=100% align="center">
    <img alt="main_02" src="https://github.com/user-attachments/assets/347a8d12-f53f-40a7-92a5-293b98462fbd" /> <br>
    <img  alt="taskbar_widget_011" src="https://github.com/user-attachments/assets/6ea23424-da30-4c07-84e3-c6952133e869" />
  </td>
   <td width=50% height=100% align="center">
    <img alt="main_01" src="https://github.com/user-attachments/assets/c2a0bb53-3e58-4132-ad7d-4475ea1e4c92" /> <br>
    <img alt="taskbar_widget_01" src="https://github.com/user-attachments/assets/d6d02043-1a94-44d8-8ed2-484ee113aedf" />
  </tr>
</table>


**[Download (Завантажити)](https://github.com/iNether/PowerMonitor-win/releases)** ·
[New in 1.4](#new-in-14) · [What it does](#what-it-does) · [Stations](#stations) · [Wi-Fi](#wi-fi) · [Inverters](#inverters) · [Another Power Monitor](#another-power-monitor) · [Local API](#local-api) · [Home Assistant](#home-assistant) · [Reporting a problem](#reporting-a-problem) · [Other versions](#other-versions)

🇺🇦 **In Ukraine?** The outages build adds the planned outage schedules of Ukraine's grid operators, with a battery forecast. Its downloads end in `-ua` <br>

🇺🇦 **В Україні?** Ця версія додає графік планових відключень електроенергії (світла) від українських операторів мереж, а також прогноз стану акумуляторів. Його файли для завантаження мають закінчення `-ua`

<table width="100%">  <tr> 
  <td width=50% height=100% align="center">
    <img alt="ua_01" src="https://github.com/user-attachments/assets/33e98cc2-1175-4188-b5d7-47aab9d1363f" />
  </td>
   <td width=50% height=100% align="center">
    <img alt="ua_02" src="https://github.com/user-attachments/assets/64b66a13-f292-42e2-8755-184bad8e59b3" />
  </tr>
</table>




## New in 1.4

- **A web page for your phone:** with the local API on, turn on **Web page** and open the
  app's window in a browser on your phone or another computer on the home network:
  the battery, the rows, the output switches and the chart. It can be added to the
  phone's home screen with the app's icon. See [Local API](#local-api).
- **Zoom and move the chart:** drag across to zoom in, drag with the right button to
  move along, use the wheel, and double-click to go back; on a phone, pinch and slide
  with two fingers.
- **Search in Settings:** type part of a setting's name, in the app's language or in
  English (Ctrl+F).
- **Taskbar text on any screen:** the main screen's taskbar, another screen's or every
  screen's.
- **Grid voltage in the history,** shown in the chart's tooltip when the station sends one.
- **No notifications from half-read values at launch:** they wait 10 seconds after
  the station connects.
- **EcoFlow over the internet** (experimental, read only), with EcoFlow's developer keys.

## Download

Get the newest zip from [Releases](https://github.com/iNether/PowerMonitor-win/releases):

- `PowerMonitor-<version>-win-x64.zip` for most PCs, `-win-arm64.zip` for ARM PCs.
- The outages build ends in `-ua` (`PowerMonitor-<version>-ua-win-x64.zip`).

Unzip it anywhere (Documents, for example) and run `PowerMonitor.exe` in the
`PowerMonitor` folder. Keep the `Resource` folder beside it: it holds the app
itself. Nothing is installed; delete the folder to remove the app. The app isn't
signed yet, so SmartScreen asks once: **More info**, then **Run anyway**.

The app needs the [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
(x64 or Arm64, like the zip). If it isn't on the PC, Windows says so when the app
starts and its **Yes** button opens the download page. The Windows App SDK comes
with the app.

Close the station's phone app first (or turn off Bluetooth on the phone): most
stations accept one Bluetooth connection at a time. Don't pair the station in
Windows Settings; the app needs no pairing.

## What it does

- **Taskbar:** battery level, time left and power in or out as a line of text
  beside the weather or the tray icons, plus a tray icon. The grid voltage shows
  there while charging, yellow or red outside the limits set in Settings. With more
  than one screen, **Taskbar text on** puts the text on the main screen's taskbar
  (the default), another screen's or every screen's; other screens have a taskbar
  with Windows' **Show my taskbar on all displays** on. A chosen screen that isn't
  plugged in gives the main screen's taskbar until it's back.
- **Settings search:** type part of a setting's name at the top of Settings, in the
  app's language or in English, to see only the settings that match (Ctrl+F goes there).
- **Window** (click the tray icon or the text): the battery ring, power in and
  out, time until empty or full from the last 5 minutes, the AC and DC output
  switches, and the station's name or model. The time until empty counts the
  inverter's losses. On Automatic (the default) the efficiency is worked out from
  the gathered history: what went out against what the battery lost, over
  stretches where the battery fell 10% or more with nothing charging it, once
  they add up to 20%. Until then, or on Custom, it's the figure in Settings: 90%
  by default, BLUETTI's figure for the AC500. The battery's size comes from the
  station when it reports one, else from the model's usual size (3072 Wh for each
  AC300 or AC500 pack). Settings shows the model the app recognised under the
  serial number; pick another model if it's wrong, or Custom to enter the size. The icon in the top-left corner opens this repository.
  The window can be detached from the taskbar.
- **Chart:** power and battery over the last 15 minutes, hour or 24 hours. Its
  top is the station's capacity (the AC300 and AC500 with the packs set in
  Settings), or a top you choose with **Fit graph: Custom**. With
  **Gather Data (Local)** off there is no chart and nothing is recorded;
  **Show chart** off hides the chart and keeps recording. The history is kept
  minute by minute for 7 days by default (1 to 14 days in Settings); older
  history is compacted into 15-minute steps and kept for three years. The grid
  voltage is kept too when the station sends one, and shows in the chart's
  tooltip on hover, in the window and on the web page; it draws no line.
- **Full history:** the button beside the chart opens all the kept history on one
  large chart. Drag across it to zoom into that stretch, as in a profiler, or use
  the mouse wheel; dragging with the right button, or Shift and the wheel, moves along. **15 min**, **3 h**, **24 h**,
  **7 d**, **30 d**, **1 y** and **All** jump to that last stretch or everything
  (each once there's more history than that), and a double-click shows
  everything again. If the station was changed, the earlier station's battery
  line is faded and dashed, and the tooltip says which station it came from. The window's own chart zooms the same way;
  its buttons go back to the last 15 minutes, hour or day, and a double-click to
  the last 15 minutes.
- **Outputs:** the AC and DC switches send a command only when you flip them,
  and ask first when you turn off an output that is powering something. Other
  apps and Home Assistant can switch them too, only with
  [remote control](#remote-control) turned on.
- **Settings:** the station and how to connect, update interval, battery packs
  (AC300 and AC500), the model and battery size, a name for the station, inverter efficiency, taskbar
  options, grid voltage limits, chart and history options, Start with Windows,
  language.
- **Languages:** English, Українська, Deutsch, Français, Español, Italiano,
  Polski, Português (Brasil), 日本語 and 简体中文. It follows the Windows display
  language, or the one picked in Settings (the app restarts to switch).
- Light and dark mode follow Windows.
- **Notifications,** each with its switch in Settings: low battery (30% by
  default, changeable), battery charged (off by default; 100% or a level you
  pick), grid voltage in the red, and, off by default, the grid going off or
  coming back, no connection to the station for 5 minutes, and an output switched
  by another app or Home Assistant. Each comes once when its line is crossed, and
  again only once things are clearly back. For the first 10 seconds after the
  station connects none of them comes, while its values are still arriving.
- **Shut down the PC on a low battery** (off by default): when the station's
  charge is at or below a level you set (10% by default) and nothing is charging
  it, a one-minute countdown with Cancel comes up, then Windows shuts down. Open
  apps are closed even if one would hold the shutdown up, so unsaved work is lost;
  no administrator rights are needed. After
  a Cancel it asks again only once the charge has risen 5% above the level. Each
  shutdown is written to control.log.
- **Updates:** once at launch the app asks GitHub whether a newer release of its
  own build (main or outages) is out. If so, it shows a notification once and
  **Update available** in the tray menu and Settings, linking the release page.
  Downloading is up to you; turn the check off in Settings.

Settings are kept in `%LOCALAPPDATA%\PowerMonitor`, and the history in its
`History` folder: `history.csv` minute by minute, and one small file a month
(`history-2026-12.bin`) of 15-minute steps. To report a
problem with a log, see [Reporting a problem](#reporting-a-problem).

## Stations

**Bluetti** stations are the main goal, read over Bluetooth with the register maps
of [bluetti-registers](https://github.com/bluetti-community/bluetti-registers),
including the stations that encrypt their Bluetooth link (the AC500 and newer).
It has been used on an AC500 with a B300 pack. The AC300 and AC500 don't report
their packs: set the number in Settings.

**Other brands, experimental:** EcoFlow, Anker SOLIX, FOSSiBOT (SYDPOWER,
AFERIY), ALLPOWERS, DJI Power and Jackery, over Bluetooth. The drivers are ported
from the Mac app with its tests, but not yet tried on real stations. A scan tries
Bluetti first. EcoFlow needs the account's user ID (Settings can sign in once to
find it; the password is sent to EcoFlow once and not kept), DJI the pair key
from the DJI Home app, and some Jackery stations a Bluetooth key. Reports from
owners (works or not, with the model) are welcome.

**EcoFlow over the internet, experimental and read only:** away from Bluetooth
range, an EcoFlow station on Wi-Fi can be read through EcoFlow's servers with its
official developer API. Sign in at [developer.ecoflow.com](https://developer.ecoflow.com)
(in Europe [developer-eu.ecoflow.com](https://developer-eu.ecoflow.com)) with the
account your station is in, and make an access key and a secret key under
**Security**; EcoFlow may take a few days to approve them. In Settings choose
**Connect over: EcoFlow over the internet**, pick the region of your account and
paste both keys, which are kept encrypted for your Windows account. Leave the
serial number empty to read the first station on the account. Readings come every
10 seconds at most and the outputs can't be switched this way. EcoFlow doesn't give
every model through this API (it answers with code 1006 for those); when a model's
fields aren't known, the connection log names the fields it got.

**Battery BMS boards, experimental and read only:** JBD (the xiaoxiang app's
boards), Daly (names starting with DL-) and JK (JK-B and JK_PB boards), over
Bluetooth. The app shows the battery level, whether it is charging or
discharging and at what power, the pack's voltage and current, and the time to
full or empty from the pack's capacity. It never changes the BMS's settings and has
no switches for it. A scan finds them by their Bluetooth name. Not supported yet:
JBD boards with a password, Daly's newer boards that speak the P81 protocol, and
JK's older JK-B boards with firmware below 10 (the JK04 protocol).

## Wi-Fi

Over Wi-Fi the app reads Bluetti stations that have **Modbus TCP**: turn it on in
the station's web page (Settings, Modbus TCP, Enable, port 502), then in the
app's Settings choose **Connect over: Wi-Fi** and enter the station's IP address.
Readings come every 15 seconds at the fastest. The AC300 and AC500 don't send
the grid voltage or the DC output power over Wi-Fi.

The other brands have no way to read them on the local network: their Wi-Fi goes
through the maker's cloud and needs your account there. Power Monitor reads them
over Bluetooth only, so it keeps working without the internet and without an
account.

## Inverters

**Home inverters, experimental and read only.** Power Monitor can read some home
inverters and battery systems on your own network or on a cable, without their
cloud. In Settings choose **Connect over: Inverter on the network or a cable**,
pick the inverter and enter its IP address, or for one on a cable its COM port. The app shows the battery level, solar, grid (buying or
selling) and home power, the battery's charge or discharge power and, where the
inverter sends it, the grid voltage. Readings come every 10 seconds at the
fastest. The app never changes the inverter's settings and has no switches for it.
None of these has been tried on a real inverter yet: reports from owners are
welcome.

| Inverter | How it connects | What to set up first |
|---|---|---|
| Deye SUN hybrids with a battery (single-phase SG01LP1, three-phase SG04LP3 and SG01HP3) | Solarman Wi-Fi stick, port 8899 | Enter the logger serial number from the sticker on the stick (it is also on the stick's own web page). The model is found by itself, or pick single-phase or three-phase. |
| Sofar HYD-EP and HYD-KTL hybrids (G3) | Solarman Wi-Fi stick, port 8899 | The logger serial number, as for Deye. |
| Solis RHI hybrids | A Solarman-made Wi-Fi stick, port 8899 | The logger serial number. Solis's newer S3 sticks don't answer on the home network. |
| Victron GX devices (Cerbo GX, Venus GX, Ekrano) | Modbus TCP, port 502 | Turn on Modbus TCP on the GX: Settings, Services, Modbus TCP. |
| Huawei SUN2000 with a LUNA2000 battery | Modbus TCP through the SDongle, port 502 or 6607 | Turn on the SDongle's Modbus TCP access in the FusionSolar app. Both ports are tried. |
| Zendure SolarFlow 800, 1600 AC+, 2400 AC | Zendure's local HTTP API, port 80 | Turn on the local API by adding HEMS in the Zendure app. |
| Voltronic-made off-grid inverters (Axpert, MUST, EASun, MPP Solar) with the PI30 protocol | The RS232 cable or a USB-to-serial adapter (a COM port, 2400 baud), or the inverter's own USB port | For a COM port, enter it (Settings lists the ports Windows sees). On USB nothing is entered: the app finds the inverter by itself, with no driver. Models with the PI16, PI17 or PI18 protocol aren't read yet. |
| Growatt SPF off-grid inverters | A USB cable or an RS485 adapter on the inverter's port (a COM port, 9600 baud, Modbus RTU) | Enter the COM port. Growatt's ShineWiFi stick talks only to Growatt's cloud, so a cable is the only local way. |

The time to full or empty comes from the battery's own power and size where the
inverter sends its size (Deye, Huawei), and from the device's own estimate where
it has one (Victron and Zendure, while discharging). Sofar, Solis, Voltronic and
Growatt don't send the battery's size, so they show no time estimate. Voltronic
inverters send the grid's voltage but not its power. String inverters and
microinverters, which have no battery, are not supported.

## Another Power Monitor

One PC can read the station that Power Monitor on another PC of the home network
reads, so the station needs only one connection. On the PC next to the station,
turn on **Local API** and **Answer on the home network** under **Other apps** in
Settings and copy its token. On the other PC, choose **Connect over: Another
Power Monitor on the home network** and enter that PC's address and the token,
which is kept encrypted for your Windows account. Readings, the time until empty
and the history come from the other PC: on connecting it takes the minutes and
the months of 15-minute steps it lacks, with the stations they came from, and
from then on it records what it reads. The AC and DC outputs can be
switched from the second PC only if the first one has **Allow remote control**
on.

## Local API

**For other apps and scripts.** Power Monitor can answer with what it reads, as
JSON over HTTP, so a script, a dashboard or another app can use it without
talking to the station itself. Every brand gives the same shape: a Bluetti
station, a Deye inverter and a JK battery all read alike. It is off by default
and only reads, unless you also allow remote control (below).

Turn it on in Settings, under **Other apps**. It answers on port 8765 (you can
change it) and only to apps on the same PC. With **Answer on the home network**
on, other devices can reach it too, but then every request needs the token
that Settings shows, and Windows may ask whether to let Power Monitor through
the firewall. **New token** makes a new one; apps with the old one stop working.

**Web page.** With **Web page** on as well (off by default), the same address
opens the app's window in a browser: the battery ring, the time until full or
empty, the same rows as the window (input and output with AC and DC, the grid
voltage in yellow or red outside your limits, the AC mode), the output switches and
the chart on the window's scale, with its spans, updated as readings come in. On
a phone, one finger on the chart reads the values (the page still scrolls up and
down), two fingers pinch to zoom and slide to move along, and a double tap goes
back to the span. With a mouse it works as in the window: drag across to zoom in,
drag with the right button to move along, the wheel to zoom (Shift with the wheel
to move), and a double-click to go back. Settings shows a
link with the token in it; open it once on your phone or another computer (with
**Answer on the home network** on) and the browser keeps the token, so later
`http://<PC address>:8765/` is enough. The page has the app's icon, also when added
to a phone's home screen; the icon beside the station's name opens Power Monitor's
page on GitHub, as in the window. The page itself holds no readings and needs
no token; everything it shows comes from the API with the token (the page reads the
window's own words from `/api/v1/page`, which is there only for the page and may
change between versions). The output switches show where the window has them; they work
only with **Allow remote control** on (until then they show greyed out, with a line
saying where to turn it on), and turning one off asks first. The link
has the token in it, so keep it to your own devices; **New token** makes the old
link stop working.

Send the token as a header, `Authorization: Bearer <token>`, or for a browser's
event stream as `?token=<token>` at the end of the address. On the same PC no
token is needed, but the address has to use `localhost` or `127.0.0.1`.

```
curl http://localhost:8765/api/v1/status
curl -H "Authorization: Bearer <token>" http://my-pc:8765/api/v1/status
```

| Address | What it gives |
|---|---|
| `/api/v1/status` | What the station reads now (below). |
| `/api/v1/history?minutes=60` | The kept readings of the last 1 to 20160 minutes (two weeks), oldest first: `time`, `inputWatts`, `outputWatts`, `percent`. Empty while **Gather Data (Local)** is off, which `gathering` says. |
| `/api/v1/history/months` | The months of older history kept in 15-minute steps, oldest first: `month` (such as `2026-12`) and how many `steps`. |
| `/api/v1/history/steps?month=2026-12` | That month's 15-minute steps, oldest first: `time` (the start), `inputWatts` and `outputWatts` (averages), `peakWatts`, `inputMinutes` (minutes with power coming in), `percentStart`, `percentEnd`, and in the outages build `plan` (`on`, `off`, `maybe`). `stations` says which station each stretch came from: `from` (null for the start), `id` (the device id of the status) and `model`. |
| `/api/v1/events` | [Server-sent events](https://developer.mozilla.org/docs/Web/API/Server-sent_events): the status now and again on each new reading, as `event: status`. |
| `/api/v1/outages` | The outages build only: the queue's planned outages. |
| `/api/v1/outputs/ac`, `/api/v1/outputs/dc` | `POST` with `{"on": true}` or `{"on": false}` switches the output, with **Allow remote control** on. See [Remote control](#remote-control). |
| `/api/v1` | The list of addresses (also `/` while **Web page** is off). |
| `/` | With **Web page** on: the web page, without the token. |
| `/api/v1/page`, `/api/v1/page/chart?from=&to=` | With **Web page** on: what the page shows, in the window's words. Only for the page; it may change between versions. |

`/api/v1/status` looks like this:

```json
{
  "schema": 1,
  "time": "2026-12-18T14:00:05+02:00",
  "connected": true,
  "problem": null,
  "updated": "2026-12-18T14:00:03+02:00",
  "device": { "brand": "BLUETTI", "model": "AC180", "name": "Kitchen", "kind": "station" },
  "battery": { "percent": 82, "watts": -120, "volts": null, "amps": null, "capacityWh": 1152,
               "estimate": "toEmpty", "estimateMinutes": 480 },
  "input": { "acWatts": 0, "dcWatts": 0, "totalWatts": 0 },
  "output": { "acWatts": 120, "dcWatts": null, "totalWatts": 120 },
  "grid": { "watts": null, "volts": null },
  "outputs": { "ac": { "on": true, "switchable": true }, "dc": { "on": null, "switchable": true } }
}
```

- A value the device doesn't send is `null`, never 0. Watts are positive in
  and out; `battery.watts` is positive while charging and `grid.watts` positive
  while buying from the grid.
- `connected` is false while the app can't reach the device, with the reason in
  `problem`; the other values are then the last ones read, from `updated`.
- `device.kind` is `station`, `inverter` or `battery`. `name` is the one set in
  Settings. The serial number is not given out.
- `estimate` is `toFull`, `toEmpty`, `charged` or null, with `estimateMinutes`,
  the same time the window shows.
- `remoteControl` says whether **Allow remote control** is on.
- `schema` changes only if a field changes meaning or goes away; new fields may
  be added without a change.

## Home Assistant

**Over MQTT.** Power Monitor can send what it reads to an MQTT broker,
such as Home Assistant's Mosquitto add-on, and Home Assistant then finds the
station by itself through MQTT discovery: one device per station, with a sensor
for each value the station sends. It is off by default and only reads, unless
you also allow remote control (below).

Turn it on in Settings, under **Other apps**: enter the broker's address and
port (1883, or 8883 with **Encrypt with TLS**) and, if the broker asks for one,
a user name and password. The password is kept encrypted for your Windows user
and is never written to a log. With TLS the broker needs a certificate that
Windows trusts.

- **Sensors:** battery level, battery power, voltage and current, capacity, time
  to full and time to empty, AC, DC and total input and output, and grid power
  and voltage, each only once the station sends it. AC and DC outputs show as on
  or off, or as switches with **Allow remote control** on.
- **Availability:** the sensors show as unavailable while Power Monitor is closed
  or can't reach the station.
- **Topics:** the state is the local API's status JSON on
  `powermonitor/<device>/state`, retained, and discovery uses the
  `homeassistant/` prefix. `powermonitor/<id>/availability` says `online` or
  `offline`.
- **Outages build:** a second device, **Planned outages**, with whether the grid
  is planned off now, when the next outage starts and when the current one ends,
  and the queue.

Names are in English, as Home Assistant's own are; you can rename them there.

## Remote control

**Switching AC and DC from other apps and Home Assistant.** With **Allow remote
control** on in Settings (off by default), the local API and Home Assistant can
switch the AC and DC outputs on and off, on stations where Power Monitor's own
switches work. Turning an output off cuts power to whatever is plugged in, and
nothing asks first, so only turn this on if you trust everything that can
reach it.

- **Local API:** `POST /api/v1/outputs/ac` or `/api/v1/outputs/dc` with
  `Content-Type: application/json` and `{"on": false}`. It always needs the
  token in the `Authorization: Bearer` header, also on the same PC. The answer
  says whether the station confirmed it and what it reports now.
- **Home Assistant:** the AC and DC outputs become switches. Their state is what
  the station reports, not what was asked. Home Assistant sends `ON` or `OFF` to
  `powermonitor/<device>/ac/set` and `.../dc/set`; anyone who can publish there
  on your broker can switch the station, so give the broker a password. A
  command the broker kept from before (retained) is ignored.
- **Log:** every switch, from the window, an app or Home Assistant, is written to
  `control.log` in the settings folder with who asked and when.

```
curl -X POST -H "Authorization: Bearer <token>" -H "Content-Type: application/json" \
     -d '{"on": false}' http://localhost:8765/api/v1/outputs/dc
```

## Reporting a problem

Report problems, and stations that work or don't, in
[Issues](https://github.com/iNether/PowerMonitor-win/issues).

**Bluetooth trouble first:** if the station isn't found or the connection keeps
dropping, update the driver of your Bluetooth adapter, from the PC's or the
adapter's maker (Windows Update often offers an older one), then restart the PC.
An old driver is the most common cause. Also close the station's phone app, and
don't pair the station in Windows Settings.

**Sending a log:**

1. Right-click the tray icon, open **Settings...**, turn on **Debug log** under
   **Windows** and press **Save**.
2. Make the problem happen again: connect, or press **Scan** in Settings.
3. Press **Open settings folder** at the bottom of Settings
   (`%LOCALAPPDATA%\PowerMonitor`) and attach `connection.log` to the issue, with
   `connection.old.log` if there is one. Add `taskbar.log` if the taskbar text sits
   in the wrong place, and `crash.log` if the app closed by itself.
4. Say which station or inverter it is, how it connects (Bluetooth, Wi-Fi or a
   cable), and which build you run (main or outages) with its version.

Serial numbers and Bluetooth addresses are hidden in `connection.log`, so it can
be shared as it is. Turn **Debug log** off again when you're done; while it's off,
neither log is written.

## Other versions

Power Monitor is the Windows port of
[Bluetti Monitor for macOS](https://github.com/boglab33/bluetti-mac) by boglab33,
in C# on .NET 10 with WinUI 3. This repository holds only the Windows app. For
other systems:

- **macOS:** [Bluetti Monitor for macOS](https://github.com/boglab33/bluetti-mac),
  in the menu bar.
- **Linux (GNOME):** [the GNOME Shell extension](https://github.com/boglab33/bluetti-gnome).

Building, the layout of `windows/`, the `bluetti-probe` console tool and the
register maps are described in [windows/README.md](windows/README.md), and the
station protocol in [docs/PROTOCOL.md](docs/PROTOCOL.md).

## License

GPL-2.0-or-later, like the Mac app. The register maps come from
[bluetti-registers](https://github.com/bluetti-community/bluetti-registers) (MIT).
The BLE encryption is ported, through the Mac app, from bluetti-bt-lib and
bluetti_mqtt (both MIT).

The Solarman frame follows [pysolarmanv5](https://github.com/jmccrohan/pysolarmanv5)
(MIT). The Deye, Sofar and Solis register addresses follow the makers' Modbus
documents as [ha-solarman](https://github.com/davidrapan/ha-solarman) gives them
(Apache-2.0). Victron's come from Victron's own Modbus TCP register list, Huawei's
from Huawei's Modbus interface definitions (checked against
[huawei-solar-lib](https://github.com/wlcrs/huawei-solar-lib); only addresses, no
code), and Zendure's from [zenSDK](https://github.com/Zendure/zenSDK).
The JBD, Daly and JK protocols follow syssi's
[esphome-jbd-bms](https://github.com/syssi/esphome-jbd-bms),
[esphome-daly-bms](https://github.com/syssi/esphome-daly-bms) and
[esphome-jk-bms](https://github.com/syssi/esphome-jk-bms) (Apache-2.0; only the
protocol, no code). The Voltronic PI30 commands follow
[mpp-solar](https://github.com/jblance/mpp-solar) (MIT; only the protocol, no
code), and the Growatt SPF registers Growatt's own SPF5000 Modbus RTU document.

Other brands' protocols are ported from the Mac app, which builds on
reverse-engineering work by others (notices in each file):
EcoFlow from [ha-ef-ble](https://github.com/rabits/ha-ef-ble) (Apache-2.0) and
[ecoflow-bluetooth](https://github.com/arselzer/ecoflow-bluetooth) (MIT); Anker from
[SolixBLE](https://github.com/flip-dots/SolixBLE) and [anker-solix-ble](https://github.com/northmendo/anker-solix-ble) (MIT);
FOSSiBOT from [brightems_ble](https://github.com/aogden24-byte/brightems_ble) (MIT), checked against
[ESP-FBot](https://github.com/Ylianst/ESP-FBot); ALLPOWERS from
[home-assistant-allpowers-ble](https://github.com/dedalodaelus/home-assistant-allpowers-ble) and
[allpowers-ble](https://github.com/madninjaskillz/allpowers-ble) (MIT); DJI from
[ha-dji-power-ble](https://github.com/zuyan9/ha-dji-power-ble) (0BSD); Jackery from
[jackerymon](https://github.com/charlieh0tel/jackerymon) (MIT or Apache-2.0) and
[private_jack](https://github.com/porcupin26/private_jack) (MIT).

All their notices, and the libraries' licences, are in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md), which also comes with every download.
The app collects nothing about you: see the [privacy policy](PRIVACY.md).

Power Monitor is an unofficial app, not affiliated with, endorsed by or sponsored by
BLUETTI or any other maker named here, or by any grid operator. Their names are used
only to say which devices the app works with, and are the trademarks of their owners.
