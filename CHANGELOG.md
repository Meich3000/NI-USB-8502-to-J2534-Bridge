# Änderungen

## 1.2.1 (30.12.2026)
- neuer Projektname „NI USB-8502 to J2534 Bridge“, Texte im Setup vereinfacht
- `NI8502PT.dll` und Treiber-Installation sind unverändert

## 1.2.0 (30.12.2026)
- Setup holt den fehlenden NI-XNET-Treiber selbst bei National Instruments: 49 MB, ohne NI-Programme und NI-Dienste
- fehlende Visual-C++-Laufzeit wird mitinstalliert
- „Entfernen“ entfernt auf Wunsch auch den selbst installierten Treiber
- auf einem PC ohne NI-Software getestet, mit eingeschalteter Speicherintegrität: Gateway-Flash in 1:38 min
- `NI8502PT.dll` ist unverändert (1.1.0)

## 1.1.0 (30.12.2026)
Erste Version. Getestet mit ODIS (Gateway-Flash 2:19 min) und Blue Gecko (1:51 min).
- `NI8502PT.dll`: SAE J2534-1 (04.04) für das NI USB-8502 über NI-XNET, rohes CAN mit 11- und 29-Bit-IDs
- meldet ODIS eine feste Spannung und Klemme 15, damit der Diagnoseeinstieg nicht mit `ODS8001E` abbricht
- Setup-Programm (Deutsch/Englisch) mit Statusanzeige, Gateway-Test und Entfernen
- ergänzt den fehlenden ODIS-Eintrag automatisch, mit Sicherung
- Skriptpaket als Alternative zur EXE
