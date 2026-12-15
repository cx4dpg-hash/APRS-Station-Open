# Actualizacion controlada de APRS Station 2.0 con el iGate en marcha: validar -> respaldar -> detener -> instalar -> arrancar -> comprobar, y RESTAURAR la version anterior si algo falla despues de detener.
# Ejecutar FUERA del arbol MSIX de Claude (p. ej. con Win32_Process.Create), para que vea el %LOCALAPPDATA% real. Solo ASCII: Windows PowerShell 5.1 lee los .ps1 sin BOM como ANSI.
#   Real:      actualizar.ps1 -Setup <AprsStation-2.0-Setup.exe> -Commit <hash corto>
#   Aislado:   actualizar.ps1 -Setup <payload.zip> -Commit <hash> -InstallScript <install.ps1 o simulacro> -InstallDir C:\t\inst -DataDir C:\t\iso-home -Instance iso -AppArgs '--home','C:\t\iso-home',...
# Garantias:
#  1. FASE 0 (nada se detiene): instalador existente, cabecera, SHA-256 (opcional el esperado), version instalada y marca, espacio en disco, carpeta de respaldo escribible,
#     scripts auxiliares, sin otra actualizacion en curso, SNAPSHOT verificado de la aplicacion instalada y de su clave de registro. -PreflightOnly termina aqui.
#  2. Un GUARDIAN independiente (proceso aparte, fuera del arbol del actualizador) vigila al actualizador: si este muere sin cerrar la operacion, el guardian restaura el snapshot y vuelve a abrir la version anterior.
#  3. Si cualquier paso falla DESPUES de detener (cierre, respaldo, instalador, version, arranque, comprobacion de salud), se restaura el snapshot, se arranca la version anterior y se comprueba su salud.
#  4. Registro propio y permanente por ejecucion en <DataDir>\logs-actualizacion\ (nunca se trunca) y diario de estado (.state.json) escrito de forma atomica.
# Codigos de salida: 0 actualizado y sano; 2 abortado en validacion o sin cambios (la version anterior sigue como estaba); 3 fallo y version anterior restaurada y sana; 4 fallo y la restauracion no pudo confirmarse.
[CmdletBinding()]
param(
    [string]$Setup = '', [string]$Commit = '', [string]$ExpectedVersion = '', [string]$ExpectedSha256 = '',
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\APRS Station 1.0'),
    [string]$DataDir = (Join-Path $env:LOCALAPPDATA 'AprsStation1'),
    [string]$Instance = '', [string[]]$AppArgs = @('--autostart', '--minimized'),
    [string]$InstallScript = '', [string]$UninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\AprsStation1', [switch]$NoRegistry,
    [int]$StopTimeoutS = 90, [int]$HealthTimeoutS = 120, [switch]$PreflightOnly,
    [string]$DesktopDir = [Environment]::GetFolderPath('Desktop'), [string]$ProgramsDir = [Environment]::GetFolderPath('Programs'), [switch]$AllowDowngrade,
    [switch]$Guard, [string]$Journal = '',
    [int]$IsBeaconMinutes = 0, [string]$IsBeaconProfile = ''      # ajuste autorizado: intervalo de la baliza APRS-IS (is-pos), aplicado con la aplicacion cerrada
)
$ErrorActionPreference = 'Stop'
$AppArgs = @($AppArgs | ForEach-Object { $_ -split ',' } | Where-Object { $_ -ne '' })        # con -File, powershell entrega 'a,b,c' como UN solo texto
$here = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
$script:LogFile = $null; $script:S = @{}; $script:JournalPath = $null; $script:newCopy = ''

# ---------- registro y diario -------------------------------------------------------------------------------------------------------------------------------
function L([string]$m) {
    $line = "{0} {1}" -f (Get-Date -Format 'HH:mm:ss.fff'), $m
    for ($i = 0; $i -lt 5; $i++) {
        try { $fs = New-Object IO.FileStream($script:LogFile, [IO.FileMode]::Append, [IO.FileAccess]::Write, [IO.FileShare]::ReadWrite); $sw = New-Object IO.StreamWriter($fs, (New-Object Text.UTF8Encoding($false))); $sw.WriteLine($line); $sw.Flush(); $sw.Dispose(); $fs.Dispose(); return }
        catch { Start-Sleep -Milliseconds 100 }
    }
    try { Add-Content -Path (Join-Path $env:TEMP 'actualizar-fallback.log') -Value $line } catch { }
}
function Save-State { $tmp = $script:JournalPath + '.tmp'; ($script:S | ConvertTo-Json -Depth 5) | Set-Content -Path $tmp -Encoding UTF8; Move-Item -Path $tmp -Destination $script:JournalPath -Force }
function Set-S([string]$k, $v) { $script:S[$k] = $v; Save-State }
function Load-State([string]$path) { $o = Get-Content $path -Raw | ConvertFrom-Json; $h = @{}; foreach ($p in $o.PSObject.Properties) { $h[$p.Name] = $p.Value }; return $h }
function Invoke-Native([scriptblock]$sb) { $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'; try { & $sb 2>&1 } finally { $ErrorActionPreference = $old } }

# ---------- utilidades de la aplicacion -------------------------------------------------------------------------------------------------------------------
function Inst-Procs { @(Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object { $_.ExecutablePath -and $_.Name -in 'AprsStation.exe', 'AprsStation.Bridge.exe', 'direwolf.exe' -and $_.ExecutablePath.StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase) }) }
function Get-Status { try { Get-Content (Join-Path $DataDir 'status.json') -Raw -ErrorAction Stop | ConvertFrom-Json } catch { $null } }
function Version-Of { try { (Get-Item (Join-Path $InstallDir 'AprsStation.exe')).VersionInfo.ProductVersion } catch { '' } }
function Frag([string]$v) { if ($v -match '\+(.+)$') { return $Matches[1] } return $v }
function Test-Health([string]$frag, $req) {
    $s = Get-Status; if (-not $s) { return 'sin status.json' }
    try { $age = ((Get-Date).ToUniversalTime() - [DateTimeOffset]::Parse([string]$s.updatedUtc).UtcDateTime).TotalSeconds } catch { return 'updatedUtc ilegible' }
    if ($age -gt 40) { return ("status.json sin actualizar hace {0:N0} s" -f $age) }
    if (([string]$s.version) -notlike "*$frag*") { return "version en marcha $($s.version), se esperaba *$frag*" }
    if (-not (Inst-Procs | Where-Object { $_.Name -eq 'AprsStation.exe' })) { return 'AprsStation.exe no esta en marcha' }
    if ($req.engine -and -not $s.engineRunning) { return 'motor detenido' }
    if ($req.is -and $s.aprsIs.state -ne 'Connected') { return "APRS-IS $($s.aprsIs.state)" }
    if ($req.audio -and -not $s.audio.capturing) { return 'audio sin capturar' }
    if ($req.dw -and -not $s.direwolf.running) { return 'Dire Wolf detenido' }
    return $null
}
function Wait-Health([string]$frag, $req, [int]$timeout) {
    $t0 = Get-Date; $why = 'sin datos'
    while (((Get-Date) - $t0).TotalSeconds -lt $timeout) { Start-Sleep -Seconds 3; $why = Test-Health $frag $req; if (-not $why) { L ("salud OK en {0:N0} s" -f ((Get-Date) - $t0).TotalSeconds); return $null } }
    return $why
}
function Start-App {
    if ($Instance) { $env:APRSSTATION_INSTANCE = $Instance }
    $q = @($AppArgs | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } })        # Start-Process no entrecomilla por si solo los argumentos con espacios
    Start-Process -FilePath (Join-Path $InstallDir 'AprsStation.exe') -ArgumentList $q -WorkingDirectory $InstallDir | Out-Null
    L ("aplicacion lanzada: " + ($AppArgs -join ' '))
}
function Stop-App([int]$timeout) {
    foreach ($p in @(Inst-Procs | Where-Object { $_.Name -eq 'AprsStation.exe' })) {
        Invoke-Native { & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $here 'stop_app.ps1') -ProcId $p.ProcessId -Send } | ForEach-Object { if ("$_" -notmatch '^[0-9A-F]+ \|') { L "stop_app: $_" } }
    }
    $t0 = Get-Date
    while (@(Inst-Procs).Count -gt 0 -and ((Get-Date) - $t0).TotalSeconds -lt $timeout) { Start-Sleep -Milliseconds 500 }
    L ("cierre: {0:N1} s, procesos restantes: {1}" -f ((Get-Date) - $t0).TotalSeconds, @(Inst-Procs).Count)
    return @(Inst-Procs).Count
}
# La app reescribe app-ui.json en cada arranque (guarda el ultimo perfil). Una version nueva puede AGREGAR campos con su valor por defecto: eso preserva los ajustes. Cambiar o quitar un campo anterior, no.
# Tambien pueden CAMBIAR DE VALOR (sin cambiar de tipo) las preferencias de vista: el operador puede tocarlas mientras se comprueba la version nueva. Cualquier otra clave es protegida.
# La lista es la de UpdateSettingsHold.ViewKeys (una prueba verifica que coincidan). $detail recibe los nombres: view = vistas cambiadas; protected = motivo del rechazo.
function Settings-Preserved([string]$oldText, [string]$newText, [hashtable]$detail = @{}) {
    $viewKeys = @('navCollapsed', 'mapExpiryMinutes', 'summaryMapFraction', 'mapLayers', 'mapShowIs', 'mapShowRf', 'mapShowTx', 'mapShowLog', 'mapRxFull', 'mapTxFirst', 'summaryActivityOpen', 'mapShowSaved', 'mapDark',
        'mapTrackWidth', 'mapOriginOff', 'mapCoverage', 'registryPrefs', 'commsPrefs', 'viewer3DDelayS', 'viewer3dTerrain', 'viewer3dBase')
    $detail.view = @(); $detail.protected = @()
    try { $o = $oldText | ConvertFrom-Json; $n = $newText | ConvertFrom-Json } catch { $detail.protected = @('JSON ilegible'); return $false }
    if ($null -eq $o -or $null -eq $n) { $detail.protected = @('JSON vacio'); return $false }
    function Kind($v) { if ($v -is [bool]) { 'logico' } elseif ($v -is [string]) { 'texto' } elseif ($v -is [int] -or $v -is [long] -or $v -is [double] -or $v -is [decimal]) { 'numero' } else { '' } }
    foreach ($p in $o.PSObject.Properties) {
        $q = $n.PSObject.Properties[$p.Name]
        # al volver a una version anterior, esta descarta al guardar las preferencias de vista que no conoce: eso no es perdida de ajustes de operacion
        if (-not $q) { if ($p.Name -in 'mapOriginOff', 'mapCoverage') { $detail.view += $p.Name } else { $detail.protected += "$($p.Name) (falta)" }; continue }
        if ((ConvertTo-Json $p.Value -Compress -Depth 8) -ceq (ConvertTo-Json $q.Value -Compress -Depth 8)) { continue }
        $kind = Kind $p.Value
        if ($viewKeys -contains $p.Name -and $kind -and $kind -eq (Kind $q.Value)) { $detail.view += $p.Name } else { $detail.protected += $p.Name }
    }
    return ($detail.protected.Count -eq 0)
}
function Key-Hashes([string]$dir) { $h = @{}; foreach ($f in 'AprsStation.exe', 'AprsStation.dll', 'AprsStation.Core.dll') { $p = Join-Path $dir $f; if (Test-Path $p) { $h[$f] = (Get-FileHash $p -Algorithm SHA256).Hash } else { $h[$f] = 'FALTA' } }; return $h }

# Accesos directos de la aplicacion (escritorio y carpetas del menu Inicio, nombre actual y anterior): se copian antes de instalar y se reponen si se restaura.
function Shortcut-Paths {
    foreach ($n in 'APRS Station 1.0', 'APRS Station 2.0') {
        Join-Path $DesktopDir "$n.lnk"
        $m = Join-Path $ProgramsDir $n
        Join-Path $m "$n.lnk"
        Join-Path $m "Desinstalar $n.lnk"
    }
}
function Restore-Shortcuts($saved) {
    $keep = @($saved | ForEach-Object { $_.path })
    $sh = New-Object -ComObject WScript.Shell
    foreach ($p in (Shortcut-Paths)) {
        if ((Test-Path $p) -and $keep -notcontains $p) { $o = $sh.CreateShortcut($p); if (($o.TargetPath + ' ' + $o.Arguments).IndexOf($InstallDir + '\', [StringComparison]::OrdinalIgnoreCase) -ge 0) { Remove-Item $p -Force } }
    }
    foreach ($s in $saved) { New-Item -ItemType Directory -Force -Path (Split-Path $s.path) | Out-Null; Copy-Item $s.copy $s.path -Force }
    foreach ($n in 'APRS Station 1.0', 'APRS Station 2.0') { $m = Join-Path $ProgramsDir $n; if ((Test-Path $m) -and -not (Get-ChildItem $m -Force | Select-Object -First 1)) { Remove-Item $m -Force } }
}

# Cambia SOLO el intervalo de la baliza 'is-pos' del texto de un perfil; el resto queda byte a byte igual. Falla si no encuentra exactamente una.
function Set-IsBeaconInterval([string]$text, [int]$minutes) {
    if ($minutes -lt 10 -or $minutes -gt 1440) { throw "intervalo de baliza fuera de 10-1440 minutos: $minutes" }
    $rx = New-Object Text.RegularExpressions.Regex '("id"\s*:\s*"is-pos"[^{}]*?"intervalSeconds"\s*:\s*)\d+'
    $n = $rx.Matches($text).Count; if ($n -ne 1) { throw "se esperaba exactamente una baliza is-pos con intervalo y hay $n" }
    return $rx.Replace($text, ('${1}' + ($minutes * 60)))
}

# ---------- copias de la version anterior --------------------------------------------------------------------------------------------------------------------
# Solo hace falta UNA copia de ejecutables para recuperarse. Se retiran los de ejecuciones anteriores MARCADAS por este actualizador (.copia-v2); sus datos se conservan.
# Las copias creadas antes de esta marca no se tocan: se administran desde la aplicacion, con confirmacion.
function Remove-OldAppCopies([string]$dataDir, [string]$current) {
    foreach ($d in @(Get-ChildItem $dataDir -Directory -Filter 'backup-pre-*' -ErrorAction SilentlyContinue)) {
        if ($d.FullName -eq $current -or -not (Test-Path (Join-Path $d.FullName '.copia-v2'))) { continue }
        foreach ($sub in 'app', 'accesos') { $p = Join-Path $d.FullName $sub; if (Test-Path $p) { Remove-Item -LiteralPath $p -Recurse -Force -ErrorAction SilentlyContinue; L "copia de ejecutables retirada: $p" } }
        if (-not (Test-Path (Join-Path $d.FullName 'datos'))) { Remove-Item -LiteralPath $d.FullName -Recurse -Force -ErrorAction SilentlyContinue }
    }
}
# La copia de esta ejecucion no hace falta si no se llego a cambiar nada.
function Remove-UnusedCopy([string]$bk) { if ($bk -and (Test-Path (Join-Path $bk '.copia-v2')) -and -not (Test-Path (Join-Path $bk 'datos'))) { Remove-Item -LiteralPath $bk -Recurse -Force -ErrorAction SilentlyContinue; L "sin cambios: copia retirada $bk" } }

# ---------- restauracion (la usan el actualizador y el guardian) ------------------------------------------------------------------------------------------
function Restore-Previous([string]$why) {
    L "RESTAURAR: $why"
    $req = $script:S.req; $oldFrag = Frag ([string]$script:S.oldVersion)
    # si la version anterior sigue sana y los archivos no se tocaron, no hay nada que hacer
    if (-not $script:S.filesTouched) {
        $r = Test-Health $oldFrag $req
        if (-not $r) { L 'la version anterior sigue en marcha y sana: sin cambios'; return $true }
        if (-not (@(Inst-Procs).Count)) { L 'archivos sin tocar y aplicacion cerrada: se vuelve a abrir la version anterior' }
    }
    else {
        L 'detener lo que quede de la instalacion nueva o parcial'
        $left = Stop-App 30
        if ($left -gt 0) { foreach ($p in (Inst-Procs)) { L "se termina el proceso residual de la instalacion fallida: $($p.Name) #$($p.ProcessId)"; try { Stop-Process -Id $p.ProcessId -Force } catch { L "no se pudo terminar $($p.ProcessId): $($_.Exception.Message)" } }; Start-Sleep -Seconds 2 }
        $snap = [string]$script:S.snapshotApp
        if (-not (Test-Path (Join-Path $snap 'AprsStation.exe'))) { L "ERROR: el snapshot no esta en $snap"; return $false }
        $out = Invoke-Native { & robocopy $snap $InstallDir /MIR /R:2 /W:1 /NFL /NDL /NJH /NJS /NP }; $rc = $LASTEXITCODE
        L "robocopy restauracion: codigo $rc"
        if ($rc -ge 8) { L "ERROR: robocopy fallo: $($out -join ' | ')"; return $false }
        $now = Key-Hashes $InstallDir; $old = $script:S.snapHashes; $bad = 0
        foreach ($k in $now.Keys) { if ($now[$k] -ne $old.$k) { $bad++; L "hash distinto tras restaurar: $k" } }
        if ($bad -gt 0) { return $false }
        L 'archivos de la version anterior restaurados y verificados por hash'
        $reg = [string]$script:S.regFile
        if (-not $NoRegistry -and $reg -and (Test-Path $reg)) { $null = Invoke-Native { & reg import $reg }; L 'clave de desinstalacion restaurada' }
        if (-not $NoRegistry -and $script:S.shortcuts) { try { Restore-Shortcuts @($script:S.shortcuts); L 'accesos directos anteriores restaurados' } catch { L "aviso: no se pudieron restaurar los accesos directos: $($_.Exception.Message)" } }
    }
    if ($script:S.profileEdit) { Copy-Item ([string]$script:S.profileEdit.backup) ([string]$script:S.profileEdit.path) -Force; L 'perfil restaurado a como estaba antes de la actualizacion' }
    if (-not (Inst-Procs | Where-Object { $_.Name -eq 'AprsStation.exe' })) { Start-App }
    $why2 = Wait-Health $oldFrag $req $HealthTimeoutS
    if ($why2) { L "ERROR: la version anterior NO quedo sana: $why2"; return $false }
    L ("version anterior restablecida: " + (Version-Of)); return $true
}

# ---------- modo GUARDIAN -----------------------------------------------------------------------------------------------------------------------------------
if ($Guard) {
    $script:JournalPath = $Journal; $script:S = Load-State $Journal; $script:LogFile = [string]$script:S.logFile
    $InstallDir = [string]$script:S.installDir; $DataDir = [string]$script:S.dataDir; $Instance = [string]$script:S.instance; $AppArgs = @($script:S.appArgs); $NoRegistry = [bool]$script:S.noRegistry; if ($script:S.desktopDir) { $DesktopDir = [string]$script:S.desktopDir; $ProgramsDir = [string]$script:S.programsDir }; $HealthTimeoutS = [int]$script:S.healthTimeoutS
    L ("GUARDIAN activo (pid $PID) vigilando al actualizador pid $($script:S.mainPid)")
    $deadline = (Get-Date).AddMinutes(45)
    while ((Get-Date) -lt $deadline -and (Get-Process -Id ([int]$script:S.mainPid) -ErrorAction SilentlyContinue)) { Start-Sleep -Seconds 2 }
    $script:S = Load-State $Journal
    if ($script:S.outcome) { L "GUARDIAN: el actualizador cerro la operacion ($($script:S.outcome)); no hace nada"; exit 0 }
    L 'GUARDIAN: el actualizador termino SIN cerrar la operacion: se espera 10 s a que acaben sus procesos hijos y se restaura la version anterior'
    Start-Sleep -Seconds 10
    try { $ok = Restore-Previous 'el actualizador murio antes de terminar (guardian)' } catch { L "GUARDIAN ERROR: $($_.Exception.Message)"; $ok = $false }
    $script:S.outcome = $(if ($ok) { 'rolled-back-by-guardian' } else { 'rollback-failed' }); Save-State
    L ("GUARDIAN: resultado " + $script:S.outcome); exit $(if ($ok) { 3 } else { 4 })
}

# ---------- actualizador ------------------------------------------------------------------------------------------------------------------------------------
if (-not $Setup -or -not $Commit) { Write-Output 'Uso: actualizar.ps1 -Setup <instalador> -Commit <hash>'; exit 2 }
$logDir = Join-Path $DataDir 'logs-actualizacion'; New-Item -ItemType Directory -Force $logDir | Out-Null
$run = "{0:yyyyMMdd-HHmmss}-{1}" -f (Get-Date), $Commit
$script:LogFile = Join-Path $logDir "$run.log"; $script:JournalPath = Join-Path $logDir "$run.state.json"
$script:S = @{ run = $run; stage = 'preflight'; mainPid = $PID; installDir = $InstallDir; dataDir = $DataDir; instance = $Instance; appArgs = $AppArgs; noRegistry = [bool]$NoRegistry; desktopDir = $DesktopDir; programsDir = $ProgramsDir; healthTimeoutS = $HealthTimeoutS; logFile = $script:LogFile; filesTouched = $false; outcome = $null }
Save-State; L "ACTUALIZADOR pid $PID; registro $script:LogFile"
$exitCode = 0
$extractedSetup = ''
try {
    # ===== FASE 0: validaciones (no se detiene nada) =====
    L 'FASE 0: validaciones'
    if (-not (Test-Path $Setup)) { throw "no existe el instalador: $Setup" }
    $sz = (Get-Item $Setup).Length; if ($sz -lt 1MB) { throw "el instalador es demasiado pequeno ($sz bytes)" }
    $fs0 = [IO.File]::OpenRead($Setup); try { $hb = New-Object byte[] 2; [void]$fs0.Read($hb, 0, 2) } finally { $fs0.Dispose() }; $magic = [Text.Encoding]::ASCII.GetString($hb)
    if ($magic -ne $(if ($InstallScript) { 'PK' } else { 'MZ' })) { throw "cabecera inesperada del instalador ($magic)" }
    $sha = (Get-FileHash $Setup -Algorithm SHA256).Hash; L "instalador: $Setup ($sz bytes) sha256=$sha"
    if ($ExpectedSha256 -and $sha -ne $ExpectedSha256.ToUpperInvariant()) { throw "el SHA-256 del instalador no es el esperado ($ExpectedSha256)" }
    if (-not (Test-Path (Join-Path $InstallDir 'AprsStation.exe'))) { throw "no hay una instalacion previa en $InstallDir" }
    if (-not (Test-Path (Join-Path $InstallDir '.aprs1-install'))) { throw "la carpeta $InstallDir no tiene la marca de APRS Station" }
    $oldVer = Version-Of; if (-not $oldVer) { throw 'no se pudo leer la version instalada' }
    $newFrag = if ($ExpectedVersion) { $ExpectedVersion } else { $Commit }
    if ($ExpectedVersion -and -not $AllowDowngrade) {
        $keys = foreach ($v in $oldVer, $ExpectedVersion) { if ($v -match '^(\d+)\.(\d+)\.(\d+)(?:-([A-Za-z]+)\.?(\d*))?') { '{0:D5}.{1:D5}.{2:D5}.{3}.{4}.{5:D5}' -f [int]$Matches[1], [int]$Matches[2], [int]$Matches[3], $(if ($Matches[4]) { 0 } else { 1 }), ([string]$Matches[4]).ToLowerInvariant(), [int]('0' + $Matches[5]) } }
        if (@($keys).Count -eq 2 -and [string]::CompareOrdinal($keys[1], $keys[0]) -lt 0) { throw "la version a instalar ($ExpectedVersion) es anterior a la instalada ($oldVer): no se instala" }
    }
    L "version instalada: $oldVer; se espera tras instalar: *$newFrag*"
    if (-not (Test-Path $DataDir)) { throw "no existe la carpeta de datos $DataDir" }
    if ((Join-Path $env:LOCALAPPDATA 'AprsStation1') -ne $DataDir -and ($AppArgs -notcontains '--home' -or $AppArgs[([array]::IndexOf($AppArgs, '--home') + 1)] -ne $DataDir)) { throw "DataDir no es el estandar: AppArgs debe llevar --home $DataDir (si no, la aplicacion abriria los datos reales)" }
    foreach ($f in 'stop_app.ps1') { if (-not (Test-Path (Join-Path $here $f))) { throw "falta $f junto al actualizador" } }
    if ($InstallScript) { if (-not (Test-Path $InstallScript)) { throw "falta el script de instalacion $InstallScript" } } elseif (-not (Test-Path (Join-Path $here 'run_setup2.ps1'))) { throw 'falta run_setup2.ps1 junto al actualizador' }
    $instSize = (Get-ChildItem $InstallDir -Recurse -File -Force | Measure-Object Length -Sum).Sum
    $dataSize = 0; foreach ($d in 'config', 'secrets', 'data') { $p = Join-Path $DataDir $d; if (Test-Path $p) { $dataSize += (Get-ChildItem $p -Recurse -File -Force | Measure-Object Length -Sum).Sum } }
    $need = 2 * $instSize + 2 * $dataSize + 300MB
    foreach ($root in @((Split-Path -Qualifier $DataDir), (Split-Path -Qualifier $InstallDir)) | Select-Object -Unique) { $free = (Get-PSDrive -Name $root.TrimEnd(':')).Free; if ($free -lt $need) { throw ("espacio libre insuficiente en ${root}: {0:N0} MB, hacen falta {1:N0} MB" -f ($free / 1MB), ($need / 1MB)) } }
    L ("espacio: instalacion {0:N0} MB, datos {1:N1} MB, margen exigido {2:N0} MB: suficiente" -f ($instSize / 1MB), ($dataSize / 1MB), ($need / 1MB))
    $bk = Join-Path $DataDir "backup-pre-$Commit"; if (Test-Path $bk) { $bk = $bk + '-' + (Get-Date -Format 'HHmmss') }
    New-Item -ItemType Directory -Force $bk | Out-Null; Set-Content (Join-Path $bk '.escritura') 'ok'; Remove-Item (Join-Path $bk '.escritura')
    Set-Content (Join-Path $bk '.copia-v2') $run; $script:newCopy = $bk
    if (-not $InstallScript) {
        $extractedSetup = Join-Path $bk ('setup-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $extractedSetup | Out-Null
        & (Join-Path $here 'run_setup2.ps1') -Setup $Setup -Destination $extractedSetup
        L 'Setup extraido y verificado antes de detener la aplicacion'
    }
    $pre = Get-Status
    $req = @{ engine = [bool]($pre -and $pre.engineRunning); is = [bool]($pre -and $pre.aprsIs.state -eq 'Connected'); audio = [bool]($pre -and $pre.audio.capturing); dw = [bool]($pre -and $pre.direwolf.running) }
    L ("estado previo: engine={0} aprsIs={1} audio={2} direwolf={3}; se exigira lo mismo tras actualizar o restaurar" -f $req.engine, $req.is, $req.audio, $req.dw)
    $hashFiles = @('config\profiles', 'config\app-ui.json', 'secrets', 'config\ptt-check') | ForEach-Object { Join-Path $DataDir $_ } | Where-Object { Test-Path $_ }
    $h0 = @{}; foreach ($p in $hashFiles) { Get-ChildItem $p -Recurse -File -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name -notlike '*.bak' -and $_.Name -notlike '*.pre-*' } | ForEach-Object { $h0[$_.FullName] = (Get-FileHash $_.FullName -Algorithm SHA256).Hash } }
    $ui0 = @{}; foreach ($k in $h0.Keys) { if ((Split-Path $k -Leaf) -eq 'app-ui.json') { $ui0[$k] = Get-Content $k -Raw -Encoding UTF8 } }
    L "huellas previas de perfiles/ajustes/secretos: $($h0.Count) archivos"
    $beaconFile = ''
    if ($IsBeaconMinutes -ne 0) {
        if ($IsBeaconProfile -notmatch '^[a-z0-9][a-z0-9-]{0,39}$') { throw 'con -IsBeaconMinutes hay que indicar -IsBeaconProfile' }
        $beaconFile = Join-Path $DataDir "config\profiles\$IsBeaconProfile.json"
        if (-not (Test-Path $beaconFile)) { throw "no existe el perfil $beaconFile" }
        $null = Set-IsBeaconInterval ([IO.File]::ReadAllText($beaconFile)) $IsBeaconMinutes
        L "ajuste previsto: baliza APRS-IS del perfil $IsBeaconProfile cada $IsBeaconMinutes min (se aplica con la aplicacion cerrada)"
    }
    # snapshot verificado de la aplicacion y de su clave de registro (con la app todavia en marcha: solo lectura)
    $snap = Join-Path $bk 'app'
    $null = Invoke-Native { & robocopy $InstallDir $snap /E /COPY:DAT /R:2 /W:1 /NFL /NDL /NJH /NJS /NP }; if ($LASTEXITCODE -ge 8) { throw "robocopy del snapshot fallo (codigo $LASTEXITCODE)" }
    $nSrc = (Get-ChildItem $InstallDir -Recurse -File -Force).Count; $nSnap = (Get-ChildItem $snap -Recurse -File -Force).Count
    $hs = Key-Hashes $snap; $hi = Key-Hashes $InstallDir; foreach ($k in $hs.Keys) { if ($hs[$k] -ne $hi[$k] -or $hs[$k] -eq 'FALTA') { throw "el snapshot difiere en $k" } }
    if ($nSrc -ne $nSnap) { throw "el snapshot tiene $nSnap archivos y la instalacion $nSrc" }
    L "snapshot verificado: $nSnap archivos en $snap (hash de exe/dll clave iguales)"
    $regFile = ''
    if (-not $NoRegistry -and (Test-Path $UninstallKey)) { $regFile = Join-Path $bk 'desinstalacion.reg'; $null = Invoke-Native { & reg export ($UninstallKey -replace '^HKCU:\\', 'HKCU\') $regFile /y }; if (-not (Test-Path $regFile)) { throw 'no se pudo exportar la clave de desinstalacion' }; L 'clave de desinstalacion exportada' }
    $saved = @()
    if (-not $NoRegistry) {
        $lnkDir = Join-Path $bk 'accesos'; New-Item -ItemType Directory -Force $lnkDir | Out-Null; $i = 0
        foreach ($p in (Shortcut-Paths)) { if (Test-Path $p) { $c = Join-Path $lnkDir ("$i.lnk"); Copy-Item $p $c; $saved += @{ path = $p; copy = $c }; $i++ } }
        L "accesos directos respaldados: $($saved.Count)"
    }
    $script:S.shortcuts = $saved; $script:S.oldVersion = $oldVer; $script:S.newFrag = $newFrag; $script:S.req = $req; $script:S.snapshotApp = $snap; $script:S.snapHashes = $hs; $script:S.regFile = $regFile; $script:S.backupDir = $bk; Save-State
    if ($PreflightOnly) { L 'PreflightOnly: validaciones correctas, no se cambia nada'; Remove-UnusedCopy $bk; Set-S 'outcome' 'preflight-ok'; Write-Output 'PREFLIGHT OK'; exit 0 }

    # ===== guardian independiente (fuera del arbol de este proceso) =====
    $cmd = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Guard -Journal `"$script:JournalPath`""
    $hidden = New-CimInstance -CimClass (Get-CimClass Win32_ProcessStartup) -Property @{ ShowWindow = [uint16]0 } -ClientOnly        # sin consola a la vista; su trabajo queda en el registro
    $g = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $cmd; CurrentDirectory = $logDir; ProcessStartupInformation = $hidden }
    if ($g.ReturnValue -ne 0) { throw "no se pudo lanzar el guardian (codigo $($g.ReturnValue))" }
    Start-Sleep -Seconds 4; if (-not (Get-Process -Id $g.ProcessId -ErrorAction SilentlyContinue)) { throw 'el guardian no esta en marcha: no se detiene nada' }
    $script:S.guardPid = $g.ProcessId; Save-State; L "guardian lanzado (pid $($g.ProcessId))"

    # ===== FASE 1: detener =====
    Set-S 'stage' 'stopping'; L 'FASE 1: cierre ordenado'
    if ((Stop-App $StopTimeoutS) -gt 0) { throw "la aplicacion no se cerro en $StopTimeoutS s (no se instala nada)" }
    # ===== FASE 2: respaldo de datos con la base cerrada =====
    Set-S 'stage' 'backup-datos'; L 'FASE 2: respaldo de datos'
    $dbk = Join-Path $bk 'datos'; New-Item -ItemType Directory -Force $dbk | Out-Null
    foreach ($d in 'config', 'secrets', 'data') { if (Test-Path (Join-Path $DataDir $d)) { Copy-Item (Join-Path $DataDir $d) (Join-Path $dbk $d) -Recurse -Force } }
    $bad = 0; Get-ChildItem $dbk -Recurse -File -Force | ForEach-Object { $rel = $_.FullName.Substring($dbk.Length); if ((Get-FileHash (Join-Path $DataDir $rel) -Algorithm SHA256).Hash -ne (Get-FileHash $_.FullName -Algorithm SHA256).Hash) { $bad++; L "DIFERENTE: $rel" } }
    L ("respaldo de datos en {0}: {1} archivos, diferencias: {2}" -f $dbk, (Get-ChildItem $dbk -Recurse -File -Force).Count, $bad)
    if ($bad -gt 0) { throw 'el respaldo de datos no coincide' }
    if ($beaconFile) {
        $copy = Join-Path $dbk "config\profiles\$IsBeaconProfile.json"
        $bytes = [IO.File]::ReadAllBytes($beaconFile); $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
        $new = Set-IsBeaconInterval ([IO.File]::ReadAllText($beaconFile)) $IsBeaconMinutes
        $script:S.profileEdit = @{ path = $beaconFile; backup = $copy }; Save-State
        [IO.File]::WriteAllText($beaconFile, $new, (New-Object Text.UTF8Encoding($bom)))
        $h0[(Get-Item $beaconFile).FullName] = (Get-FileHash $beaconFile -Algorithm SHA256).Hash
        L "baliza APRS-IS ajustada a $IsBeaconMinutes min; el perfil anterior queda en $copy"
    }
    # ===== FASE 3: instalar =====
    Set-S 'stage' 'installing'; $script:S.filesTouched = $true; Save-State; L 'FASE 3: instalacion'
    if ($InstallScript) { $dg = @(); if ($AllowDowngrade) { $dg = @('-AllowDowngrade') }; $out = Invoke-Native { & powershell -NoProfile -ExecutionPolicy Bypass -File $InstallScript -Payload $Setup -InstallDir $InstallDir -NoShortcuts -NoRegistry -Silent @dg }; $code = $LASTEXITCODE }
    else {
        $installer = Join-Path $extractedSetup 'install.ps1'
        $installArgs = @{
            Payload = Join-Path $extractedSetup 'payload.zip'
            InstallDir = $InstallDir
            UninstallKey = $UninstallKey
            Silent = $true
            NoRegistry = [bool]$NoRegistry
            NoShortcuts = [bool]$NoRegistry
            DesktopDir = $DesktopDir
            StartMenuDir = Join-Path $ProgramsDir 'APRS Station 2.0'
        }
        if ($AllowDowngrade) { $installArgs.AllowDowngrade = $true }        # el instalador tiene su propia guardia contra versiones anteriores
        # La app ya obtuvo la confirmacion. El script corre en este proceso: el guardian
        # solo puede restaurar tras la salida del actualizador, cuando dejaron de copiarse archivos.
        # Dentro de una funcion, "$LASTEXITCODE = -1" crea una variable LOCAL y el "exit" del instalador actualiza la GLOBAL: se leeria siempre -1 (falso fallo). Se usa la global en ambos lados.
        $global:LASTEXITCODE = -1
        $out = & $installer @installArgs 6>&1
        $code = $global:LASTEXITCODE
    }
    $out | ForEach-Object { L "instalador: $_" }
    if ($code -ne 0) { throw "el instalador termino con codigo $code" }
    $newVer = Version-Of; L "version instalada ahora: $newVer"
    if ($newVer -notlike "*$newFrag*") { throw "la version instalada ($newVer) no corresponde a *$newFrag*" }
    # ===== FASE 4: arrancar y comprobar =====
    Set-S 'stage' 'starting-new'; L 'FASE 4: arranque de la version nueva'
    Start-App
    $why = Wait-Health $newFrag $req $HealthTimeoutS
    if ($why) { throw "la version nueva no quedo sana: $why" }
    $bad = 0
    foreach ($f in $h0.Keys) {
        if ((Test-Path $f) -and (Get-FileHash $f -Algorithm SHA256).Hash -ne $h0[$f]) {
            $d = @{}
            if ($ui0.ContainsKey($f) -and (Settings-Preserved $ui0[$f] (Get-Content $f -Raw -Encoding UTF8) $d)) { L ("ajustes: $f cambio solo en preferencias de vista [" + ($d.view -join ', ') + "] o por campos nuevos; los ajustes protegidos se conservan (permitido)") }
            else {
                $bad++; L "CAMBIO tras actualizar: $f"
                if ($ui0.ContainsKey($f)) { L ("  ajustes protegidos distintos: " + ($d.protected -join ', ')); try { $ev = Join-Path $bk 'cambiado'; New-Item -ItemType Directory -Force $ev | Out-Null; Copy-Item $f $ev -Force; Set-Content (Join-Path $ev 'app-ui.antes.json') $ui0[$f] -Encoding UTF8 } catch { L "aviso: no se pudo conservar la evidencia: $($_.Exception.Message)" } }
            }
        } elseif (-not (Test-Path $f)) { $bad++; L "FALTA tras actualizar: $f" }
    }
    L ("perfiles/ajustes/secretos: {0} archivos comprobados, cambios: {1}" -f $h0.Count, $bad)
    if ($bad -gt 0) { throw 'cambiaron perfiles, ajustes o secretos durante la actualizacion' }
    Set-S 'outcome' 'ok'; Set-S 'stage' 'done'; L 'RESULTADO: ACTUALIZADO Y SANO'; Write-Output 'RESULTADO: OK'
    try { Remove-OldAppCopies $DataDir $bk } catch { L "aviso: no se pudieron retirar copias anteriores: $($_.Exception.Message)" }
}
catch {
    $msg = $_.Exception.Message; L "ERROR en etapa '$($script:S.stage)': $msg"
    if ($script:S.stage -eq 'preflight') { Remove-UnusedCopy $script:newCopy; Set-S 'outcome' 'aborted-preflight'; L 'RESULTADO: ABORTADO EN VALIDACION; no se detuvo ni se cambio nada'; Write-Output 'RESULTADO: ABORTADO (validacion)'; $exitCode = 2 }
    else {
        try { $ok = Restore-Previous $msg } catch { L "ERROR restaurando: $($_.Exception.Message)"; $ok = $false }
        if ($ok -and -not $script:S.filesTouched) { Set-S 'outcome' 'aborted-no-change'; L 'RESULTADO: SIN CAMBIOS; la version anterior esta en marcha'; Write-Output 'RESULTADO: SIN CAMBIOS'; $exitCode = 2 }
        elseif ($ok) { Set-S 'outcome' 'rolled-back'; L 'RESULTADO: FALLO; VERSION ANTERIOR RESTAURADA Y SANA'; Write-Output 'RESULTADO: RESTAURADA'; $exitCode = 3 }
        else { Set-S 'outcome' 'rollback-failed'; L 'RESULTADO: FALLO Y LA RESTAURACION NO SE PUDO CONFIRMAR'; Write-Output 'RESULTADO: RESTAURACION FALLIDA'; $exitCode = 4 }
    }
}
finally {
    if ($extractedSetup) { Remove-Item -LiteralPath $extractedSetup -Recurse -Force -ErrorAction SilentlyContinue }
}
exit $exitCode
