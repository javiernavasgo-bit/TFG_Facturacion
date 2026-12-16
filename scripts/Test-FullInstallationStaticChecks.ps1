[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$path = Join-Path $PSScriptRoot 'Test-FullInstallationInNativePostgres.ps1'
$parseErrors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($path, [ref]$null, [ref]$parseErrors)
if ($parseErrors) { throw 'El lanzador no supera el parser de PowerShell.' }

# Solo se evalúan funciones puras, con una fuente de listeners en memoria.
$allowed = @('Assert-OwnedListener','Get-MigratorSessions','Get-MigrationEvidence','Assert-NoDdlAfterInterruption',
    'Find-OwnedParent','Release-SessionBlocker','Assert-OwnedProcessesExited','Get-TlsCleanupClassification')
foreach ($name in $allowed) {
    $definition = $ast.FindAll({ param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst]
    }, $false) | Where-Object Name -eq $name
    if (@($definition).Count -ne 1) { throw "No se encontró una única función $name." }
    . ([scriptblock]::Create($definition.Extent.Text))
}
function Get-Listeners { $script:fakeListeners }
function Expect-Rejection([scriptblock] $Action) {
    $rejected = $false
    try { & $Action } catch { $rejected = $true }
    if (-not $rejected) { throw 'Una entrada insegura fue aceptada.' }
    $script:checks++
}
$script:checks = 0

$script:fakeListeners = @([pscustomobject]@{ LocalAddress = '127.0.0.1'; LocalPort = 50890; OwningProcess = 123 })
Assert-OwnedListener 50890 123
$script:checks++
Expect-Rejection { Assert-OwnedListener 5432 123 }
Expect-Rejection { Assert-OwnedListener 55432 123 }
Expect-Rejection { Assert-OwnedListener 0 123 }
Expect-Rejection { Assert-OwnedListener 65536 123 }
Expect-Rejection { Assert-OwnedListener 50890 124 }
$script:fakeListeners[0].LocalAddress = '0.0.0.0'
Expect-Rejection { Assert-OwnedListener 50890 123 }
$script:fakeListeners[0].LocalAddress = '127.0.0.1'
$script:fakeListeners += [pscustomobject]@{ LocalAddress = '127.0.0.1'; LocalPort = 50891; OwningProcess = 123 }
Expect-Rejection { Assert-OwnedListener 50890 123 }

$prefix = '|abc.123|tfg_migrator|tfg_facturacion|TFG.Migrator isolated-installation preflight] '
$oneSession = '[123' + $prefix + 'LOG: execute: SELECT current_database();' + "`n" +
    '[123' + $prefix + 'LOG: execute: CREATE TABLE test();'
if ((Get-MigrationEvidence $oneSession -RequireDdl) -cne '123') { throw 'No se reconoció la sesión válida.' }
$script:checks++
Expect-Rejection { Get-MigrationEvidence '' }
Expect-Rejection { Get-MigrationEvidence ('[123' + $prefix + 'LOG: SELECT current_database();') -RequireDdl }
Expect-Rejection { Get-MigrationEvidence ($oneSession + "`n" + '[124' + $prefix + 'LOG: SELECT 1;') }

$administrative = '[125|def.125|tfg_migrator|postgres|otra-aplicacion] LOG: connection authorized: user=tfg_migrator database=postgres'
if (@(Get-MigratorSessions $administrative).Count -ne 1) { throw 'No se observó la conexión administrativa.' }
$script:checks++
Expect-Rejection { Get-MigrationEvidence ($oneSession + "`n" + $administrative) }
Expect-Rejection { Get-MigrationEvidence ($oneSession + "`n" + '[123|def.126|tfg_migrator|otra-base|] LOG: SELECT 1;') }
Expect-Rejection { Release-SessionBlocker $false $null 'no-se-utiliza' }
Expect-Rejection { Assert-NoDdlAfterInterruption $oneSession 'marcador-ausente' }
$interrupted = $oneSession + "`n" + 'TFG-SESSION-INTERRUPTED 123'
Assert-NoDdlAfterInterruption $interrupted 'TFG-SESSION-INTERRUPTED 123'
$script:checks++
Expect-Rejection {
    Assert-NoDdlAfterInterruption ($interrupted + "`n" + '[123' + $prefix + 'LOG: execute <unnamed>: ALTER TABLE test ADD c int;') 'TFG-SESSION-INTERRUPTED 123'
}

$created = [datetime]'2026-11-18T12:00:00'
$ownedProcesses = @{
    root = [pscustomobject]@{ ProcessId=100; CreationDate=$created; ExitedAt=$null }
}
$processSnapshot = @()
$descendant = [pscustomobject]@{ ProcessId=200; ParentProcessId=100; CreationDate=$created.AddSeconds(1) }
if (@(Find-OwnedParent $descendant).Count -ne 1) { throw 'No se reconoció el descendiente sin runId.' }
$script:checks++
$descendant.ParentProcessId = 101
if (@(Find-OwnedParent $descendant).Count) { throw 'Se atribuyó un proceso ajeno a la ejecución.' }
$script:checks++
$descendant.ParentProcessId = 100
$ownedProcesses.root.ExitedAt = $created.AddMilliseconds(500)
if (@(Find-OwnedParent $descendant).Count) { throw 'Se aceptó un descendiente posterior al fin del padre.' }
$script:checks++
$ownedProcesses.root.ExitedAt = $null
$processSnapshot = @([pscustomobject]@{ ProcessId=100; CreationDate=$created.AddMilliseconds(500) })
if (@(Find-OwnedParent $descendant).Count) { throw 'Se aceptó un PID de padre reutilizado.' }
$script:checks++

# La limpieza se prueba con inventarios simulados, sin consultar procesos de Windows.
# Solo se usa como etiqueta del diagnóstico; esta ruta única no se crea ni se consulta.
$runDirectory = Join-Path ([IO.Path]::GetTempPath()) ('tfg-static-memory-' + [Guid]::NewGuid().ToString('N'))
function Update-OwnedProcesses { }
$ownedProcesses = @{}
$processSnapshot = @()
$processTrackingUncertain = $true
$unregisteredChildren = 0
Expect-Rejection { Assert-OwnedProcessesExited }
$processTrackingUncertain = $false
$unregisteredChildren = 1
Expect-Rejection { Assert-OwnedProcessesExited }
$unregisteredChildren = 0
$ownedProcesses.live = [pscustomobject]@{ ProcessId=100; CreationDate=$created; ExitedAt=$null }
Expect-Rejection { Assert-OwnedProcessesExited }
$ownedProcesses = @{}
$executionStarted = $created
$processSnapshot = @([pscustomobject]@{ ProcessId=300; ParentProcessId=400; CreationDate=$created; Name='postgres.exe' })
Expect-Rejection { Assert-OwnedProcessesExited }
$processSnapshot = @()
$script:fakeListeners = @()
Assert-OwnedProcessesExited
$script:checks++

# TLS-01 clasifica evidencias; estas simulaciones no abren certificados ni contenedores.
$tlsCases = @(
    @{ Name='Presencia previa y ausencia posterior'; Validated=$true; MetadataStatus='Identified'; Before='PRESENT'; After='ABSENT'; Closed=$true; Expected='ELIMINACION ACREDITADA' }
    @{ Name='Contenedor persistente'; Validated=$true; MetadataStatus='Identified'; Before='PRESENT'; After='PRESENT'; Closed=$true; Expected='TODAVIA PRESENTE' }
    @{ Name='Metadatos no identificables'; Validated=$true; MetadataStatus='Unidentifiable'; Before='UNIDENTIFIABLE'; After='INCONCLUSIVE'; Closed=$true; Expected='NO IDENTIFICABLE' }
    @{ Name='Metadatos sin validar'; Validated=$false; MetadataStatus='Identified'; Before='PRESENT'; After='ABSENT'; Closed=$true; Expected='NO CONCLUYENTE' }
    @{ Name='Cierre sin acreditar'; Validated=$true; MetadataStatus='Identified'; Before='PRESENT'; After='ABSENT'; Closed=$false; Expected='NO CONCLUYENTE' }
    @{ Name='Ausencia sin presencia previa'; Validated=$true; MetadataStatus='Identified'; Before='ABSENT'; After='ABSENT'; Closed=$true; Expected='NO CONCLUYENTE' }
    @{ Name='Consulta previa ambigua'; Validated=$true; MetadataStatus='Identified'; Before='INCONCLUSIVE'; After='ABSENT'; Closed=$true; Expected='NO CONCLUYENTE' }
    @{ Name='Consulta posterior ambigua'; Validated=$true; MetadataStatus='Identified'; Before='PRESENT'; After='INCONCLUSIVE'; Closed=$true; Expected='NO CONCLUYENTE' }
    @{ Name='Consulta posterior no identificable'; Validated=$true; MetadataStatus='Identified'; Before='PRESENT'; After='UNIDENTIFIABLE'; Closed=$true; Expected='NO CONCLUYENTE' }
    @{ Name='Estado posterior desconocido'; Validated=$true; MetadataStatus='Identified'; Before='PRESENT'; After='UNKNOWN'; Closed=$true; Expected='NO CONCLUYENTE' }
    @{ Name='Estado previo desconocido'; Validated=$true; MetadataStatus='Identified'; Before='UNKNOWN'; After='ABSENT'; Closed=$true; Expected='NO CONCLUYENTE' }
    @{ Name='Estado previo ausente'; Validated=$true; MetadataStatus='Identified'; Before=''; After='ABSENT'; Closed=$true; Expected='NO CONCLUYENTE' }
    @{ Name='Estado posterior ausente'; Validated=$true; MetadataStatus='Identified'; Before='PRESENT'; After=''; Closed=$true; Expected='NO CONCLUYENTE' }
    @{ Name='Estados incompatibles con metadatos no identificables'; Validated=$true; MetadataStatus='Unidentifiable'; Before='PRESENT'; After='ABSENT'; Closed=$true; Expected='NO IDENTIFICABLE' }
    @{ Name='No identificable sin validar'; Validated=$false; MetadataStatus='Unidentifiable'; Before='UNIDENTIFIABLE'; After='INCONCLUSIVE'; Closed=$true; Expected='NO CONCLUYENTE' }
    @{ Name='Presencia posterior con consulta previa ambigua'; Validated=$true; MetadataStatus='Identified'; Before='INCONCLUSIVE'; After='PRESENT'; Closed=$true; Expected='TODAVIA PRESENTE' }
    @{ Name='Presencia posterior sin cierre acreditado'; Validated=$true; MetadataStatus='Identified'; Before='PRESENT'; After='PRESENT'; Closed=$false; Expected='NO CONCLUYENTE' }
)
foreach ($case in $tlsCases) {
    $classification = Get-TlsCleanupClassification $case.Validated $case.MetadataStatus $case.Before $case.After $case.Closed
    if ($classification -cnotin @('ELIMINACION ACREDITADA','TODAVIA PRESENTE','NO IDENTIFICABLE','NO CONCLUYENTE') -or
        $classification -cne $case.Expected) {
        throw "Clasificación TLS incoherente: $($case.Name)."
    }
    $script:checks++
}

# Estas comprobaciones son de presencia estática. No prueban ACL, TLS ni consultas reales.
$source = $ast.Extent.Text
foreach ($required in @('Assert-RunDirectory','Get-Postmaster','Assert-Postmaster','Get-OwnedApi','Get-SqlGuard',
        'Assert-TreeWithoutLinks','Get-KeyInventory','migrate-isolated-installation','PGPASSWORD',
        '--disable-build-servers','-p:UseSharedCompilation=false','-nodeReuse:false','preserveResources',
        '$tlsClassification = Get-TlsCleanupClassification $tlsValidated $tlsMetadataStatus $tlsBefore.State $tlsAfter.State $apiClosed',
        '$tlsReportStatus = if ($tlsClassification -ceq ''ELIMINACION ACREDITADA'') { ''SUPERADO'' } else { $tlsClassification }',
        'Record ''Material TLS nativo'' $tlsReportStatus "Resultado=$tlsClassification;')) {
    if (-not $source.Contains($required)) { throw "Falta la protección $required." }
}
if (-not @($ast.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq 'VerifySessionLoss' }).Count -or
    $source -match 'pg_sleep\(20\)') { throw 'La interrupción debe ser opcional y su bloqueo no puede vencer a los 20 segundos.' }
$lossFunction = $ast.FindAll({ param($node)
    $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Invoke-SessionLossVerification'
}, $false)[0].Extent.Text
if ($lossFunction.IndexOf('pg_terminate_backend') -gt $lossFunction.IndexOf('Release-SessionBlocker $true') -or
    $source.IndexOf('    $complete = $true') -gt $source.LastIndexOf('        Invoke-SessionLossVerification')) {
    throw 'El bloqueo debe liberarse después de confirmar la interrupción, y la prueba después del flujo principal.'
}
if ($source -match '(?i)Stop-Service|Restart-Service|Stop-Process|robocopy|git\s+(add|commit|push)') {
    throw 'Se detectó una operación ajena al lanzador.'
}
$client = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'FullInstallation/Program.cs'))
foreach ($required in @('CookieContainer','AllowAutoRedirect = false','UseProxy = false',
        'FixedTimeEquals','EnumerateIPAddresses','RemoteCertificateChainErrors','X-CSRF-TOKEN',
        'GenerateConsoleCtrlEvent','AllocConsole')) {
    if (-not $client.Contains($required)) { throw "Falta el mecanismo $required del cliente." }
}
# El inventario actual y el prefijo tras retirar la última entrada deben evolucionar juntos.
if (-not $lossFunction.Contains('$historyBefore.Count -ne $expected.Count -or $expected.Count -ne 17') -or
    -not $lossFunction.Contains('$historyBefore[0..($historyBefore.Count - 2)]') -or
    -not $source.Contains('pendientes=17\.')) {
    throw 'La prueba de interrupción no conserva el inventario actual y su prefijo.'
}
"SUPERADO | Parser, $checks casos en memoria (incluidos $($tlsCases.Count) casos TLS) y comprobaciones estáticas. No se inició ningún proceso externo."
