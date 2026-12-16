[CmdletBinding()]
param()

$ErrorActionPreference = 'Continue'
$results = [System.Collections.Generic.List[object]]::new()

function Add-Result([string]$Name, [string]$Status, [string]$Version, [string]$Notes) {
    $results.Add([pscustomobject]@{
        Componente = $Name
        Estado = $Status
        Version = $Version
        Notas = $Notes
    })
}

function Get-Version([string]$Command, [string[]]$Arguments) {
    try {
        $cmd = Get-Command $Command -ErrorAction Stop
        $output = & $cmd.Source @Arguments 2>&1 | Select-Object -First 2
        return (($output | ForEach-Object { "$_" }) -join ' ').Trim()
    } catch {
        return $null
    }
}

$os = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue
if ($os) {
    Add-Result 'Windows' 'OK' "$($os.Caption) $($os.Version) (build $($os.BuildNumber))" 'Sistema detectado'
} else {
    Add-Result 'Windows' 'ERROR' '' 'No se pudo consultar el sistema'
}

$checks = @(
    @{Name='Git'; Command='git'; Args=@('--version')},
    @{Name='.NET SDK'; Command='dotnet'; Args=@('--list-sdks')},
    @{Name='Node.js'; Command='node'; Args=@('--version')},
    @{Name='npm'; Command='npm'; Args=@('--version')},
    @{Name='VS Code'; Command='code'; Args=@('--version')},
    @{Name='PostgreSQL cliente'; Command='psql'; Args=@('--version')}
)

foreach ($check in $checks) {
    $version = Get-Version $check.Command $check.Args
    if ($version) {
        $status = 'OK'
        $notes = ''
        if ($check.Name -eq '.NET SDK' -and $version -notmatch '(^|\s)10\.') {
            $status = 'REVISAR'
            $notes = 'No se aprecia un SDK 10.x en la salida; confirma la versión requerida.'
        }
        Add-Result $check.Name $status $version $notes
    } else {
        Add-Result $check.Name 'FALTA/NO EN PATH' '' "No se encontró el comando $($check.Command)"
    }
}

# Detección del servicio PostgreSQL; puede estar instalado aunque psql no esté en PATH.
try {
    $services = Get-Service -ErrorAction Stop | Where-Object { $_.Name -match 'postgres' -or $_.DisplayName -match 'postgres' }
    if ($services) {
        $desc = ($services | ForEach-Object { "$($_.Name): $($_.Status)" }) -join '; '
        Add-Result 'Servicio PostgreSQL' 'DETECTADO' $desc 'Verifica que el servicio correcto esté iniciado.'
    } else {
        Add-Result 'Servicio PostgreSQL' 'NO DETECTADO' '' 'Puede no estar instalado como servicio o usar otro nombre.'
    }
} catch {
    Add-Result 'Servicio PostgreSQL' 'NO VERIFICADO' '' $_.Exception.Message
}

# EF Core CLI
$ef = Get-Version 'dotnet-ef' @('--version')
if (-not $ef) {
    $ef = Get-Version 'dotnet' @('ef', '--version')
}
if ($ef) {
    Add-Result 'EF Core CLI' 'DETECTADO' $ef 'La versión debe ser compatible con el paquete Microsoft.EntityFrameworkCore.Design del proyecto.'
} else {
    Add-Result 'EF Core CLI' 'NO INSTALADO/NO DETECTADO' '' 'Se instalará cuando el proyecto fije su versión de EF Core.'
}

# Contexto del repositorio Git, si el script se ejecuta dentro de uno.
$gitRoot = $null
try { $gitRoot = (& git rev-parse --show-toplevel 2>$null | Select-Object -First 1) } catch {}
if ($gitRoot) {
    Add-Result 'Repositorio Git' 'OK' $gitRoot 'Se ha detectado un repositorio en el directorio actual.'
} else {
    Add-Result 'Repositorio Git' 'NO DETECTADO' '' 'Ejecuta este verificador dentro del directorio del proyecto para comprobarlo.'
}

$results | Format-Table -Wrap -AutoSize

$reportDir = Join-Path $PSScriptRoot '..\reports'
New-Item -ItemType Directory -Path $reportDir -Force | Out-Null
$timestamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$reportPath = Join-Path $reportDir "environment-check-$timestamp.txt"
@(
    "Informe de entorno de desarrollo TFG"
    "Fecha: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')"
    "Equipo: $env:COMPUTERNAME"
    "Usuario: $env:USERNAME"
    ""
    ($results | Format-Table -Wrap -AutoSize | Out-String)
) | Set-Content -Path $reportPath -Encoding UTF8

Write-Host "`nInforme guardado en: $reportPath" -ForegroundColor Green
Write-Host "Este informe comprueba presencia y versiones; no garantiza por sí solo compatibilidad ni funcionamiento de la aplicación."
