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

The package lists the app's ten languages (English, Ukrainian, German, French, Spanish,
Italian, Polish, Portuguese (Brazil), Japanese, Chinese (Simplified)), so Partner Center
asks for a Store listing in each. The descriptions below cover all ten.

## Submission fields

- **Pricing:** free. **Category:** Utilities & tools.
- **Privacy policy URL:** https://github.com/iNether/PowerMonitor-win/blob/main/PRIVACY.md
- **Additional license terms:** "Free software under the GNU General Public License,
  version 2 or later: https://github.com/iNether/PowerMonitor-win/blob/ukraine/LICENSE.
  Source: https://github.com/iNether/PowerMonitor-win."
- **Restricted capability runFullTrust (why it's needed):** "PowerMonitor is a desktop
  app (WinUI 3) that shows the power station on the taskbar, reads it over Bluetooth,
  serial ports and the local network, and can shut down the PC on a low battery when
  the user turns that on."
- **Support / website:** https://github.com/iNether/PowerMonitor-win

## Description (Ukrainian)

> PowerMonitor показує вашу зарядну станцію на панелі завдань Windows: заряд, потужність на вході й виході та час до повного заряду чи розряду. Підтримує BLUETTI через Bluetooth або Wi-Fi, а також інші бренди. Без облікового запису й без збору даних.
>
> За бажанням: графік планових відключень вашої черги з сайтів операторів мереж України (потрібен інтернет).
>
> Неофіційний застосунок, не пов'язаний із BLUETTI, іншими виробниками чи операторами мереж.

## Description (English)

> PowerMonitor shows your power station on the Windows taskbar: charge, power in and out, and time until full or empty. Works with BLUETTI over Bluetooth or Wi-Fi, plus other brands. No account, no data collection.
>
> Optional: your queue's planned outage schedule from the websites of Ukraine's grid operators (needs the internet).
>
> An unofficial app, not affiliated with BLUETTI, other makers or any grid operator.

## Description (German)

> PowerMonitor zeigt Ihre Powerstation in der Windows-Taskleiste: Ladestand, Leistung rein und raus und die Zeit bis voll oder leer. Funktioniert mit BLUETTI über Bluetooth oder WLAN sowie mit weiteren Marken. Kein Konto, keine Datenerfassung.
>
> Optional: der Plan der geplanten Stromabschaltungen Ihrer Gruppe von den Websites der ukrainischen Netzbetreiber (braucht Internet).
>
> Eine inoffizielle App, nicht verbunden mit BLUETTI, anderen Herstellern oder Netzbetreibern.

## Description (French)

> PowerMonitor affiche votre station électrique dans la barre des tâches de Windows : charge, puissance en entrée et en sortie, et temps restant avant la charge complète ou la décharge. Fonctionne avec BLUETTI en Bluetooth ou en Wi-Fi, ainsi qu'avec d'autres marques. Sans compte, sans collecte de données.
>
> En option : le planning des coupures programmées de votre groupe, depuis les sites des gestionnaires de réseau ukrainiens (nécessite Internet).
>
> Application non officielle, sans lien avec BLUETTI, d'autres fabricants ou un gestionnaire de réseau.

## Description (Spanish)

> PowerMonitor muestra tu estación de energía en la barra de tareas de Windows: carga, potencia de entrada y salida, y el tiempo hasta carga completa o descarga. Funciona con BLUETTI por Bluetooth o wifi, y con otras marcas. Sin cuenta y sin recopilar datos.
>
> Opcional: el horario de cortes programados de tu grupo, de los sitios web de los operadores de red de Ucrania (necesita Internet).
>
> Aplicación no oficial, sin relación con BLUETTI, otros fabricantes ni operadores de red.

## Description (Italian)

> PowerMonitor mostra la tua power station nella barra delle applicazioni di Windows: carica, potenza in ingresso e in uscita e tempo alla carica completa o alla scarica. Funziona con BLUETTI via Bluetooth o Wi-Fi e con altri marchi. Nessun account, nessuna raccolta di dati.
>
> Facoltativo: il piano delle interruzioni programmate del tuo gruppo, dai siti dei gestori di rete ucraini (richiede Internet).
>
> App non ufficiale, non affiliata a BLUETTI, ad altri produttori o a gestori di rete.

## Description (Polish)

> PowerMonitor pokazuje Twoją stację zasilania na pasku zadań Windows: naładowanie, moc na wejściu i wyjściu oraz czas do pełnego naładowania lub rozładowania. Działa z BLUETTI przez Bluetooth lub Wi-Fi, a także z innymi markami. Bez konta i bez zbierania danych.
>
> Opcjonalnie: harmonogram planowanych wyłączeń Twojej grupy ze stron ukraińskich operatorów sieci (wymaga internetu).
>
> Nieoficjalna aplikacja, niezwiązana z BLUETTI, innymi producentami ani operatorami sieci.

## Description (Portuguese (Brazil))

> O PowerMonitor mostra sua estação de energia na barra de tarefas do Windows: carga, potência de entrada e saída e o tempo até carregar ou descarregar. Funciona com BLUETTI por Bluetooth ou Wi-Fi, além de outras marcas. Sem conta e sem coleta de dados.
>
> Opcional: o horário de cortes programados do seu grupo, dos sites das operadoras de rede da Ucrânia (precisa de internet).
>
> App não oficial, sem vínculo com a BLUETTI, outros fabricantes ou operadoras de rede.

## Description (Japanese)

> PowerMonitor は、ポータブル電源を Windows のタスクバーに表示します。残量、入力と出力の電力、満充電または空になるまでの時間がわかります。BLUETTI には Bluetooth または Wi-Fi で接続でき、他のブランドにも対応しています。アカウント不要、データ収集なし。
>
> オプション: ウクライナの配電事業者のウェブサイトから、お住まいのグループの計画停電スケジュールを表示します(インターネット接続が必要です)。
>
> 非公式アプリであり、BLUETTI、その他のメーカー、配電事業者とは関係ありません。

## Description (Chinese (Simplified))

> PowerMonitor 在 Windows 任务栏上显示你的便携电源：电量、输入和输出功率，以及充满或用完所需的时间。支持通过蓝牙或 Wi-Fi 连接 BLUETTI，也支持其他品牌。无需账户，不收集数据。
>
> 可选：从乌克兰配电运营商的网站获取你所在分组的计划停电时间表（需要联网）。
>
> 非官方应用，与 BLUETTI、其他制造商或任何配电运营商均无关联。

Leave brand names out of the app's title and the search terms.
