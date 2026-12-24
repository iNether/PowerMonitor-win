# Microsoft Store submission (outages build)

The Store gets only the outages build (the `ukraine` branch). Each push there builds the
Store package; the release zips are made as before.

## Package

From the Windows workflow run of the commit to publish, download the artifact
**PowerMonitor-&lt;version&gt;-ua-store-upload** and upload the `.msixupload` in it under
**Packages** in the Partner Center submission. It holds the x64 and Arm64 packages,
unsigned; the Store signs them.

The artifact **PowerMonitor-&lt;version&gt;-ua-store-test** holds the same packages signed with
a certificate made for that run only, and the certificate. It is only for trying the
package on a PC before submitting: the certificate has to be added to the PC's
**Trusted People** store first (an administrator's step), and the Store's own package
replaces it later.

The package's identity (`nthr.PowerMonitor`, publisher `CN=CF2160AA-B1F9-446F-9D33-665ED2B3C1A3`)
is in `src/PowerMonitor/Store/Package.appxmanifest`, and its display name, **PowerMonitor** (no space),
must be the name reserved in Partner Center. The version follows `Directory.Build.props`.

## Submission fields

- **Pricing:** free. **Category:** Utilities & tools.
- **Privacy policy URL:** https://github.com/iNether/PowerMonitor-win/blob/ukraine/PRIVACY.md
- **Additional license terms:** "Free software under the GNU General Public License,
  version 2 or later: https://github.com/iNether/PowerMonitor-win/blob/ukraine/LICENSE.
  Source: https://github.com/iNether/PowerMonitor-win."
- **Restricted capability runFullTrust (why it's needed):** "PowerMonitor is a desktop
  app (WinUI 3) that shows the power station on the taskbar, reads it over Bluetooth,
  serial ports and the local network, and can shut down the PC on a low battery when
  the user turns that on."
- **Support / website:** https://github.com/iNether/PowerMonitor-win

## Description (Ukrainian)

> Застосунок показує графіки планових відключень світла від сайтів і сервісів
> операторів систем розподілу України та спільнотних копій цих графіків, тож потрібен
> інтернет.
>
> PowerMonitor показує вашу зарядну станцію на панелі завдань Windows: заряд батареї,
> потужність на вході й виході, скільки часу до повного заряду чи розряду, а також
> графік планових відключень вашої черги з прогнозом, чи вистачить батареї. Станції
> BLUETTI через Bluetooth або Wi-Fi у вашій мережі, а також інші бренди. Без облікового
> запису й без збору даних.
>
> За бажанням: вебсторінка для телефона в домашній мережі, Home Assistant через MQTT,
> вимкнення ПК за низького заряду (типово вимкнено; закриває застосунки без збереження).
>
> Неофіційний застосунок, не пов'язаний із BLUETTI, іншими виробниками чи операторами мереж.

## Description (English)

> Planned outage schedules come from the websites and services of Ukraine's grid
> operators and from community copies of them, so the app needs the internet.
>
> PowerMonitor shows your power station on the Windows taskbar: battery charge, power
> in and out, the time until full or empty, and your queue's planned outage schedule
> with a forecast of whether the battery will last. BLUETTI stations over Bluetooth or
> Wi-Fi on your own network, and other brands. No account, no data collection.
>
> Optional: a web page for your phone on the home network, Home Assistant over MQTT,
> and shutting down the PC on a low battery (off by default; it closes apps without saving).
>
> An unofficial app, not affiliated with BLUETTI, other makers or any grid operator.

Leave brand names out of the app's title and the search terms.
