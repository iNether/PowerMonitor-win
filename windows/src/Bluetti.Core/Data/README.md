# Register maps

`bluetooth.json` and `modbus-tcp.json` are the release files of
[bluetti-community/bluetti-registers](https://github.com/bluetti-community/bluetti-registers)
tag **0.0.83**, unchanged. They are MIT licensed; the notice is in
`LICENSE-bluetti-registers.txt`.

SHA-256:

```
43ff90908592c0d81ee178ae24ca0165915ba43fbb53e2abec9f018486b5f099  bluetooth.json
127b412dde713c4e6176fd5a70fe2e60bcce7a982cd7cf0e49d181ea696d56cc  modbus-tcp.json
```

To update: download both files from a newer release
(`https://github.com/bluetti-community/bluetti-registers/releases/download/<tag>/<file>`),
replace them here, update the tag above and run the tests. `RegisterMapTests`
compares the Bluetooth maps with the Mac app's `Sources/BluettiCore/Devices.swift`,
so a changed address shows up as a failing test.

Corrections that the JSON does not carry (yet) live in `RegisterMaps.Overrides`
in `RegisterMaps.cs`, each with its source.
