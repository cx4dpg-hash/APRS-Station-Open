# Ventana de progreso de la actualizacion de APRS Station. Es un proceso APARTE y de SOLO LECTURA: no instala, no detiene ni restaura nada; cerrarla o matarla no afecta al actualizador.
# Sigue el registro que escribe actualizar.ps1 (nunca su diario .state.json) y, antes de que ese registro exista, el archivo "previo" que escribe la aplicacion mientras descarga y respalda.
#   Desde la aplicacion:  progreso.ps1 -Previo <previo.json>
#   Sobre una ejecucion:  progreso.ps1 -Registro <ejecucion.log>
# -SoloFunciones: define las funciones y termina (pruebas). -Foto <png>: dibuja el estado actual en un PNG sin mostrar la ventana. Guardar este archivo en UTF-8 CON BOM.
[CmdletBinding()]
param([string]$Previo = '', [string]$Registro = '', [string]$Foto = '', [switch]$VerDetalle, [switch]$SoloFunciones)
$ErrorActionPreference = 'Stop'

$script:Nombres = [ordered]@{ descarga = 'Descarga'; verificacion = 'Verificación'; respaldo = 'Respaldo'; instalacion = 'Instalación'; reapertura = 'Reapertura'; comprobacion = 'Comprobación'; restauracion = 'Restauración' }

function Get-VersionCorta([string]$v) { if (-not $v) { return '' }; $b = ($v -split '\+')[0]; if ($b) { return $b } return $v }

function Get-Explicacion([string]$m) {
    if (-not $m) { return 'El actualizador no informó el motivo. El detalle técnico tiene el registro completo.' }
    switch -Regex ($m) {
        'no se cerro' { return 'APRS Station no terminó de cerrarse a tiempo, así que no se instaló nada.' }
        'SHA-256|cabecera|demasiado pequeno|no existe el instalador' { return 'El archivo del instalador no superó la verificación (incompleto o distinto del publicado).' }
        'espacio libre' { return 'No hay espacio libre suficiente en el disco para actualizar con respaldo.' }
        'no quedo sana' { return 'La versión nueva no llegó a quedar en marcha y sana dentro del plazo.' }
        'cambiaron perfiles' { return 'Cambiaron perfiles, ajustes o secretos durante la actualización.' }
        'es anterior' { return 'La versión a instalar es anterior a la instalada.' }
        'instalador termino|no corresponde' { return 'El instalador no completó la instalación de la versión esperada.' }
        'respaldo|snapshot|robocopy' { return 'No se pudo crear o verificar el respaldo previo.' }
        'guardian' { return 'No se pudo iniciar el proceso de protección que restaura en caso de fallo.' }
        default { return 'La actualización encontró un problema: ' + $m }
    }
}

# Estado a mostrar a partir de las lineas del registro y, si lo hay, del archivo previo. Sin efectos: se prueba sin ventana.
function Get-EstadoActualizacion {
    param([string[]]$Lineas = @(), $Previo = $null, [bool]$ActualizadorVivo = $true, [bool]$GuardianVivo = $false, [double]$SegundosSinProceso = 0, [bool]$AplicacionViva = $true)
    $e = @{ desde = ''; hacia = ''; actual = 'verificacion'; falla = ''; texto = 'Iniciando la actualización…'; porcentaje = $null; final = ''; titulo = ''; motivo = ''; error = ''; actualizador = 0; guardian = 0; cancelable = $false; etapas = @() }
    $conDescarga = $false; $restaurando = $false; $tocado = $false
    if ($Previo) {
        $e.desde = Get-VersionCorta ([string]$Previo.from); $e.hacia = Get-VersionCorta ([string]$Previo.to); $conDescarga = [bool]$Previo.download
    }
    if (@($Lineas).Count -eq 0 -and $Previo) {
        $e.cancelable = $true
        switch ([string]$Previo.stage) {
            'descarga' { $e.actual = 'descarga'; $e.texto = 'Descargando el instalador. El iGate sigue funcionando.'; if ($null -ne $Previo.percent) { $e.porcentaje = [Math]::Max(0.0, [Math]::Min(1.0, [double]$Previo.percent)) } }
            'verificacion' { $e.actual = 'verificacion'; $e.texto = 'Comprobando la firma y el contenido de la descarga.' }
            'respaldo' { $e.actual = 'respaldo'; $e.texto = 'Creando y verificando un respaldo de sus datos.' }
            'lanzado' { $e.cancelable = $false; $e.texto = 'Iniciando el actualizador…'; if (-not $ActualizadorVivo -and $SegundosSinProceso -gt 15) { $e.final = 'sin-cambios'; $e.motivo = 'El actualizador se cerró antes de empezar. No se detuvo ni se cambió nada.' } }
            'error' { $e.cancelable = $false; $e.final = 'sin-cambios'; $e.actual = $(if ($Previo.failed) { [string]$Previo.failed } else { 'verificacion' }); $e.error = [string]$Previo.detail; $e.motivo = [string]$Previo.detail }
            'cancelado' { $e.cancelable = $false; $e.final = 'cancelada'; $e.motivo = 'No se detuvo ni se cambió nada.' }
            default { $e.texto = 'Preparando la actualización…' }
        }
        if (-not $e.final -and $e.cancelable -and -not $AplicacionViva) { $e.cancelable = $false; $e.final = 'sin-cambios'; $e.motivo = 'APRS Station se cerró antes de iniciar la instalación. No se cambió nada.' }
    }
    foreach ($cruda in @($Lineas)) {
        $m = $cruda -replace '^\d\d:\d\d:\d\d\.\d+ ', ''
        if ($m -match '^ACTUALIZADOR pid (\d+)') { $e.actualizador = [int]$Matches[1]; $e.actual = 'verificacion'; $e.texto = 'Comprobando el instalador y el equipo. El iGate sigue funcionando.' }
        elseif ($m -match '^version instalada: (\S+); se espera tras instalar: \*(.*)\*') { $e.desde = Get-VersionCorta $Matches[1]; if (-not $e.hacia) { $e.hacia = Get-VersionCorta $Matches[2] } }
        elseif ($m.StartsWith('Setup extraido y verificado')) { $e.texto = 'Instalador extraído y verificado.' }
        elseif ($m.StartsWith('huellas previas')) { $e.actual = 'respaldo'; $e.texto = 'Copiando la versión instalada para poder restaurarla.' }
        elseif ($m -match '^guardian lanzado \(pid (\d+)\)') { $e.guardian = [int]$Matches[1] }
        elseif ($m.StartsWith('FASE 1')) { $tocado = $true; $e.actual = 'respaldo'; $e.texto = 'Cerrando APRS Station. El iGate se detiene durante la instalación.' }
        elseif ($m.StartsWith('FASE 2')) { $e.actual = 'respaldo'; $e.texto = 'Respaldando perfiles, ajustes e historial.' }
        elseif ($m.StartsWith('FASE 3')) { $e.actual = 'instalacion'; $e.texto = 'Instalando los archivos de la versión nueva.' }
        elseif ($m.StartsWith('FASE 4')) { $e.actual = 'reapertura'; $e.texto = 'Abriendo la versión nueva.' }
        elseif ($m.StartsWith('aplicacion lanzada') -and -not $restaurando -and $e.actual -eq 'reapertura') { $e.actual = 'comprobacion'; $e.texto = 'Comprobando que la versión nueva quede en marcha y sana.' }
        elseif ($m.StartsWith('RESTAURAR: ')) { $restaurando = $true; if (-not $e.falla) { $e.falla = $e.actual }; $e.actual = 'restauracion'; $e.texto = 'Hubo un problema: volviendo a la versión anterior.' }
        elseif ($m -match "^ERROR en etapa '[^']*': (.*)") { $e.error = $Matches[1]; if (-not $e.falla) { $e.falla = $e.actual } }
        elseif ($m.StartsWith('GUARDIAN: el actualizador termino SIN')) { $restaurando = $true; if (-not $e.falla) { $e.falla = $e.actual }; $e.actual = 'restauracion'; $e.texto = 'El actualizador se interrumpió: el proceso de protección restaura la versión anterior.'; if (-not $e.error) { $e.error = 'el actualizador se interrumpio antes de terminar' } }
        elseif ($m.StartsWith('GUARDIAN: resultado rolled-back-by-guardian')) { $e.final = 'restaurada' }
        elseif ($m.StartsWith('GUARDIAN: resultado rollback-failed')) { $e.final = 'error' }
        elseif ($m.StartsWith('RESULTADO: ACTUALIZADO Y SANO')) { $e.final = 'completada' }
        elseif ($m.StartsWith('RESULTADO: ABORTADO') -or $m.StartsWith('RESULTADO: SIN CAMBIOS')) { $e.final = 'sin-cambios' }
        elseif ($m.StartsWith('RESULTADO: FALLO; VERSION ANTERIOR RESTAURADA')) { $e.final = 'restaurada' }
        elseif ($m.StartsWith('RESULTADO: FALLO Y LA RESTAURACION')) { $e.final = 'error' }
    }
    if (@($Lineas).Count -gt 0) {
        $e.cancelable = $false
        if (-not $e.final -and -not $ActualizadorVivo -and -not $GuardianVivo -and $SegundosSinProceso -gt 20) {
            if ($tocado -or $restaurando) { $e.final = 'error'; if (-not $e.error) { $e.error = 'el actualizador y su proteccion terminaron sin informar un resultado' }; $e.motivo = 'La actualización se interrumpió sin un resultado confirmado. Abra APRS Station y revise la versión instalada.' }
            else { $e.final = 'sin-cambios'; $e.motivo = 'El actualizador se interrumpió antes de detener la aplicación. No se cambió nada.' }
            if (-not $e.falla) { $e.falla = $e.actual }
        }
    }
    switch ($e.final) {
        'completada' { $e.titulo = 'Actualización completada'; $e.texto = 'La versión nueva está en marcha y comprobada.'; $e.porcentaje = $null }
        'restaurada' { $e.titulo = 'Se restauró la versión anterior'; if (-not $e.motivo) { $e.motivo = (Get-Explicacion $e.error) + ' La versión anterior está de nuevo en marcha.' } }
        'sin-cambios' { $e.titulo = 'No se actualizó: error'; if (-not $e.motivo) { $e.motivo = (Get-Explicacion $e.error) + ' No se cambió la versión instalada.' } elseif ($Previo -and $e.motivo -eq [string]$Previo.detail) { $e.motivo = (Get-Explicacion $e.error) + ' No se detuvo ni se cambió nada.' } }
        'error' { $e.titulo = 'Error: la restauración no se pudo confirmar'; if (-not $e.motivo) { $e.motivo = (Get-Explicacion $e.error) + ' No se pudo confirmar que la versión anterior quedara en marcha: abra APRS Station y compruébelo.' } }
        'cancelada' { $e.titulo = 'Actualización cancelada' }
        default { $e.titulo = 'Actualizando APRS Station' }
    }
    if ($e.final -and $e.final -ne 'completada') { $e.texto = $e.motivo; $e.porcentaje = $null }
    # etapas que corresponden a esta ejecucion
    $lista = @(); if ($conDescarga) { $lista += 'descarga' }; $lista += 'verificacion', 'respaldo', 'instalacion', 'reapertura', 'comprobacion'
    if ($restaurando -and $e.final -ne 'sin-cambios') { $lista += 'restauracion' }
    $cur = if ($e.final -and $e.final -ne 'completada' -and $e.falla) { $e.falla } else { $e.actual }
    $iCur = [array]::IndexOf($lista, $cur); $i = 0
    $e.etapas = @(foreach ($k in $lista) {
        $st = if ($e.final -eq 'completada') { 'hecha' }
              elseif ($k -eq 'restauracion') { if ($e.final -eq 'restaurada') { 'hecha' } elseif ($e.final -eq 'error') { 'falla' } else { 'actual' } }
              elseif ($restaurando -and -not $e.final) { if ($k -eq $e.falla) { 'falla' } elseif ($i -lt [array]::IndexOf($lista, $e.falla)) { 'hecha' } else { 'pendiente' } }
              elseif ($i -lt $iCur) { 'hecha' }
              elseif ($i -eq $iCur) { if (-not $e.final) { 'actual' } elseif ($e.final -eq 'cancelada') { 'pendiente' } else { 'falla' } }
              else { 'pendiente' }
        $i++
        [pscustomobject]@{ clave = $k; nombre = $script:Nombres[$k]; estado = $st }
    })
    return $e
}

function Read-Compartido([string]$ruta) {
    try {
        $fs = New-Object IO.FileStream($ruta, [IO.FileMode]::Open, [IO.FileAccess]::Read, ([IO.FileShare]'ReadWrite, Delete'))
        try { $sr = New-Object IO.StreamReader($fs, [Text.Encoding]::UTF8); return $sr.ReadToEnd() } finally { $fs.Dispose() }
    } catch { return $null }
}

if ($SoloFunciones) { return }

# ---------- ventana ------------------------------------------------------------------------------------------------------------------------------------------
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$api = Add-Type -PassThru -Namespace AprsUpd -Name Win -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool ShowWindow(System.IntPtr h, int c);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool IsWindow(System.IntPtr h);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool IsWindowVisible(System.IntPtr h);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr h);
[System.Runtime.InteropServices.DllImport("user32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode)] public static extern System.IntPtr FindWindow(string c, string t);
[System.Runtime.InteropServices.DllImport("user32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode)] public static extern int GetClassName(System.IntPtr h, System.Text.StringBuilder s, int n);
[System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern bool FreeConsole();
[System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern bool AttachConsole(uint p);
[System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern System.IntPtr GetConsoleWindow();
[System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode)] public static extern bool SetConsoleTitle(string t);
[System.Runtime.InteropServices.DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(System.IntPtr h, int a, ref int v, int s);
'@
[void]$api::SetProcessDPIAware()
[System.Windows.Forms.Application]::EnableVisualStyles()

# una sola ventana por carpeta de datos; al llegar a un resultado final se libera para la siguiente actualizacion
$ancla = if ($Previo) { Split-Path -Parent (Split-Path -Parent (Split-Path -Parent ([IO.Path]::GetFullPath($Previo)))) } else { Split-Path -Parent (Split-Path -Parent ([IO.Path]::GetFullPath($Registro))) }
$md5 = [Security.Cryptography.MD5]::Create(); $marcaDatos = -join ($md5.ComputeHash([Text.Encoding]::UTF8.GetBytes($ancla.ToLowerInvariant())) | ForEach-Object { $_.ToString('x2') })
$script:Mutex = $null
if (-not $Foto) {
    $nuevo = $false; $script:Mutex = New-Object Threading.Mutex($true, "Local\AprsStationActualizacion-$marcaDatos", [ref]$nuevo)
    if (-not $nuevo) { exit 0 }
}

function Color([string]$hex) { [System.Drawing.ColorTranslator]::FromHtml($hex) }
$cBg = Color '#202020'; $cPanel = Color '#282828'; $cHead = Color '#303030'; $cTrack = Color '#1A1A1A'; $cLine = Color '#464646'; $cText = Color '#EAEAEA'; $cMuted = Color '#A4A4A4'; $cAccent = Color '#CFCFCF'
$cOk = Color '#3DA862'; $cWarn = Color '#E5A20A'; $cBad = Color '#E5484D'; $cPrimary = Color '#5C5C5C'
$fBase = New-Object System.Drawing.Font('Segoe UI', 9); $fBold = New-Object System.Drawing.Font('Segoe UI', 9, [System.Drawing.FontStyle]::Bold); $fTitle = New-Object System.Drawing.Font('Segoe UI', 12, [System.Drawing.FontStyle]::Bold); $fSmall = New-Object System.Drawing.Font('Segoe UI', 8)
$gr = [System.Drawing.Graphics]::FromHwnd([IntPtr]::Zero); $esc = $gr.DpiX / 96.0; $gr.Dispose()
function P([double]$v) { [int][Math]::Round($v * $esc) }

$form = New-Object System.Windows.Forms.Form
$form.Text = 'Actualización de APRS Station'; $form.FormBorderStyle = 'FixedSingle'; $form.MaximizeBox = $false; $form.StartPosition = 'CenterScreen'
$form.BackColor = $cBg; $form.ForeColor = $cText; $form.Font = $fBase; $form.AutoScaleMode = 'None'; $form.ClientSize = New-Object System.Drawing.Size((P 460), (P 360))
$lienzo = New-Object System.Windows.Forms.Panel; $lienzo.Dock = 'Top'; $lienzo.BackColor = $cBg
$flags = [System.Reflection.BindingFlags]'Instance, NonPublic'; [System.Windows.Forms.Control].GetProperty('DoubleBuffered', $flags).SetValue($lienzo, $true, $null)
function Boton([string]$texto, [int]$ancho) {
    $b = New-Object System.Windows.Forms.Button; $b.Text = $texto; $b.FlatStyle = 'Flat'; $b.FlatAppearance.BorderColor = $cLine; $b.BackColor = $cHead; $b.ForeColor = $cText
    $b.Size = New-Object System.Drawing.Size((P $ancho), (P 28)); $b.Visible = $false; $b.UseVisualStyleBackColor = $false; return $b
}
$bCerrar = Boton 'Cerrar' 92; $bCerrar.BackColor = $cPrimary; $bDetalle = Boton 'Ver detalle técnico' 140; $bCopiar = Boton 'Copiar detalle' 112; $bCancelar = Boton 'Cancelar' 92
$caja = New-Object System.Windows.Forms.TextBox; $caja.Multiline = $true; $caja.ReadOnly = $true; $caja.ScrollBars = 'Both'; $caja.WordWrap = $false; $caja.BorderStyle = 'FixedSingle'; $caja.BackColor = $cTrack; $caja.ForeColor = $cText
$caja.Font = New-Object System.Drawing.Font('Consolas', 8.25); $caja.Visible = $false; $caja.MaxLength = 0
$icono = Join-Path $PSScriptRoot 'progreso.ico'; if (Test-Path -LiteralPath $icono) { try { $form.Icon = New-Object System.Drawing.Icon($icono) } catch { } }
$form.Controls.AddRange(@($caja, $bDetalle, $bCopiar, $bCancelar, $bCerrar, $lienzo))

$script:E = Get-EstadoActualizacion -Previo ([pscustomobject]@{ stage = 'preparando' }); $script:fase = 0; $script:log = $Registro; $script:sinProceso = $null; $script:detalleVisto = $false; $script:oculta = [IntPtr]::Zero; $script:marcaConsola = ''; $script:intentos = 0; $script:guardianIdo = $null; $script:finalMostrado = $false; $script:textoRegistro = ''; $script:previoObj = $null

$medida = [System.Windows.Forms.TextFormatFlags]'WordBreak, NoPrefix'
function Alto-Texto([string]$t, $f, [int]$w) { [System.Windows.Forms.TextRenderer]::MeasureText($t, $f, (New-Object System.Drawing.Size($w, 10000)), $medida).Height }

function Disponer {
    $w = $form.ClientSize.Width - (P 36)
    $alto = (P 84) + @($script:E.etapas).Count * (P 24) + (P 10) + [Math]::Max((P 36), (Alto-Texto $script:E.texto $fBase $w)) + (P 34)
    if (-not $script:E.final) { $alto += (P 22) }
    $lienzo.Height = $alto
    $y = $alto + (P 4); $x = $form.ClientSize.Width - (P 18)
    foreach ($b in $bCerrar, $bCancelar, $bCopiar, $bDetalle) { if ($b.Tag) { $x -= $b.Width; $b.Location = New-Object System.Drawing.Point($x, $y); $x -= (P 8); $b.Visible = $true } else { $b.Visible = $false } }
    $total = $alto; if ($bCerrar.Tag -or $bCancelar.Tag -or $bDetalle.Tag) { $total = $y + (P 40) } else { $total += (P 6) }
    if ($script:detalleVisto) { $caja.SetBounds((P 18), $total, $w, (P 200)); $total += (P 212) }
    $caja.Visible = $script:detalleVisto
    if ($form.ClientSize.Height -ne $total) {
        $form.ClientSize = New-Object System.Drawing.Size($form.ClientSize.Width, $total)
        if ($form.Visible) { $wa = [System.Windows.Forms.Screen]::FromControl($form).WorkingArea; if ($form.Bottom -gt $wa.Bottom) { $form.Top = [Math]::Max($wa.Top, $wa.Bottom - $form.Height) } }
    }
}

$lienzo.add_Paint({
    param($s, $a)
    $g = $a.Graphics; $g.SmoothingMode = 'AntiAlias'; $E = $script:E; $x = P 18; $w = $lienzo.Width - (P 36)
    function T([string]$t, $f, $c, [int]$tx, [int]$ty) { [System.Windows.Forms.TextRenderer]::DrawText($g, $t, $f, (New-Object System.Drawing.Point($tx, $ty)), $c, [System.Windows.Forms.TextFormatFlags]'NoPrefix') }
    function Relleno($c, $rx, $ry, $rw, $rh) { $br = New-Object System.Drawing.SolidBrush($c); $g.FillRectangle($br, [single]$rx, [single]$ry, [single]$rw, [single]$rh); $br.Dispose() }
    $ct = switch ($E.final) { 'completada' { $cOk } 'restaurada' { $cWarn } 'sin-cambios' { $cBad } 'error' { $cBad } default { $cText } }
    Relleno $cPanel 0 0 $lienzo.Width (P 72)
    T $E.titulo $fTitle $ct ($x - (P 3)) (P 12)
    $vers = if ($E.desde -and $E.hacia) { "Versión $($E.desde)  →  $($E.hacia)" } elseif ($E.hacia) { "Hacia la versión $($E.hacia)" } else { 'Leyendo las versiones…' }
    T $vers $fBase $cMuted ($x - (P 1)) (P 44)
    $y = P 84
    foreach ($et in $E.etapas) {
        $cx = $x + (P 2); $cy = $y + (P 5); $d = P 12
        switch ($et.estado) {
            'hecha' { $pen = New-Object System.Drawing.Pen($cOk, [single](P 2)); $g.DrawLines($pen, [System.Drawing.Point[]]@((New-Object System.Drawing.Point($cx, ($cy + (P 6)))), (New-Object System.Drawing.Point(($cx + (P 4)), ($cy + (P 10)))), (New-Object System.Drawing.Point(($cx + (P 12)), ($cy + (P 2)))))); $pen.Dispose() }
            'actual' { $br = New-Object System.Drawing.SolidBrush($cAccent); $g.FillEllipse($br, $cx + (P 2), $cy + (P 2), (P 8), (P 8)); $br.Dispose(); $pen = New-Object System.Drawing.Pen($cAccent, [single](P 1)); $g.DrawEllipse($pen, $cx - (P 1), $cy - (P 1), (P 14), (P 14)); $pen.Dispose() }
            'falla' { $pen = New-Object System.Drawing.Pen($cBad, [single](P 2)); $g.DrawLine($pen, $cx + (P 2), $cy + (P 2), $cx + (P 10), $cy + (P 10)); $g.DrawLine($pen, $cx + (P 10), $cy + (P 2), $cx + (P 2), $cy + (P 10)); $pen.Dispose() }
            default { $pen = New-Object System.Drawing.Pen($cLine, [single](P 1)); $g.DrawEllipse($pen, $cx + (P 1), $cy + (P 1), (P 10), (P 10)); $pen.Dispose() }
        }
        $fe = if ($et.estado -eq 'actual') { $fBold } else { $fBase }
        $col = if ($et.estado -eq 'pendiente') { $cMuted } else { $cText }
        T $et.nombre $fe $col ($x + (P 24)) ($y + (P 2))
        $y += P 24
    }
    $y += P 10
    $h = [Math]::Max((P 36), (Alto-Texto $E.texto $fBase $w))
    [System.Windows.Forms.TextRenderer]::DrawText($g, $E.texto, $fBase, (New-Object System.Drawing.Rectangle($x, $y, $w, $h)), $cText, $medida)
    $y += $h + (P 6); $bh = P 8
    Relleno $cTrack $x $y $w $bh
    if ($E.final -eq 'completada') { Relleno $cOk $x $y $w $bh }
    elseif ($E.final) { Relleno $ct $x $y $w (P 2) }
    elseif ($null -ne $E.porcentaje) {
        $pw = [int]($w * $E.porcentaje); Relleno $cOk $x $y $pw $bh
        $pt = '{0:0} %' -f [Math]::Floor($E.porcentaje * 100); $sz = [System.Windows.Forms.TextRenderer]::MeasureText($pt, $fSmall); T $pt $fSmall $cMuted ($x + $w - $sz.Width) ($y + $bh + (P 3))
    }
    else {
        # sin avance medible: segmento en movimiento, sin porcentaje
        $seg = [int]($w * 0.28); $pos = [int](($script:fase % 60) / 60.0 * ($w + $seg)) - $seg
        $ini = [Math]::Max(0, $pos); $fin = [Math]::Min($w, $pos + $seg); if ($fin -gt $ini) { Relleno $cAccent ($x + $ini) $y ($fin - $ini) $bh }
    }
    if (-not $E.final) { $nota = if ($E.cancelable) { 'Puede cancelar mientras no empiece la instalación.' } else { 'No apague el equipo. Puede minimizar; la ventana no se cierra hasta terminar.' }; T $nota $fSmall $cMuted ($x - (P 1)) ($y + $bh + (P 18)) }
})

function Detalle-Texto {
    $t = "APRS Station - detalle de la actualizacion`r`nResultado: $($script:E.titulo)`r`nVersiones: $($script:E.desde) -> $($script:E.hacia)`r`n"
    if ($script:E.error) { $t += "Error: $($script:E.error)`r`n" }
    if ($script:log) { $t += "Registro: $script:log`r`n`r`n" + (($script:textoRegistro -split "`r?`n") -join "`r`n") }
    elseif ($Previo) { $t += "El actualizador no llego a iniciar un registro.`r`n" }
    return $t
}
$bDetalle.add_Click({ $script:detalleVisto = -not $script:detalleVisto; $bDetalle.Text = $(if ($script:detalleVisto) { 'Ocultar detalle' } else { 'Ver detalle técnico' }); if ($script:detalleVisto) { $caja.Text = Detalle-Texto }; Disponer })
$bCopiar.add_Click({ try { [System.Windows.Forms.Clipboard]::SetText((Detalle-Texto)); $bCopiar.Text = 'Copiado' } catch { $bCopiar.Text = 'No se pudo copiar' } })
$bCerrar.add_Click({ $form.Close() })
function Pedir-Cancelar { if ($Previo) { try { Set-Content -LiteralPath ($Previo + '.cancelar') -Value 'cancelar' -Encoding ASCII; $bCancelar.Enabled = $false; $bCancelar.Text = 'Cancelando…' } catch { } } }
$bCancelar.add_Click({ Pedir-Cancelar })
$form.add_FormClosing({
    param($s, $a)
    if ($script:E.final -or $a.CloseReason -eq 'WindowsShutDown') { return }
    $a.Cancel = $true
    if ($script:E.cancelable) { Pedir-Cancelar } else { $form.WindowState = 'Minimized' }
})

function Vivo([int]$id) { if ($id -le 0) { return $false }; return [bool](Get-Process -Id $id -ErrorAction SilentlyContinue) }

# El actualizador de versiones anteriores abre su proceso de proteccion en una consola visible: se OCULTA su ventana (el proceso y sus registros no se tocan).
function Ocultar-Consola([int]$guardian) {
    if ($script:oculta -ne [IntPtr]::Zero) {
        if (Vivo $guardian) { return }
        if (-not $script:guardianIdo) { $script:guardianIdo = Get-Date; return }
        # si la ventana sobrevive al guardian es que tenia algo mas (otras pestanas): se vuelve a mostrar
        if (((Get-Date) - $script:guardianIdo).TotalSeconds -gt 3) { if ($api::IsWindow($script:oculta)) { [void]$api::ShowWindow($script:oculta, 8) }; $script:oculta = [IntPtr]::Zero; $script:intentos = 1000 }
        return
    }
    if ($script:intentos -ge 40 -or -not (Vivo $guardian)) { return }
    $script:intentos++
    if (-not $script:marcaConsola) {
        $cl = (Get-CimInstance Win32_Process -Filter "ProcessId=$guardian" -ErrorAction SilentlyContinue).CommandLine
        if ($cl -notmatch '-Guard\b') { $script:intentos = 1000; return }
        [void]$api::FreeConsole()
        if (-not $api::AttachConsole([uint32]$guardian)) { $script:intentos = 1000; return }
        $c = $api::GetConsoleWindow(); $script:marcaConsola = "APRS Station - proteccion de la actualizacion $guardian"; [void]$api::SetConsoleTitle($script:marcaConsola); [void]$api::FreeConsole()
        $n = New-Object Text.StringBuilder 200; [void]$api::GetClassName($c, $n, 200)
        if ($n.ToString() -eq 'ConsoleWindowClass' -and $api::IsWindowVisible($c)) { [void]$api::ShowWindow($c, 0); [void]$api::ShowWindow($c, 0); $script:oculta = $c }
        return
    }
    $h = $api::FindWindow('CASCADIA_HOSTING_WINDOW_CLASS', $script:marcaConsola)
    if ($h -ne [IntPtr]::Zero -and $api::IsWindowVisible($h)) { [void]$api::ShowWindow($h, 0); [void]$api::ShowWindow($h, 0); $script:oculta = $h }
}

function Actualizar-Estado {
    $p = $null
    if ($Previo) { $t = Read-Compartido $Previo; if ($t) { try { $script:previoObj = $t | ConvertFrom-Json } catch { } }; $p = $script:previoObj }
    if ($p -and -not $script:log -and [string]$p.stage -eq 'lanzado' -and [int]$p.updaterPid -gt 0) {
        $dir = Join-Path ([string]$p.dataDir) 'logs-actualizacion'
        foreach ($f in @(Get-ChildItem -LiteralPath $dir -Filter '*.log' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 3)) {
            $c = Read-Compartido $f.FullName; if ($c -and $c -match ('ACTUALIZADOR pid ' + [int]$p.updaterPid + '\b')) { $script:log = $f.FullName; break }
        }
    }
    $lineas = @(); if ($script:log) { $c = Read-Compartido $script:log; if ($null -ne $c) { $script:textoRegistro = $c }; $lineas = @($script:textoRegistro -split "`r?`n" | Where-Object { $_ }) }
    $pre = Get-EstadoActualizacion -Lineas $lineas -Previo $p
    $upd = if ($pre.actualizador) { $pre.actualizador } elseif ($p) { [int]$p.updaterPid } else { 0 }
    $vivoU = if ($upd) { Vivo $upd } else { $true }; $vivoG = Vivo $pre.guardian
    if ($vivoU -or $vivoG) { $script:sinProceso = $null } elseif (-not $script:sinProceso) { $script:sinProceso = Get-Date }
    $seg = if ($script:sinProceso) { ((Get-Date) - $script:sinProceso).TotalSeconds } else { 0 }
    $vivaApp = if ($p -and [int]$p.appPid -gt 0) { Vivo ([int]$p.appPid) } else { $true }
    if (-not $script:finalMostrado) { $script:E = Get-EstadoActualizacion -Lineas $lineas -Previo $p -ActualizadorVivo $vivoU -GuardianVivo $vivoG -SegundosSinProceso $seg -AplicacionViva $vivaApp }
    if ($pre.guardian -and -not $Foto) { try { Ocultar-Consola $pre.guardian } catch { $script:intentos = 1000 } }
    $E = $script:E
    $bCancelar.Tag = [bool]($E.cancelable -and -not $E.final)
    $bCerrar.Tag = [bool]$E.final
    $mal = $E.final -and $E.final -notin 'completada', 'cancelada'
    $bDetalle.Tag = [bool]$mal; $bCopiar.Tag = [bool]$mal
    if ($E.final -and -not $script:finalMostrado) {
        $script:finalMostrado = $true
        if ($script:Mutex) { try { $script:Mutex.ReleaseMutex(); $script:Mutex.Dispose() } catch { }; $script:Mutex = $null }
        if (-not $Foto) { $form.WindowState = 'Normal'; $form.TopMost = $true; $form.Activate(); $form.TopMost = $false }
    }
    Disponer; $lienzo.Invalidate()
}

if ($Foto) {
    $form.StartPosition = 'Manual'; $form.Location = New-Object System.Drawing.Point(-4000, -4000); $form.ShowInTaskbar = $false; $form.Show()
    Actualizar-Estado; if ($VerDetalle -and $bDetalle.Tag) { $script:detalleVisto = $true; $bDetalle.Text = 'Ocultar detalle'; $caja.Text = Detalle-Texto; Disponer }
    [System.Windows.Forms.Application]::DoEvents()
    $bmp = New-Object System.Drawing.Bitmap($form.Width, $form.Height); $form.DrawToBitmap($bmp, (New-Object System.Drawing.Rectangle(0, 0, $form.Width, $form.Height))); $bmp.Save($Foto, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    $script:E = @{ final = 'cancelada' }; $form.Close(); exit 0
}

$reloj = New-Object System.Windows.Forms.Timer; $reloj.Interval = 50
$reloj.add_Tick({
    $script:fase++
    if ($script:fase % 12 -eq 1) { try { Actualizar-Estado } catch { } }
    if (-not $script:E.final) { $lienzo.Invalidate() }
    if ($script:E.final -eq 'cancelada') { $form.Close() }
    if ($script:E.final -and $script:oculta -ne [IntPtr]::Zero -and $script:fase % 12 -eq 7) { try { Ocultar-Consola $script:E.guardian } catch { } }
})
$form.add_HandleCreated({ $on = 1; try { [void]$api::DwmSetWindowAttribute($form.Handle, 20, [ref]$on, 4) } catch { } })
# quien la lanza puede pedir arranque oculto (para no abrir una consola): la ventana se muestra de forma explicita
$form.add_Shown({ [void]$api::ShowWindow($form.Handle, 1); [void]$api::ShowWindow($form.Handle, 5); $form.TopMost = $true; $form.Activate(); [void]$api::SetForegroundWindow($form.Handle) })
try { Actualizar-Estado } catch { }
$reloj.Start()
[System.Windows.Forms.Application]::Run($form)
$reloj.Stop()
exit 0
