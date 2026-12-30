# Holt den NI-XNET-Treiber fuer das USB-8502 direkt bei NI und stellt daraus das schlanke Treiberpaket zusammen.
# Dieses Skript enthaelt keine Dateien von NI, nur deren Adressen und Pruefsummen.
param([switch]$NurHolen)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$Paket = Split-Path -Parent $PSScriptRoot
$Ziel  = Join-Path $Paket 'NI-USB-8502-Treiber'
$Tmp   = Join-Path ([IO.Path]::GetTempPath()) 'NI8502-Download'

function Gut($t)     { Write-Host "[ OK ]    $t" -ForegroundColor Green }
function Hinweis($t) { Write-Host "[HINWEIS] $t" -ForegroundColor Yellow }
function Fehler($t)  { Write-Host "[FEHLER]  $t" -ForegroundColor Red }
function Lies-Liste($n, $teile) { Get-Content -LiteralPath (Join-Path $PSScriptRoot $n) | Where-Object { $_.Trim() } | ForEach-Object { ,($_ -split ' ', $teile) } }
function Hash-Datei($p) { (Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash.ToLower() }

function Hole($p) {
  $name, $groesse, $hash, $url = $p
  $f = Join-Path $Tmp "$name.nipkg"
  if ((Test-Path -LiteralPath $f) -and (Hash-Datei $f) -eq $hash) { Gut "$name schon geladen"; return $f }
  $mb = [Math]::Round([long]$groesse / 1e6, 1)
  Write-Host "Lade $name von download.ni.com ($mb MB) ..."
  $script:letzte = 0
  $melden = [Action[int]]{ param($x) if ($mb -gt 50 -and $x -ge $script:letzte + 10) { $script:letzte = $x - $x % 10; Write-Host "  $($script:letzte) %" } }
  [NiPaket]::Download($url, $f, $melden)
  if ((Hash-Datei $f) -ne $hash) { Remove-Item -LiteralPath $f; throw "Pruefsumme von $name stimmt nicht. Bitte noch einmal starten." }
  $f
}

function Zeige-Lizenz($rtf) {
  Add-Type -AssemblyName System.Windows.Forms, System.Drawing
  $w = New-Object Windows.Forms.Form -Property @{ Text = 'Lizenzvertrag von National Instruments'; Width = 820; Height = 720; StartPosition = 'CenterScreen'; TopMost = $true }
  $t = New-Object Windows.Forms.RichTextBox -Property @{ Dock = 'Fill'; ReadOnly = $true; BackColor = 'White' }
  $t.LoadFile($rtf)
  $u = New-Object Windows.Forms.FlowLayoutPanel -Property @{ Dock = 'Bottom'; Height = 48; FlowDirection = 'RightToLeft'; Padding = '6,6,6,6' }
  $n = New-Object Windows.Forms.Button -Property @{ Text = 'Ablehnen'; Width = 120; Height = 32; DialogResult = 'Cancel' }
  $j = New-Object Windows.Forms.Button -Property @{ Text = 'Akzeptieren'; Width = 120; Height = 32; DialogResult = 'OK' }
  $u.Controls.AddRange(@($n, $j)); $w.Controls.AddRange(@($t, $u)); $w.CancelButton = $n
  $w.ShowDialog() -eq 'OK'
}

function Los {
  if (-not ('NiPaket' -as [type])) { Add-Type -IgnoreWarnings -WarningAction SilentlyContinue -TypeDefinition ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'NiPaket.cs'))) }
  $pakete = @(Lies-Liste 'pakete.txt' 4)
  $soll = @(Lies-Liste 'dateien.txt' 3)
  New-Item -ItemType Directory -Force $Tmp | Out-Null

  # 1. Lizenz
  $f = Hole ($pakete | Where-Object { $_[0] -eq 'eula-ni-standard' })
  $f = @($f)[-1]
  $script:rtf = $null
  [NiPaket]::Lesen($f, [Func[string,bool]]{ param($n) $n -like '*German.rtf' }, [Action[string,byte[]]]{ param($n, $b) $script:rtf = Join-Path $Tmp 'NI-Lizenz.rtf'; [IO.File]::WriteAllBytes($script:rtf, $b) })
  if (-not $script:rtf) { throw 'Lizenztext nicht gefunden' }
  if (-not (Zeige-Lizenz $script:rtf)) { Hinweis 'Lizenz nicht akzeptiert. Es wurde nichts installiert.'; return $false }

  # 2. Laden und die 45 gebrauchten Dateien heraussuchen
  $suche = New-Object 'Collections.Generic.Dictionary[string,bool]'; $gr = New-Object 'Collections.Generic.Dictionary[long,bool]'
  foreach ($d in $soll) { $suche[$d[0]] = $true; $gr[[long]$d[1]] = $true }
  $script:fund = @{}
  foreach ($p in $pakete) {
    if ($p[0] -in 'eula-ni-standard', 'ni-msvcrt-2015') { continue }
    $f = @(Hole $p)[-1]
    [NiPaket]::Lesen($f, [Func[string,bool]]{ param($n) $n -like '*.cab' -and $n -notlike '*_mft.cab' }, [Action[string,byte[]]]{ param($n, $b)
      [NiPaket]::Cab($b, $suche, $gr, [Action[string,byte[]]]{ param($h, $x) $script:fund[$h] = $x }) })
  }

  # 3. Paket zusammenstellen
  $fehlt = @($soll | Where-Object { -not $script:fund.ContainsKey($_[0]) })
  if ($fehlt) { throw "In den NI-Paketen fehlen: $(($fehlt | ForEach-Object { $_[2] }) -join ', ')" }
  foreach ($d in $soll) {
    $z = $Ziel; foreach ($t in $d[2] -split '\\') { $z = Join-Path $z $t }
    New-Item -ItemType Directory -Force (Split-Path -Parent $z) | Out-Null
    [IO.File]::WriteAllBytes($z, $script:fund[$d[0]])
  }
  New-Item -ItemType Directory -Force (Join-Path $Ziel 'Skript') | Out-Null
  Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'NI8502.ps1') -Destination (Join-Path $Ziel 'Skript') -Force
  Copy-Item -LiteralPath $script:rtf -Destination $Ziel -Force
  Set-Content -LiteralPath (Join-Path $Ziel 'SHA256SUMS.txt') -Value ($soll | ForEach-Object { "$($_[0])  $($_[2])" }) -Encoding ASCII
  foreach ($a in @('1_Installieren', 'Installieren'), @('2_Testen', 'Testen'), @('3_Entfernen', 'Entfernen')) {
    Set-Content -LiteralPath (Join-Path $Ziel "$($a[0]).cmd") -Encoding ASCII -Value "@echo off`r`npowershell.exe -NoProfile -ExecutionPolicy Bypass -File ""%~dp0Skript\NI8502.ps1"" -Aktion $($a[1])"
  }
  $mb = [Math]::Round((Get-ChildItem -LiteralPath $Ziel -Recurse -File | Measure-Object Length -Sum).Sum / 1e6)
  Gut "$($soll.Count) Dateien von NI geholt und geprueft, zusammen $mb MB"
  Remove-Item -LiteralPath $Tmp -Recurse -Force
  $true
}

if ($env:NI8502_NUR_LADEN) { return }
Write-Host "=== NI-XNET-Treiber fuer das USB-8502, schlank ===`n"
Write-Host 'Laedt etwa 245 MB direkt von NI und behaelt davon rund 49 MB.'
Write-Host 'Kein NI-Programm, kein NI-Dienst, kein Autostart.'
Write-Host ''
try {
  if (@(Los)[-1] -eq $true -and -not $NurHolen) {
    Write-Host ''
    Write-Host 'Bitte das USB-8502 anstecken.'
    if ((Read-Host 'Treiber jetzt installieren? (J/N)') -match '^[jJ]') { & (Join-Path $Ziel '1_Installieren.cmd'); exit }
    Write-Host "Spaeter installieren mit: $Ziel\1_Installieren.cmd"
  }
} catch { Fehler $_.Exception.Message }
Write-Host ''
[void](Read-Host 'Enter zum Schliessen')
