# NI USB-8502 als PassThru-Geraet (SAE J2534) fuer ODIS
param([Parameter(Mandatory=$true)][ValidateSet('Installieren','Testen','ODIS-Eintrag','Einstellungen','Entfernen')][string]$Aktion)
$ErrorActionPreference = 'Stop'
$Paket  = Split-Path -Parent $PSScriptRoot
$Ziel   = Join-Path ${env:ProgramFiles(x86)} 'NI8502-PassThru'
$Daten  = Join-Path $env:ProgramData 'NI8502-PassThru'
$Ini    = Join-Path $Daten 'NI8502PT.ini'
$Merker = Join-Path $Daten 'odis-eintrag.txt'
$PtRoot = 'HKLM:\SOFTWARE\WOW6432Node\PassThruSupport.04.04'
$PtKey  = "$PtRoot\0_NI_USB-8502"     # 0_ = steht in der Geraeteliste vorne
$ApiName= 'VW_D_PDU_API_OE'
$VBattStd = 12500

function Gut($t)     { Write-Host "[ OK ]    $t" -ForegroundColor Green }
function Hinweis($t) { Write-Host "[HINWEIS] $t" -ForegroundColor Yellow }
function Fehler($t)  { Write-Host "[FEHLER]  $t" -ForegroundColor Red }
function Test-Admin {
  $id = [Security.Principal.WindowsIdentity]::GetCurrent()
  (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}
function Test-Belegt {
  while ($true) {
    $p = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'OffboardDiag*' -or $_.Name -like 'PduProtocolLayer*' })
    if (-not $p) { return }
    Hinweis "ODIS laeuft noch ($(($p.Name | Sort-Object -Unique) -join ', ')). Bitte ODIS beenden."
    if ((Read-Host 'Danach Enter druecken, A = Abbrechen') -match '^[aA]') { throw 'Abgebrochen, nichts geaendert.' }
  }
}
function Get-RdfPfad {
  $r = $null
  try { $r = (Get-ItemProperty 'HKLM:\SOFTWARE\D-PDU API' -ErrorAction Stop).'Root File' } catch { }
  if (-not $r) { $r = Join-Path $env:ProgramData 'D-PDU API\rdf64.xml' }
  $r
}
function Zu-Pfad($uri) { [Uri]::UnescapeDataString(($uri -replace '^file:/+', '')) -replace '/', '\' }
function Lies-Rdf($pfad) { $x = New-Object Xml.XmlDocument; $x.PreserveWhitespace = $true; $x.Load($pfad); $x }

function ODIS-Pruefen {
  Write-Host ''
  Write-Host '--- ODIS-Anbindung (nur Kontrolle) ---'
  Get-ChildItem $PtRoot -ErrorAction SilentlyContinue | ForEach-Object {
    $p = Get-ItemProperty $_.PSPath
    Write-Host "  PassThru-Geraet: $($p.Vendor) / $($p.Name)"
  }
  $rdf = Get-RdfPfad
  if (-not (Test-Path -LiteralPath $rdf)) { Fehler "D-PDU-API-Liste fehlt: $rdf"; return }
  $x = Lies-Rdf $rdf
  $da = $false
  foreach ($n in $x.SelectNodes('//MVCI_PDU_API')) {
    $name = $n.SelectSingleNode('SHORT_NAME').InnerText
    $dll = Zu-Pfad $n.SelectSingleNode('LIBRARY_FILE').GetAttribute('URI')
    $ok = Test-Path -LiteralPath $dll
    Write-Host "  D-PDU-API: $name -> $dll $(if (-not $ok) { '(DATEI FEHLT)' })"
    if ($name -eq $ApiName -and $ok) { $da = $true }
  }
  if ($da) { Gut "$ApiName ist eingetragen, ODIS-E kann seine VCI-Schnittstelle finden" }
  else { Hinweis "$ApiName fehlt oder zeigt ins Leere. ODIS-E findet so vermutlich kein VCI. Loesung: 1_Installieren.cmd noch einmal ausfuehren." }
}

function Installieren {
  Test-Belegt
  $nx = Join-Path $env:windir 'SysWOW64\nixnet.dll'
  if (-not (Test-Path $nx)) { throw 'Der NI-XNET-Treiber fehlt (nixnet.dll, 32 Bit). Bitte zuerst NI-Treiber\NI-Treiber-holen.cmd ausfuehren.' }
  New-Item -ItemType Directory -Force $Ziel, $Daten | Out-Null
  foreach ($f in 'NI8502PT.dll', 'PassThruTest.exe') {
    Copy-Item -LiteralPath (Join-Path $Paket "Programm\$f") -Destination $Ziel -Force
    Unblock-File -LiteralPath (Join-Path $Ziel $f)
  }
  & icacls.exe $Daten /grant '*S-1-5-32-545:(OI)(CI)M' | Out-Null
  if (-not (Test-Path $Ini)) {
    Write-Host 'Wo wird das USB-8502 benutzt?'
    Write-Host '  1 = Tischaufbau (Abschlusswiderstand 120 Ohm im USB-8502 EIN)'
    Write-Host '  2 = Fahrzeug    (Abschlusswiderstand AUS)'
    do { $wo = Read-Host 'Auswahl 1 oder 2' } until ($wo -in '1', '2')
    @('[NI8502]', 'Port=CAN1', '; 1 = 120 Ohm im USB-8502 ein (nur Tischaufbau), 0 = aus (Fahrzeug)', "Terminierung=$(if ($wo -eq '1') { 1 } else { 0 })",
      '; Fester Spannungswert fuer ODIS in mV (Klemme 30 und 15). Wird NICHT gemessen. 0 = ODIS bricht ab.', "VBatt_mV=$VBattStd",
      'SendeTimeout_ms=1000', '; 0 = aus, 1 = Ablauf, 2 = zusaetzlich jede Botschaft', 'LogLevel=1') | Set-Content -LiteralPath $Ini -Encoding ASCII
  }
  elseif ((Lies-Ini 'VBatt_mV') -in $null, '', '0') {
    Setz-Ini 'VBatt_mV' $VBattStd
    Gut "Spannungswert fuer ODIS von 0 auf $VBattStd mV gesetzt (bei 0 V bricht ODIS den Diagnoseeinstieg ab)"
  }
  New-Item -Path $PtKey -Force | Out-Null
  $w = @{ Vendor='NI-XNET Bridge'; Name='NI USB-8502'; FunctionLibrary=(Join-Path $Ziel 'NI8502PT.dll'); ConfigApplication=''; ProtocolsSupported='CAN:1' }
  foreach ($k in $w.Keys) { New-ItemProperty -Path $PtKey -Name $k -Value $w[$k] -PropertyType String -Force | Out-Null }
  $z = @{ CAN=1; ISO15765=0; ISO9141=0; ISO14230=0; J1850VPW=0; J1850PWM=0; SCI_A_ENGINE=0; SCI_A_TRANS=0; SCI_B_ENGINE=0; SCI_B_TRANS=0 }
  foreach ($k in $z.Keys) { New-ItemProperty -Path $PtKey -Name $k -Value $z[$k] -PropertyType DWord -Force | Out-Null }
  Gut 'PassThru-Geraet "NI USB-8502" installiert und angemeldet'
  try { ODIS-Eintrag } catch { Fehler "ODIS-Eintrag: $($_.Exception.Message)" }
  ODIS-Pruefen
  Write-Host ''
  Write-Host "Einstellungen: Terminierung $(if ((Lies-Ini 'Terminierung') -eq '1') { 'EIN (Tischaufbau)' } else { 'AUS (Fahrzeug)' }), Spannung fest $(Lies-Ini 'VBatt_mV') mV"
  Hinweis 'Das USB-8502 misst keine Spannung. ODIS zeigt immer diesen festen Wert, auch bei leerer Batterie.'
  Write-Host ''
  Write-Host 'Weiter mit 2_Testen.cmd (Gateway anschliessen).'
}

function Testen {
  $exe = Join-Path $Ziel 'PassThruTest.exe'
  if (-not (Test-Path $exe)) { throw 'Bitte zuerst 1_Installieren.cmd ausfuehren.' }
  $t = Lies-Ini 'Terminierung'
  Write-Host "Terminierung im USB-8502: $(if ($t -eq '1') { 'EIN (Tischaufbau)' } else { 'AUS (Fahrzeug)' }), aenderbar mit 3_Einstellungen.cmd"
  & $exe -still -dauer 100
  ODIS-Pruefen
}

# Ergaenzt den fehlenden Eintrag der VW-D-PDU-API. Laeuft bei jeder Installation automatisch mit.
function ODIS-Eintrag {
  $rdf = Get-RdfPfad
  if (-not (Test-Path -LiteralPath $rdf)) { throw "D-PDU-API-Liste fehlt: $rdf" }
  $x = Lies-Rdf $rdf
  $alt = $x.SelectSingleNode("//MVCI_PDU_API[SHORT_NAME='$ApiName']")
  if ($alt) {
    $dll = Zu-Pfad $alt.SelectSingleNode('LIBRARY_FILE').GetAttribute('URI')
    if (Test-Path -LiteralPath $dll) { Gut "$ApiName ist schon richtig eingetragen, nichts zu tun."; return }
    throw "$ApiName ist eingetragen, zeigt aber auf eine fehlende Datei: $dll. Das bitte nicht automatisch aendern."
  }
  $ordner = $null
  foreach ($o in 'VW_PDUAPI_OE_34', 'VW_PDUAPI_OE') {
    $p = Join-Path $env:ProgramFiles $o
    if (@('PDUAPI_VW.dll','MDF_VW.xml','CDF_VW.xml','PduProtocolLayer.J2534.exe' | Where-Object { -not (Test-Path (Join-Path $p $_)) }).Count -eq 0) { $ordner = $p; break }
  }
  if (-not $ordner) { throw 'Kein vollstaendiger VW-D-PDU-API-Ordner gefunden.' }
  $sich = "$rdf.vor-NI8502"
  if (-not (Test-Path -LiteralPath $sich)) { Copy-Item -LiteralPath $rdf -Destination $sich }
  $u = 'file:/' + ($ordner -replace '\\', '/')
  $f = $x.CreateDocumentFragment()
  $f.InnerXml = "  <MVCI_PDU_API>`r`n    <SHORT_NAME>$ApiName</SHORT_NAME>`r`n    <DESCRIPTION>D-PDU-API implementation used for MVCI of Volkswagen AG</DESCRIPTION>`r`n    <SUPPLIER_NAME>Volkswagen AG</SUPPLIER_NAME>`r`n    <LIBRARY_FILE URI=""$u/PDUAPI_VW.dll""/>`r`n    <MODULE_DESCRIPTION_FILE URI=""$u/MDF_VW.xml""/>`r`n    <CABLE_DESCRIPTION_FILE URI=""$u/CDF_VW.xml""/>`r`n  </MVCI_PDU_API>`r`n"
  [void]$x.DocumentElement.AppendChild($f)
  $s = New-Object Xml.XmlWriterSettings; $s.Encoding = New-Object Text.UTF8Encoding($false)
  $vorher = [IO.File]::ReadAllBytes($rdf)
  try {
    $wr = [Xml.XmlWriter]::Create($rdf, $s); try { $x.Save($wr) } finally { $wr.Close() }
    if (-not (Lies-Rdf $rdf).SelectSingleNode("//MVCI_PDU_API[SHORT_NAME='$ApiName']")) { throw 'Eintrag nach dem Speichern nicht lesbar' }
  } catch { [IO.File]::WriteAllBytes($rdf, $vorher); throw }
  New-Item -ItemType Directory -Force $Daten | Out-Null
  Set-Content -LiteralPath $Merker -Value $rdf -Encoding UTF8
  Gut "ODIS-Eintrag $ApiName ergaenzt -> $ordner"
  Write-Host "  Geaendert: $rdf (vorhandene Eintraege unveraendert)"
  Write-Host "  Sicherung: $sich"
}

function Lies-Ini($k) { if (Test-Path $Ini) { foreach ($z in Get-Content -LiteralPath $Ini) { if ($z -match "^$k=(.*)$") { return $Matches[1].Trim() } } } }
function Setz-Ini($k, $v) { (Get-Content -LiteralPath $Ini) | ForEach-Object { if ($_ -match "^$k=") { "$k=$v" } else { $_ } } | Set-Content -LiteralPath $Ini -Encoding ASCII }
function Einstellungen {
  if (-not (Test-Path $Ini)) { throw 'Bitte zuerst 1_Installieren.cmd ausfuehren.' }
  while ($true) {
    Write-Host ''
    Write-Host "1 = Terminierung 120 Ohm      jetzt: $(if ((Lies-Ini 'Terminierung') -eq '1') { 'EIN (Tischaufbau)' } else { 'AUS (Fahrzeug)' })"
    Write-Host "2 = Fester Spannungswert      jetzt: $(Lies-Ini 'VBatt_mV') mV (Klemme 30 und 15 fuer ODIS)"
    Write-Host "3 = Protokoll jeder Botschaft jetzt: $(if ((Lies-Ini 'LogLevel') -eq '2') { 'EIN' } else { 'AUS' })"
    Write-Host '0 = Ende'
    switch (Read-Host 'Auswahl') {
      '1' { Setz-Ini 'Terminierung' $(if ((Lies-Ini 'Terminierung') -eq '1') { 0 } else { 1 }) }
      '2' {
        Hinweis 'Das USB-8502 misst nichts. ODIS zeigt dann immer diesen Wert, auch bei leerer Batterie.'
        $v = Read-Host 'Wert in mV, z. B. 12500 (0 = keine Angabe, ODIS bricht dann ab)'
        if ($v -match '^\d{1,5}$' -and ([int]$v -eq 0 -or ([int]$v -ge 6000 -and [int]$v -le 32000))) { Setz-Ini 'VBatt_mV' $v } else { Fehler 'Erlaubt sind 0 oder 6000 bis 32000' }
      }
      '3' { Setz-Ini 'LogLevel' $(if ((Lies-Ini 'LogLevel') -eq '2') { 1 } else { 2 }) }
      '0' { Write-Host 'Aenderungen gelten ab dem naechsten Verbindungsaufbau.'; return }
    }
  }
}

function Entfernen {
  Test-Belegt
  if (Test-Path $PtKey) { Remove-Item $PtKey -Recurse -Force }
  if (Test-Path $Merker) {
    $rdf = (Get-Content -LiteralPath $Merker -Encoding UTF8 | Select-Object -First 1)
    if ((Read-Host "Auch den ergaenzten ODIS-Eintrag $ApiName wieder entfernen? Andere VCIs in ODIS-E brauchen ihn. (J/N)") -match '^[jJ]') {
      $x = Lies-Rdf $rdf
      $n = $x.SelectSingleNode("//MVCI_PDU_API[SHORT_NAME='$ApiName']")
      if ($n) {
        [void]$n.ParentNode.RemoveChild($n)
        $s = New-Object Xml.XmlWriterSettings; $s.Encoding = New-Object Text.UTF8Encoding($false)
        $wr = [Xml.XmlWriter]::Create($rdf, $s); try { $x.Save($wr) } finally { $wr.Close() }
      }
    }
  }
  foreach ($d in $Ziel, $Daten) { if (Test-Path $d) { Remove-Item -LiteralPath $d -Recurse -Force } }
  Gut 'PassThru-Bruecke entfernt. Der NI-Treiber bleibt installiert.'
}

if ($env:NI8502_NUR_LADEN) { return }
if (-not [Environment]::Is64BitProcess) { Fehler 'Bitte in einer 64-Bit-Umgebung starten.'; exit 1 }
if ($Aktion -in 'Installieren','ODIS-Eintrag','Entfernen' -and -not (Test-Admin)) {
  Start-Process powershell.exe -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Aktion $Aktion"
  exit
}
Write-Host "=== NI USB-8502 PassThru fuer ODIS: $Aktion ===`n"
try { Start-Transcript -Path (Join-Path $Paket "Protokoll_$Aktion.txt") -Force | Out-Null } catch { }
try { & $Aktion } catch { Fehler $_.Exception.Message }
try { Stop-Transcript | Out-Null } catch { }
Write-Host ''
[void](Read-Host 'Enter zum Schliessen')
