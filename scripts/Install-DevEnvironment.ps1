[CmdletBinding()]
param(
    [switch]$IncludeVSCode,
    [switch]$IncludePostgreSQL,
    [switch]$IncludeNode,
    [switch]$IncludeDotNet,
    [switch]$IncludeGit,
    [switch]$All,
    [switch]$WhatIf
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

if ($All) {
    $IncludeVSCode = $true
    $IncludePostgreSQL = $true
    $IncludeNode = $true
    $IncludeDotNet = $true
    $IncludeGit = $true
}

function Write-Step([string]$Message) {
    Write-Host "`n==> $Message" -ForegroundColor Cyan
}

function Test-Command([string]$Name) {
    return [bool](Get-Command $Name -ErrorAction SilentlyContinue)
}

Write-Step "Comprobación del sistema"
$os = Get-CimInstance Win32_OperatingSystem
Write-Host "Sistema: $($os.Caption) | versión $($os.Version) | compilación $($os.BuildNumber)"
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
    throw "Este script solo está diseñado para Windows."
}
if (-not (Test-Command 'winget')) {
    throw "No se encuentra winget. Instala/actualiza 'App Installer' desde Microsoft Store y vuelve a ejecutar."
}
$wingetVersion = (& winget --version 2>$null | Select-Object -First 1)
Write-Host "winget: $wingetVersion"

$admin = ([Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
Write-Host "Sesión elevada como administrador: $admin"
if (-not $admin) {
    Write-Host "No estás en una consola elevada. Algunas instalaciones pueden pedir autorización o fallar; el script no se autoeleva." -ForegroundColor Yellow
}

$packages = @()
if ($IncludeGit)      { $packages += @{Id='Git.Git'; Name='Git for Windows'} }
if ($IncludeVSCode)   { $packages += @{Id='Microsoft.VisualStudioCode'; Name='Visual Studio Code'} }
if ($IncludeDotNet)   { $packages += @{Id='Microsoft.DotNet.SDK.10'; Name='.NET 10 SDK'} }
if ($IncludeNode)     { $packages += @{Id='OpenJS.NodeJS.LTS'; Name='Node.js LTS (incluye npm)'} }
if ($IncludePostgreSQL) { $packages += @{Id='PostgreSQL.PostgreSQL'; Name='PostgreSQL (paquete winget)'} }

if ($packages.Count -eq 0) {
    Write-Host "`nNo se ha seleccionado ningún componente para instalar."
    Write-Host "Ejemplo: .\Install-DevEnvironment.ps1 -All"
    Write-Host "O selecciona componentes, por ejemplo: .\Install-DevEnvironment.ps1 -IncludeGit -IncludeDotNet"
    exit 0
}

Write-Step "Plan de instalación"
$packages | ForEach-Object { Write-Host ("{0} [{1}]" -f $_.Name, $_.Id) }
Write-Host "`nSe utilizará winget. Los identificadores y versiones del catálogo pueden cambiar."
Write-Host "PostgreSQL puede requerir pasos interactivos y configuración manual de contraseña/servicio."

if ($WhatIf) {
    Write-Host "`nModo WhatIf: no se ha instalado ni modificado nada." -ForegroundColor Yellow
    exit 0
}

$failed = @()
foreach ($pkg in $packages) {
    Write-Step "Instalando $($pkg.Name)"
    try {
        & winget install --id $pkg.Id --exact --source winget --accept-source-agreements --accept-package-agreements
        if ($LASTEXITCODE -ne 0) {
            throw "winget terminó con código $LASTEXITCODE"
        }
        Write-Host "Solicitud de instalación completada: $($pkg.Name)" -ForegroundColor Green
    } catch {
        $failed += [pscustomobject]@{Name=$pkg.Name; Id=$pkg.Id; Error=$_.Exception.Message}
        Write-Host "No se pudo completar $($pkg.Name): $($_.Exception.Message)" -ForegroundColor Red
    }
}

Write-Step "Resultado"
if ($failed.Count -eq 0) {
    Write-Host "winget no informó errores para los componentes seleccionados." -ForegroundColor Green
} else {
    $failed | Format-Table -AutoSize
    Write-Host "Revisa los errores y ejecuta después scripts\Test-DevEnvironment.ps1." -ForegroundColor Yellow
    exit 1
}
Write-Host "Cierra y vuelve a abrir la terminal antes de verificar, para actualizar PATH."
