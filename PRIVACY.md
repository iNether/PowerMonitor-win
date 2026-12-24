# Privacy policy

*Power Monitor for Windows, both builds (the main build and the outages build, also in
the Microsoft Store). Last changed: 24 December 2026.*

Power Monitor collects nothing about you. It has no account, no analytics, no ads and
no telemetry, and the developers receive no data from it.

## What stays on your PC

Settings, the history of your station's readings and the app's logs are kept in your
Windows profile (`%LOCALAPPDATA%\PowerMonitor`; in the Microsoft Store package, Windows
keeps that folder inside the app's own storage). They never leave the PC unless you
send them yourself, for example by attaching a log to a problem report.

## What the app connects to

Only what you set up, and only to do what you asked:

- **Your power station or inverter,** over Bluetooth or your own network.
- **Grid operators' schedules (outages build):** the app downloads the schedule of the
  region and queue you picked from that operator's website or app service, or from
  the community copies named in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). If
  you ask the app to find your queue by address, the address you type is sent to that
  operator's service for the lookup, and it's kept on your PC only if you tick
  **Keep my address to update the queue**.
- **EcoFlow's servers,** only if you choose EcoFlow over the internet, with the keys
  you enter (they are kept encrypted for your Windows account).
- **Your MQTT broker,** only if you turn on Home Assistant.
- **Another Power Monitor** on your network, only if you choose that connection.
- **GitHub,** to check for a newer version, unless you turn that off (the Microsoft
  Store package doesn't check; the Store updates it).

These services have their own privacy policies.

## Local API and web page

Both are off unless you turn them on. Then the app answers on your PC, or on your home
network if you allow it, only to requests that carry the token shown in Settings. The
web page and the data it shows go only to the browsers you open it in.

## Contact

Questions about privacy: open an issue at
https://github.com/iNether/PowerMonitor-win/issues.
