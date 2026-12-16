[CmdletBinding()]
param(
    [switch] $ConfirmValidation,
    [switch] $StaticChecksOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Assert-SafePath([string] $Path) {
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    if ($full -notmatch '^[A-Za-z]:\\' -or $Path.TrimEnd('\') -ine $full -or
        ([IO.DriveInfo]::new([IO.Path]::GetPathRoot($full))).DriveType -ne 'Fixed') {
        throw 'La ruta no es absoluta, local y canónica.'
    }
    for ($part = $full; $part; $part = [IO.Path]::GetDirectoryName($part)) {
        if (Test-Path -LiteralPath $part) {
            if ((Get-Item -LiteralPath $part -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'La ruta contiene un punto de reanálisis.'
            }
        }
        if ($part -eq [IO.Path]::GetPathRoot($part)) { break }
    }
    $full
}

function Get-CampaignStatus([int] $Code, [bool] $Evidence, [bool] $Clean) {
    if (-not $Clean) { return 'NO CONCLUYENTE' }
    if ($Code -ne 0) { return 'FALLIDA' }
    if (-not $Evidence) { return 'NO CONCLUYENTE' }
    'SUPERADA'
}

function Test-RepositoryIdentity([string] $Root, [string] $TopLevel, [string] $Inside,
    [string] $Branch, [string] $Commit) {
    if ($Inside -cne 'true' -or $Commit -cnotmatch '^(?:[0-9a-f]{40}|[0-9a-f]{64})$' -or
        $Branch -match '[\r\n]' -or [string]::IsNullOrWhiteSpace($TopLevel)) { return $false }
    try {
        $expected = [IO.Path]::GetFullPath($Root.Replace('/','\')).TrimEnd('\')
        $actual = [IO.Path]::GetFullPath($TopLevel.Replace('/','\')).TrimEnd('\')
        [string]::Equals($expected,$actual,[StringComparison]::OrdinalIgnoreCase)
    }
    catch { $false }
}

function Test-InventoryUnchanged([Collections.IDictionary] $Before, [Collections.IDictionary] $After) {
    if ($Before.Count -ne $After.Count) { return $false }
    foreach ($name in $Before.Keys) {
        if (-not $After.Contains($name) -or $Before[$name] -cne $After[$name]) { return $false }
    }
    $true
}

function Test-ReferencesUnchanged([string] $BeforeCommit, [string] $AfterCommit,
    [string] $BeforeBranch, [string] $AfterBranch, [string[]] $BeforeRefs, [string[]] $AfterRefs) {
    $BeforeCommit -ceq $AfterCommit -and $BeforeBranch -ceq $AfterBranch -and
        ($BeforeRefs -join '|') -ceq ($AfterRefs -join '|')
}

function Test-ReportExclusion([int] $IgnoreCode, [int] $TrackedArtifacts) {
    $IgnoreCode -eq 0 -and $TrackedArtifacts -eq 0
}

function Test-RlsSummary([string] $Text, [int] $Expected) {
    $matches = [regex]::Matches($Text,
        'Ejecutadas: (\d+)\. Satisfactorias: (\d+)\. Fallidas: (\d+)\. Omitidas: (\d+)\.')
    if ($matches.Count -ne 1) { return $false }
    $m = $matches[0]
    ([int]$m.Groups[1].Value -eq $Expected -and [int]$m.Groups[2].Value -eq $Expected -and
        [int]$m.Groups[3].Value -eq 0 -and [int]$m.Groups[4].Value -eq 0)
}

function Test-IntegralSummary([string] $Text) {
    foreach ($phase in @('Requisitos','Compilación','Clúster','SQL 01','Preflight','Clúster incorrecto',
            'Migraciones','Segunda ejecución','SQL 02','HTTPS y autenticación','Data Protection',
            'Cierre ordenado de la API','Eliminación del PFX','Limpieza')) {
        $pattern = '(?m)^' + [regex]::Escape($phase) + ' \| SUPERADO \|'
        if ([regex]::Matches($Text, $pattern).Count -ne 1) { return $false }
    }
    # La clasificación TLS sigue separada del resultado funcional, sin atribuir una eliminación no acreditada.
    if ($Text -notmatch '(?m)^Pérdida de sesión \| NO EJECUTADO \|' -or
        [regex]::Matches($Text, '(?m)^Material TLS nativo \| (SUPERADO|TODAVIA PRESENTE|NO IDENTIFICABLE|NO CONCLUYENTE) \|').Count -ne 1) {
        return $false
    }
    $true
}

function Test-MigrationHistory([string] $Text, [string[]] $Expected) {
    $line = [regex]::Matches($Text, '(?m)^Migraciones \| SUPERADO \|[^\r\n]*')
    if ($line.Count -ne 1 -or $Expected.Count -ne 17) { return $false }
    $actual = @([regex]::Matches($line[0].Value, '\d{14}_[A-Za-z0-9]+') | ForEach-Object Value)
    ($actual -join '|') -ceq ($Expected -join '|')
}

function Test-TrxSummary([string] $Path, [int] $Expected) {
    $null = Assert-SafePath $Path
    $settings = [Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $reader = [Xml.XmlReader]::Create($Path,$settings)
    try { $xml = [Xml.XmlDocument]::new(); $xml.Load($reader) }
    finally { $reader.Dispose() }
    $ns = [Xml.XmlNamespaceManager]::new($xml.NameTable)
    $ns.AddNamespace('t','http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
    $c = $xml.SelectSingleNode('/t:TestRun/t:ResultSummary/t:Counters',$ns)
    $rows = @($xml.SelectNodes('/t:TestRun/t:Results/t:UnitTestResult',$ns))
    if (-not $c -or $rows.Count -ne $Expected -or @($rows | Where-Object outcome -cne 'Passed').Count) { return $false }
    foreach ($name in @('total','executed','passed','failed','notExecuted')) {
        $number = -1
        $wanted = if ($name -in @('failed','notExecuted')) { 0 } else { $Expected }
        if (-not [int]::TryParse($c.GetAttribute($name),[ref]$number) -or $number -ne $wanted) { return $false }
    }
    $true
}

function Invoke-GitRead([string[]] $Arguments) {
    # Git emite las rutas sin escapar en UTF-8, con independencia de la página de códigos de la consola.
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $script:git
    $gitArguments = @('-C',$script:root) + $Arguments
    if (@($gitArguments | Where-Object { $_.Contains('"') }).Count) { throw 'Argumento Git no admitido.' }
    $start.Arguments = ($gitArguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $start
    try {
        if (-not $process.Start()) { throw 'No se pudo consultar Git.' }
        $output = $process.StandardOutput.ReadToEndAsync()
        $errors = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw 'No se pudo consultar el repositorio local.' }
        $output.GetAwaiter().GetResult() -split '\r?\n' | Where-Object { $_ -ne '' }
        $null = $errors.GetAwaiter().GetResult()
    }
    finally { $process.Dispose() }
}

function Get-SourceInventory {
    $names = @(Invoke-GitRead @('-c','core.quotepath=false','ls-files')) +
        @(Invoke-GitRead @('-c','core.quotepath=false','ls-files','--others','--exclude-standard'))
    $inventory = [ordered]@{}
    foreach ($name in $names | Sort-Object -Unique) {
        if ($name -match '[\r\n"]|(^|/)\.\.(/|$)' -or [IO.Path]::IsPathRooted($name)) {
            throw 'El inventario contiene una ruta no admitida.'
        }
        $file = Assert-SafePath (Join-Path $script:root $name)
        if (-not $file.StartsWith($script:root + '\', [StringComparison]::OrdinalIgnoreCase) -or
            -not (Test-Path -LiteralPath $file -PathType Leaf)) { throw 'Archivo fuera del worktree o inexistente.' }
        $inventory[$name] = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    }
    $inventory
}

function Get-TemporaryDirectories {
    foreach ($parent in $script:temporaryParents) {
        foreach ($item in Get-ChildItem -LiteralPath $parent -Directory -Force -ErrorAction Stop) {
            if ($item.Name -cmatch '^tfg-(?:rls-native|migrator-preflight|install|pg-startup)-[a-f0-9]{32}$') {
                $item.FullName
            }
        }
    }
}

function Test-NoNewResources([string[]] $Before, [string[]] $RunIds, [int[]] $Ports) {
    $remaining = @(Get-TemporaryDirectories | Where-Object { $Before -inotcontains $_ })
    # Solo se observa. Nunca se retira ni se detiene un recurso desde este coordinador.
    if ($remaining.Count) { return $false }
    $processes = @(Get-CimInstance Win32_Process -Filter "Name='postgres.exe' OR Name='initdb.exe' OR Name='psql.exe' OR Name='dotnet.exe'" -ErrorAction Stop)
    foreach ($process in $processes) {
        foreach ($id in $RunIds) {
            if ($process.CommandLine -and $process.CommandLine.IndexOf($id, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                return $false
            }
        }
    }
    foreach ($port in $Ports) {
        if ($port -in 5432,55432 -or $port -lt 1 -or $port -gt 65535) { return $false }
        if (@(Get-NetTCPConnection -State Listen -ErrorAction Stop | Where-Object LocalPort -eq $port).Count) {
            return $false
        }
    }
    $true
}

function Invoke-ValidationChild([string] $Executable, [string[]] $Arguments) {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $Executable
    foreach ($argument in $Arguments) {
        if ($argument.Contains('"')) { throw 'Argumento no admitido.' }
    }
    $start.Arguments = ($Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
    $start.WorkingDirectory = $script:root
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $false
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($name in @($start.EnvironmentVariables.Keys)) {
        if ($name -match '^(PG|TFG_|Database__|ConnectionStrings__|ASPNETCORE_|DOTNET_)') {
            $start.EnvironmentVariables.Remove($name)
        }
    }
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $start
    $script:currentChild = $process
    if (-not $process.Start()) { throw 'No se pudo iniciar el procedimiento.' }
    $process.StandardInput.Close()
    $output = $process.StandardOutput.ReadToEndAsync()
    $errors = $process.StandardError.ReadToEndAsync()
    # Los ejecutores mantienen sus límites propios; si el coordinador agota el suyo, no mata procesos.
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (-not $process.WaitForExit(1000)) {
        if ($timer.Elapsed.TotalMinutes -ge 60) { throw 'Tiempo máximo del coordinador agotado; no se detiene el hijo.' }
    }
    $code = $process.ExitCode
    if (-not [Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($output,$errors), 5000)) {
        throw 'No se acreditó el cierre de las tuberías del procedimiento.'
    }
    # La salida completa solo permanece en memoria. Nunca se copia a informes ni a consola.
    $result = [pscustomobject]@{ Code=$code; Text=($output.Result + "`n" + $errors.Result) }
    $start.EnvironmentVariables.Clear()
    $process.Dispose()
    $script:currentChild = $null
    $result
}

if ($StaticChecksOnly) {
    $checks = 0
    foreach ($case in @(
        @(0,$true,$true,'SUPERADA'), @(1,$true,$true,'FALLIDA'),
        @(0,$false,$true,'NO CONCLUYENTE'), @(0,$true,$false,'NO CONCLUYENTE'),
        @(1,$false,$false,'NO CONCLUYENTE'))) {
        if ((Get-CampaignStatus $case[0] $case[1] $case[2]) -cne $case[3]) { throw 'Clasificación incorrecta.' }
        $checks++
    }
    foreach ($expected in @(29,4,1)) {
        $good = "Ejecutadas: $expected. Satisfactorias: $expected. Fallidas: 0. Omitidas: 0."
        foreach ($case in @(@($good,$true), @($good.Replace('Omitidas: 0','Omitidas: 1'),$false),
                @($good.Replace('Fallidas: 0','Fallidas: 1'),$false), @(($good + $good),$false))) {
            if ((Test-RlsSummary $case[0] $expected) -ne $case[1]) { throw 'Recuento incorrecto.' }
            $checks++
        }
    }
    $phases = @('Requisitos','Compilación','Clúster','SQL 01','Preflight','Clúster incorrecto','Migraciones',
        'Segunda ejecución','SQL 02','HTTPS y autenticación','Data Protection','Cierre ordenado de la API','Eliminación del PFX','Limpieza')
    $base = (($phases | ForEach-Object { "$_ | SUPERADO | prueba" }) -join "`n") +
        "`nPérdida de sesión | NO EJECUTADO | opcional`nMaterial TLS nativo | SUPERADO | prueba"
    foreach ($case in @(@($base,$true), @($base.Replace('SQL 02 | SUPERADO','SQL 02 | FALLIDO'),$false),
            @($base.Replace('Limpieza | SUPERADO','Limpieza | NO CONCLUYENTE'),$false),
            @($base.Replace('Material TLS nativo | SUPERADO','Material TLS nativo | inventado'),$false))) {
        if ((Test-IntegralSummary $case[0]) -ne $case[1]) { throw 'Resumen integral incorrecto.' }
        $checks++
    }
    $ids = @(1..17 | ForEach-Object { '202612160000{0:00}_Example' -f $_ })
    $history = 'Migraciones | SUPERADO | Historial: ' + ($ids -join ', ')
    foreach ($case in @(@($history,$true), @($history.Replace($ids[-1],''),$false),
            @($history.Replace($ids[-1],$ids[0]),$false), @(($history + "`n" + $history),$false))) {
        if ((Test-MigrationHistory $case[0] $ids) -ne $case[1]) { throw 'Historial incorrecto.' }
        $checks++
    }
    # Identidades y cambios simulados: no se crean repositorios ni se modifican referencias.
    $newCommit = 'a' * 40
    foreach ($branch in @('publicacion-tfg','main','')) {
        if (-not (Test-RepositoryIdentity 'C:\clone' 'C:/clone' 'true' $branch $newCommit)) {
            throw 'Se rechazó una identidad Git válida, incluido detached HEAD.'
        }
        $checks++
    }
    foreach ($case in @(@('C:/other','true',$newCommit), @('C:/clone','false',$newCommit),
            @('C:/clone','true',''), @('C:/clone','true','commit-invalido'))) {
        if (Test-RepositoryIdentity 'C:\clone' $case[0] $case[1] 'main' $case[2]) { throw 'Repositorio inválido aceptado.' }
        $checks++
    }
    foreach ($case in @(@(@{a='1';b='2'},$true), @(@{a='1';b='3'},$false),
            @(@{a='1'},$false), @(@{a='1';b='2';c='3'},$false))) {
        if ((Test-InventoryUnchanged @{a='1';b='2'} $case[0]) -ne $case[1]) { throw 'Inventario alterado no detectado.' }
        $checks++
    }
    foreach ($case in @(@($newCommit,'main',@('refs/heads/main:a'),$true),
            @(('b'*40),'main',@('refs/heads/main:a'),$false),
            @($newCommit,'otra',@('refs/heads/main:a'),$false),
            @($newCommit,'main',@('refs/heads/main:b'),$false))) {
        if ((Test-ReferencesUnchanged $newCommit $case[0] 'main' $case[1] @('refs/heads/main:a') $case[2]) -ne $case[3]) {
            throw 'Cambio de referencias no detectado.'
        }
        $checks++
    }
    foreach ($case in @(@(0,0,$true), @(1,0,$false), @(128,0,$false), @(0,1,$false))) {
        if ((Test-ReportExclusion $case[0] $case[1]) -ne $case[2]) { throw 'Exclusión insegura aceptada.' }
        $checks++
    }
    $ownSource = [IO.File]::ReadAllText($PSCommandPath)
    $ownAst = [Management.Automation.Language.Parser]::ParseInput($ownSource,[ref]$null,[ref]$null)
    $selfTest = $ownAst.FindAll({ param($node)
        $node -is [Management.Automation.Language.IfStatementAst] -and
            $node.Extent.Text.StartsWith('if ($StaticChecksOnly)')
    }, $false)[0].Extent
    $ownSource = $ownSource.Remove($selfTest.StartOffset,$selfTest.EndOffset - $selfTest.StartOffset)
    foreach ($guard in @('if (-not $ConfirmValidation)',"'Desktop'",'FileMajorPart -ne 17',
            'Get-CimInstance Win32_Process','Get-NetTCPConnection -State Listen',
            '$port -in 5432,55432','Test-NoNewResources $before $allRunIds $allPorts',
            "if (`$step.Status -cne 'SUPERADA')",'Test-ReportExclusion $ignoreCode',
            'TFG_|Database__|ConnectionStrings__','Test-InventoryUnchanged $sourceBefore')) {
        if (-not $ownSource.Contains($guard)) { throw 'Falta un control de aislamiento o integridad.' }
        $checks++
    }
    "SUPERADO | $checks comprobaciones en memoria (simulaciones y controles estáticos); sin procesos, archivos ni PostgreSQL."
    exit 0
}

if (-not $ConfirmValidation) { throw 'La ejecución requiere -ConfirmValidation.' }
if ($PSVersionTable.PSEdition -ne 'Desktop' -or $PSVersionTable.PSVersion.Major -ne 5 -or
    $PSVersionTable.PSVersion.Minor -lt 1) { throw 'Utiliza Windows PowerShell 5.1.' }

$script:root = Assert-SafePath ([IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..')))
$script:git = (Get-Command git.exe -CommandType Application -ErrorAction Stop).Source
$previousLocks = [Environment]::GetEnvironmentVariable('GIT_OPTIONAL_LOCKS','Process')
$env:GIT_OPTIONAL_LOCKS = '0'
$script:currentChild = $null
$script:temporaryParents = @()
$reportDirectory = $null
$phase = 'Preparación'
$sourceBefore = $null
$before = @()
$allRunIds = @()
$allPorts = @()
$report = [ordered]@{
    StartedUtc=[datetime]::UtcNow.ToString('o'); FinishedUtc=$null; Branch=''; HeadState=''; Commit=''; WorktreeStatus=@();
    Overall='NO CONCLUYENTE'; Error=$null; SourceUnchanged=$null; FinalResources='NO CONCLUYENTE';
    SessionLoss='NO EJECUTADA: opción desactivada'; Steps=@()
}
$referencesBefore = @()
$campaigns = @(
    @{Name='RLS'; Script='Test-RlsInNativePostgres.ps1'; Args=@(); Expected=29; Kind='RLS'},
    @{Name='Persistencia canónica'; Script='Test-RlsInNativePostgres.ps1'; Args=@('-VerifyCanonicalPersistence'); Expected=4; Kind='RLS'},
    @{Name='Histórica 14 a 15'; Script='Test-RlsInNativePostgres.ps1'; Args=@('-VerifyImportInitiatorMigration'); Expected=1; Kind='RLS'},
    @{Name='Integridad de auditoría'; Script='Test-RlsInNativePostgres.ps1'; Args=@('-VerifyAuditIntegrity'); Expected=1; Kind='RLS'},
    @{Name='Integridad de facturas'; Script='Test-RlsInNativePostgres.ps1'; Args=@('-VerifyInvoiceIntegrity'); Expected=1; Kind='RLS'},
    @{Name='Preflight y 17 migraciones'; Script='Test-MigratorPreflightInNativePostgres.ps1'; Args=@('-ApplyMigrations'); Expected=0; Kind='Migrator'},
    @{Name='Instalación integral'; Script='Test-FullInstallationInNativePostgres.ps1'; Args=@('-ConfirmInstallationVerification'); Expected=0; Kind='Full'}
)
foreach ($campaign in $campaigns) {
    $report.Steps += [ordered]@{ Name=$campaign.Name; Status='NO EJECUTADA'; Reason='Secuencia no iniciada';
        ExitCode=$null; Expected=$campaign.Expected; Clean=$null; Evidence=@(); Tls=$null }
}

try {
    $branch = [string](Invoke-GitRead @('branch','--show-current'))
    $report.Commit = [string](Invoke-GitRead @('rev-parse','--verify','HEAD^{commit}'))
    $topLevel = [string](Invoke-GitRead @('rev-parse','--show-toplevel'))
    $inside = [string](Invoke-GitRead @('rev-parse','--is-inside-work-tree'))
    if (-not (Test-RepositoryIdentity $script:root $topLevel $inside $branch $report.Commit)) {
        throw 'No se acredita un repositorio Git válido en la raíz de los scripts.'
    }
    $script:root = Assert-SafePath ($topLevel.Replace('/','\'))
    $report.Branch = if ($branch) { $branch } else { 'DETACHED HEAD' }
    $report.HeadState = if ($branch) { 'BRANCH' } else { 'DETACHED' }
    $report.WorktreeStatus = @(Invoke-GitRead @('-c','core.quotepath=false','status','--short','--untracked-files=all'))
    $referencesBefore = @(Invoke-GitRead @('for-each-ref','--format=%(refname):%(objectname)'))
    $report['LocalReferences'] = $referencesBefore
    if (@(Invoke-GitRead @('diff','--cached','--name-only')).Count) { throw 'El índice contiene cambios.' }
    $sourceBefore = Get-SourceInventory
    $report['SourceInventory'] = $sourceBefore
    $artifactRoot = Join-Path $script:root 'artifacts\diagnostics'
    $reportDirectory = Assert-SafePath (Join-Path $artifactRoot ('public-integration-' + [Guid]::NewGuid().ToString('N')))
    & $script:git -C $script:root check-ignore -q -- (Join-Path $reportDirectory 'validation-summary.json')
    $ignoreCode = $LASTEXITCODE
    $trackedArtifacts = @(Invoke-GitRead @('ls-files','--','artifacts')).Count
    if (-not (Test-ReportExclusion $ignoreCode $trackedArtifacts)) {
        $reportDirectory = $null
        throw 'La ubicación de informes no está excluida de Git.'
    }
    [void][IO.Directory]::CreateDirectory($reportDirectory)
    $null = Assert-SafePath $reportDirectory

    $phase = 'Requisitos'
    foreach ($campaign in $campaigns) {
        $file = Assert-SafePath (Join-Path $PSScriptRoot $campaign.Script)
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw 'Falta un lanzador requerido.' }
    }
    foreach ($relative in @('Test-FullInstallationStaticChecks.ps1','FullInstallation\FullInstallation.csproj','FullInstallation\Program.cs',
            '..\backend\TFG.sln','..\backend\TFG.Tests\TFG.Tests.csproj','..\backend\TFG.Api\TFG.Api.csproj',
            '..\backend\TFG.Migrator\TFG.Migrator.csproj','01-create-roles-and-database.sql','02-harden-runtime.sql')) {
        $file = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot $relative))
        $null = Assert-SafePath $file
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw 'Falta un componente requerido.' }
    }
    $migrationCatalog = Join-Path $script:root 'backend\TFG.Migrator\Preflight\PreflightEvaluator.cs'
    $expectedMigrations = @([regex]::Matches([IO.File]::ReadAllText($migrationCatalog), '"(\d{14}_[A-Za-z0-9]+)"') |
        ForEach-Object { $_.Groups[1].Value })
    if ($expectedMigrations.Count -ne 17 -or $expectedMigrations[-1] -cne '20261124125202_AddInvoiceIntegrity') {
        throw 'El inventario actual no corresponde a las 17 migraciones autorizadas.'
    }
    $powershell = Join-Path $PSHOME 'powershell.exe'
    $dotnet = (Get-Command dotnet.exe -CommandType Application -ErrorAction Stop).Source
    foreach ($name in @('initdb.exe','pg_ctl.exe','postgres.exe','psql.exe')) {
        $binary = Assert-SafePath (Join-Path $env:ProgramFiles ('PostgreSQL\17\bin\' + $name))
        if (-not (Test-Path -LiteralPath $binary -PathType Leaf) -or
            (Get-Item -LiteralPath $binary).VersionInfo.FileMajorPart -ne 17) { throw 'Se requieren binarios PostgreSQL 17.' }
    }
    $sdk = Invoke-ValidationChild $dotnet @('--version')
    if ($sdk.Code -ne 0 -or $sdk.Text.Trim() -notmatch '^10\.\d+\.\d+$') { throw 'Se requiere SDK .NET 10.' }
    $identity = Get-CimInstance Win32_Process -Filter "ProcessId = $PID" -ErrorAction Stop
    if (-not $identity -or $identity.CreationDate -isnot [datetime] -or -not $identity.ExecutablePath -or
        -not $identity.CommandLine -or -not $identity.Name -or $null -eq $identity.ParentProcessId) {
        throw 'CIM no permite acreditar la identidad del proceso propio.'
    }
    $null = @(Get-NetTCPConnection -State Listen -ErrorAction Stop)
    $script:temporaryParents = @(
        Assert-SafePath ([Environment]::GetFolderPath('LocalApplicationData'))
        Assert-SafePath ([IO.Path]::GetFullPath($env:TEMP).TrimEnd('\'))
    ) | Sort-Object -Unique
    $before = @(Get-TemporaryDirectories)
    # Las rutas y puertos concretos aún no existen: cada ejecutor los genera y valida antes de escribir.
    $report['Prerequisites'] = 'PowerShell 5.1, PG17, SDK10, CIM y listeners comprobados; ubicaciones locales sin enlaces.'
    $phase = 'Compilación y comprobador estático'
    Write-Host $phase
    $build = Invoke-ValidationChild $dotnet @('build','backend/TFG.sln','--disable-build-servers',
        '-p:UseSharedCompilation=false','-nodeReuse:false')
    if ($build.Code -ne 0) { throw 'La compilación previa no terminó correctamente.' }
    $static = Invoke-ValidationChild $powershell @('-NoProfile','-NonInteractive','-File',
        (Join-Path $PSScriptRoot 'Test-FullInstallationStaticChecks.ps1'))
    if ($static.Code -ne 0 -or $static.Text -notmatch 'SUPERADO \| Parser, 45 casos en memoria') {
        throw 'El comprobador estático no acreditó sus casos.'
    }
    $report['BuildAndStaticChecks'] = 'SUPERADA'

    for ($index = 0; $index -lt $campaigns.Count; $index++) {
        $campaign = $campaigns[$index]; $step = $report.Steps[$index]; $phase = $campaign.Name
        Write-Host "[$($index+1)/$($campaigns.Count)] $phase"
        $step.Reason = 'Procedimiento iniciado; pendiente de acreditar resultado y limpieza'
        $step.Status = 'NO CONCLUYENTE'
        if (-not (Test-NoNewResources $before @() @())) { throw 'Existen recursos nuevos no resueltos.' }
        $reportsBefore = @(Get-ChildItem -LiteralPath $artifactRoot -File -Filter 'full-installation-tfg-install-*.txt' | ForEach-Object FullName)
        $trxBefore = @(Get-ChildItem -LiteralPath $artifactRoot -Directory -Filter 'tfg-rls-native-*' | ForEach-Object FullName)
        $result = Invoke-ValidationChild $powershell (@('-NoProfile','-NonInteractive','-File',
            (Join-Path $PSScriptRoot $campaign.Script)) + $campaign.Args)
        $step.ExitCode = $result.Code
        $ids = @([regex]::Matches($result.Text,'tfg-(?:rls-native|migrator-preflight|install)-[a-f0-9]{32}') |
            ForEach-Object Value | Sort-Object -Unique)
        $ports = @([regex]::Matches($result.Text,'PID \d+, 127\.0\.0\.1:(\d+),') |
            ForEach-Object { [int]$_.Groups[1].Value } | Sort-Object -Unique)
        $allRunIds = @($allRunIds + $ids | Sort-Object -Unique)
        $allPorts = @($allPorts + $ports | Sort-Object -Unique)
        $step.Clean = Test-NoNewResources $before $allRunIds $allPorts
        $evidence = $false
        if ($campaign.Kind -eq 'RLS') {
            $evidence = (Test-RlsSummary $result.Text $campaign.Expected) -and
                $result.Text.Contains('Pruebas PostgreSQL/RLS completadas y cl')
            $step.Evidence = @(Get-ChildItem -LiteralPath $artifactRoot -Directory -Filter 'tfg-rls-native-*' |
                Where-Object { $trxBefore -inotcontains $_.FullName } |
                ForEach-Object { Join-Path $_.FullName 'rls-results.trx' })
            if ($step.Evidence.Count -ne 1 -or -not (Test-Path -LiteralPath $step.Evidence[0] -PathType Leaf)) { $evidence = $false }
            elseif (-not (Test-TrxSummary $step.Evidence[0] $campaign.Expected)) { $evidence = $false }
        }
        elseif ($campaign.Kind -eq 'Migrator') {
            $evidence = $result.Text.Contains('17 aplicadas, estructura/RLS/propiedad verificadas y segunda ejecuci') -and
                $result.Text.Contains('temporal detenido, proceso finalizado y directorio propio eliminado.')
            if (-not $evidence) { $step.Clean = $false }
        }
        else {
            $files = @(Get-ChildItem -LiteralPath $artifactRoot -File -Filter 'full-installation-tfg-install-*.txt' |
                Where-Object { $reportsBefore -inotcontains $_.FullName })
            if ($files.Count -eq 1) {
                $fullPath = Assert-SafePath $files[0].FullName
                $text = [IO.File]::ReadAllText($fullPath)
                $evidence = (Test-IntegralSummary $text) -and (Test-MigrationHistory $text $expectedMigrations)
                $step.Evidence = @($fullPath)
                $tls = [regex]::Match($text,'(?m)^Material TLS nativo \| ([^|\r\n]+) \|')
                $step.Tls = if ($tls.Success) { $tls.Groups[1].Value.Trim() } else { 'NO CONCLUYENTE' }
                if ($text -notmatch '(?m)^Limpieza \| SUPERADO \|') { $step.Clean = $false }
            }
            else { $step.Clean = $false }
        }
        $step.Status = Get-CampaignStatus $result.Code $evidence $step.Clean
        $step.Reason = "Código=$($result.Code); evidencia=$evidence; limpieza=$($step.Clean)"
        $result = $null
        Write-Host "$phase | $($step.Status) | $($step.Reason)"
        if ($step.Status -cne 'SUPERADA') { throw 'La secuencia se detiene por resultado o limpieza no acreditados.' }
    }
    $report.Overall = 'SUPERADA'
}
catch {
    $report.Error = "Fase=$phase; tipo=$($_.Exception.GetType().FullName); HResult=$($_.Exception.HResult). No se vuelca la salida privada del hijo."
    $report.Overall = 'NO CONCLUYENTE'
    if (@($report.Steps | Where-Object { $_.Status -eq 'FALLIDA' }).Count) { $report.Overall = 'FALLIDA' }
}
finally {
    try {
        if ($report.Commit) {
            $referencesAfter = @(Invoke-GitRead @('for-each-ref','--format=%(refname):%(objectname)'))
            $finalBranch = [string](Invoke-GitRead @('branch','--show-current'))
            $report['FinalBranch'] = if ($finalBranch) { $finalBranch } else { 'DETACHED HEAD' }
            $report['FinalCommit'] = [string](Invoke-GitRead @('rev-parse','--verify','HEAD^{commit}'))
            $report['FinalLocalReferences'] = $referencesAfter
            $report['FinalWorktreeStatus'] = @(Invoke-GitRead @('-c','core.quotepath=false','status','--short','--untracked-files=all'))
            $report['LocalReferencesUnchanged'] = Test-ReferencesUnchanged $report.Commit $report.FinalCommit $report.Branch $report.FinalBranch $referencesBefore $referencesAfter
            if (-not $report.LocalReferencesUnchanged) { $report.Overall = 'NO CONCLUYENTE' }
        }
        if ($sourceBefore) {
            $sourceAfter = Get-SourceInventory
            $report['FinalSourceInventory'] = $sourceAfter
            $report.SourceUnchanged = Test-InventoryUnchanged $sourceBefore $sourceAfter
            if (-not $report.SourceUnchanged) { $report.Overall = 'NO CONCLUYENTE' }
        }
        if ($script:currentChild -and -not $script:currentChild.HasExited) {
            $report.FinalResources = "NO CONCLUYENTE: hijo PID $($script:currentChild.Id) activo; no se detiene."
            $report.Overall = 'NO CONCLUYENTE'
        }
        elseif ($script:temporaryParents -and (Test-NoNewResources $before $allRunIds $allPorts)) {
            $report.FinalResources = 'Sin nuevos directorios, procesos identificados ni listeners conocidos; consultar Clean de cada campaña.'
        }
        elseif ($script:temporaryParents) { $report.FinalResources = 'NO CONCLUYENTE: quedan recursos nuevos'; $report.Overall = 'NO CONCLUYENTE' }
    }
    catch { $report.FinalResources = 'NO CONCLUYENTE: comprobación final no disponible'; $report.Overall = 'NO CONCLUYENTE' }
    $report.FinishedUtc = [datetime]::UtcNow.ToString('o')
    if ($reportDirectory) {
        try {
            $null = Assert-SafePath $reportDirectory
            $path = Join-Path $reportDirectory 'validation-summary.json'
            $stream = [IO.File]::Open($path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
            try {
                $bytes = [Text.UTF8Encoding]::new($false).GetBytes(($report | ConvertTo-Json -Depth 8))
                $stream.Write($bytes,0,$bytes.Length)
            }
            finally { $stream.Dispose() }
            Write-Host "Informe final: $path"
        }
        catch { $report.Overall = 'NO CONCLUYENTE'; Write-Warning 'No se pudo conservar el informe final.' }
    }
    [Environment]::SetEnvironmentVariable('GIT_OPTIONAL_LOCKS',$previousLocks,'Process')
}
Write-Host "Resultado global: $($report.Overall)"
if ($report.Error) { Write-Warning $report.Error }
if ($report.Overall -cne 'SUPERADA') { exit 1 }
