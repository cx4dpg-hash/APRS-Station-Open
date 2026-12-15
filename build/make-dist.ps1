# Genera la distribucion Windows x64 de APRS Station 2.0 en dist\:
#   dist\AprsStation-2.0-win-x64\      carpeta lista para ejecutar (sin SDK, sin consola, sin rutas del repositorio ni de produccion)
#   dist\AprsStation-2.0-win-x64.zip   la misma carpeta comprimida (version portable)
#   dist\AprsStation-2.0-Setup.exe     instalador (IExpress + install.ps1)
# .NET: el SDK aislado del proyecto no tiene los paquetes de runtime autocontenido (no hay fuentes NuGet), asi que se usa el mecanismo oficial «AppHostRelativeDotNet»: los ejecutables
# buscan el .NET 10 en la subcarpeta runtime\ que se copia desde el propio .NET 10 aislado (host + Microsoft.NETCore.App + Microsoft.WindowsDesktop.App). No hace falta .NET instalado.
[CmdletBinding()]
# VERSION: no se escribe aqui. La fuente unica es Directory.Build.props (VersionPrefix + VersionSuffix); este script solo pone el identificador de la compilacion (commit y «-dirty» si el arbol
# tiene cambios sin confirmar) y, tras publicar, LEE la version del propio AprsStation.exe y la usa para el instalador, el registro de desinstalacion y dist\VERSION.txt.
param([switch]$SkipInstaller)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
. (Join-Path $PSScriptRoot 'prepare.ps1') -VerifyOnly
function Remove-BuildTree([string]$path) {
    $full = [IO.Path]::GetFullPath($path)
    if (-not $full.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Limpieza fuera del repositorio rechazada.' }
    if (Test-Path -LiteralPath $full) { Remove-Item -LiteralPath $full -Recurse -Force }
}
$dotnet = Join-Path $root '.dotnet\dotnet.exe'
$dist = Join-Path $root 'dist'
$name = 'AprsStation-2.0-win-x64'
$stage = Join-Path $dist $name
function Step($t) { Write-Host "== $t" -ForegroundColor Cyan }
$rev = ''
try { $rev = (& git -C $root rev-parse --short=10 HEAD 2>$null); if ($LASTEXITCODE -ne 0) { $rev = '' } } catch { $rev = '' }
if ($rev) { $dirty = @(& git -C $root status --porcelain 2>$null | Where-Object { $_ -notmatch '^\?\? dist/' }); if ($dirty.Count -gt 0) { $rev += '-dirty' } }
function Pub([string]$proj, [string]$out, [string]$rel) {
    # el apphost con la ruta relativa al runtime se reutiliza de obj\ si ya existe (aunque la ruta pedida cambie): se borra para que se regenere con el valor de ESTA publicacion
    foreach ($d in 'obj', 'bin') { $dir = Join-Path $root "$proj\$d"; if (Test-Path $dir) { Remove-BuildTree $dir } }        # salida de compilacion del propio proyecto (regenerable): sin apphost reutilizado
    $extra = @(); if ($rev) { $extra += "-p:SourceRevisionId=$rev" }          # identificador de la compilacion tras «+» en la version informativa
    & $dotnet publish (Join-Path $root $proj) -c Release -o $out "-p:AppHostRelativeDotNet=$rel" "-p:DebugType=none" @extra -nologo -v:q
    if ($LASTEXITCODE -ne 0) { throw "Fallo la publicacion de $proj" }
}

Step 'Limpieza'
if (Test-Path $dist) { Remove-BuildTree $dist }
New-Item -ItemType Directory -Force -Path $stage | Out-Null

Step 'Publicacion: aplicacion grafica, puente ASIO y consola de diagnostico'
Pub 'src\AprsStation.App' $stage 'runtime'                                         # su destino de compilacion es la carpeta de salida: su CopyBridge deja ahi un puente con otra ruta de runtime...
Remove-Item (Join-Path $stage 'bridge') -Recurse -Force -ErrorAction SilentlyContinue                           # publicar sobre archivos de igual tamano y fecha no los reemplaza: se parte de cero
Pub 'src\AprsStation.Bridge' (Join-Path $stage 'bridge') '..\runtime'              # ...que estas publicaciones (posteriores) sobrescriben con la correcta
Pub 'src\AprsStation.Host' (Join-Path $stage 'diagnostico') '..\runtime'
function HasText([string]$file, [string]$text) { $b = [IO.File]::ReadAllBytes($file); return ([Text.Encoding]::GetEncoding(28591).GetString($b)).Contains($text) }
if (-not (HasText (Join-Path $stage 'bridge\AprsStation.Bridge.exe') '..\runtime')) { throw 'El puente no quedo configurado para usar ..\runtime.' }
if (-not (HasText (Join-Path $stage 'diagnostico\AprsStation.Host.exe') '..\runtime')) { throw 'La consola no quedo configurada para usar ..\runtime.' }
Get-ChildItem $stage -File | Where-Object { $_.Name -like 'AprsStation.Bridge.*' -or $_.Name -in @('AprsStation.AudioSetup.exe', 'AprsStation.AudioSetup.runtimeconfig.json', 'AprsStation.AudioSetup.deps.json') } | Remove-Item -Force      # restos de proyectos referenciados (la biblioteca AudioSetup.dll SI se usa)
Remove-Item (Join-Path $stage 'diagnostico\bridge') -Recurse -Force -ErrorAction SilentlyContinue                                                        # la consola usa el puente de ..\bridge

Step 'Version (leida del binario; fuente unica: Directory.Build.props)'
$Version = (Get-Item (Join-Path $stage 'AprsStation.exe')).VersionInfo.ProductVersion
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?\+[0-9A-Za-z.-]+$') { throw "La version del binario no lleva identificador de compilacion: '$Version'" }
$news = Get-Content (Join-Path $root 'src\AprsStation.Core\Release\novedades.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($news.versions[0].version -ne ($Version -split '\+')[0]) { throw "novedades.json no describe la version que se empaqueta ($Version)." }
foreach ($f in 'bridge\AprsStation.Bridge.exe', 'diagnostico\AprsStation.Host.exe') {
    $v = (Get-Item (Join-Path $stage $f)).VersionInfo.ProductVersion
    if ($v -ne $Version) { throw "Version distinta entre AprsStation.exe ($Version) y $f ($v)." }
}
Write-Host "   version: $Version"
Set-Content -Path (Join-Path $dist 'VERSION.txt') -Value $Version -Encoding ASCII

Step 'Runtime .NET 10 (host, Microsoft.NETCore.App y Microsoft.WindowsDesktop.App)'
$sdkRoot = Join-Path $root '.dotnet'
$rt = Join-Path $stage 'runtime'
$ver = (Get-Content (Join-Path $PSScriptRoot 'dependencies.json') -Raw | ConvertFrom-Json).sdk.runtime
foreach ($rel in @("host\fxr\$ver", "shared\Microsoft.NETCore.App\$ver", "shared\Microsoft.WindowsDesktop.App\$ver")) {
    New-Item -ItemType Directory -Force -Path (Join-Path $rt $rel) | Out-Null
    Copy-Item (Join-Path $sdkRoot "$rel\*") (Join-Path $rt $rel) -Recurse -Force
}

Step 'Dire Wolf y licencias'
Copy-Item (Join-Path $root 'vendor\direwolf') (Join-Path $stage 'direwolf') -Recurse -Force
$lic = Join-Path $stage 'licenses'; New-Item -ItemType Directory -Force -Path $lic | Out-Null
Copy-Item (Join-Path $root 'lib\naudio\LICENSE-NAudio.txt') $lic
Copy-Item (Join-Path $root 'lib\purehdf\README.md') (Join-Path $lic 'LICENSE-PureHDF.md')
Copy-Item (Join-Path $sdkRoot 'LICENSE.txt') (Join-Path $lic 'LICENSE-dotnet.txt')
Copy-Item (Join-Path $sdkRoot 'ThirdPartyNotices.txt') (Join-Path $lic 'ThirdPartyNotices-dotnet.txt')
Copy-Item (Join-Path $root 'vendor\direwolf\LICENSE-DireWolf.txt') $lic
Copy-Item (Join-Path $root 'lib\webview2\LICENSE.txt') (Join-Path $lic 'LICENSE-WebView2.txt')
Copy-Item (Join-Path $root 'lib\webview2\NOTICE.txt') (Join-Path $lic 'NOTICE-WebView2.txt')
Copy-Item (Join-Path $root 'src\AprsStation.App\viewer3d\cesium\LICENSE.md') (Join-Path $lic 'LICENSE-CesiumJS.md')
New-Item -ItemType Directory -Force -Path (Join-Path $lic 'aprs-symbols') | Out-Null
foreach ($f in 'COPYRIGHT.md','CREDITOS.md','README-upstream.md') { Copy-Item (Join-Path $root "assets\aprs-symbols\$f") (Join-Path $lic 'aprs-symbols') }
Copy-Item (Join-Path $root 'build\installer\NOTICE.txt') (Join-Path $stage 'NOTICE.txt')
Copy-Item (Join-Path $root 'build\installer\uninstall.ps1') (Join-Path $stage 'uninstall.ps1')
$upd = Join-Path $stage 'updater'; New-Item -ItemType Directory -Force -Path $upd | Out-Null      # actualizador local: lo usa «Comprobar actualizaciones» para instalar con respaldo y reversion
foreach ($f in 'actualizar.ps1','stop_app.ps1','run_setup2.ps1','progreso.ps1') { Copy-Item (Join-Path $root "tools\instalacion\$f") $upd }
Copy-Item (Join-Path $root 'assets\aprs-station.ico') (Join-Path $upd 'progreso.ico')

Step 'Comprobaciones de contenido'
$need = @('AprsStation.exe', 'AprsStation.dll', 'AprsStation.Runtime.dll', 'AprsStation.Core.dll', 'AprsStation.AudioSetup.dll', 'NAudio.Asio.dll', 'NAudio.Core.dll', 'PureHDF.dll', 'viewer3d\weather.js', 'licenses\LICENSE-PureHDF.md','bridge\AprsStation.Bridge.exe', 'bridge\AprsStation.Bridge.dll', 'bridge\NAudio.Asio.dll',
          'direwolf\direwolf.exe', 'direwolf\gen_packets.exe', 'direwolf\symbols-new.txt', 'diagnostico\AprsStation.Host.exe', "runtime\host\fxr\$ver\hostfxr.dll", "runtime\shared\Microsoft.NETCore.App\$ver\hostpolicy.dll",
          "runtime\shared\Microsoft.WindowsDesktop.App\$ver\System.Windows.Forms.dll", 'licenses\LICENSE-NAudio.txt', 'licenses\LICENSE-DireWolf.txt', 'licenses\LICENSE-WebView2.txt', 'licenses\NOTICE-WebView2.txt', 'licenses\LICENSE-CesiumJS.md', 'direwolf\direwolf-1.8.1-src.tar.gz', 'licenses\aprs-symbols\COPYRIGHT.md', 'updater\actualizar.ps1', 'updater\stop_app.ps1', 'updater\run_setup2.ps1', 'updater\progreso.ps1', 'NOTICE.txt', 'uninstall.ps1')
$missing = $need | Where-Object { -not (Test-Path (Join-Path $stage $_)) }
if ($missing) { throw ('Faltan archivos en la distribucion: ' + ($missing -join ', ')) }
$bytes = (Get-ChildItem $stage -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("Carpeta: {0:N1} MB, {1} archivos" -f ($bytes / 1MB), (Get-ChildItem $stage -Recurse -File).Count)

Step 'ZIP portable'
$zip = Join-Path $dist "$name.zip"
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal
Write-Host ("ZIP: {0:N1} MB" -f ((Get-Item $zip).Length / 1MB))
if ($SkipInstaller) { return }

Step 'Instalador (IExpress)'
# IExpress falla con rutas que contienen espacios: se arma en una carpeta temporal y se usan rutas cortas (8.3).
$tmp = Join-Path $env:TEMP ('aprs1ix' + [guid]::NewGuid().ToString('N').Substring(0, 8))
$pk = Join-Path $tmp 'pack'; New-Item -ItemType Directory -Force -Path $pk | Out-Null
Copy-Item $zip (Join-Path $pk 'payload.zip'); Copy-Item (Join-Path $root 'build\installer\install.ps1') (Join-Path $pk 'install.ps1')
$short = (New-Object -ComObject Scripting.FileSystemObject).GetFolder($tmp).ShortPath
if ($short -match ' ') { throw 'IExpress requiere rutas cortas 8.3; use un checkout con ruta corta sin espacios.' }
$setup = Join-Path $dist 'AprsStation-2.0-Setup.exe'
$sed = @"
[Version]
Class=IEXPRESS
SEDVersion=3
[Options]
PackagePurpose=InstallApp
ShowInstallProgramWindow=0
HideExtractAnimation=1
UseLongFileName=1
InsideCompressed=0
CAB_FixedSize=0
CAB_ResvCodeSigning=0
RebootMode=N
InstallPrompt=
DisplayLicense=
FinishMessage=
TargetName=$short\Setup.exe
FriendlyName=APRS Station 2.0 - Instalador
AppLaunched=powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File install.ps1 -Version $Version
PostInstallCmd=<None>
AdminQuietInstCmd=
UserQuietInstCmd=
SourceFiles=SourceFiles
[SourceFiles]
SourceFiles0=$short\pack\
[SourceFiles0]
%FILE0%=
%FILE1%=
[Strings]
FILE0="payload.zip"
FILE1="install.ps1"
"@
$sedPath = Join-Path $tmp 'setup.sed'; Set-Content -Path $sedPath -Value $sed -Encoding ASCII
$sedShort = Join-Path $short 'setup.sed'
$p = Start-Process -FilePath "$env:SystemRoot\System32\iexpress.exe" -ArgumentList '/N', '/Q', $sedShort -PassThru -WindowStyle Hidden
if (-not $p.WaitForExit(600000)) { $p.Kill(); throw 'IExpress no termino a tiempo.' }
$built = Join-Path $tmp 'Setup.exe'
if (-not (Test-Path $built)) { throw 'IExpress no genero el instalador.' }
Move-Item $built $setup -Force; Copy-Item $sedPath (Join-Path $dist 'setup.sed.txt'); Remove-Item $tmp -Recurse -Force
Write-Host ("Instalador: {0:N1} MB -> {1}" -f ((Get-Item $setup).Length / 1MB), $setup)

if ($p.ExitCode -ne 0) { throw "IExpress termino con error $($p.ExitCode)" }
Get-FileHash -LiteralPath $zip,$setup -Algorithm SHA256 | ForEach-Object { '{0}  {1}' -f $_.Hash.ToLowerInvariant(),(Split-Path -Leaf $_.Path) } | Set-Content -LiteralPath (Join-Path $dist 'SHA256SUMS.txt') -Encoding ASCII
