# NI USB-8502: minimales Treiberpaket ohne NI-Programme und NI-Dienste
param(
  [Parameter(Mandatory=$true)]
  [ValidateSet('Installieren','Testen','Entfernen')]
  [string]$Aktion
)
$ErrorActionPreference = 'Stop'
$Paket   = Split-Path -Parent $PSScriptRoot
$Sys64   = Join-Path $env:windir 'System32'
$Sys32   = Join-Path $env:windir 'SysWOW64'
$Daten   = Join-Path $env:ProgramData 'National Instruments\NI-XNET'
$Status  = Join-Path $env:ProgramData 'NI-USB-8502-Minimal'
$Liste   = Join-Path $Status 'installierte-dateien.txt'
$RegListe= Join-Path $Status 'importierte-schluessel.txt'
# Pfadangaben, die der NI-Installer sonst setzt (nach dessen Ordnerstruktur nachgebildet)
$RegWerte = [ordered]@{
  AppDataPath = "$Daten\"
  PublicPath  = (Join-Path $env:PUBLIC 'Documents\National Instruments\NI-XNET') + '\'
}
$RegKeys = @(
  @{ Key='HKLM\SOFTWARE\National Instruments\NI-XNET\CurrentVersion';             Path=(Join-Path $env:ProgramFiles 'National Instruments\NI-XNET') + '\' },
  @{ Key='HKLM\SOFTWARE\WOW6432Node\National Instruments\NI-XNET\CurrentVersion'; Path=(Join-Path ${env:ProgramFiles(x86)} 'National Instruments\NI-XNET') + '\' }
)

function Gut($t)     { Write-Host "[ OK ]    $t" -ForegroundColor Green }
function Warnung($t) { Write-Host "[HINWEIS] $t" -ForegroundColor Yellow }
function Fehler($t)  { Write-Host "[FEHLER]  $t" -ForegroundColor Red }
function PsPfad($k)  { $k -replace '^HKLM\\','HKLM:\' }

function Test-Admin {
  $id = [Security.Principal.WindowsIdentity]::GetCurrent()
  (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}
function Test-NISuite {
  Test-Path (Join-Path ${env:ProgramFiles(x86)} 'National Instruments\NI-XNET\staging')
}
function Test-Paket {
  $n = 0
  foreach ($z in Get-Content (Join-Path $Paket 'SHA256SUMS.txt')) {
    if (-not $z.Trim()) { continue }
    $soll, $rel = $z -split '\s+', 2
    $p = Join-Path $Paket $rel
    if (-not (Test-Path -LiteralPath $p)) { throw "Datei fehlt im Paket: $rel" }
    if ((Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash -ne $soll) { throw "Datei ist beschaedigt: $rel" }
    $n++
  }
  Gut "$n Paketdateien vollstaendig und unveraendert"
}
function Get-TreiberInf {
  foreach ($f in Get-ChildItem (Join-Path $env:windir 'INF') -Filter 'oem*.inf') {
    if (Select-String -LiteralPath $f.FullName -Pattern 'CatalogFile\s*=\s*nixnetusb\.cat' -Quiet) { $f.Name }
  }
}

function Installieren {
  if (Test-NISuite) { throw 'Die grosse NI-Installation ist noch vorhanden. Bitte zuerst deinstallieren und neu starten (siehe LIESMICH.txt).' }
  Test-Paket
  foreach ($d in @("$Sys64\msvcp140.dll","$Sys64\vcruntime140.dll","$Sys64\vcruntime140_1.dll","$Sys32\msvcp140.dll","$Sys32\vcruntime140.dll")) {
    if (-not (Test-Path $d)) { Warnung "$d fehlt. Bitte die Microsoft Visual C++ Redistributable (x64 und x86) von Microsoft installieren." }
  }
  New-Item -ItemType Directory -Force $Status | Out-Null

  $paare = @()
  $paare += Get-ChildItem (Join-Path $Paket 'Runtime\x64') -Filter *.dll | ForEach-Object { ,@($_.FullName, (Join-Path $Sys64 $_.Name)) }
  $paare += Get-ChildItem (Join-Path $Paket 'Runtime\x86') -Filter *.dll | ForEach-Object { ,@($_.FullName, (Join-Path $Sys32 $_.Name)) }
  $paare += Get-ChildItem (Join-Path $Paket 'Firmware') -Filter *.enb    | ForEach-Object { ,@($_.FullName, (Join-Path "$Daten\firmware" $_.Name)) }
  $paare += ,@((Join-Path $Paket 'Firmware\nixntcfg.ini'), (Join-Path $Daten 'nixntcfg.ini'))
  foreach ($o in 'firmware','dbCache','locks') { New-Item -ItemType Directory -Force (Join-Path $Daten $o) | Out-Null }

  $neu = 0; $da = 0
  foreach ($p in $paare) {
    $q, $z = $p
    if (Test-Path -LiteralPath $z) {
      if ((Get-FileHash -LiteralPath $q).Hash -eq (Get-FileHash -LiteralPath $z).Hash) { $da++ }
      else { Warnung "andere Version vorhanden, bleibt unveraendert: $z" }
      continue
    }
    Copy-Item -LiteralPath $q -Destination $z
    Unblock-File -LiteralPath $z
    Add-Content -LiteralPath $Liste -Value $z -Encoding UTF8
    $neu++
  }
  Gut "$neu Dateien kopiert, $da waren schon vorhanden"

  foreach ($r in $RegKeys) {
    $k = PsPfad $r.Key
    if (-not (Test-Path $k)) {
      New-Item -Path $k -Force | Out-Null
      Add-Content -LiteralPath $RegListe -Value $r.Key -Encoding UTF8
    }
    $vorhanden = (Get-Item $k).GetValueNames()
    $soll = @{ Path = $r.Path; AppDataPath = $RegWerte.AppDataPath; PublicPath = $RegWerte.PublicPath }
    foreach ($n in $soll.Keys) {
      if ($vorhanden -notcontains $n) { New-ItemProperty -Path $k -Name $n -Value $soll[$n] -PropertyType String | Out-Null }
    }
    Gut "Registry: $($r.Key)"
  }

  & pnputil.exe /add-driver (Join-Path $Paket 'Treiber\nixnetusb.inf') /install
  $c = $LASTEXITCODE
  if ($c -eq 3010)    { Warnung 'Treiber installiert. Windows verlangt einen Neustart.' }
  elseif ($c -eq 259) { Gut 'Treiber ist hinterlegt. Kein Geraet musste aktualisiert werden.' }
  elseif ($c -ne 0)   { throw "pnputil meldet Fehlercode $c" }
  else                { Gut 'Treiber installiert' }
  Start-Sleep -Seconds 4
  Write-Host ''
  Testen
}

function Testen {
  $g = @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -like 'USB\VID_3923*' })
  if (-not $g) { Fehler 'Kein NI-USB-Geraet gefunden. Ist das USB-8502 angesteckt?' }
  foreach ($x in $g) {
    if ($x.Status -eq 'OK') { Gut "Geraet: $($x.FriendlyName) ($($x.InstanceId))" }
    else { Fehler "Geraet: $($x.FriendlyName), Status $($x.Status), Problem $($x.Problem)" }
  }
  if (-not (Test-Path "$Sys64\nixnet.dll")) { Fehler 'nixnet.dll fehlt'; return }

  if (-not ('NiX' -as [type])) {
    Add-Type -TypeDefinition @'
using System; using System.Text; using System.Runtime.InteropServices;
public static class NiX {
  [DllImport("nixnet.dll", CharSet=CharSet.Ansi)] public static extern int nxSystemOpen(out IntPtr s);
  [DllImport("nixnet.dll", CharSet=CharSet.Ansi)] public static extern int nxSystemClose(IntPtr s);
  [DllImport("nixnet.dll", CharSet=CharSet.Ansi)] public static extern int nxCreateSession(string db, string cluster, string list, string intf, uint mode, out IntPtr s);
  [DllImport("nixnet.dll", CharSet=CharSet.Ansi)] public static extern int nxClear(IntPtr s);
  [DllImport("nixnet.dll", CharSet=CharSet.Ansi)] public static extern void nxStatusToString(int st, uint size, StringBuilder b);
}
'@
  }
  function Klartext($st) {
    $b = New-Object Text.StringBuilder 2048
    [NiX]::nxStatusToString($st, 2048, $b)
    '0x{0:X8} {1}' -f $st, $b.ToString().Trim()
  }
  try {
    $s = [IntPtr]::Zero
    $r = [NiX]::nxSystemOpen([ref]$s)
    if ($r -lt 0) { Fehler "XNET-Schnittstelle: $(Klartext $r)"; return }
    Gut 'XNET-Schnittstelle (nixnet.dll) antwortet'
    [void][NiX]::nxSystemClose($s)

    # Modus 6 = Frame Input Stream. Die Sitzung wird nur angelegt, nicht gestartet: kein Senden.
    $treffer = $false; $letzter = 0
    foreach ($n in 1..4) {
      $s = [IntPtr]::Zero
      $r = [NiX]::nxCreateSession(':memory:', '', '', "CAN$n", 6, [ref]$s)
      if ($r -ge 0) { Gut "CAN-Port CAN$n laesst sich oeffnen"; [void][NiX]::nxClear($s); $treffer = $true }
      elseif ($n -eq 1) { $letzter = $r }
    }
    if (-not $treffer) { Fehler "Kein CAN-Port CAN1 bis CAN4: $(Klartext $letzter)" }
  } catch { Fehler "nixnet.dll laesst sich nicht benutzen: $($_.Exception.Message)" }

  if (-not (Test-NISuite)) {
    $rest = @(Get-ChildItem (Join-Path $env:windir 'INF') -Filter 'oem*.inf' | Where-Object {
      (Select-String -LiteralPath $_.FullName -Pattern 'National Instruments' -Quiet) -and
      -not (Select-String -LiteralPath $_.FullName -Pattern 'nixnetusb\.cat' -Quiet) })
    if ($rest) { Warnung "Uebrige NI-Treiberpakete: $($rest.Name -join ', ')" }
  }
}

function Entfernen {
  if (Test-NISuite) { throw 'Die grosse NI-Installation ist vorhanden. Bitte ueber den NI Package Manager entfernen.' }
  foreach ($inf in @(Get-TreiberInf)) {
    & pnputil.exe /delete-driver $inf /uninstall
    if ($LASTEXITCODE -notin 0,3010) { Warnung "$inf : pnputil meldet $LASTEXITCODE" }
  }
  if (Test-Path $Liste) {
    $rest = @()
    foreach ($z in Get-Content -LiteralPath $Liste -Encoding UTF8) {
      if (-not (Test-Path -LiteralPath $z)) { continue }
      try { Remove-Item -LiteralPath $z -Force } catch { Warnung "in Benutzung: $z"; $rest += $z }
    }
    if ($rest) {
      Set-Content -LiteralPath $Liste -Value $rest -Encoding UTF8
      Warnung 'CAN-Software schliessen und dieses Skript noch einmal starten.'
      return
    }
  }
  if (Test-Path $RegListe) {
    foreach ($k in Get-Content -LiteralPath $RegListe -Encoding UTF8) {
      if (Test-Path (PsPfad $k)) { Remove-Item -LiteralPath (PsPfad $k) -Recurse -Force }
    }
  }
  if (Test-Path $Status) { Remove-Item -LiteralPath $Status -Recurse -Force }
  Gut 'Minimaltreiber entfernt'
}

if ($env:NI8502_NUR_LADEN) { return }

if (-not [Environment]::Is64BitProcess) { Fehler 'Bitte in einer 64-Bit-Umgebung starten.'; exit 1 }
if ($Aktion -in 'Installieren','Entfernen' -and -not (Test-Admin)) {
  Start-Process powershell.exe -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Aktion $Aktion"
  exit
}
Write-Host "=== NI USB-8502 Minimaltreiber: $Aktion ===`n"
try { Start-Transcript -Path (Join-Path $Paket "Protokoll_$Aktion.txt") -Force | Out-Null } catch { }
try { & $Aktion } catch { Fehler $_.Exception.Message }
try { Stop-Transcript | Out-Null } catch { }
Write-Host ''
[void](Read-Host 'Enter zum Schliessen')
