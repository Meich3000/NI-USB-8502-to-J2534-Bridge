# NI USB-8502 to J2534 Bridge

**Deutsch** | [English](README.en.md)

![NI USB-8502 als VCI in ODIS](docs/images/banner.jpg)

Das CAN-Interface **NI USB-8502** als J2534-VCI für **ODIS**, **Blue Gecko 😉**, **DiagRA** und **VC-Tool**: Diagnose und Flashen, ohne die Programme zu verändern. **Gateway geflasht in 1:38 min.**

Der Weg ist bewusst der kleinstmögliche: **eine DLL mit 59 kB, ein J2534-Registry-Eintrag, ein Listeneintrag für die VW D-PDU API.** Kein eigener Kerneltreiber, kein Dienst, kein Autostart, kein NI-Programm im Hintergrund.

## Inhalt
1. [Referenzwerte](#referenz)
2. [Das Interface](#interface)
3. [So funktioniert es](#aufbau)
4. [Voraussetzungen](#voraussetzungen)
5. [Installation](#installation)
6. [Grenzen](#grenzen)
7. [Fehlersuche](#fehlersuche)
8. [Bau aus den Quellen](#bau)
9. [Herkunft, Lizenz und Marken](#lizenz)

<a id="referenz"></a>
## 1. Referenzwerte
Flash eines ausgebauten Gateways (J533, `3Q0907530AA`, Hardware `3Q0907530C`, Software 5366) am 30.12.2026, CAN mit 500 kbit/s. Immer dieselbe Datei:

| Lauf | Gesamtdauer laut Programm |
|---|---|
| **ODIS, Shuttle DH610** | **1:38 min** |
| Blue Gecko 😉, ThinkPad X1 Carbon Gen 9 | 1:51 min |
| ODIS, ThinkPad X1 Carbon Gen 9 | 2:19 min |

**Die beiden PCs**

| | Shuttle DH610 | Lenovo ThinkPad X1 Carbon Gen 9 |
|---|---|---|
| Prozessor | Intel Core i5-13600T, 14 Kerne, 20 Threads | Intel Core i5-1145G7 vPro, 4 Kerne, 8 Threads |
| Arbeitsspeicher | 32 GB DDR4-3200<br>Crucial CT16G4SFRA32A | 16 GB LPDDR4X-4266 |
| Betriebssystem | Windows 11 Pro, 26H2 | Windows 11 Pro, 26H2 |
| Speicherintegrität (HVCI) | **eingeschaltet** | **eingeschaltet** |
| Secure Boot | aus | **eingeschaltet** |

Der Lauf auf dem Shuttle laut ODIS: 1.523.200 Byte, 0 Wiederholungen, 97,988 s.

**Die beiden Läufe auf dem ThinkPad im Detail** (mit Protokoll jeder Botschaft):

| Messwert | Blue Gecko 😉 | ODIS |
|---|---|---|
| Übertragene Flashdaten | 1.523.200 Byte | 1.523.200 Byte |
| Blöcke | 2.975 | 2.975 |
| Reine Übertragung | 101 s | 128 s |
| Datenrate | rund 15 kB/s | rund 12 kB/s |
| Speicher löschen | rund 6 s | rund 6 s |
| Ergebnis | erfolgreich, ohne Fehler | erfolgreich, 0 Wiederholungen |

In beiden Protokollen zusammen stehen über 440.000 gesendete CAN-Botschaften. Jede wurde vom Bus bestätigt, keine ging verloren. Die Detailprotokollierung war dabei eingeschaltet.

Die ODX-Datei ist 3.060.923 Byte groß, weil sie die Daten als Hex-Text enthält. Übertragen wurde der komplette Inhalt.

**Zum Vergleich**

| Interface | Gateway-Flash |
|---|---|
| **NI USB-8502 mit dieser Brücke** | **1:38 bis 2:19 min** |
| VAS5054A mit [VAS5054A_Win11_x64_RESURRECTED](https://github.com/Meich3000/VAS5054A_Win11_x64_RESURRECTED) | 4:07 min |

Das sind Einzelwerte, keine Messreihe. Eigene Zeiten mit anderen Interfaces sind als [Issue](../../issues) willkommen, am besten mit Programm, Teilenummer und Dateigröße.

<a id="interface"></a>
## 2. Das Interface
<img src="docs/images/usb-8502.jpg" alt="NI USB-8502, Variante mit einem Port" width="380">

| | NI USB-8502 |
|---|---|
| Bus | 1 oder 2 × CAN High-Speed / CAN FD |
| Transceiver | NXP TJA1043T |
| Datenrate | klassisches CAN bis 1 Mbit/s, CAN FD bis 5 Mbit/s (8 Mbit/s experimentell) |
| Abschlusswiderstand | 120 Ω, per Software schaltbar |
| Isolation | 60 V DC, Port gegen Erde |
| Spannung an CAN_H/CAN_L | −27 V bis +40 V DC |
| Anschluss | USB 2.0 High-Speed, fest angeschlossenes Kabel (2 m), Versorgung über USB |
| CAN-Stecker | D-Sub 9, Stift: Pin 2 = CAN_L, Pin 7 = CAN_H, Pin 3 und 6 = COM |
| Maße, Gewicht (1 Port) | 8,38 × 10,29 × 2,49 cm, 207 g |

Quelle: [USB-8502 Specifications, NI](https://www.ni.com/docs/en-US/bundle/usb-8502-specs/page/specs.html). Getestet wurde die Variante mit einem Port.

<a id="aufbau"></a>
## 3. So funktioniert es
```
ODIS
 └─ VW D-PDU API ................. gehört zu ODIS, macht ISO-TP und TP 2.0 selbst
     └─ PduProtocolLayer.J2534.exe  gehört zur D-PDU API, 32 Bit
         └─ NI8502PT.dll ......... dieses Projekt: SAE J2534-1 (04.04), rohes CAN
             └─ nixnet.dll ....... NI-XNET-Treiber von NI
                 └─ USB-8502 ── CAN
```

Damit ODIS das Interface annimmt, waren drei Dinge nötig:
1. **Sendebestätigung in Reihenfolge.** Die VW-Schicht erwartet jede gesendete Botschaft unverändert und in Sendereihenfolge zurück. Die Brücke nutzt dafür das echte Sende-Echo von NI-XNET: Bestätigt wird, was auf dem Bus war.
2. **Spannung und Klemme 15.** Ohne Angabe sieht ODIS 0,000 V und bricht den Diagnoseeinstieg mit `ODS8001E` ab. Das USB-8502 kann nicht messen, deshalb meldet die Brücke einen festen Wert (siehe [Grenzen](#grenzen)).
3. **Eintrag der VW D-PDU API** in `rdf64.xml`. Fehlt er, zeigt ODIS gar keine Interfaces. Das Setup ergänzt ihn bei Bedarf und legt vorher eine Sicherung an.

| Pfad | Inhalt |
|---|---|
| `src/ni8502pt.c` | die Brücke `NI8502PT.dll` |
| `src/passthrutest.c` | `PassThruTest.exe`, prüft das Interface mit demselben Ablauf wie ODIS |
| `setup/` | Setup-Programm (C#) |
| `driver/` | Adressen und Prüfsummen der NI-Pakete und der Entpacker dafür |
| `scripts/` | dasselbe als Skriptpaket ohne EXE |
| `test/` | simulierte `nixnet.dll` und Test der Installer-Logik |

<a id="voraussetzungen"></a>
## 4. Voraussetzungen
- Windows 10/11 x64. Getestet mit Windows 11, auch mit eingeschalteter Speicherintegrität und Secure Boot.
- NI USB-8502. Den NI-XNET-Treiber 26.8 holt das Setup bei Bedarf selbst direkt bei National Instruments: 49 MB statt mehrerer Gigabyte, ohne NI-Programme und NI-Dienste. Ein vorhandenes [NI-XNET](https://www.ni.com/en/support/downloads/drivers/download.ni-xnet.html) mit 32-Bit-DLL wird weiterverwendet.
- Internetverbindung für den Treiber-Download (rund 245 MB, bei fehlender Visual-C++-Laufzeit 285 MB).
- Ein Diagnoseprogramm mit J2534-Anbindung, das rohes CAN nutzt:
  - **ODIS** und **Blue Gecko**: Diagnose und Flashen getestet
  - **DiagRA** und **VC-Tool**: über J2534 wählbar, noch keine Referenzwerte
- Kabel von D-Sub 9 auf OBD: Pin 7 → OBD 6 (CAN_H), Pin 2 → OBD 14 (CAN_L), Pin 3 → OBD 5 (Masse).

<a id="installation"></a>
## 5. Installation
1. USB-8502 anstecken und ODIS beenden.
2. `NI8502-J2534-Bridge-Setup-1.2.1.exe` aus den [Releases](../../releases) starten.
3. **Tischaufbau** (Abschlusswiderstand ein) oder **Fahrzeug** (aus) wählen, dann **Installieren**. Fehlt der NI-Treiber, zeigt das Setup zuerst den Lizenzvertrag von NI und lädt ihn dann.
4. Gateway anschließen, **Gateway testen**. Am Ende muss `ERGEBNIS: ALLES OK` stehen. Der Test liest nur.
5. In ODIS als Diagnose-Interface **„J2534 PassThru-Interface“** und dann **„NI USB-8502“** wählen.

Die EXE ist nicht signiert. Windows SmartScreen zeigt deshalb einen Hinweis. Prüfsummen stehen in `SHA256SUMS.txt`. Wer keine EXE starten will, nimmt das ZIP: erst `NI-Treiber\NI-Treiber-holen.cmd`, dann `1_Installieren.cmd`.

**Was das Setup ändert**

| Änderung | „Entfernen“ im Setup |
|---|---|
| NI-Treiber, nur falls er fehlt: 38 DLLs in `System32` und `SysWOW64`, Firmware in `C:\ProgramData\National Instruments\NI-XNET`, Gerätetreiber `nixnetusb`, Registry-Pfade unter `HKLM\SOFTWARE\National Instruments\NI-XNET` (64 und 32 Bit) | auf Wunsch, es verschwindet nur selbst Installiertes |
| Visual-C++-Laufzeit von Microsoft, nur falls sie fehlt oder zu alt ist | bleibt |
| Ordner `C:\Program Files (x86)\NI8502-PassThru` | wird gelöscht |
| Ordner `C:\ProgramData\NI8502-PassThru` (Einstellungen, Protokoll) | wird gelöscht |
| `HKLM\SOFTWARE\WOW6432Node\PassThruSupport.04.04\0_NI_USB-8502` | wird gelöscht |
| Eintrag der VW D-PDU API in `rdf64.xml`, nur falls er fehlt. Sicherung: `rdf64.xml.vor-NI8502` | bleibt auf Wunsch, weil andere Interfaces ihn brauchen |

<a id="grenzen"></a>
## 6. Grenzen
> [!WARNING]
> **Die Spannung ist nicht gemessen.** ODIS sieht immer den eingestellten Festwert (12,5 V) und „Zündung ein“, auch wenn die Versorgung einbricht. Beim Flashen muss die Spannung deshalb unabhängig überwacht und stabil gehalten werden.

- Flashen ist mit einem Gateway am Tisch dreimal erfolgreich getestet, zweimal mit ODIS und einmal mit Blue Gecko, auf zwei PCs. Im Fahrzeug ist die Brücke noch nicht getestet.
- Ein Kanal, klassisches CAN bis 1 Mbit/s. Kein CAN FD, kein DoIP, keine K-Line.
- Eigenbau ohne Freigabe von NI oder Volkswagen. Nutzung auf eigene Verantwortung.
- ODIS schreibt beim Öffnen eines Steuergeräts Werkstattcode und Datum hinein. Das macht ODIS mit jedem Interface.

<a id="fehlersuche"></a>
## 7. Fehlersuche
| Anzeichen | Ursache und Lösung |
|---|---|
| ODIS zeigt gar keine Interfaces | Der Eintrag der VW D-PDU API in `rdf64.xml` fehlt. ODIS beenden, Setup starten, „Übernehmen“. |
| `ODS8001E` beim Diagnoseeinstieg | ODIS sieht 0 V. Spannungswert im Setup prüfen. |
| Test: „keine Antwort“ | Gateway versorgt? CAN_H/CAN_L vertauscht? Am Tisch: Abschlusswiderstand ein? |
| Test: Gerät nicht angesteckt oder belegt | Läuft noch ein anderes Programm mit NI-XNET oder ODIS? |

Protokoll: `C:\ProgramData\NI8502-PassThru\NI8502PT.log`. Mit „Jede Botschaft protokollieren“ enthält es den kompletten Datenverkehr, also auch **Fahrgestellnummern**. Vor dem Hochladen in ein Issue bitte prüfen. Ein Flash erzeugt dabei rund 27 MB.

<a id="bau"></a>
## 8. Bau aus den Quellen
Ubuntu 24.04:
```bash
sudo apt install gcc-mingw-w64-i686 gcc-mingw-w64-x86-64 mono-devel libmono-system-windows-forms4.0-cil zip
./build.sh
```
Mit GCC 13-win32 und Binutils 2.41.90 entsteht `NI8502PT.dll` byte-gleich zu der Datei, mit der alle Referenzflashs liefen:
```
2cbc1a83c7a47dd8b64c2fa93d031ca5c646c59c00a8bca0a5e179a2663433ae  NI8502PT.dll
```

<a id="lizenz"></a>
## 9. Herkunft, Lizenz und Marken
Eigenständig entwickelt auf Grundlage von SAE J2534-1. Die Schnittstelle zwischen VW D-PDU API und J2534 wurde nur untersucht, um Interoperabilität herzustellen. Das Repo enthält keine Dateien von NI oder Volkswagen und umgeht keine Schutzfunktionen. Den Treiber lädt jeder Nutzer selbst von den Servern von NI und akzeptiert dabei deren Lizenz. NI unterstützt offiziell nur den eigenen Installer.

Lizenz: [GPL-3.0](LICENSE).

Inoffizielles Projekt, nicht verbunden mit National Instruments (NI/Emerson) oder der Volkswagen AG. „National Instruments“, „NI“ und „NI-XNET“ sowie „ODIS“, „VAS“, „DiagRA“ und „VC-Tool“ gehören ihren jeweiligen Inhabern und dienen hier nur zur Beschreibung. Das Foto ist eine eigene Aufnahme.
