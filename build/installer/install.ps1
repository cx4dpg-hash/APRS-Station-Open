# Instalador de APRS Station 2.0 (version de prueba). Por usuario (sin administrador): copia la aplicacion a una carpeta propia, crea los accesos directos y registra la desinstalacion.
# No toca APRS Station 0.2.2 ni el iGate de produccion, no activa autoinicio, tareas programadas ni servicios, y NUNCA escribe datos personales dentro de la carpeta de instalacion:
# los perfiles, los secretos (DPAPI) y la base SQLite viven en %LOCALAPPDATA%\AprsStation1 y la aplicacion los crea al usarse.
# Parametros de prueba: -InstallDir / -DesktopDir / -StartMenuDir / -UninstallKey redirigen todo a carpetas de prueba; -Silent no pregunta.
[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\APRS Station 1.0'),   # nombre interno de la carpeta: se conserva por continuidad (actualizador, autoinicio)
    [string]$DesktopDir = [Environment]::GetFolderPath('Desktop'),
    [string]$StartMenuDir = (Join-Path ([Environment]::GetFolderPath('Programs')) 'APRS Station 2.0'),
    [string]$OldStartMenuDir = (Join-Path ([Environment]::GetFolderPath('Programs')) 'APRS Station 1.0'),
    [string]$UninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\AprsStation1',
    [string]$Payload = '',
    [string]$Version = '',            # solo para el texto de la confirmacion (lo pasa make-dist leyendolo del binario); la version REGISTRADA es siempre la del AprsStation.exe instalado
    [switch]$NoShortcuts,
    [switch]$NoRegistry,
    [switch]$Silent,
    [switch]$AllowDowngrade            # sin este modificador no se instala una version anterior a la instalada
)
$ErrorActionPreference = 'Stop'
# $PSScriptRoot puede llegar vacio en los valores por defecto de param() (PowerShell 5.1, -File con ruta relativa desde Setup.exe): se resuelve aqui
$here = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
if (-not $Payload) { $Payload = Join-Path $here 'payload.zip' }
Add-Type -AssemblyName System.Windows.Forms
$log = Join-Path $env:TEMP 'AprsStation1-install.log'
function Log($m) { try { Add-Content -Path $log -Value ("{0:yyyy-MM-dd HH:mm:ss} {1}" -f (Get-Date), $m) -Encoding UTF8 } catch { } }
function Say([string]$text, [string]$icon = 'Information', [string]$buttons = 'OK') {
    Log $text
    if ($Silent) { Write-Host $text; return 'OK' }
    return [string][System.Windows.Forms.MessageBox]::Show($text, 'APRS Station 2.0 - Instalacion', $buttons, $icon)
}
function Fail([string]$text) { Say $text 'Error' | Out-Null; exit 1 }

$DataDir = Join-Path $env:LOCALAPPDATA 'AprsStation1'
$Marker = Join-Path $InstallDir '.aprs1-install'
Log "inicio: InstallDir=$InstallDir Version=$Version"

if (-not (Test-Path $Payload)) { Fail "No se encuentra el contenido del instalador (payload.zip). Vuelva a ejecutar Setup.exe." }
$full = [IO.Path]::GetFullPath($InstallDir)
if ((Test-Path (Join-Path $full 'aprs-igate.exe')) -or (Test-Path (Join-Path $full 'asio8-bridge.exe')) -or ($full -match '\\APRS Station$')) { Fail "La carpeta elegida parece ser la del iGate de produccion o de APRS Station 0.2.2. No se instala ahi:`n$full" }
if ((Test-Path $full) -and (Get-ChildItem $full -Force | Select-Object -First 1) -and -not (Test-Path $Marker)) { Fail "La carpeta de destino ya existe y no es de APRS Station 2.0. No se sobrescribe:`n$full" }

function Get-Running { @(Get-Process -Name 'AprsStation', 'AprsStation.Host', 'AprsStation.Bridge' -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($full, [StringComparison]::OrdinalIgnoreCase) }) }
$running = @(Get-Running)
# sin preguntas (lo ejecuta el actualizador, que ya pidio el cierre): el ultimo proceso puede tardar unos segundos mas en salir; los actualizadores hasta la candidata 33 no lo esperaban
for ($i = 0; $Silent -and $running.Count -gt 0 -and $i -lt 60; $i++) { Start-Sleep -Milliseconds 500; $running = @(Get-Running) }
if ($running.Count -gt 0) { Fail "APRS Station 2.0 esta abierta. Cierrela (detenga el motor) y vuelva a ejecutar el instalador." }

function Get-VersionKey([string]$v) {
    if ($v -notmatch '^(\d+)\.(\d+)\.(\d+)(?:-([A-Za-z]+)\.?(\d*))?') { return $null }
    $stable = if ($Matches[4]) { 0 } else { 1 }
    return '{0:D5}.{1:D5}.{2:D5}.{3}.{4}.{5:D5}' -f [int]$Matches[1], [int]$Matches[2], [int]$Matches[3], $stable, ([string]$Matches[4]).ToLowerInvariant(), [int]('0' + $Matches[5])
}
$installedExe = Join-Path $full 'AprsStation.exe'
if (-not $AllowDowngrade -and (Test-Path $installedExe)) {
    # se lee la version del paquete ANTES de borrar nada
    $probe = Join-Path $env:TEMP ('aprs-ver-' + [guid]::NewGuid().ToString('N') + '.exe')
    try {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = [IO.Compression.ZipFile]::OpenRead($Payload)
        try { $entry = $zip.Entries | Where-Object { $_.FullName -eq 'AprsStation.exe' } | Select-Object -First 1; if ($entry) { [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $probe) } } finally { $zip.Dispose() }
        if (Test-Path $probe) {
            $have = (Get-Item $installedExe).VersionInfo.ProductVersion; $new = (Get-Item $probe).VersionInfo.ProductVersion
            $a = Get-VersionKey $have; $b = Get-VersionKey $new
            if ($a -and $b -and [string]::CompareOrdinal($b, $a) -lt 0) { Fail "No se instala: el paquete ($new) es anterior a la version instalada ($have). No se modifico nada." }
        }
    } finally { Remove-Item $probe -Force -ErrorAction SilentlyContinue }
}

# Cuando lo ejecuta el actualizador (en su mismo proceso, se ve su diario), se abre la ventana de progreso incluida en ESTE paquete: asi tambien se ve durante la actualizacion desde una version que no la tenia.
# Es solo informativa: si no se puede abrir, la instalacion sigue igual.
function Show-UpdateProgress {
    try {
        $journal = [string](Get-Variable -Name JournalPath -ValueOnly -ErrorAction SilentlyContinue)
        if (-not $Silent -or $journal -notmatch '\\logs-actualizacion\\[^\\]+\.state\.json$') { return }
        $record = $journal -replace '\.state\.json$', '.log'
        $dir = Join-Path (Split-Path -Parent (Split-Path -Parent $journal)) 'updates\ventana'
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = [IO.Compression.ZipFile]::OpenRead($Payload)
        try { $entry = $zip.Entries | Where-Object { ($_.FullName -replace '\\', '/') -eq 'updater/progreso.ps1' } | Select-Object -First 1; if (-not $entry) { return }; [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $dir 'progreso.ps1'), $true)
            $icon = $zip.Entries | Where-Object { ($_.FullName -replace '\\', '/') -eq 'updater/progreso.ico' } | Select-Object -First 1; if ($icon) { [IO.Compression.ZipFileExtensions]::ExtractToFile($icon, (Join-Path $dir 'progreso.ico'), $true) } } finally { $zip.Dispose() }
        $cmd = "powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File `"$(Join-Path $dir 'progreso.ps1')`" -Registro `"$record`""
        $hidden = New-CimInstance -CimClass (Get-CimClass Win32_ProcessStartup) -Property @{ ShowWindow = [uint16]0 } -ClientOnly
        $r = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $cmd; CurrentDirectory = $dir; ProcessStartupInformation = $hidden }
        Log "ventana de progreso: codigo $($r.ReturnValue)"
    }
    catch { Log "aviso: no se pudo abrir la ventana de progreso: $($_.Exception.Message)" }
}
Show-UpdateProgress

$shown = if ($Version) { $Version } else { 'del paquete' }
$msg = "Se instalara APRS Station 2.0 (version de desarrollo $shown) en:`n$full`n`n" +
       "- No se modifica APRS Station 0.2.2 ni el iGate de produccion.`n- No se activa el inicio automatico ni ningun servicio.`n" +
       "- Sus datos (perfiles, passcode protegido y base de datos) se guardan fuera de la instalacion, en:`n$DataDir`n`nContinuar?"
if ((Say $msg 'Question' 'YesNo') -ne 'Yes' -and -not $Silent) { Log 'cancelado por el usuario'; exit 2 }

try {
    if (Test-Path $full) { Get-ChildItem $full -Force | Remove-Item -Recurse -Force }          # reinstalacion de 1.0: solo la carpeta de la aplicacion (marcada), nunca los datos
    New-Item -ItemType Directory -Force -Path $full | Out-Null
    Expand-Archive -Path $Payload -DestinationPath $full -Force
    $exe = Join-Path $full 'AprsStation.exe'
    if (-not (Test-Path $exe)) { throw "Falta AprsStation.exe tras la copia." }
    # FUENTE UNICA: la version que se registra (marcador y «Aplicaciones» de Windows) es la del binario instalado, nunca un texto escrito aqui.
    $built = (Get-Item $exe).VersionInfo.ProductVersion
    if (-not $built) { throw "AprsStation.exe no declara su version." }
    if ($Version -and $Version -ne $built) { Log "aviso: la version indicada ($Version) difiere de la del binario ($built); se registra la del binario" }
    $Version = $built
    Set-Content -Path $Marker -Value "APRS Station 2.0 $Version" -Encoding UTF8
    Log 'archivos copiados'

    if (-not $NoShortcuts) {
        $sh = New-Object -ComObject WScript.Shell
        function New-Link([string]$path, [string]$target, [string]$arguments, [int]$style, [string]$desc) {
            New-Item -ItemType Directory -Force -Path (Split-Path $path) | Out-Null
            $l = $sh.CreateShortcut($path); $l.TargetPath = $target; $l.Arguments = $arguments; $l.WorkingDirectory = $full
            $l.WindowStyle = $style; $l.Description = $desc; $l.IconLocation = "$exe,0"; $l.Save()
        }
        New-Link (Join-Path $DesktopDir 'APRS Station 2.0.lnk') $exe '' 1 'APRS Station 2.0'                 # WindowStyle 1 = ventana normal (no minimizada)
        New-Link (Join-Path $StartMenuDir 'APRS Station 2.0.lnk') $exe '' 1 'APRS Station 2.0'
        New-Link (Join-Path $StartMenuDir 'Desinstalar APRS Station 2.0.lnk') 'powershell.exe' "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$(Join-Path $full 'uninstall.ps1')`"" 7 'Desinstalar APRS Station 2.0 (conserva sus datos)'
        # accesos directos con el nombre anterior: solo se retiran los que apuntan a ESTA instalacion
        foreach ($old in @((Join-Path $DesktopDir 'APRS Station 1.0.lnk'), (Join-Path $OldStartMenuDir 'APRS Station 1.0.lnk'), (Join-Path $OldStartMenuDir 'Desinstalar APRS Station 1.0.lnk'))) {
            if (-not (Test-Path $old)) { continue }
            $o = $sh.CreateShortcut($old)
            if (($o.TargetPath + ' ' + $o.Arguments).IndexOf($full + '\', [StringComparison]::OrdinalIgnoreCase) -ge 0) { Remove-Item $old -Force; Log "acceso directo anterior retirado: $old" }
        }
        if ((Test-Path $OldStartMenuDir) -and -not (Get-ChildItem $OldStartMenuDir -Force | Select-Object -First 1)) { Remove-Item $OldStartMenuDir -Force }
        Log 'accesos directos creados'
    }
    if (-not $NoRegistry) {
        $size = [int]((Get-ChildItem $full -Recurse -File | Measure-Object Length -Sum).Sum / 1KB)
        New-Item -Path $UninstallKey -Force | Out-Null
        $vals = @{ DisplayName = 'APRS Station 2.0'; DisplayVersion = ($Version -split '\+')[0]; Publisher = 'APRS Station'; InstallLocation = $full; DisplayIcon = $exe
                   UninstallString = "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$(Join-Path $full 'uninstall.ps1')`"" }
        foreach ($k in $vals.Keys) { New-ItemProperty -Path $UninstallKey -Name $k -Value $vals[$k] -PropertyType String -Force | Out-Null }
        New-ItemProperty -Path $UninstallKey -Name NoModify -Value 1 -PropertyType DWord -Force | Out-Null
        New-ItemProperty -Path $UninstallKey -Name NoRepair -Value 1 -PropertyType DWord -Force | Out-Null
        New-ItemProperty -Path $UninstallKey -Name EstimatedSize -Value $size -PropertyType DWord -Force | Out-Null
        Log 'desinstalacion registrada'
    }
}
catch { Fail "No se pudo completar la instalacion:`n$($_.Exception.Message)`n`nRegistro: $log" }

Say "APRS Station 2.0 se instalo correctamente.`n`nSus datos se guardaran en:`n$DataDir`n(la desinstalacion NO los borra).`n`nAbra la aplicacion desde el acceso directo del escritorio o del menu Inicio." | Out-Null
Log 'instalacion completada'
exit 0
