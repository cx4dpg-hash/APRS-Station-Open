# Desinstalador de APRS Station 2.0. Elimina SOLO la carpeta de la aplicacion (marcada con .aprs1-install), sus accesos directos y su entrada de desinstalacion.
# NO borra los datos personales (perfiles, passcode protegido con DPAPI y base SQLite de %LOCALAPPDATA%\AprsStation1) y no toca APRS Station 0.2.2 ni el iGate.
[CmdletBinding()]
param(
    [string]$InstallDir = '',
    [string]$DesktopDir = [Environment]::GetFolderPath('Desktop'),
    [string]$StartMenuDir = (Join-Path ([Environment]::GetFolderPath('Programs')) 'APRS Station 2.0'),
    [string]$UninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\AprsStation1',
    [switch]$FromTemp,
    [switch]$Silent
)
$ErrorActionPreference = 'Stop'
if (-not $InstallDir) { $InstallDir = Split-Path -Parent $PSCommandPath }
Add-Type -AssemblyName System.Windows.Forms
function Say([string]$text, [string]$icon = 'Information', [string]$buttons = 'OK') {
    if ($Silent) { Write-Host $text; return 'Yes' }
    return [string][System.Windows.Forms.MessageBox]::Show($text, 'APRS Station 2.0 - Desinstalacion', $buttons, $icon)
}

if (-not $FromTemp) {                                    # se relanza desde %TEMP% para poder borrar la carpeta que contiene este script
    $tmp = Join-Path $env:TEMP ('AprsStation1-uninstall-{0}.ps1' -f [guid]::NewGuid().ToString('N'))
    Copy-Item $PSCommandPath $tmp -Force
    $q = { param($x) '"' + $x + '"' }                                   # Start-Process no entrecomilla los argumentos: las rutas con espacios deben ir entre comillas
    $a = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (& $q $tmp), '-FromTemp', '-InstallDir', (& $q $InstallDir), '-DesktopDir', (& $q $DesktopDir), '-StartMenuDir', (& $q $StartMenuDir), '-UninstallKey', (& $q $UninstallKey))
    if ($Silent) { $a += '-Silent' }
    $p = Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -ArgumentList $a -Wait -PassThru -WindowStyle Hidden
    exit $p.ExitCode
}

$full = [IO.Path]::GetFullPath($InstallDir); $marker = Join-Path $full '.aprs1-install'; $dataDir = Join-Path $env:LOCALAPPDATA 'AprsStation1'
if (-not (Test-Path $marker)) { Say "La carpeta no es una instalacion de APRS Station 2.0 (falta .aprs1-install). No se borra nada:`n$full" 'Error' | Out-Null; exit 1 }
$running = @(Get-Process -Name 'AprsStation', 'AprsStation.Host', 'AprsStation.Bridge' -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($full, [StringComparison]::OrdinalIgnoreCase) })
if ($running.Count -gt 0) { Say "APRS Station 2.0 esta abierta. Cierrela y vuelva a intentarlo." 'Error' | Out-Null; exit 1 }
if ((Say "Se desinstalara APRS Station 2.0 de:`n$full`n`nSus datos (perfiles, passcode y base de datos) se CONSERVAN en:`n$dataDir`n`nContinuar?" 'Question' 'YesNo') -ne 'Yes') { exit 2 }

foreach ($l in @((Join-Path $DesktopDir 'APRS Station 2.0.lnk'), (Join-Path $StartMenuDir 'APRS Station 2.0.lnk'), (Join-Path $StartMenuDir 'Desinstalar APRS Station 2.0.lnk'))) { if (Test-Path $l) { Remove-Item $l -Force } }
if ((Test-Path $StartMenuDir) -and -not (Get-ChildItem $StartMenuDir -Force | Select-Object -First 1)) { Remove-Item $StartMenuDir -Force }
if (Test-Path $UninstallKey) { Remove-Item $UninstallKey -Recurse -Force }
Remove-Item $full -Recurse -Force
Say "APRS Station 2.0 se desinstalo.`n`nSus datos se conservaron en:`n$dataDir`n(puede borrar esa carpeta a mano si ya no los necesita)." | Out-Null
exit 0
