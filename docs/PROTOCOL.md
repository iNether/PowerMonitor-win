# Bluetti protocol notes

How the station protocol works and what to avoid, from the development notes of
[Bluetti Monitor for macOS](https://github.com/boglab33/bluetti-mac) (its
`docs/DEVELOPMENT.md`, sections 3 and 5). Names such as `BLELink` or `poll()`
are the Mac app's; the Windows code in `windows/src` follows the same rules.

## Bluetti BLE protocol

Unencrypted Bluetti stations speak **Modbus RTU over a GATT service**:

- Service `0000FF00-0000-1000-8000-00805F9B34FB` (`FF00`)
- Notify characteristic `FF01`: responses arrive here, possibly split over several notifications
- Write characteristic `FF02`: requests go here

Frames (`Command` in `Protocol.swift`):

```
Request:  01 fn addrHi addrLo valHi valLo crcLo crcHi
  fn 03 = read `val` registers starting at `addr`
  fn 06 = write `val` to register `addr`
Response: read  -> 01 03 byteCount data... crcLo crcHi      (2*count + 5 bytes)
          write -> echo of the request                       (8 bytes)
          error -> 01 (fn|80) code crcLo crcHi               (5 bytes)
CRC: CRC-16/MODBUS (init 0xFFFF, poly 0xA001 reflected), little endian
```

Known-good frames (tested in `ProtocolTests`):

| Command | Bytes |
|---|---|
| read 36, count 8 | `01 03 00 24 00 08 04 07` |
| read 3007, count 2 | `01 03 0B BF 00 02 F7 CB` |
| write 3008 = 1 (DC on) | `01 06 0B C0 00 01 4A 12` |

Registers are 16-bit big endian. AC200PL (protocol V1) fields the app uses:

| Register | Field | Meaning |
|---|---|---|
| 36 | `dc_input_power` | solar / car input, W |
| 37 | `ac_input_power` | grid input, W |
| 38 | `ac_output_power` | W |
| 39 | `dc_output_power` | 12 V + USB, W |
| 43 | `total_battery_percent` | 0–100 |
| 70 | `ac_output_mode` | enum `OutputMode`: STOP, INVERTER_OUTPUT, BYPASS_OUTPUT_C/D (grid passthrough), LOAD_MATCHING |
| 3007 | `ctrl_ac` | AC output on/off (read and write, 0/1) |
| 3008 | `ctrl_dc` | DC output on/off (read and write, 0/1). **USB follows DC; there is no separate USB switch.** |

`planReads` merges these into three requests: `[36, 8]`, `[70, 1]`, `[3007, 2]`. V2 models use
other addresses (e.g. AC180: `[102, 1]`, `[140, 7]`, `[2011, 2]`); `Devices.swift` has all 29.

**One connection at a time.** The station accepts a single BLE central. While the app (or the
GNOME extension on another computer, or the BLUETTI phone app) is connected, nothing else can
connect. *Stay connected* (default on) keeps the link between readings; off, it connects for each
reading.

**Encryption.** Some newer V2 firmware encrypts the BLE traffic (handshake + AES), ported from
bluetti-bt-lib in `Encryption.swift` (`EncryptedSession`, a pure state machine; `BLELink` feeds it
notifications and writes what it returns). Key-exchange messages are
`2a 2a | type, length, data | 2-byte byte sum`:

1. The station sends a plain challenge (type 1, 4 bytes). IV = MD5(challenge reversed), temporary
   AES-128 key = IV XOR a static local key. We answer with type 2 (IV bytes 8–11); the station
   confirms with type 3.
2. Inside the temporary channel (AES-CBC with that key and IV, header = 2-byte length) the station
   sends its P-256 public key, signed with its key and verified with the static public key "K2"
   (type 4). We send our own new P-256 key, signed with the static private key "L1" (type 5).
   The station accepts it (type 6, code 0).
3. The secure key is the ECDH P-256 shared secret. From then on every frame is
   `BE16 length | 4-byte seed | AES-256-CBC(zero-padded Modbus frame)` with IV = MD5(seed).

Detection: the station advertises it in its manufacturer data: `"BLUETTI"` = plain, `"BLUETTE"` /
`"BLUETTF"` = encrypted. CoreBluetooth puts the 2-byte company id in front of that data, so
`isEncrypted(manufacturerData:)` searches for the marker instead of checking a prefix. With the
marker, `BLELink` waits for the handshake (15 s) before the first request. Without it (unknown
marker, or a station opened by its saved identifier), the station's challenge starts the session
(`EncryptedSession.isChallenge`: exactly `2a 2a 01 04`, 4 bytes and a valid byte sum). A plain
Modbus reply can span several notifications and its register data can start with `2a 2a`, so
detection is skipped while a plain reply is half assembled, and when the marker says plain. A
plain request already in flight is sent again, encrypted. Encrypted stations are read-only for
now: writes are refused, the menu hides the switches. Before switching an output on a freshly
opened link, the app reads the station once, so a plain write never goes out before an
encrypted station has been detected. The three static keys were extracted from
BLUETTI firmware/apps by bluetti_mqtt and bluetti-bt-lib; BLUETTI may change them in new
firmware, and a station that needs BLUETTI's per-device authorisation fails with "Encryption
handshake failed" or "Encryption handshake did not finish".

**Names.** BLE names are model + serial, e.g. `AC200PL2425000061395`; `modelFromName` uses the
regex from bluetti-bt-lib. macOS never exposes the BLE MAC address, so the selected station is
stored as the `CBPeripheral.identifier` UUID, which is specific to this Mac.

## Lessons from the GNOME version (do not reintroduce)

1. **A stopped monitor must not keep or cut the link.** In GNOME, restarting after auto-detect
   let the old monitor's late `Disconnect` cut the new monitor's connection ("Connection lost").
   Here: `poll()` drops the link if the monitor was stopped while connecting, and auto-detect does
   not restart the monitor at all.
2. **One request at a time, and wait for the previous write.** BlueZ failed with `InProgress`
   when the next write started before the previous `WriteValue` returned. CoreBluetooth queues
   writes, but `BLELink` still allows only one request in flight.
3. **Fixed polling period**, not "sleep N seconds after each poll", otherwise the effective
   interval is N + read time (~1 s per reading).
4. **ETA thresholds.** Without them the estimate showed "341 h" at 100 % during grid
   passthrough. Rules (`Reading.eta`): `charged` if SoC ≥ 100 and input > 0; to full only if net
   power > +30 W; to empty only if net < −30 W; nothing above 99 h.
5. **History gaps.** When the station was out of range, a straight line across the gap looked
   like real data. `historyRuns` splits at gaps larger than max(90 s, 3 × median spacing).
6. **Switch feedback loops.** In GNOME, setting a switch from code fired the "toggled" handler
   and could send a write. The SwiftUI `Binding` setter only runs on user action, but keep it
   that way (do not write to the station from `onChange`).
7. **Error text.** Show short messages (e.g. "Not Connected"), keep details in the log.
