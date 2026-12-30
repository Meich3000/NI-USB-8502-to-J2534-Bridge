#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-only
# Baut alles nach out/. Getestet mit Ubuntu 24.04:
#   apt install gcc-mingw-w64-i686 gcc-mingw-w64-x86-64 mono-devel libmono-system-windows-forms4.0-cil zip
# Mit demselben Compiler (GCC 13-win32, Binutils 2.41.90) sind NI8502PT.dll und PassThruTest.exe byte-gleich mit dem Release.
set -euo pipefail
cd "$(dirname "$0")"
VERSION=1.2.1
export SOURCE_DATE_EPOCH=1798592953 TZ=UTC
rm -rf out && mkdir -p out/tmp && cd out/tmp

CC="i686-w64-mingw32-gcc -O2 -std=gnu11 -march=i686 -static-libgcc"
$CC -Wall -Wextra -mstackrealign -shared -o NI8502PT.dll ../../src/ni8502pt.c -Wl,--kill-at -s   # Ausgabe ohne Pfad: der Name bestimmt die Basisadresse
$CC -w -o PassThruTest.exe ../../src/passthrutest.c -s

(cd ../../setup && x86_64-w64-mingw32-windres app.rc -O res -o ../out/tmp/app.res)
mcs -langversion:5 -sdk:4.5 -target:winexe -platform:x64 -optimize -win32res:app.res -out:setup.exe \
  -r:System.Windows.Forms.dll -r:System.Drawing.dll -r:System.Xml.dll \
  -resource:NI8502PT.dll -resource:PassThruTest.exe -resource:../../driver/pakete.txt,pakete.txt -resource:../../driver/dateien.txt,dateien.txt \
  ../../setup/Core.cs ../../setup/Driver.cs ../../setup/Setup.cs ../../driver/NiPaket.cs
cp setup.exe ../NI8502-J2534-Bridge-Setup-$VERSION.exe

# Paket ohne Setup-EXE: Skripte + dieselben Binaerdateien
Z=NI8502-J2534-Bridge-$VERSION
mkdir -p $Z/Programm && cp -r ../../scripts/. $Z/ && cp ../../driver/* $Z/NI-Treiber/Skript/ && cp NI8502PT.dll PassThruTest.exe $Z/Programm/ && cp ../../LICENSE $Z/
find $Z -exec touch -d "@$SOURCE_DATE_EPOCH" {} +
find $Z -type f | LC_ALL=C sort | zip -X -q ../$Z.zip -@

cd .. && { sha256sum NI8502-J2534-Bridge-*; (cd tmp && sha256sum NI8502PT.dll PassThruTest.exe); } > SHA256SUMS.txt && cat SHA256SUMS.txt
