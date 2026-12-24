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

## Description (German)

> Die Pläne für geplante Stromabschaltungen stammen von den Websites und Diensten der
> ukrainischen Netzbetreiber und von Community-Kopien davon, daher braucht die App Internet.
>
> PowerMonitor zeigt Ihre Powerstation in der Windows-Taskleiste: Akkustand, Leistung rein
> und raus, die Zeit bis voll oder leer und den Abschaltplan Ihrer Gruppe mit einer
> Prognose, ob der Akku reicht. BLUETTI-Stationen über Bluetooth oder WLAN im eigenen Netz,
> dazu weitere Marken. Kein Konto, keine Datenerfassung.
>
> Optional: eine Webseite fürs Handy im Heimnetz, Home Assistant über MQTT und das
> Herunterfahren des PCs bei niedrigem Akku (standardmäßig aus; schließt Apps ohne Speichern).
>
> Eine inoffizielle App, nicht verbunden mit BLUETTI, anderen Herstellern oder Netzbetreibern.

## Description (French)

> Les plannings de coupures programmées proviennent des sites et services des gestionnaires
> de réseau ukrainiens et de copies communautaires, l'application a donc besoin d'Internet.
>
> PowerMonitor affiche votre station électrique dans la barre des tâches de Windows : charge
> de la batterie, puissance en entrée et en sortie, temps restant avant la charge complète
> ou la décharge, et le planning de coupures de votre groupe avec une prévision de
> l'autonomie. Stations BLUETTI en Bluetooth ou en Wi-Fi sur votre réseau, et d'autres
> marques. Sans compte, sans collecte de données.
>
> En option : une page web pour votre téléphone sur le réseau domestique, Home Assistant via
> MQTT et l'arrêt du PC quand la batterie est faible (désactivé par défaut ; ferme les
> applications sans enregistrer).
>
> Application non officielle, sans lien avec BLUETTI, d'autres fabricants ou un gestionnaire de réseau.

## Description (Spanish)

> Los horarios de cortes programados provienen de los sitios web y servicios de los operadores
> de red de Ucrania y de copias de la comunidad, por lo que la aplicación necesita Internet.
>
> PowerMonitor muestra tu estación de energía en la barra de tareas de Windows: carga de la
> batería, potencia de entrada y salida, el tiempo hasta carga completa o descarga, y el
> horario de cortes de tu grupo con una previsión de si la batería aguantará. Estaciones
> BLUETTI por Bluetooth o wifi en tu propia red, y otras marcas. Sin cuenta y sin recopilar datos.
>
> Opcional: una página web para el móvil en la red de casa, Home Assistant por MQTT y apagar
> el PC con la batería baja (desactivado por defecto; cierra las aplicaciones sin guardar).
>
> Aplicación no oficial, sin relación con BLUETTI, otros fabricantes ni operadores de red.

## Description (Italian)

> Gli orari delle interruzioni programmate provengono dai siti e dai servizi dei gestori di
> rete ucraini e da copie della comunità, quindi l'app ha bisogno di Internet.
>
> PowerMonitor mostra la tua power station nella barra delle applicazioni di Windows: carica
> della batteria, potenza in ingresso e in uscita, il tempo alla carica completa o alla
> scarica e il piano delle interruzioni del tuo gruppo con una previsione sulla durata della
> batteria. Stazioni BLUETTI via Bluetooth o Wi-Fi sulla tua rete, e altri marchi. Nessun
> account, nessuna raccolta di dati.
>
> Facoltativo: una pagina web per il telefono sulla rete di casa, Home Assistant via MQTT e
> lo spegnimento del PC con batteria scarica (disattivato per impostazione predefinita;
> chiude le app senza salvare).
>
> App non ufficiale, non affiliata a BLUETTI, ad altri produttori o a gestori di rete.

## Description (Polish)

> Harmonogramy planowanych wyłączeń pochodzą ze stron i usług ukraińskich operatorów sieci
> oraz z ich kopii prowadzonych przez społeczność, więc aplikacja potrzebuje internetu.
>
> PowerMonitor pokazuje Twoją stację zasilania na pasku zadań Windows: naładowanie baterii,
> moc na wejściu i wyjściu, czas do pełnego naładowania lub rozładowania oraz harmonogram
> wyłączeń Twojej grupy z prognozą, czy bateria wystarczy. Stacje BLUETTI przez Bluetooth
> lub Wi-Fi we własnej sieci, a także inne marki. Bez konta i bez zbierania danych.
>
> Opcjonalnie: strona internetowa na telefon w sieci domowej, Home Assistant przez MQTT oraz
> wyłączanie komputera przy niskiej baterii (domyślnie wyłączone; zamyka aplikacje bez zapisywania).
>
> Nieoficjalna aplikacja, niezwiązana z BLUETTI, innymi producentami ani operatorami sieci.

## Description (Portuguese (Brazil))

> Os horários de cortes programados vêm dos sites e serviços das operadoras de rede da
> Ucrânia e de cópias da comunidade, por isso o app precisa de internet.
>
> O PowerMonitor mostra sua estação de energia na barra de tarefas do Windows: carga da
> bateria, potência de entrada e saída, o tempo até carregar ou descarregar e o horário de
> cortes do seu grupo com uma previsão de se a bateria vai durar. Estações BLUETTI por
> Bluetooth ou Wi-Fi na sua rede, e outras marcas. Sem conta e sem coleta de dados.
>
> Opcional: uma página web para o celular na rede de casa, Home Assistant via MQTT e
> desligar o PC com bateria baixa (desativado por padrão; fecha os apps sem salvar).
>
> App não oficial, sem vínculo com a BLUETTI, outros fabricantes ou operadoras de rede.

## Description (Japanese)

> 計画停電のスケジュールは、ウクライナの配電事業者のウェブサイトやサービス、およびその
> コミュニティによるコピーから取得するため、インターネット接続が必要です。
>
> PowerMonitor は、ポータブル電源を Windows のタスクバーに表示します。バッテリー残量、
> 入力と出力の電力、満充電または空になるまでの時間、さらにお住まいのグループの計画停電
> スケジュールと、バッテリーが持つかどうかの予測を表示します。BLUETTI の電源には
> Bluetooth または自宅ネットワークの Wi-Fi で接続でき、他のブランドにも対応しています。
> アカウント不要、データ収集なし。
>
> オプション: 自宅ネットワーク内のスマートフォン用ウェブページ、MQTT 経由の Home Assistant、
> バッテリー低下時の PC シャットダウン(既定ではオフ。保存せずにアプリを閉じます)。
>
> 非公式アプリであり、BLUETTI、その他のメーカー、配電事業者とは関係ありません。

## Description (Chinese (Simplified))

> 计划停电时间表来自乌克兰配电运营商的网站和服务以及社区维护的副本，因此应用需要联网。
>
> PowerMonitor 在 Windows 任务栏上显示你的便携电源：电池电量、输入和输出功率、充满或用完
> 所需的时间，以及你所在分组的计划停电时间表和电池能否撑住的预测。BLUETTI 电源可通过蓝牙
> 或家庭网络中的 Wi-Fi 连接，也支持其他品牌。无需账户，不收集数据。
>
> 可选：家庭网络中的手机网页、通过 MQTT 接入 Home Assistant，以及电量低时关闭电脑
> (默认关闭；会关闭应用且不保存)。
>
> 非官方应用，与 BLUETTI、其他制造商或任何配电运营商均无关联。

Leave brand names out of the app's title and the search terms.
