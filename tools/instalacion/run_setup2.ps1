[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Setup,
    [Parameter(Mandatory)][string]$Destination,
    [ValidateRange(1, 3600)][int]$MaxSeconds = 240
)
# IExpress solo desempaqueta el Setup verificado. /C sin comando no ejecuta el instalador.
$ErrorActionPreference = 'Stop'
$arguments = '/Q /C /T:"{0}"' -f $Destination
$process = Start-Process -FilePath $Setup -ArgumentList $arguments -PassThru
try {
    if (-not $process.WaitForExit($MaxSeconds * 1000)) {
        $process.Kill()
        throw "IExpress no termino de extraer el paquete en $MaxSeconds s"
    }
    if ($process.ExitCode -ne 0) { throw "IExpress no pudo extraer el paquete (codigo $($process.ExitCode))" }
}
finally { $process.Dispose() }

foreach ($name in 'install.ps1', 'payload.zip') {
    if (-not (Test-Path -LiteralPath (Join-Path $Destination $name) -PathType Leaf)) {
        throw "el paquete de IExpress no contiene $name"
    }
}
