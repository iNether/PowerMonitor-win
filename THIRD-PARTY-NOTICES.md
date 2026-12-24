# Third-party notices

Power Monitor for Windows is free software under the GNU General Public License,
version 2 or (at your option) any later version; see [LICENSE](LICENSE). Its source is at
https://github.com/iNether/PowerMonitor-win. It started as a port of
[bluetti-mac](https://github.com/boglab33/bluetti-mac) by boglab33 (GPL-2.0-or-later).

Parts of it come from, or follow, the projects below. Their notices are kept here, as
their licences ask, and this file ships with every download of the app.

Power Monitor is not affiliated with, endorsed by or sponsored by BLUETTI, EcoFlow,
Anker, Jackery, DJI, ALLPOWERS, FOSSiBOT, Victron Energy, Huawei, Deye, Sofar, Solis,
Growatt, Zendure, Voltronic, any battery maker or any Ukrainian grid operator. Their
names are used only to say which devices and schedules the app works with; they are
the trademarks of their owners.

## Code ported into the app

### Under the MIT License

| Project | Copyright | Used for |
|---|---|---|
| [Patrick762/bluetti-bt-lib](https://github.com/Patrick762/bluetti-bt-lib) | Copyright (c) 2025 Patrick762 | BLUETTI Bluetooth encryption |
| [nhurman/bluetti_mqtt](https://github.com/nhurman/bluetti_mqtt) | Copyright 2022 Stephen Augenstein | BLUETTI encryption and the battery pack registers |
| [bluetti-community/bluetti-registers](https://github.com/bluetti-community/bluetti-registers) | Copyright (c) 2026 Patrick762 | BLUETTI register maps (the JSON files, unchanged) |
| [flip-dots/SolixBLE](https://github.com/flip-dots/SolixBLE) | Copyright (c) 2026 Harvey Lelliott | Anker SOLIX stations |
| [northmendo/anker-solix-ble](https://github.com/northmendo/anker-solix-ble) | Copyright (c) 2026 northmendo | Anker SOLIX stations |
| dedalodaelus/home-assistant-allpowers-ble | Copyright (c) 2026 dedalodaelus | ALLPOWERS stations |
| madninjaskillz/allpowers-ble | Copyright (c) 2023 James Johnston | ALLPOWERS stations (cross-checked) |
| aogden24-byte/brightems_ble | Copyright (c) 2026 aogden24-byte | FOSSiBOT and Sydpower stations |
| iamslan/ha-fossibot | Copyright (c) 2025 iamslan | FOSSiBOT registers (cross-checked) |
| charlieh0tel/jackerymon (MIT OR Apache-2.0, used under MIT) | Copyright (c) 2026 Christopher Hoover | Jackery stations |
| porcupin26/private_jack | Copyright (c) 2026 Porcupin | Jackery stations |
| arselzer/ecoflow-bluetooth | Copyright (c) 2026 arselzer | EcoFlow Bluetooth (cross-checked) |

Each of these is under the following licence, with the copyright line above:

```
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### Under the Apache License 2.0

| Project | Copyright | Used for |
|---|---|---|
| [rabits/ha-ef-ble](https://github.com/rabits/ha-ef-ble) | Copyright (c) rabits and the ha-ef-ble contributors | EcoFlow Bluetooth: the sign-in handshake, encryption, packets and message formats |

Changes: rewritten in Swift for the Mac app, then in C#, as described at the top of
each file in `windows/src/Bluetti.Core/Brands/EcoFlow`. The licence text is at the end
of this file.

### Under the BSD Zero Clause License (0BSD)

[zuyan9/ha-dji-power-ble](https://github.com/zuyan9/ha-dji-power-ble): DJI Power
stations. The 0BSD licence asks for no notice; it is credited here as thanks.

## Facts followed, no code copied

Protocol and register facts only, credited as thanks: syssi/esphome-jbd-bms,
syssi/esphome-jk-bms and syssi/esphome-daly-bms (Apache-2.0; JBD, JK and Daly
battery boards), Ylianst/ESP-FBot (Apache-2.0), jblance/mpp-solar (MIT, Copyright (c)
2017 jblance; Voltronic, MUST and EASun inverters), jmccrohan/pysolarmanv5 (MIT; the
Solarman frame), davidrapan/ha-solarman (Apache-2.0; Deye, Sofar and Solis register
addresses as given in the makers' Modbus documents), wlcrs/huawei-solar-lib (Huawei
addresses), Zendure/zenSDK (Zendure addresses) and Victron Energy's own Modbus TCP
register list, and Growatt's own SPF5000 Modbus RTU document.

## Outage schedules (outages build)

The outages build downloads each grid operator's public schedule from the operator's
own website or app service, or from these community copies of them:
[uapowerguardkit/outage-data-ua](https://github.com/uapowerguardkit/outage-data-ua)
(MIT) and [yaroslav2901/OE_OUTAGE_DATA](https://github.com/yaroslav2901/OE_OUTAGE_DATA).
The schedules belong to the grid operators. The app shows where a schedule comes from.

## Libraries in the download

| Library | Licence |
|---|---|
| .NET runtime (Store package only), System.Drawing.Common, System.IO.Ports | MIT, Copyright (c) .NET Foundation and Contributors |
| Vortice.Direct2D1, Vortice.DXGI | MIT, Copyright (c) Amer Koleci and Contributors |
| SharpGen.Runtime | MIT, (c) 2010-2017 Alexandre Mutel, 2017-2023 Jeremy Koritzinsky, 2023-2024 Amer Koleci |
| Interop.UIAutomationClient | MIT, Copyright (c) 2019 Roman |
| Windows App SDK (WinUI, Foundation, DWrite) | Microsoft Software License Terms, redistributable with apps; https://www.nuget.org/packages/Microsoft.WindowsAppSDK |

The MIT libraries are under the MIT licence text above, with their own copyright line.

## Apache License 2.0

```
Apache License
                           Version 2.0, January 2004
                        http://www.apache.org/licenses/

   TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION

   1. Definitions.

      "License" shall mean the terms and conditions for use, reproduction,
      and distribution as defined by Sections 1 through 9 of this document.

      "Licensor" shall mean the copyright owner or entity authorized by
      the copyright owner that is granting the License.

      "Legal Entity" shall mean the union of the acting entity and all
      other entities that control, are controlled by, or are under common
      control with that entity. For the purposes of this definition,
      "control" means (i) the power, direct or indirect, to cause the
      direction or management of such entity, whether by contract or
      otherwise, or (ii) ownership of fifty percent (50%) or more of the
      outstanding shares, or (iii) beneficial ownership of such entity.

      "You" (or "Your") shall mean an individual or Legal Entity
      exercising permissions granted by this License.

      "Source" form shall mean the preferred form for making modifications,
      including but not limited to software source code, documentation
      source, and configuration files.

      "Object" form shall mean any form resulting from mechanical
      transformation or translation of a Source form, including but
      not limited to compiled object code, generated documentation,
      and conversions to other media types.

      "Work" shall mean the work of authorship, whether in Source or
      Object form, made available under the License, as indicated by a
      copyright notice that is included in or attached to the work
      (an example is provided in the Appendix below).

      "Derivative Works" shall mean any work, whether in Source or Object
      form, that is based on (or derived from) the Work and for which the
      editorial revisions, annotations, elaborations, or other modifications
      represent, as a whole, an original work of authorship. For the purposes
      of this License, Derivative Works shall not include works that remain
      separable from, or merely link (or bind by name) to the interfaces of,
      the Work and Derivative Works thereof.

      "Contribution" shall mean any work of authorship, including
      the original version of the Work and any modifications or additions
      to that Work or Derivative Works thereof, that is intentionally
      submitted to Licensor for inclusion in the Work by the copyright owner
      or by an individual or Legal Entity authorized to submit on behalf of
      the copyright owner. For the purposes of this definition, "submitted"
      means any form of electronic, verbal, or written communication sent
      to the Licensor or its representatives, including but not limited to
      communication on electronic mailing lists, source code control systems,
      and issue tracking systems that are managed by, or on behalf of, the
      Licensor for the purpose of discussing and improving the Work, but
      excluding communication that is conspicuously marked or otherwise
      designated in writing by the copyright owner as "Not a Contribution."

      "Contributor" shall mean Licensor and any individual or Legal Entity
      on behalf of whom a Contribution has been received by Licensor and
      subsequently incorporated within the Work.

   2. Grant of Copyright License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      copyright license to reproduce, prepare Derivative Works of,
      publicly display, publicly perform, sublicense, and distribute the
      Work and such Derivative Works in Source or Object form.

   3. Grant of Patent License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      (except as stated in this section) patent license to make, have made,
      use, offer to sell, sell, import, and otherwise transfer the Work,
      where such license applies only to those patent claims licensable
      by such Contributor that are necessarily infringed by their
      Contribution(s) alone or by combination of their Contribution(s)
      with the Work to which such Contribution(s) was submitted. If You
      institute patent litigation against any entity (including a
      cross-claim or counterclaim in a lawsuit) alleging that the Work
      or a Contribution incorporated within the Work constitutes direct
      or contributory patent infringement, then any patent licenses
      granted to You under this License for that Work shall terminate
      as of the date such litigation is filed.

   4. Redistribution. You may reproduce and distribute copies of the
      Work or Derivative Works thereof in any medium, with or without
      modifications, and in Source or Object form, provided that You
      meet the following conditions:

      (a) You must give any other recipients of the Work or
          Derivative Works a copy of this License; and

      (b) You must cause any modified files to carry prominent notices
          stating that You changed the files; and

      (c) You must retain, in the Source form of any Derivative Works
          that You distribute, all copyright, patent, trademark, and
          attribution notices from the Source form of the Work,
          excluding those notices that do not pertain to any part of
          the Derivative Works; and

      (d) If the Work includes a "NOTICE" text file as part of its
          distribution, then any Derivative Works that You distribute must
          include a readable copy of the attribution notices contained
          within such NOTICE file, excluding those notices that do not
          pertain to any part of the Derivative Works, in at least one
          of the following places: within a NOTICE text file distributed
          as part of the Derivative Works; within the Source form or
          documentation, if provided along with the Derivative Works; or,
          within a display generated by the Derivative Works, if and
          wherever such third-party notices normally appear. The contents
          of the NOTICE file are for informational purposes only and
          do not modify the License. You may add Your own attribution
          notices within Derivative Works that You distribute, alongside
          or as an addendum to the NOTICE text from the Work, provided
          that such additional attribution notices cannot be construed
          as modifying the License.

      You may add Your own copyright statement to Your modifications and
      may provide additional or different license terms and conditions
      for use, reproduction, or distribution of Your modifications, or
      for any such Derivative Works as a whole, provided Your use,
      reproduction, and distribution of the Work otherwise complies with
      the conditions stated in this License.

   5. Submission of Contributions. Unless You explicitly state otherwise,
      any Contribution intentionally submitted for inclusion in the Work
      by You to the Licensor shall be under the terms and conditions of
      this License, without any additional terms or conditions.
      Notwithstanding the above, nothing herein shall supersede or modify
      the terms of any separate license agreement you may have executed
      with Licensor regarding such Contributions.

   6. Trademarks. This License does not grant permission to use the trade
      names, trademarks, service marks, or product names of the Licensor,
      except as required for reasonable and customary use in describing the
      origin of the Work and reproducing the content of the NOTICE file.

   7. Disclaimer of Warranty. Unless required by applicable law or
      agreed to in writing, Licensor provides the Work (and each
      Contributor provides its Contributions) on an "AS IS" BASIS,
      WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or
      implied, including, without limitation, any warranties or conditions
      of TITLE, NON-INFRINGEMENT, MERCHANTABILITY, or FITNESS FOR A
      PARTICULAR PURPOSE. You are solely responsible for determining the
      appropriateness of using or redistributing the Work and assume any
      risks associated with Your exercise of permissions under this License.

   8. Limitation of Liability. In no event and under no legal theory,
      whether in tort (including negligence), contract, or otherwise,
      unless required by applicable law (such as deliberate and grossly
      negligent acts) or agreed to in writing, shall any Contributor be
      liable to You for damages, including any direct, indirect, special,
      incidental, or consequential damages of any character arising as a
      result of this License or out of the use or inability to use the
      Work (including but not limited to damages for loss of goodwill,
      work stoppage, computer failure or malfunction, or any and all
      other commercial damages or losses), even if such Contributor
      has been advised of the possibility of such damages.

   9. Accepting Warranty or Additional Liability. While redistributing
      the Work or Derivative Works thereof, You may choose to offer,
      and charge a fee for, acceptance of support, warranty, indemnity,
      or other liability obligations and/or rights consistent with this
      License. However, in accepting such obligations, You may act only
      on Your own behalf and on Your sole responsibility, not on behalf
      of any other Contributor, and only if You agree to indemnify,
      defend, and hold each Contributor harmless for any liability
      incurred by, or claims asserted against, such Contributor by reason
      of your accepting any such warranty or additional liability.

   END OF TERMS AND CONDITIONS

   APPENDIX: How to apply the Apache License to your work.

      To apply the Apache License to your work, attach the following
      boilerplate notice, with the fields enclosed by brackets "[]"
      replaced with your own identifying information. (Don't include
      the brackets!)  The text should be enclosed in the appropriate
      comment syntax for the file format. We also recommend that a
      file or class name and description of purpose be included on the
      same "printed page" as the copyright notice for easier
      identification within third-party archives.

   Copyright [yyyy] [name of copyright owner]

   Licensed under the Apache License, Version 2.0 (the "License");
   you may not use this file except in compliance with the License.
   You may obtain a copy of the License at

       http://www.apache.org/licenses/LICENSE-2.0

   Unless required by applicable law or agreed to in writing, software
   distributed under the License is distributed on an "AS IS" BASIS,
   WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
   See the License for the specific language governing permissions and
   limitations under the License.
```
