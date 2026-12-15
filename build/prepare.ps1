[CmdletBinding()]
param([switch]$VerifyOnly)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$deps = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'dependencies.json') -Raw | ConvertFrom-Json
$sdkRoot = Join-Path $root '.dotnet'
$dotnet = Join-Path $sdkRoot 'dotnet.exe'
foreach ($entry in $deps.files) {
    $file = Join-Path $root $entry.path
    if (-not (Test-Path -LiteralPath $file) -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $entry.sha256) { throw "Dependencia ausente o alterada: $($entry.path)" }
}
if (-not (Test-Path -LiteralPath $dotnet)) {
    if ($VerifyOnly) { throw 'Falta el SDK local. Ejecute build\prepare.ps1 sin -VerifyOnly.' }
    if ((Test-Path -LiteralPath $sdkRoot) -and (Get-ChildItem -LiteralPath $sdkRoot -Force | Select-Object -First 1)) { throw '.dotnet no esta vacio; no se sobrescribe.' }
    $cache = Join-Path $root '.cache'; New-Item -ItemType Directory -Path $cache -Force | Out-Null
    $archive = Join-Path $cache ('dotnet-sdk-' + $deps.sdk.version + '-win-x64.zip')
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -Uri $deps.sdk.url -OutFile $archive -UseBasicParsing
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA512).Hash -ne $deps.sdk.sha512) { throw 'SHA-512 del SDK incorrecto. No se extrae.' }
    Expand-Archive -LiteralPath $archive -DestinationPath $sdkRoot
}
$env:DOTNET_ROOT = $sdkRoot
$env:DOTNET_CLI_HOME = Join-Path $root '.dotnet-home'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$env:DOTNET_MULTILEVEL_LOOKUP = '0'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
$env:MSBUILDDISABLENODEREUSE = '1'
$env:NUGET_PACKAGES = Join-Path $root '.nuget\packages'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $root '.nuget\http-cache'
$tempRoot = Join-Path $root '.tmp'; New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null
$env:TEMP = $tempRoot; $env:TMP = $tempRoot
$version = (& $dotnet --version).Trim()
if ($LASTEXITCODE -ne 0 -or $version -ne $deps.sdk.version) { throw "SDK incorrecto: $version" }
foreach ($family in 'Microsoft.NETCore.App','Microsoft.WindowsDesktop.App') {
    if (-not (Test-Path -LiteralPath (Join-Path $sdkRoot ("shared\$family\" + $deps.sdk.runtime)))) { throw "Falta runtime $family $($deps.sdk.runtime)" }
}
Write-Host "Dependencias verificadas; SDK $version local. No se instala nada en Windows."
