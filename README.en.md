# NI USB-8502 to J2534 Bridge

[Deutsch](README.md) | **English**

![NI USB-8502 as a VCI in ODIS](docs/images/banner.en.jpg)

Use the **NI USB-8502** CAN interface as a J2534 VCI for **ODIS**, **Blue Gecko 😉**, **DiagRA** and **VC-Tool**: diagnostics and flashing, without modifying the applications. **Gateway flashed in 1:38 min.**

The approach is deliberately as small as possible: **one 59 kB DLL, one J2534 registry entry, one list entry for the VW D-PDU API.** No custom kernel driver, no service, no autostart, no NI application running in the background.

## Contents
1. [Reference results](#reference)
2. [The interface](#interface)
3. [How it works](#how)
4. [Requirements](#requirements)
5. [Installation](#installation)
6. [Limitations](#limitations)
7. [Troubleshooting](#troubleshooting)
8. [Building from source](#build)
9. [Origin, license and trademarks](#license)

<a id="reference"></a>
## 1. Reference results
Flashing a gateway on the bench (J533, `3Q0907530AA`, hardware `3Q0907530C`, software 5366) on 30 December 2026, CAN at 500 kbit/s. Always the same file:

| Run | Total time reported by the application |
|---|---|
| **ODIS, Shuttle DH610** | **1:38 min** |
| Blue Gecko 😉, ThinkPad X1 Carbon Gen 9 | 1:51 min |
| ODIS, ThinkPad X1 Carbon Gen 9 | 2:19 min |

**The two PCs**

| | Shuttle DH610 | Lenovo ThinkPad X1 Carbon Gen 9 |
|---|---|---|
| Processor | Intel Core i5-13600T, 14 cores, 20 threads | Intel Core i5-1145G7 vPro, 4 cores, 8 threads |
| Memory | 32 GB DDR4-3200<br>Crucial CT16G4SFRA32A | 16 GB LPDDR4X-4266 |
| Operating system | Windows 11 Pro, 26H2 | Windows 11 Pro, 26H2 |
| Memory integrity (HVCI) | **on** | **on** |
| Secure Boot | off | **on** |

The run on the Shuttle as reported by ODIS: 1,523,200 bytes, 0 retries, 97.988 s.

**The two runs on the ThinkPad in detail** (with every frame logged):

| Measurement | Blue Gecko 😉 | ODIS |
|---|---|---|
| Flash data transferred | 1,523,200 bytes | 1,523,200 bytes |
| Blocks | 2,975 | 2,975 |
| Transfer only | 101 s | 128 s |
| Data rate | about 15 kB/s | about 12 kB/s |
| Erasing memory | about 6 s | about 6 s |
| Result | successful, no errors | successful, 0 retries |

Both logs together contain more than 440,000 transmitted CAN frames. Every one was confirmed on the bus, none was lost. Detailed frame logging was switched on during both runs.

The ODX file is 3,060,923 bytes because it stores the data as hex text. Its complete content was transferred.

**For comparison**

| Interface | Gateway flash |
|---|---|
| **NI USB-8502 with this bridge** | **1:38 to 2:19 min** |
| VAS5054A with [VAS5054A_Win11_x64_RESURRECTED](https://github.com/Meich3000/VAS5054A_Win11_x64_RESURRECTED) | 4:07 min |

These are single runs, not a measurement series. Times from other interfaces are welcome as an [issue](../../issues), ideally with application, part number and file size.

<a id="interface"></a>
## 2. The interface
<img src="docs/images/usb-8502.jpg" alt="NI USB-8502, single-port version" width="380">

| | NI USB-8502 |
|---|---|
| Bus | 1 or 2 × high-speed CAN / CAN FD |
| Transceiver | NXP TJA1043T |
| Bit rate | classic CAN up to 1 Mbit/s, CAN FD up to 5 Mbit/s (8 Mbit/s experimental) |
| Termination | 120 Ω, switchable in software |
| Isolation | 60 V DC, port to earth ground |
| Voltage on CAN_H/CAN_L | −27 V to +40 V DC |
| Connection | USB 2.0 High-Speed, captive 2 m cable, bus-powered |
| CAN connector | male D-Sub 9: pin 2 = CAN_L, pin 7 = CAN_H, pins 3 and 6 = COM |
| Size, weight (1 port) | 8.38 × 10.29 × 2.49 cm, 207 g |

Source: [USB-8502 Specifications, NI](https://www.ni.com/docs/en-US/bundle/usb-8502-specs/page/specs.html). The single-port version was tested.

<a id="how"></a>
## 3. How it works
```
ODIS
 └─ VW D-PDU API ................. part of ODIS, handles ISO-TP and TP 2.0 itself
     └─ PduProtocolLayer.J2534.exe  part of the D-PDU API, 32-bit
         └─ NI8502PT.dll ......... this project: SAE J2534-1 (04.04), raw CAN
             └─ nixnet.dll ....... NI-XNET driver by NI
                 └─ USB-8502 ── CAN
```

Three things were needed for ODIS to accept the interface:
1. **Transmit confirmation in order.** The VW layer expects every frame it sends to come back unchanged and in order. The bridge uses the real transmit echo of NI-XNET: only what was on the bus gets confirmed.
2. **Voltage and terminal 15.** Without a value ODIS sees 0.000 V and aborts the diagnostic session with `ODS8001E`. The USB-8502 cannot measure, so the bridge reports a fixed value (see [Limitations](#limitations)).
3. **The VW D-PDU API entry** in `rdf64.xml`. If it is missing, ODIS shows no interfaces at all. The setup adds it when needed and creates a backup first.

| Path | Content |
|---|---|
| `src/ni8502pt.c` | the bridge, `NI8502PT.dll` |
| `src/passthrutest.c` | `PassThruTest.exe`, checks the interface using the same sequence as ODIS |
| `setup/` | setup program (C#) |
| `driver/` | addresses and checksums of the NI packages, plus the unpacker |
| `scripts/` | the same as a script package without EXE (German) |
| `test/` | simulated `nixnet.dll` and a test of the installer logic |

<a id="requirements"></a>
## 4. Requirements
- Windows 10/11 x64. Tested on Windows 11, including with memory integrity and Secure Boot turned on.
- NI USB-8502. If the NI-XNET driver 26.8 is missing, the setup fetches it directly from National Instruments: 49 MB instead of several gigabytes, without NI applications or services. An existing [NI-XNET](https://www.ni.com/en/support/downloads/drivers/download.ni-xnet.html) installation with the 32-bit DLL is used as is.
- Internet connection for the driver download (about 245 MB, or 285 MB if the Visual C++ runtime is missing).
- A diagnostic application with J2534 support that uses raw CAN:
  - **ODIS** and **Blue Gecko**: diagnostics and flashing tested
  - **DiagRA** and **VC-Tool**: selectable via J2534, no reference results yet
- Cable from D-Sub 9 to OBD: pin 7 → OBD 6 (CAN_H), pin 2 → OBD 14 (CAN_L), pin 3 → OBD 5 (ground).

<a id="installation"></a>
## 5. Installation
1. Plug in the USB-8502 and close ODIS.
2. Start `NI8502-J2534-Bridge-Setup-1.2.1.exe` from the [releases](../../releases).
3. Choose **Bench** (termination on) or **Vehicle** (off), then **Install**. If the NI driver is missing, the setup first shows the NI license agreement and then downloads it.
4. Connect the gateway and click **Test gateway**. The output (in German) must end with `ERGEBNIS: ALLES OK`. The test only reads.
5. In ODIS choose the **J2534 PassThru** interface, then **"NI USB-8502"**.

The EXE is not signed, so Windows SmartScreen shows a notice. Checksums are in `SHA256SUMS.txt`. If you prefer not to run an EXE, use the ZIP: first `NI-Treiber\NI-Treiber-holen.cmd`, then `1_Installieren.cmd`.

**What the setup changes**

| Change | "Uninstall" in the setup |
|---|---|
| NI driver, only if missing: 38 DLLs in `System32` and `SysWOW64`, firmware in `C:\ProgramData\National Instruments\NI-XNET`, device driver `nixnetusb`, registry paths under `HKLM\SOFTWARE\National Instruments\NI-XNET` (64 and 32-bit) | optional, removes only what the setup installed |
| Microsoft Visual C++ runtime, only if missing or too old | kept |
| Folder `C:\Program Files (x86)\NI8502-PassThru` | deleted |
| Folder `C:\ProgramData\NI8502-PassThru` (settings, log) | deleted |
| `HKLM\SOFTWARE\WOW6432Node\PassThruSupport.04.04\0_NI_USB-8502` | deleted |
| VW D-PDU API entry in `rdf64.xml`, only if missing. Backup: `rdf64.xml.vor-NI8502` | kept if you wish, because other interfaces need it |

<a id="limitations"></a>
## 6. Limitations
> [!WARNING]
> **The voltage is not measured.** ODIS always sees the configured fixed value (12.5 V) and "ignition on", even if the supply collapses. When flashing, the voltage must be monitored independently and kept stable.

- Flashing has been tested successfully three times with a gateway on the bench, twice with ODIS and once with Blue Gecko, on two PCs. The bridge has not yet been tested in a vehicle.
- One channel, classic CAN up to 1 Mbit/s. No CAN FD, no DoIP, no K-line.
- Home-made, not approved by NI or Volkswagen. Use at your own risk.
- When opening a control unit, ODIS writes workshop code and date into it. ODIS does that with any interface.

<a id="troubleshooting"></a>
## 7. Troubleshooting
| Symptom | Cause and fix |
|---|---|
| ODIS shows no interfaces at all | The VW D-PDU API entry in `rdf64.xml` is missing. Close ODIS, start the setup, click "Apply". |
| `ODS8001E` when starting diagnostics | ODIS sees 0 V. Check the voltage value in the setup. |
| Test: "keine Antwort" (no response) | Gateway powered? CAN_H/CAN_L swapped? On the bench: termination on? |
| Test: device not connected or in use | Is another NI-XNET program or ODIS still running? |

Log: `C:\ProgramData\NI8502-PassThru\NI8502PT.log`. With "Log every frame" it contains all traffic, including **vehicle identification numbers**. Please check it before attaching it to an issue. One flash produces about 27 MB.

<a id="build"></a>
## 8. Building from source
Ubuntu 24.04:
```bash
sudo apt install gcc-mingw-w64-i686 gcc-mingw-w64-x86-64 mono-devel libmono-system-windows-forms4.0-cil zip
./build.sh
```
With GCC 13-win32 and Binutils 2.41.90 the resulting `NI8502PT.dll` is byte-identical to the file used for all reference flashes:
```
2cbc1a83c7a47dd8b64c2fa93d031ca5c646c59c00a8bca0a5e179a2663433ae  NI8502PT.dll
```

<a id="license"></a>
## 9. Origin, license and trademarks
Developed independently on the basis of SAE J2534-1. The interface between the VW D-PDU API and J2534 was examined solely to achieve interoperability. The repo contains no files from NI or Volkswagen and does not bypass any protection features. Each user downloads the driver from NI's own servers and accepts NI's license. NI officially supports only its own installer.

License: [GPL-3.0](LICENSE).

Unofficial project, not affiliated with National Instruments (NI/Emerson) or Volkswagen AG. "National Instruments", "NI" and "NI-XNET" as well as "ODIS", "VAS", "DiagRA" and "VC-Tool" belong to their respective owners and are used here for description only. The photo is our own.
