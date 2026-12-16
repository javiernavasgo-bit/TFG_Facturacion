[CmdletBinding()]
param(
    [switch] $ConfirmInstallationVerification,
    [switch] $VerifySessionLoss,
    [switch] $InitializeOnly,
    [switch] $ProvisioningOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $ConfirmInstallationVerification) {
    throw 'La prueba requiere autorización y -ConfirmInstallationVerification.'
}
if (($InitializeOnly -and $ProvisioningOnly) -or (($InitializeOnly -or $ProvisioningOnly) -and $VerifySessionLoss)) {
    throw 'Los modos parciales son excluyentes y no se pueden combinar con -VerifySessionLoss.'
}
$partialVerification = $InitializeOnly -or $ProvisioningOnly
if ($PSVersionTable.PSEdition -ne 'Desktop' -or $PSVersionTable.PSVersion -lt [version]'5.1' -or $env:OS -ne 'Windows_NT') {
    throw 'Utiliza Windows PowerShell 5.1.'
}

function Assert-LocalPath([string] $Path) {
    if ($Path -notmatch '^[A-Za-z]:\\' -or $Path -match '["%!]' -or $Path.Substring(2).Contains(':')) {
        throw 'Ruta Windows local no admitida.'
    }
    $full = [IO.Path]::GetFullPath($Path)
    if ($Path -ine $full -or ([IO.DriveInfo]::new([IO.Path]::GetPathRoot($full))).DriveType -ne 'Fixed') {
        throw 'La ruta debe pertenecer a una unidad local fija.'
    }
    for ($part = $full; $part; $part = [IO.Path]::GetDirectoryName($part)) {
        if ((Get-Item -LiteralPath $part -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'Se detectó un punto de reanálisis.'
        }
        if ($part -eq [IO.Path]::GetPathRoot($part)) { break }
    }
}

function Assert-RunDirectory {
    Assert-LocalPath $runDirectory
    Assert-LocalPath $marker
    if ([IO.Path]::GetDirectoryName($runDirectory) -ine $localData -or
        [IO.Path]::GetFileName($runDirectory) -cne $runId -or [IO.File]::ReadAllText($marker) -cne $runId) {
        throw 'La raíz temporal no corresponde a esta ejecución.'
    }
    $acl = Get-Acl -LiteralPath $runDirectory
    $rules = @($acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]))
    if ($acl.GetOwner([Security.Principal.SecurityIdentifier]) -ne $sid -or
        -not $acl.AreAccessRulesProtected -or $rules.Count -ne 1 -or
        $rules[0].IdentityReference -ne $sid -or $rules[0].AccessControlType -ne 'Allow' -or
        ($rules[0].FileSystemRights -band [Security.AccessControl.FileSystemRights]::FullControl) -ne
            [Security.AccessControl.FileSystemRights]::FullControl) {
        throw 'La ACL de la ejecución no permite continuar.'
    }
}

function Get-Listeners { Get-NetTCPConnection -State Listen -ErrorAction Stop }

function Select-TemporaryPort([int] $Exclude = 0) {
    for ($attempt = 0; $attempt -lt 10; $attempt++) {
        $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
        try { $listener.Start(); $number = $listener.LocalEndpoint.Port }
        finally { $listener.Stop() }
        if ($number -notin @(5432, 55432, $Exclude) -and
            -not @(Get-Listeners | Where-Object LocalPort -eq $number).Count) { return $number }
    }
    throw 'No se pudo seleccionar un puerto temporal libre.'
}

function Assert-OwnedListener([int] $Port, [int] $ProcessId) {
    if ($Port -lt 1 -or $Port -gt 65535 -or $Port -in @(5432, 55432)) { throw 'Puerto reservado o inválido.' }
    $listeners = @(Get-Listeners | Where-Object { $_.LocalPort -eq $Port -or $_.OwningProcess -eq $ProcessId })
    if ($listeners.Count -ne 1 -or $listeners[0].LocalAddress -ne '127.0.0.1' -or
        $listeners[0].LocalPort -ne $Port -or $listeners[0].OwningProcess -ne $ProcessId) {
        throw 'No se acredita una única escucha local del proceso esperado.'
    }
}

function Add-OwnedProcess($Record, [string] $Relation, $NativeProcess = $null) {
    if ($Record.CreationDate -isnot [datetime]) {
        $script:processTrackingUncertain = $true
        Note-ProcessTracking "PID $($Record.ProcessId): sin fecha de creacion; no se puede establecer su identidad."
        return
    }
    if (-not $Record.ExecutablePath) {
        # Un candidato con identidad temporal conocida se sigue hasta acreditar su salida.
        # No se utiliza para detener procesos ni se considera verificado mientras siga activo.
        Note-ProcessTracking "PID $($Record.ProcessId), padre $($Record.ParentProcessId), creado $($Record.CreationDate.ToString('o')): ejecutable pendiente de verificar ($Relation)."
    }
    $key = "$($Record.ProcessId)-$($Record.CreationDate.Ticks)"
    if (-not $ownedProcesses.ContainsKey($key)) {
        $ownedProcesses[$key] = [pscustomobject]@{
            ProcessId = $Record.ProcessId
            ParentProcessId = $Record.ParentProcessId
            CreationDate = $Record.CreationDate
            ExecutablePath = $Record.ExecutablePath
            Relation = $Relation
            ExitedAt = $null
            NativeProcess = $NativeProcess
        }
    }
}

function Find-OwnedParent($Record) {
    foreach ($candidate in $ownedProcesses.Values) {
        if ($candidate.ProcessId -eq $Record.ParentProcessId -and $candidate.CreationDate -le $Record.CreationDate -and
            ($null -eq $candidate.ExitedAt -or $Record.CreationDate -le $candidate.ExitedAt)) {
            $reused = @($processSnapshot | Where-Object {
                $_.ProcessId -eq $candidate.ProcessId -and $_.CreationDate -gt $candidate.CreationDate -and
                $_.CreationDate -le $Record.CreationDate
            })
            if (-not $reused.Count) { $candidate }
        }
    }
}

function Update-OwnedProcesses {
    $snapshot = @(Get-CimInstance Win32_Process -Property ProcessId,ParentProcessId,CreationDate,ExecutablePath,Name)
    $script:processSnapshot = $snapshot
    $changed = $true
    while ($changed) {
        $changed = $false
        foreach ($record in $snapshot) {
            if ($record.CreationDate -isnot [datetime]) { continue }
            $key = "$($record.ProcessId)-$($record.CreationDate.Ticks)"
            if ($ownedProcesses.ContainsKey($key)) {
                $known = $ownedProcesses[$key]
                if (-not $known.ExecutablePath -and $record.ExecutablePath -and
                    $known.ParentProcessId -eq $record.ParentProcessId) {
                    $known.ExecutablePath = $record.ExecutablePath
                    Note-ProcessTracking "PID $($record.ProcessId): ejecutable recuperado para la misma fecha y parentesco."
                }
                continue
            }
            $parents = @(Find-OwnedParent $record)
            if ($parents.Count -gt 1) {
                $script:processTrackingUncertain = $true
                Note-ProcessTracking "PID $($record.ProcessId): varios padres registrados compatibles."
            }
            elseif ($parents.Count -eq 1) {
                $before = $ownedProcesses.Count
                Add-OwnedProcess $record "descendiente de $($parents[0].ProcessId)"
                $changed = $changed -or $ownedProcesses.Count -ne $before
            }
        }
    }
    foreach ($record in $ownedProcesses.Values) {
        if ($null -ne $record.NativeProcess) {
            # El handle conservado por el lanzador identifica su proceso aunque se reutilice el PID.
            if (-not $record.NativeProcess.HasExited) { $record.ExitedAt = $null; continue }
        }
        else {
            $samePid = @($snapshot | Where-Object ProcessId -eq $record.ProcessId)
            $alive = @($samePid | Where-Object { $_.CreationDate -is [datetime] -and $_.CreationDate -eq $record.CreationDate })
            $unknownDate = @($samePid | Where-Object { $_.CreationDate -isnot [datetime] })
            if ($alive.Count -or $unknownDate.Count) {
                $record.ExitedAt = $null
                continue
            }
        }
        # Una consulta CIM fallida propaga el error; solo una instantanea completa acredita ausencia.
        if ($null -eq $record.ExitedAt) {
            $record.ExitedAt = [datetime]::Now
            if (-not $record.ExecutablePath) {
                Note-ProcessTracking "PID $($record.ProcessId), creado $($record.CreationDate.ToString('o')): identidad ausente en CIM; candidato finalizado sin ejecutable recuperado."
            }
        }
    }
    $script:processSnapshot = $snapshot
}

function Assert-OwnedProcessesExited {
    $script:cleanupStage = 'Actualizar inventario CIM de procesos propios'
    $script:cleanupTarget = $runDirectory
    Update-OwnedProcesses
    $script:cleanupStage = 'Validar continuidad del seguimiento de procesos'
    if ($processTrackingUncertain -or $unregisteredChildren -ne 0) {
        throw 'La relación de procesos no pudo verificarse durante toda la ejecución.'
    }
    $script:cleanupStage = 'Consultar listeners durante la limpieza'
    $listeners = @(Get-Listeners)
    foreach ($record in $ownedProcesses.Values) {
        $script:cleanupStage = 'Comprobar salida y listeners de un proceso registrado'
        $script:cleanupTarget = "PID $($record.ProcessId), creado $($record.CreationDate.ToString('o'))"
        if ($null -eq $record.ExitedAt) {
            throw 'Queda un proceso propio o no se puede descartar la reutilización de su PID.'
        }
        $sameIdentity = @($processSnapshot | Where-Object {
            $_.ProcessId -eq $record.ProcessId -and $_.CreationDate -is [datetime] -and
            $_.CreationDate -eq $record.CreationDate
        })
        if ($sameIdentity.Count -and @($listeners | Where-Object OwningProcess -eq $record.ProcessId).Count) {
            throw 'Queda un proceso propio o no se puede descartar la reutilización de su PID.'
        }
    }
    # Si aparece un proceso relevante nuevo sin ascendencia conocida, se conserva la carpeta.
    foreach ($record in $processSnapshot) {
        if ($record.Name -in @('postgres.exe','initdb.exe','psql.exe','pg_ctl.exe','dotnet.exe',
                'MSBuild.exe','VBCSCompiler.exe','FullInstallation.exe') -and
            ($record.CreationDate -isnot [datetime] -or $record.CreationDate -ge $executionStarted)) {
            $script:cleanupStage = 'Comprobar proceso relevante fuera del inventario propio'
            $script:cleanupTarget = "PID $($record.ProcessId), nombre $($record.Name), padre $($record.ParentProcessId)"
            if ($record.CreationDate -isnot [datetime]) { throw 'Un proceso relevante carece de fecha de creación verificable.' }
            $key = "$($record.ProcessId)-$($record.CreationDate.Ticks)"
            if (-not $ownedProcesses.ContainsKey($key)) { throw 'Hay un proceso relevante cuya ascendencia no se puede reconstruir.' }
        }
    }
}

function Start-Native([string] $Executable, [string[]] $Arguments, [hashtable] $Variables = @{}, [string[]] $InputLines) {
    $script:lastExecutable = [IO.Path]::GetFileName($Executable)
    $script:lastExitCode = $null
    $script:lastProcessState = 'INICIO'
    $script:lastProcessNumber = $null
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $Executable
    $start.WorkingDirectory = $runDirectory
    $start.Arguments = ($Arguments | ForEach-Object {
        if ($_ -match '"' -or $_.EndsWith('\')) { throw 'Argumento nativo no admitido.' }
        '"' + $_ + '"'
    }) -join ' '
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.RedirectStandardInput = $true
    $start.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
    $start.StandardErrorEncoding = [Text.UTF8Encoding]::new($false)
    # Cada hijo recibe un entorno reducido. No hereda PGHOSTADDR, roles ni credenciales locales.
    foreach ($name in @($start.EnvironmentVariables.Keys)) {
        if ($name -notin @('PATH','TEMP','TMP','SystemRoot','windir','COMSPEC','PATHEXT','USERPROFILE',
                'LOCALAPPDATA','APPDATA','ProgramFiles','ProgramFiles(x86)','ProgramData','PROCESSOR_ARCHITECTURE',
                'NUMBER_OF_PROCESSORS','ALLUSERSPROFILE','HOMEDRIVE','HOMEPATH')) {
            $start.EnvironmentVariables.Remove($name)
        }
    }
    foreach ($name in $Variables.Keys) { $start.EnvironmentVariables[$name] = [string] $Variables[$name] }
    try {
        $process = [Diagnostics.Process]::Start($start)
        $script:lastProcessNumber = $process.Id
        $script:unregisteredChildren++
    }
    finally {
        foreach ($name in @($start.EnvironmentVariables.Keys)) {
            if ($name -match 'PASSWORD') { $start.EnvironmentVariables.Remove($name) }
        }
        foreach ($name in @($Variables.Keys)) {
            if ($name -match 'PASSWORD') { $Variables.Remove($name) }
        }
    }
    $job = [pscustomobject]@{
        Process = $process
        ProcessNumber = $process.Id
        Started = $process.StartTime
        Executable = $Executable
        Arguments = $start.Arguments
        Out = $process.StandardOutput.ReadToEndAsync()
        Err = $process.StandardError.ReadToEndAsync()
        State = 'EN EJECUCION'
        ExitCode = $null
    }
    $children.Add($job)
    $script:unregisteredChildren--
    try {
        $record = Get-CimInstance Win32_Process -Filter "ProcessId = $($process.Id)"
        if ($record -and $record.CreationDate -is [datetime] -and $record.ExecutablePath -ieq $Executable) {
            Add-OwnedProcess $record 'lanzado directamente' $process
        }
        else {
            # La identidad del hijo directo procede del handle de Process.Start, no solo de CIM.
            Add-OwnedProcess ([pscustomobject]@{
                ProcessId = $process.Id; ParentProcessId = $PID
                CreationDate = $job.Started; ExecutablePath = $Executable
            }) 'lanzado directamente; identidad conservada mediante handle' $process
        }
        Update-OwnedProcesses
        if ($InputLines) {
            foreach ($line in $InputLines) { $process.StandardInput.WriteLine($line) }
            $process.StandardInput.Close()
        }
    }
    finally {
        if ($InputLines) { [Array]::Clear($InputLines, 0, $InputLines.Length) }
        $line = $null
    }
    return $job
}

function Complete-Native($Job, [int] $Seconds, [switch] $AllowPartialOutput) {
    $script:lastExecutable = [IO.Path]::GetFileName($Job.Executable)
    $script:lastProcessNumber = $Job.ProcessNumber
    $script:lastExitCode = $null
    $script:lastProcessState = $Job.State
    $wait = [Diagnostics.Stopwatch]::StartNew()
    while (-not $Job.Process.WaitForExit(100)) {
        Update-OwnedProcesses
        if ($wait.Elapsed.TotalSeconds -ge $Seconds) {
            # El handle permite distinguir una salida simultanea del proceso de un bloqueo.
            if ($Job.Process.HasExited) { break }
            $Job.State = 'TIEMPO AGOTADO; PROCESO ACTIVO'
            $script:lastProcessState = $Job.State
            throw 'Tiempo de espera agotado; el proceso sigue activo. Se conservan sus recursos.'
        }
    }
    $script:lastExitCode = $Job.Process.ExitCode
    $Job.ExitCode = $Job.Process.ExitCode
    $Job.State = if ($Job.ExitCode -eq 0) { 'CORRECTO' } else { 'ERROR' }
    $script:lastProcessState = $Job.State
    Update-OwnedProcesses
    $complete = $Job.Out.Wait(1000) -and $Job.Err.Wait(1000)
    if (-not $complete -and -not $AllowPartialOutput) {
        $Job.State += '; CAPTURA INCOMPLETA'
        $script:lastProcessState = $Job.State
        throw 'No se completó la captura de salida.'
    }
    [pscustomobject]@{
        Code = $Job.Process.ExitCode
        Out = if ($Job.Out.IsCompleted) { $Job.Out.GetAwaiter().GetResult() } else { '' }
        Err = if ($Job.Err.IsCompleted) { $Job.Err.GetAwaiter().GetResult() } else { '' }
    }
}

function Invoke-Checked([string] $Executable, [string[]] $Arguments, [hashtable] $Variables = @{}, [string[]] $InputLines,
    [int] $Seconds = 120, [switch] $AllowPartialOutput) {
    $result = Complete-Native (Start-Native $Executable $Arguments $Variables $InputLines) $Seconds -AllowPartialOutput:$AllowPartialOutput
    if ($result.Code -ne 0) { throw "Proceso fallido: código $($result.Code). Se omite la salida sin filtrar." }
    $result.Out
}

function Get-Postmaster {
    Assert-RunDirectory
    Assert-LocalPath $pgData
    Assert-LocalPath $pgPidFile
    $lines = [IO.File]::ReadAllLines($pgPidFile)
    $postgresId = 0
    $epoch = 0L
    if ($lines.Count -lt 6 -or -not [int]::TryParse($lines[0], [ref] $postgresId) -or $postgresId -le 0 -or
        $lines[1].Replace('/', '\') -ine $pgData -or -not [long]::TryParse($lines[2], [ref] $epoch) -or
        $lines[3] -cne [string] $pgPort -or $lines[5] -cne '127.0.0.1') {
        throw 'postmaster.pid no corresponde al directorio y puerto de la prueba.'
    }
    $record = Get-CimInstance Win32_Process -Filter "ProcessId = $postgresId"
    $started = [DateTimeOffset]::FromUnixTimeSeconds($epoch).LocalDateTime
    if (-not $record -or $record.ExecutablePath -ine $postgres -or $record.CreationDate -isnot [datetime] -or
        $record.CreationDate -lt $pgStartedAt -or [Math]::Abs(($record.CreationDate - $started).TotalSeconds) -gt 30 -or
        $record.CommandLine -cnotmatch ('(?:^|\s)cluster_name=' + [regex]::Escape($runId) + '(?=\s|$)') -or
        $record.CommandLine -notmatch ('(?:^|\s)-p\s+' + $pgPort + '(?=\s|$)')) {
        throw 'CIM no acredita la identidad del postmaster.'
    }
    $data = [regex]::Matches($record.CommandLine, '(?:^|\s)-D\s+(?:"([^"]+)"|([^\s"]+))(?=\s|$)')
    if ($data.Count -ne 1 -or ($data[0].Groups[1].Value + $data[0].Groups[2].Value).Replace('/', '\') -ine $pgData) {
        throw 'CIM no acredita el directorio -D del postmaster.'
    }
    $parents = @(Find-OwnedParent $record)
    if ($parents.Count -ne 1) { throw 'No se pudo relacionar el postmaster con el proceso lanzado por la prueba.' }
    Add-OwnedProcess $record "postmaster de $($parents[0].ProcessId)"
    Update-OwnedProcesses
    $record
}

function Assert-Postmaster {
    $record = Get-Postmaster
    if ($verifiedPostmaster -and ($record.ProcessId -ne $verifiedPostmaster.ProcessId -or
        $record.CreationDate -ne $verifiedPostmaster.CreationDate)) { throw 'El postmaster fue sustituido.' }
    Assert-OwnedListener $pgPort $record.ProcessId
}

function Get-SqlGuard([string] $Database, [string] $Role) {
    $dataCheck = if ($Role -eq 'postgres') {
        "AND lower(translate(current_setting('data_directory'), chr(92), '/')) = lower(:'expected_data')"
    } else { '' }
    @"
SELECT current_database() = '$Database' AND session_user = '$Role' AND current_user = '$Role'
  AND host(inet_server_addr()) = '127.0.0.1' AND inet_server_port() = :expected_port
  AND current_setting('server_version_num')::int / 10000 = 17
  AND current_setting('cluster_name') = :'expected_cluster' $dataCheck AS installation_ok
\gset
\if :installation_ok
\else
SELECT 1 / 0;
\endif
"@
}

function ConvertTo-AutomatedProvisioning([string] $Sql) {
    # Solo se adaptan las dos solicitudes interactivas; el archivo versionado no se modifica.
    if ([regex]::Matches($Sql, '(?m)^[\t ]*\\password\b').Count -ne 2) {
        throw 'SQL 01 no contiene exactamente las dos solicitudes de contrasena previstas.'
    }
    foreach ($role in @('tfg_migrator', 'tfg_runtime')) {
        $pattern = '(?m)^[\t ]*\\password[\t ]+' + $role + '[\t ]*\r?$'
        if ([regex]::Matches($Sql, $pattern).Count -ne 1) { throw 'SQL 01 contiene una solicitud de contrasena inesperada.' }
        $variable = 'TFG_INSTALL_' + $role.ToUpperInvariant() + '_PASSWORD'
        $replacement = '\getenv provisioning_password ' + $variable + [Environment]::NewLine +
            'ALTER ROLE ' + $role + ' PASSWORD :''provisioning_password'';' + [Environment]::NewLine +
            '\unset provisioning_password' + [Environment]::NewLine + '\setenv ' + $variable
        $Sql = [regex]::Replace($Sql, $pattern, $replacement)
    }
    return $Sql
}

function Start-Sql([string] $Database, [string] $Sql, [string[]] $InputLines, [string] $Role = 'postgres',
    [string] $Application = 'installation-control', [switch] $ProvisioningCredentials) {
    Assert-Postmaster
    $wrapper = Join-Path $runDirectory ('sql-' + [Guid]::NewGuid().ToString('N') + '.psql')
    $scriptText = (Get-SqlGuard $Database $Role) + [Environment]::NewLine + $Sql +
        [Environment]::NewLine + '\echo VERIFIED-END'
    [IO.File]::WriteAllText($wrapper, $scriptText, [Text.UTF8Encoding]::new($false))
    $credential = if ($Role -eq 'tfg_runtime') { $runtimeSecret } else { $adminSecret }
    $variables = @{
        PGPASSWORD = $credential
        PGAPPNAME = $Application
        PGCONNECT_TIMEOUT = '5'
    }
    if ($ProvisioningCredentials) {
        if ($Role -cne 'postgres' -or $Database -cne 'postgres' -or -not $migratorSecret -or -not $runtimeSecret) {
            throw 'Las credenciales de aprovisionamiento solo se permiten para SQL 01.'
        }
        $variables.TFG_INSTALL_TFG_MIGRATOR_PASSWORD = $migratorSecret
        $variables.TFG_INSTALL_TFG_RUNTIME_PASSWORD = $runtimeSecret
    }
    try {
        $job = Start-Native $psql @('-X','-w','-q','-A','-t','-v','ON_ERROR_STOP=1','-v','VERBOSITY=verbose','-h','127.0.0.1','-p',"$pgPort",
        '-U',$Role,'-d',$Database,'-v',"expected_port=$pgPort",'-v',"expected_cluster=$runId",
        '-v',('expected_data=' + $pgData.Replace('\','/')),'-f',$wrapper) $variables $InputLines
        # Los SQL por archivo no necesitan una consola ni una entrada abierta indefinidamente.
        if (-not $InputLines) { $job.Process.StandardInput.Close() }
        return $job
    }
    finally { $credential = $null }
}

function Complete-Sql($Job, [int] $Seconds = 40) {
    $result = Complete-Native $Job $Seconds
    if ($result.Code -ne 0 -or $result.Out -notmatch '(?m)^VERIFIED-END\s*$') {
        $state = [regex]::Match($result.Err, '(?m)ERROR:\s+([0-9A-Z]{5}):')
        if ($state.Success) { $script:lastSqlState = $state.Groups[1].Value }
        throw 'Falló una operación PostgreSQL protegida. Se omite la salida sin filtrar.'
    }
    $result.Out -split '\r?\n' | Where-Object { $_ -and $_ -ne 'VERIFIED-END' }
}

function Invoke-Sql([string] $Database, [string] $Sql, [string[]] $InputLines, [string] $Role = 'postgres',
    [switch] $ProvisioningCredentials) {
    Complete-Sql (Start-Sql $Database $Sql $InputLines $Role -ProvisioningCredentials:$ProvisioningCredentials)
}

function New-Secret {
    $bytes = [byte[]]::new(32)
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes); [BitConverter]::ToString($bytes).Replace('-', '') }
    finally { [Array]::Clear($bytes, 0, $bytes.Length); $rng.Dispose() }
}

function Get-KeyInventory {
    $usual = Join-Path $localData 'ASP.NET\DataProtection-Keys'
    if (-not (Test-Path -LiteralPath $usual -ErrorAction Stop)) { return 'ABSENT' }
    Assert-LocalPath $usual
    'PRESENT'
    foreach ($file in Get-ChildItem -LiteralPath $usual -Force | Sort-Object Name) {
        Assert-LocalPath $file.FullName
        if ($file.PSIsContainer) { throw 'El anillo habitual contiene un directorio inesperado.' }
        $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        "$($file.Name)|$($file.Length)|$($file.LastWriteTimeUtc.Ticks)|$hash"
    }
}

function Get-PgLog {
    Assert-RunDirectory
    Assert-LocalPath $pgLog
    $stream = [IO.File]::Open($pgLog, 'Open', 'Read', 'ReadWrite')
    $reader = [IO.StreamReader]::new($stream)
    try { $reader.ReadToEnd() } finally { $reader.Dispose() }
}

function Start-Migrator([string] $Operation, [string] $Cluster = $runId) {
    Assert-Postmaster
    Start-Native $dotnet @($migratorDll,$Operation) @{
        TFG_MIGRATOR_MODE = 'isolated-installation'
        TFG_MIGRATOR_HOST = '127.0.0.1'
        TFG_MIGRATOR_PORT = "$pgPort"
        TFG_MIGRATOR_DATABASE = 'tfg_facturacion'
        TFG_MIGRATOR_USERNAME = 'tfg_migrator'
        TFG_MIGRATOR_EFFECTIVE_ROLE = 'tfg_owner'
        TFG_INSTALLATION_TEST_CLUSTER_NAME = $Cluster
        TFG_INSTALLATION_TEST_MIGRATOR_PASSWORD = $migratorSecret
    }
}

function Get-MigratorSessions([string] $Log) {
    [regex]::Matches($Log, '(?m)^\[(\d+)\|([^|\r\n]+)\|tfg_migrator\|([^|\r\n]*)\|([^\]\r\n]*)\]\s+([^\r\n]+)') |
        ForEach-Object { [pscustomobject]@{
            ProcessId = $_.Groups[1].Value
            SessionId = $_.Groups[2].Value
            Database = $_.Groups[3].Value
            Application = $_.Groups[4].Value
            Message = $_.Groups[5].Value
        } }
}

function Get-MigrationEvidence([string] $Log, [switch] $RequireDdl) {
    $entries = @(Get-MigratorSessions $Log)
    $sessions = @($entries | Select-Object -ExpandProperty SessionId -Unique)
    $sql = @($entries | Select-Object -ExpandProperty Message) -join [Environment]::NewLine
    if ($sessions.Count -ne 1 -or @($entries | Select-Object -ExpandProperty ProcessId -Unique).Count -ne 1 -or
        $sql -notmatch 'SELECT current_database\(' -or
        @($entries | Where-Object {
            $_.Database -ne 'tfg_facturacion' -or $_.Application -ne 'TFG.Migrator isolated-installation preflight'
        }).Count -or ($RequireDdl -and $sql -notmatch 'CREATE TABLE')) {
        throw 'El registro no acredita una única sesión de preflight y migración.'
    }
    $entries[0].ProcessId
}

function Get-SchemaEvidence {
    Invoke-Sql tfg_facturacion @'
SELECT jsonb_build_object(
  'columns',(SELECT jsonb_agg(to_jsonb(x)) FROM (
    SELECT c.relname,a.attnum,a.attname,format_type(a.atttypid,a.atttypmod) AS type,
           a.attnotnull,pg_get_expr(d.adbin,d.adrelid) AS expression,c.relrowsecurity,c.relforcerowsecurity
      FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
      JOIN pg_attribute a ON a.attrelid=c.oid
      LEFT JOIN pg_attrdef d ON d.adrelid=c.oid AND d.adnum=a.attnum
     WHERE n.nspname='public' AND c.relkind IN ('r','p') AND a.attnum>0 AND NOT a.attisdropped
     ORDER BY c.relname,a.attnum) x),
  'constraints',(SELECT jsonb_agg(to_jsonb(x)) FROM (
    SELECT c.relname,p.conname,pg_get_constraintdef(p.oid) AS definition
      FROM pg_constraint p JOIN pg_class c ON c.oid=p.conrelid JOIN pg_namespace n ON n.oid=c.relnamespace
     WHERE n.nspname='public' ORDER BY c.relname,p.conname) x),
  'indexes',(SELECT jsonb_agg(to_jsonb(x)) FROM (
    SELECT tablename,indexname,indexdef FROM pg_indexes WHERE schemaname='public' ORDER BY tablename,indexname) x),
  'policies',(SELECT jsonb_agg(to_jsonb(x)) FROM (
    SELECT * FROM pg_policies WHERE schemaname='public' ORDER BY tablename,policyname) x))::text;
'@
}

function Assert-NoDdlAfterInterruption([string] $Log, [string] $InterruptionMarker) {
    $offset = $Log.IndexOf($InterruptionMarker, [StringComparison]::Ordinal)
    if ($offset -lt 0) { throw 'No se encontró el marcador servidor de la interrupción.' }
    $after = @(Get-MigratorSessions $Log.Substring($offset))
    if (@($after | Where-Object {
        $_.Message -match '(?i)(?:statement:|execute [^:]*:)\s*(CREATE|ALTER|DROP|TRUNCATE|GRANT|REVOKE|COMMENT|REINDEX|CLUSTER)\b'
    }).Count) { throw 'Hay DDL posterior a la interrupción en el registro disponible.' }
}

function Release-SessionBlocker([bool] $InterruptionConfirmed, $LockJob, [string] $ReleaseFile) {
    if (-not $InterruptionConfirmed) { throw 'No se libera el bloqueo sin confirmar la interrupción.' }
    Assert-RunDirectory
    if ($LockJob.Process.HasExited -or (Test-Path -LiteralPath $ReleaseFile)) {
        throw 'El bloqueo terminó antes de recibir su señal de liberación.'
    }
    [IO.File]::WriteAllText($ReleaseFile, $runId, [Text.UTF8Encoding]::new($false))
    $null = Complete-Sql $LockJob 15
}

function Invoke-SessionLossVerification {
    $historyRemoved = $false
    try {
        Assert-Postmaster
        $historyBefore = @(Invoke-Sql tfg_facturacion 'SELECT "MigrationId" || chr(124) || "ProductVersion" FROM public."__EFMigrationsHistory" ORDER BY 1;')
        if ($historyBefore.Count -ne $expected.Count -or $expected.Count -ne 17) { throw 'El historial previo no contiene las 17 entradas esperadas.' }
        $entry = $historyBefore[-1].Split('|')
        if ($entry.Count -ne 2 -or $entry[0] -cne $expected[-1] -or $entry[1] -notmatch '^\d+\.\d+\.\d+$') {
            throw 'La última entrada no coincide con la migración esperada.'
        }
        $schemaBefore = Get-SchemaEvidence
        $lastMigration = $entry[0]
        $productVersion = $entry[1]
        Record 'Entrada temporal del historial' 'NO EJECUTADO' "$lastMigration, versión $productVersion."
        # Invoke-Sql verifica otra vez la identidad en la propia sesión que retira la fila.
        $removed = @(Invoke-Sql tfg_facturacion @"
DELETE FROM public."__EFMigrationsHistory"
 WHERE "MigrationId"='$lastMigration' AND "ProductVersion"='$productVersion'
RETURNING "MigrationId" || chr(124) || "ProductVersion";
"@)
        $historyRemoved = $true
        if ($removed.Count -ne 1 -or $removed[0] -cne $historyBefore[-1]) { throw 'No se retiró exactamente la entrada prevista.' }

        $releaseFile = Join-Path $runDirectory 'session-lock-release'
        if (Test-Path -LiteralPath $releaseFile) { throw 'La señal de liberación ya existe.' }
        $releaseLiteral = $releaseFile.Replace('\','/').Replace("'","''")
        $gateTag = '$gate$'
        # El plazo lo controla el supervisor. Este bloqueo no vence ni depende de stdin.
        # Si el supervisor falla, solo se deshace al detener el clúster identificado.
        $blocker = Start-Sql tfg_facturacion @"
BEGIN;
LOCK TABLE public."__EFMigrationsHistory" IN ACCESS SHARE MODE;
DO $gateTag
BEGIN
  WHILE pg_stat_file('$releaseLiteral',true) IS NULL LOOP
    PERFORM pg_sleep(0.1);
  END LOOP;
END $gateTag;
ROLLBACK;
"@ -Application 'installation-lock'
        $lockObserved = $false
        $lockTimer = [Diagnostics.Stopwatch]::StartNew()
        while (-not $lockObserved -and $lockTimer.Elapsed.TotalSeconds -lt 10) {
            Update-OwnedProcesses
            $lockObserved = (Invoke-Sql tfg_facturacion @'
SELECT EXISTS (SELECT FROM pg_locks l JOIN pg_stat_activity a ON a.pid=l.pid
 WHERE a.application_name='installation-lock' AND a.usename='postgres' AND a.datname=current_database()
 AND l.relation='public."__EFMigrationsHistory"'::regclass AND l.mode='AccessShareLock' AND l.granted);
'@) -ceq 't'
        }
        if (-not $lockObserved) { throw 'No se observó el bloqueo controlado.' }
        $logBefore = Get-PgLog
        $faultJob = Start-Migrator migrate-isolated-installation
        $victim = Invoke-Sql tfg_facturacion @'
DO $probe$
DECLARE target integer;
BEGIN
  FOR attempt IN 1..120 LOOP
    PERFORM pg_stat_clear_snapshot();
    SELECT a.pid INTO target FROM pg_stat_activity a
      JOIN pg_stat_activity b ON b.pid=ANY(pg_blocking_pids(a.pid))
     WHERE a.datname=current_database() AND a.usename='tfg_migrator'
       AND a.application_name='TFG.Migrator isolated-installation preflight'
       AND a.client_addr=inet '127.0.0.1' AND a.wait_event_type='Lock'
       AND a.query LIKE 'LOCK TABLE "__EFMigrationsHistory"%'
       AND b.datname=current_database() AND b.usename='postgres' AND b.application_name='installation-lock';
    IF target IS NOT NULL THEN
      IF NOT pg_terminate_backend(target,3000) THEN RAISE EXCEPTION 'No se cerró la sesión identificada'; END IF;
      RAISE LOG 'TFG-SESSION-INTERRUPTED %',target;
      PERFORM set_config('tfg.installation_interrupted_pid',target::text,false);
      RETURN;
    END IF;
    PERFORM pg_sleep(0.05);
  END LOOP;
  RAISE EXCEPTION 'No se observó una sesión de migración bloqueada';
END $probe$;
SELECT current_setting('tfg.installation_interrupted_pid');
'@
        $interrupted = Complete-Native $faultJob 30
        if ($interrupted.Code -ne 1 -or $interrupted.Out -notmatch 'Aplicando migración') {
            throw 'No se acreditó el fallo del migrador después de identificar su sesión.'
        }
        $noMigrators = Invoke-Sql tfg_facturacion "SELECT NOT EXISTS (SELECT FROM pg_stat_activity WHERE usename='tfg_migrator');"
        if ($noMigrators -cne 't') { throw 'Quedan sesiones migradoras en el clúster temporal.' }
        Release-SessionBlocker $true $blocker $releaseFile
        $logAfter = Get-PgLog
        if (-not $logAfter.StartsWith($logBefore,[StringComparison]::Ordinal)) { throw 'El registro cambió durante la prueba.' }
        $window = $logAfter.Substring($logBefore.Length)
        $original = Get-MigrationEvidence $window
        if ($original -cne $victim) { throw 'El registro contiene sesiones inesperadas o evidencia insuficiente.' }
        Assert-NoDdlAfterInterruption $window "TFG-SESSION-INTERRUPTED $victim"
        if ((Get-SchemaEvidence) -cne $schemaBefore) { throw 'El esquema afectado cambió durante la interrupción.' }
        $remaining = @(Invoke-Sql tfg_facturacion 'SELECT "MigrationId" || chr(124) || "ProductVersion" FROM public."__EFMigrationsHistory" ORDER BY 1;')
        if (($remaining -join '|') -cne ($historyBefore[0..($historyBefore.Count - 2)] -join '|')) { throw 'El historial no coincide con el prefijo original.' }
        $null = Invoke-Sql tfg_facturacion "INSERT INTO public.""__EFMigrationsHistory"" VALUES ('$lastMigration','$productVersion');"
        $restored = @(Invoke-Sql tfg_facturacion 'SELECT "MigrationId" || chr(124) || "ProductVersion" FROM public."__EFMigrationsHistory" ORDER BY 1;')
        if (($restored -join '|') -cne ($historyBefore -join '|') -or (Get-SchemaEvidence) -cne $schemaBefore) {
            throw 'La restauración no reproduce el historial y el esquema anteriores.'
        }
        $historyRemoved = $false
        Record 'Entrada temporal del historial' 'SUPERADO' "$lastMigration, versión $productVersion, retirada y restaurada exactamente."
        Record 'Pérdida de sesión' 'SUPERADO' "Original: PID $victim. Auxiliares SQL de tfg_migrator: ninguna prevista. Inesperadas: ninguna observada. Sin DDL posterior en el registro disponible."
    }
    catch {
        if ($historyRemoved) {
            $script:preserveResources = $true
            Record 'Entrada temporal del historial' 'FALLIDO' 'No se acreditó su restauración exacta. Se conserva el clúster para diagnóstico.'
        }
        throw
    }
}

function Get-OwnedApi {
    Assert-RunDirectory
    Assert-LocalPath $apiPidFile
    $apiId = 0
    if (-not [int]::TryParse([IO.File]::ReadAllText($apiPidFile), [ref] $apiId) -or $apiId -le 0) {
        throw 'El supervisor no ha identificado un PID válido de la API.'
    }
    $record = Get-CimInstance Win32_Process -Filter "ProcessId = $apiId"
    if (-not $record -or $record.ParentProcessId -ne $apiSupervisor.Process.Id -or
        $record.ExecutablePath -ine $dotnet -or $record.CreationDate -isnot [datetime] -or
        $record.CreationDate -lt $apiSupervisor.Started.AddSeconds(-1) -or
        $record.CommandLine -notmatch ('(?i)\s"?' + [regex]::Escape($apiDll) + '"?\s*$')) {
        throw 'La identidad del proceso API no coincide con la ejecución.'
    }
    if ($verifiedApi -and ($record.ProcessId -ne $verifiedApi.ProcessId -or
        $record.CreationDate -ne $verifiedApi.CreationDate)) { throw 'La API fue sustituida.' }
    $record
}

function Record-ApiSupervisorDiagnostic {
    if (-not $apiSupervisor) {
        Record 'Diagnostico supervisor API' 'NO DISPONIBLE' 'No se obtuvo el handle del supervisor.'
        return
    }
    try {
        $exited = $apiSupervisor.Process.HasExited
        if ($exited) {
            $code = $apiSupervisor.Process.ExitCode
            $apiSupervisor.ExitCode = $code
            $apiSupervisor.State = if ($code -eq 0) { 'CORRECTO' } else { 'ERROR' }
            if ($lastProcessNumber -eq $apiSupervisor.ProcessNumber) {
                $script:lastExitCode = $code
                $script:lastProcessState = $apiSupervisor.State
            }
            $null = $apiSupervisor.Err.Wait(500)
            $summary = "PID $($apiSupervisor.ProcessNumber); finalizado; codigo real=$code."
        }
        else { $summary = "PID $($apiSupervisor.ProcessNumber); activo; codigo real=NO DISPONIBLE." }
        $records = @()
        if ($apiSupervisor.Err.Status -eq [Threading.Tasks.TaskStatus]::RanToCompletion) {
            # Solo mensajes del supervisor con etapas y eventos conocidos; nunca salida libre de la API.
            $pattern = '^TFG-SUPERVISOR\|(?:OPEN_INPUT|FREE_CONSOLE|ALLOC_CONSOLE|HIDE_CONSOLE|START_API|WAIT_API|WRITE_PID|WAIT_COMMAND|SIGNAL_STOP|WAIT_EXIT|DRAIN_OUTPUT)\|(?:ENTER|RESULT|WIN32|ERROR_HRESULT|API_EXIT|EXIT)\|(-?\d{1,11})$'
            $records = @($apiSupervisor.Err.GetAwaiter().GetResult() -split '\r?\n' | Where-Object {
                if ($_ -cmatch $pattern) {
                    $number = 0
                    [int]::TryParse($Matches[1], [ref] $number)
                }
            })
        }
        $detail = if ($records.Count) { $records -join ' ; ' } else { 'Sin mensajes estructurados disponibles; no se vuelca stderr.' }
        Record 'Diagnostico supervisor API' 'INFORMACION' ($summary + ' ' + $detail)
    }
    catch {
        Record 'Diagnostico supervisor API' 'NO CONCLUYENTE' ('No se pudo leer el diagnostico seguro; tipo=' + $_.Exception.GetType().Name)
    }
}

function Assert-TlsMetadataIdentity($Metadata) {
    if ($Metadata.Version -isnot [int] -or $Metadata.Version -ne 1 -or $Metadata.ApiPid -isnot [int] -or
        $Metadata.ProviderType -isnot [int] -or $Metadata.KeySpec -isnot [int] -or $Metadata.NativeError -isnot [int] -or
        $Metadata.RunId -cne $runId -or
        $Metadata.ApiPid -ne $verifiedApi.ProcessId -or $Metadata.Sid -cne $sid.Value -or
        $Metadata.CertificateSha256 -cne $pin -or $Metadata.Machine -isnot [bool] -or $Metadata.Machine -or
        $Metadata.Status -cnotin @('Identified', 'Unidentifiable')) {
        throw 'Identidad de metadatos TLS inconsistente.'
    }
    $start = [datetimeoffset]::Parse($Metadata.ApiStartUtc, [Globalization.CultureInfo]::InvariantCulture)
    if ([Math]::Abs(($start.UtcDateTime - ([datetime] $verifiedApi.CreationDate).ToUniversalTime()).TotalMilliseconds) -ge 1) {
        throw 'Fecha de proceso TLS inconsistente.'
    }
    if ($Metadata.Status -ceq 'Identified') {
        if ($Metadata.Family -cnotin @('CAPI','CNG') -or
            ($Metadata.ProviderType -eq 0) -ne ($Metadata.Family -ceq 'CNG') -or
            $Metadata.KeySpec -cnotin @(0,1,2) -or
            ($Metadata.Family -ceq 'CAPI' -and ($Metadata.ProviderType -gt 999 -or $Metadata.KeySpec -eq 0)) -or
            [string]::IsNullOrWhiteSpace($Metadata.Provider) -or [string]::IsNullOrWhiteSpace($Metadata.Container) -or
            $Metadata.Provider.Length -gt 4096 -or $Metadata.Container.Length -gt 4096 -or
            $Metadata.Provider -match '[\x00-\x1f]' -or $Metadata.Container -match '[\x00-\x1f]') {
            throw 'Descripcion del contenedor TLS inconsistente.'
        }
    }
    elseif ($Metadata.Family -cne 'NONE') { throw 'Familia TLS inconsistente.' }
}

function Read-PrivateTlsMetadata {
    Assert-RunDirectory
    Assert-LocalPath $tlsMetadataPath
    if ([IO.Path]::GetDirectoryName($tlsMetadataPath) -ine $runDirectory -or
        [IO.Path]::GetFileName($tlsMetadataPath) -cne 'tls-key-metadata.json') { throw 'Ubicacion TLS inconsistente.' }
    $file = Get-Item -LiteralPath $tlsMetadataPath -Force
    if ($file.PSIsContainer -or $file.Length -gt 65536) { throw 'Archivo TLS no admitido.' }
    $acl = Get-Acl -LiteralPath $tlsMetadataPath
    $rules = @($acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]))
    if ($acl.GetOwner([Security.Principal.SecurityIdentifier]) -ne $sid -or -not $rules.Count -or
        @($rules | Where-Object { $_.IdentityReference -ne $sid -or $_.AccessControlType -ne 'Allow' }).Count -or
        -not @($rules | Where-Object { ($_.FileSystemRights -band [Security.AccessControl.FileSystemRights]::FullControl) -eq [Security.AccessControl.FileSystemRights]::FullControl }).Count) {
        throw 'ACL de metadatos TLS no admitida.'
    }
    $metadata = [IO.File]::ReadAllText($tlsMetadataPath) | ConvertFrom-Json
    Assert-TlsMetadataIdentity $metadata
    return $metadata
}

function Invoke-TlsKeyProbe {
    $metadata = Read-PrivateTlsMetadata
    if ((Get-FileHash -LiteralPath $tlsMetadataPath -Algorithm SHA256).Hash -cne $tlsMetadataHash) {
        throw 'Los metadatos TLS cambiaron entre consultas.'
    }
    # Complete-Native espera la salida del auxiliar: no queda ningun handle suyo durante el cierre.
    $result = Complete-Native (Start-Native $dotnet @($clientDll,'tls-key-check',$tlsMetadataPath)) 15
    if ($result.Code -ne 0 -or $result.Out.Trim() -cnotmatch '^TLS-KEY\|(PRESENT|ABSENT|UNIDENTIFIABLE|INCONCLUSIVE)\|(CAPI|CNG|NONE)\|(-?[0-9]{1,11})$') {
        throw 'Respuesta de consulta TLS no admitida.'
    }
    $state = $Matches[1]; $family = $Matches[2]; $nativeCode = [int]::Parse($Matches[3], [Globalization.CultureInfo]::InvariantCulture)
    if ($state -ceq 'PRESENT' -and $nativeCode -ne 0) { throw 'Presencia TLS sin apertura correcta.' }
    if (($state -cin @('PRESENT','ABSENT')) -and $family -cne $metadata.Family) { throw 'Familia TLS de respuesta inconsistente.' }
    if ($state -ceq 'ABSENT' -and ($family -cne 'CNG' -or $metadata.Provider -cne 'Microsoft Software Key Storage Provider' -or $nativeCode -ne -2146893802)) {
        throw 'Ausencia TLS no acreditada por un proveedor compatible.'
    }
    return [pscustomobject]@{ State=$state; Family=$family; Code=$nativeCode }
}

function Get-TlsCleanupClassification([bool] $Validated, [string] $MetadataStatus, [string] $Before, [string] $After, [bool] $Closed) {
    if (-not $Validated) { return 'NO CONCLUYENTE' }
    if ($MetadataStatus -ceq 'Unidentifiable') { return 'NO IDENTIFICABLE' }
    if (-not $Closed) { return 'NO CONCLUYENTE' }
    if ($After -ceq 'PRESENT') { return 'TODAVIA PRESENTE' }
    if ($Before -ceq 'PRESENT' -and $After -ceq 'ABSENT') { return 'ELIMINACION ACREDITADA' }
    return 'NO CONCLUYENTE'
}

function Assert-TreeWithoutLinks([string] $Path) {
    foreach ($item in Get-ChildItem -LiteralPath $Path -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Punto de reanálisis durante la limpieza.' }
        if ($item.PSIsContainer) { Assert-TreeWithoutLinks $item.FullName }
    }
}

function Copy-BuildSources([string] $Source, [string] $Target) {
    Assert-LocalPath $Source
    [void] [IO.Directory]::CreateDirectory($Target)
    foreach ($file in Get-ChildItem -LiteralPath $Source -Force) {
        if ($file.Name -in @('bin','obj','.git','.vs')) { continue }
        if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Enlace en los archivos de compilación.' }
        $destination = Join-Path $Target $file.Name
        if ($file.PSIsContainer) { Copy-BuildSources $file.FullName $destination }
        elseif ($file.Extension -in @('.cs','.csproj','.sln') -or $file.Name -cin @('appsettings.json','NuGet.Config')) {
            [IO.File]::Copy($file.FullName, $destination)
        }
    }
}

function Record([string] $Step, [string] $Status, [string] $Details) { $results[$Step] = "$Status | $Details" }

function Note-ProcessTracking([string] $Detail) {
    if (-not $processTrackingNotes.Contains($Detail)) { $processTrackingNotes.Add($Detail) }
}

function Record-CleanupFailure($Failure) {
    $script:cleanupFailureNumber++
    # No volcar mensajes nativos, argumentos ni contenido de archivos: pueden contener secretos.
    $knownReasons = @(
        'La relación de procesos no pudo verificarse durante toda la ejecución.',
        'Queda un proceso propio o no se puede descartar la reutilización de su PID.',
        'Un proceso relevante carece de fecha de creación verificable.',
        'Hay un proceso relevante cuya ascendencia no se puede reconstruir.',
        'Quedan recursos de identidad o estado incierto.',
        'La raíz temporal no corresponde a esta ejecución.',
        'La ACL de la ejecución no permite continuar.',
        'Se detectó un punto de reanálisis.',
        'La raíz temporal sigue existiendo.',
        'Cambió el postmaster.',
        'No se acreditó la salida de PostgreSQL.'
    )
    $reason = if ($knownReasons -ccontains $Failure.Exception.Message) { $Failure.Exception.Message }
        else { 'Excepcion no incluida en la lista de mensajes seguros; consultar tipo, categoria y linea.' }
    $details = "Fase=$cleanupStage; recurso=$cleanupTarget; motivo=$reason; tipo=$($Failure.Exception.GetType().Name); HResult=$($Failure.Exception.HResult); categoria=$($Failure.CategoryInfo.Category); linea=$($Failure.InvocationInfo.ScriptLineNumber); seguimientoIncierto=$processTrackingUncertain; hijosSinRegistrar=$unregisteredChildren; preservar=$preserveResources."
    Record "Detalle limpieza $cleanupFailureNumber" 'NO CONCLUYENTE' $details
    if ($processTrackingNotes.Count) {
        Record 'Diagnostico del seguimiento' 'INFORMACION' ($processTrackingNotes -join ' | ')
    }
}

$runId = 'tfg-install-' + [Guid]::NewGuid().ToString('N')
$localData = [Environment]::GetFolderPath('LocalApplicationData')
if (-not $localData) { throw 'Windows no devolvió LocalApplicationData.' }
$runDirectory = Join-Path $localData $runId
$marker = Join-Path $runDirectory 'execution-id'
$passwordFile = Join-Path $runDirectory 'initdb-password.txt'
$pgData = Join-Path $runDirectory 'data'
$pgPidFile = Join-Path $pgData 'postmaster.pid'
$pgLog = Join-Path $runDirectory 'postgresql.log'
$apiPidFile = Join-Path $runDirectory 'api-pid'
$keys = Join-Path $runDirectory 'keys'
$pfx = Join-Path $runDirectory 'server.pfx'
$tlsMetadataPath = Join-Path $runDirectory 'tls-key-metadata.json'
$tlsMetadataHash = ''
$tlsValidated = $false
$tlsMetadataStatus = ''
$tlsBefore = [pscustomobject]@{ State='INCONCLUSIVE'; Family='NONE'; Code=0 }
$tlsAfter = [pscustomobject]@{ State='INCONCLUSIVE'; Family='NONE'; Code=0 }
$apiClosed = $false
$project = [IO.Path]::GetDirectoryName($PSScriptRoot)
$children = [Collections.Generic.List[object]]::new()
$ownedProcesses = @{}
$processSnapshot = @()
$processTrackingUncertain = $false
$processTrackingNotes = [Collections.Generic.List[string]]::new()
$cleanupFailureNumber = 0
$cleanupStage = ''
$cleanupTarget = ''
$unregisteredChildren = 0
$executionStarted = [datetime]::Now
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
$results = [ordered]@{}
foreach ($name in @('Requisitos','Compilación','Clúster','SQL 01','Preflight','Clúster incorrecto',
        'Migraciones','Segunda ejecución','Pérdida de sesión','SQL 02','HTTPS y autenticación','Data Protection',
        'Cierre ordenado de la API','Eliminación del PFX','Material TLS nativo','Limpieza')) {
    Record $name 'NO EJECUTADO' ''
}
if (-not $VerifySessionLoss) { Record 'Pérdida de sesión' 'NO EJECUTADO' 'Prueba opcional: requiere -VerifySessionLoss.' }
$created = $false
$pgStartAttempted = $false
$apiAttempted = $false
$verifiedPostmaster = $null
$verifiedApi = $null
$apiSupervisor = $null
$baselineKeys = $null
$complete = $false
$clean = $false
$preserveResources = $false
$phase = 'Requisitos'
$lastExitCode = $null
$lastSqlState = $null
$lastExecutable = ''
$lastProcessNumber = $null
$lastProcessState = 'NO INICIADO'
$adminSecret = $migratorSecret = $runtimeSecret = $pfxSecret = $null
try {
    Assert-LocalPath $localData
    $pgBin = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'PostgreSQL\17\bin'
    $initdb = Join-Path $pgBin 'initdb.exe'
    $pgCtl = Join-Path $pgBin 'pg_ctl.exe'
    $postgres = Join-Path $pgBin 'postgres.exe'
    $psql = Join-Path $pgBin 'psql.exe'
    if (-not $partialVerification) {
        $dotnet = (Get-Command dotnet.exe -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    }
    foreach ($tool in @($initdb,$pgCtl,$postgres,$psql)) {
        Assert-LocalPath $tool
        if ((Get-Item -LiteralPath $tool).VersionInfo.FileMajorPart -ne 17) { throw 'Se requieren binarios PostgreSQL 17.' }
    }
    if (-not $partialVerification) { Assert-LocalPath $dotnet }
    $current = Get-CimInstance Win32_Process -Filter "ProcessId = $PID"
    if (-not $current -or -not $current.ExecutablePath -or -not $current.CommandLine) { throw 'CIM no devuelve identidad.' }
    $null = @(Get-Listeners)
    $initialSql = Join-Path $PSScriptRoot '01-create-roles-and-database.sql'
    $hardenSql = Join-Path $PSScriptRoot '02-harden-runtime.sql'
    foreach ($file in @($initialSql,$hardenSql)) { Assert-LocalPath $file }
    if (Test-Path -LiteralPath $runDirectory) { throw 'La raíz temporal ya existe.' }
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetOwner($sid)
    $acl.SetAccessRuleProtection($true, $false)
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        $sid, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
    [IO.DirectoryInfo]::new($runDirectory).Create($acl)
    $created = $true
    [IO.File]::WriteAllText($marker, $runId, [Text.UTF8Encoding]::new($false))
    Assert-RunDirectory
    if ($partialVerification) {
        Record $phase 'SUPERADO' "PowerShell $($PSVersionTable.PSVersion), PostgreSQL $((Get-Item $postgres).VersionInfo.FileVersion); modo parcial sin compilacion."
    }
    if (-not $partialVerification) {
    [void] [IO.Directory]::CreateDirectory($keys)
    $sdk = (Invoke-Checked $dotnet @('--version')).Trim()
    if ($sdk -notmatch '^10\.\d+\.\d+$') { throw 'Se requiere el SDK .NET 10 estable.' }
    Record $phase 'SUPERADO' "PowerShell $($PSVersionTable.PSVersion), .NET $sdk, PostgreSQL $((Get-Item $postgres).VersionInfo.FileVersion)."

    $phase = 'Compilación'
    $source = Join-Path $runDirectory 'source'
    Copy-BuildSources (Join-Path $project 'backend') (Join-Path $source 'backend')
    Copy-BuildSources (Join-Path $PSScriptRoot 'FullInstallation') (Join-Path $source 'FullInstallation')
    $restoreConfiguration = Join-Path $runDirectory 'NuGet.Config'
    [IO.File]::WriteAllText($restoreConfiguration,
        '<configuration><packageSources><clear/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>',
        [Text.UTF8Encoding]::new($false))
    foreach ($component in @('backend/TFG.Api/TFG.Api.csproj','backend/TFG.Migrator/TFG.Migrator.csproj','FullInstallation/FullInstallation.csproj')) {
        $componentPath = Join-Path $source $component
        $null = Invoke-Checked $dotnet @('restore',$componentPath,'--disable-build-servers',
            '-nodeReuse:false','--configfile',$restoreConfiguration) -Seconds 300
        $null = Invoke-Checked $dotnet @('build',$componentPath,'-c','Release','--nologo','--no-restore',
            '--disable-build-servers','-p:UseSharedCompilation=false','-nodeReuse:false') -Seconds 300
    }
    $apiDll = Join-Path $source 'backend\TFG.Api\bin\Release\net10.0\TFG.Api.dll'
    $migratorDll = Join-Path $source 'backend\TFG.Migrator\bin\Release\net10.0\TFG.Migrator.dll'
    $clientDll = Join-Path $source 'FullInstallation\bin\Release\net10.0\FullInstallation.dll'
    foreach ($file in @($apiDll,$migratorDll,$clientDll)) { Assert-LocalPath $file }
    Record $phase 'SUPERADO' 'API, migrador y cliente compilados desde una copia temporal sin bin ni obj.'
    }

    $phase = 'Clúster'
    $pgPort = Select-TemporaryPort
    if (-not $partialVerification) { $apiPort = Select-TemporaryPort $pgPort }
    $adminSecret = New-Secret
    $migratorSecret = New-Secret
    $runtimeSecret = New-Secret
    if (-not $partialVerification) { $pfxSecret = New-Secret }
    try {
        Assert-RunDirectory
        # El archivo hereda exclusivamente el acceso del usuario de la raiz privada.
        $passwordStream = [IO.File]::Open($passwordFile, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try {
            $passwordBytes = [Text.Encoding]::ASCII.GetBytes($adminSecret + [Environment]::NewLine)
            try { $passwordStream.Write($passwordBytes, 0, $passwordBytes.Length) }
            finally { [Array]::Clear($passwordBytes, 0, $passwordBytes.Length) }
        }
        finally { $passwordStream.Dispose() }
        Assert-LocalPath $passwordFile
        $null = Invoke-Checked $initdb @('-D',$pgData,'--username=postgres','--auth=scram-sha-256',
            "--pwfile=$passwordFile",'--encoding=UTF8','--no-locale')
    }
    finally {
        if (Test-Path -LiteralPath $passwordFile) {
            Assert-RunDirectory
            Assert-LocalPath $passwordFile
            Remove-Item -LiteralPath $passwordFile -Force
        }
    }
    Assert-LocalPath $pgData
    if ($InitializeOnly) {
        if ([IO.File]::ReadAllText((Join-Path $pgData 'PG_VERSION')).Trim() -cne '17' -or
            (Test-Path -LiteralPath $passwordFile)) { throw 'Inicializacion o retirada de la credencial no acreditadas.' }
        Record $phase 'SUPERADO' 'Solo initdb: codigo 0, PG_VERSION=17 y archivo de contrasena retirado. Sin arranque ni SQL.'
        $complete = $true
    }
    else {
    [IO.File]::AppendAllText((Join-Path $pgData 'postgresql.conf'), [Environment]::NewLine + @'
log_line_prefix = '[%p|%c|%u|%d|%a] '
log_connections = on
log_statement = 'none'
log_min_error_statement = 'panic'
'@ + [Environment]::NewLine)
    if (@(Get-Listeners | Where-Object LocalPort -eq $pgPort).Count) { throw 'El puerto PostgreSQL dejó de estar libre.' }
    $pgStartedAt = [datetime]::Now
    $pgStartAttempted = $true
    $null = Invoke-Checked $pgCtl @('start','-D',$pgData,'-l',$pgLog,'-o',
        "-h 127.0.0.1 -p $pgPort -c cluster_name=$runId",'-w','-t','45') -Seconds 55 -AllowPartialOutput
    $verifiedPostmaster = Get-Postmaster
    Assert-Postmaster
    $null = Invoke-Sql postgres "SELECT current_setting('cluster_name');"
    Record $phase 'SUPERADO' "PID $($verifiedPostmaster.ProcessId), 127.0.0.1:$pgPort, clúster $runId."

    $phase = 'SQL 01'
    Assert-RunDirectory
    Assert-LocalPath $initialSql
    $adaptedSql = ConvertTo-AutomatedProvisioning ([IO.File]::ReadAllText($initialSql))
    $adaptedPath = Join-Path $runDirectory 'sql01-noninteractive.psql'
    [IO.File]::WriteAllText($adaptedPath, $adaptedSql, [Text.UTF8Encoding]::new($false))
    $initial = $adaptedPath.Replace('\','/')
    if ($initial.Contains("'")) { throw 'La ruta del SQL no se puede incluir de forma inequívoca.' }
    $afterInitial = Get-SqlGuard 'tfg_facturacion' 'postgres'
    $migrationLogging = if ($ProvisioningOnly) { '' } else {
        "ALTER ROLE tfg_migrator IN DATABASE tfg_facturacion SET log_statement = 'all';"
    }
    $null = Invoke-Sql postgres @"
SELECT NOT EXISTS (SELECT FROM pg_roles WHERE rolname IN ('tfg_owner','tfg_migrator','tfg_runtime'))
   AND NOT EXISTS (SELECT FROM pg_database WHERE datname = 'tfg_facturacion') AS empty_cluster
\gset
\if :empty_cluster
SET log_statement = 'none';
SET log_min_error_statement = 'panic';
SET log_min_duration_statement = -1;
SET log_min_duration_sample = -1;
SET log_duration = off;
\set ECHO none
\set ECHO_HIDDEN off
\i '$initial'
\else
SELECT 1 / 0;
\endif
$afterInitial
$migrationLogging
"@ -ProvisioningCredentials
    $null = Invoke-Sql tfg_facturacion 'SELECT 1;' -Role tfg_runtime
    if ($ProvisioningOnly) {
        # Los mismos controles de catalogo que la prueba del SQL inicial, sin migraciones.
        $provisioningResult = @(Invoke-Sql tfg_facturacion @'
SELECT (
    (SELECT pg_get_userbyid(datdba) = 'tfg_owner' FROM pg_database WHERE datname = current_database())
    AND (SELECT pg_get_userbyid(nspowner) = 'tfg_owner' FROM pg_namespace WHERE nspname = 'public')
    AND (
        SELECT count(*) = 3 AND bool_and(
            rolcanlogin = (rolname <> 'tfg_owner')
            AND NOT (rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls)
        )
        FROM pg_roles WHERE rolname IN ('tfg_owner', 'tfg_migrator', 'tfg_runtime')
    )
    AND EXISTS (
        SELECT 1 FROM pg_auth_members
        WHERE roleid = 'tfg_owner'::regrole AND member = 'tfg_migrator'::regrole
          AND inherit_option AND set_option AND NOT admin_option
    )
    AND pg_has_role('tfg_migrator', 'tfg_owner', 'USAGE')
    AND pg_has_role('tfg_migrator', 'tfg_owner', 'SET')
    AND NOT pg_has_role('tfg_runtime', 'tfg_owner', 'MEMBER')
    AND has_database_privilege('tfg_runtime', current_database(), 'CONNECT')
    AND NOT has_database_privilege('tfg_runtime', current_database(), 'CREATE')
    AND NOT has_database_privilege('tfg_runtime', current_database(), 'TEMP')
    AND has_schema_privilege('tfg_runtime', 'public', 'USAGE')
    AND NOT has_schema_privilege('tfg_runtime', 'public', 'CREATE')
) IS TRUE;
'@)
        if ($provisioningResult.Count -ne 1 -or $provisioningResult[0] -cne 't') {
            throw 'El aprovisionamiento no cumple los controles de propietarios, roles y privilegios.'
        }
        Record $phase 'SUPERADO' 'Copia adaptada de SQL 01; autenticacion runtime, propietarios de base y public, atributos, membresias y privilegios minimos verificados. Original intacto.'
        $complete = $true
    }
    else {
    Record $phase 'SUPERADO' 'Copia de SQL 01 adaptada solo en las dos solicitudes de contrasena; original intacto y autenticacion runtime comprobada. Credenciales fuera de archivos, argumentos e informes.'

    $phase = 'Preflight'
    $preflight = Complete-Native (Start-Migrator preflight) 45
    if ($preflight.Code -ne 0 -or $preflight.Out -notmatch 'PREFLIGHT APTO') { throw 'Preflight no aprobado.' }
    Record $phase 'SUPERADO' 'Destino, propietarios, roles, permisos y esquema vacío aprobados.'

    $phase = 'Clúster incorrecto'
    $wrong = 'tfg-install-' + [Guid]::NewGuid().ToString('N')
    $negative = Complete-Native (Start-Migrator migrate-isolated-installation $wrong) 45
    $historyAbsent = Invoke-Sql tfg_facturacion "SELECT to_regclass('public.""__EFMigrationsHistory""') IS NULL;"
    if ($negative.Code -ne 1 -or $negative.Err -notmatch 'cluster_name' -or $historyAbsent -cne 't') {
        throw 'No se acreditó el rechazo antes de crear el historial.'
    }
    Record $phase 'SUPERADO' 'Identificador rechazado e historial ausente.'

    $phase = 'Migraciones'
    $before = Get-PgLog
    $applied = Complete-Native (Start-Migrator migrate-isolated-installation) 180
    $after = Get-PgLog
    if (-not $after.StartsWith($before, [StringComparison]::Ordinal)) { throw 'El registro cambió durante la migración.' }
    $backendId = Get-MigrationEvidence $after.Substring($before.Length) -RequireDdl
    $expected = @([regex]::Matches([IO.File]::ReadAllText((Join-Path $source 'backend\TFG.Migrator\Preflight\PreflightEvaluator.cs')),
        '"(\d{14}_[A-Za-z0-9]+)"') | ForEach-Object { $_.Groups[1].Value })
    $history = @(Invoke-Sql tfg_facturacion 'SELECT "MigrationId" FROM public."__EFMigrationsHistory" ORDER BY 1;')
    if ($applied.Code -ne 0 -or $applied.Out -notmatch 'pendientes=17\.' -or $expected.Count -ne 17 -or
        ($history -join '|') -cne ($expected -join '|')) { throw 'Las 17 migraciones no coinciden con el historial.' }
    Record $phase 'SUPERADO' "Sesión SQL $backendId. Historial: $($history -join ', ')."

    $phase = 'Segunda ejecución'
    $again = Complete-Native (Start-Migrator migrate-isolated-installation) 60
    $secondHistory = @(Invoke-Sql tfg_facturacion 'SELECT "MigrationId" FROM public."__EFMigrationsHistory" ORDER BY 1;')
    if ($again.Code -ne 0 -or $again.Out -notmatch 'pendientes=0\.' -or
        ($secondHistory -join '|') -cne ($history -join '|')) { throw 'La segunda ejecución no fue idempotente.' }
    Record $phase 'SUPERADO' 'Cero pendientes e historial idéntico.'

    $phase = 'SQL 02'
    $sql02Check = 'Preparar ruta y ejecutar SQL 02 con comprobacion de destino'
    $sql02Marker = 'NO EVALUADO'
    $sql02Discrepancies = @()
    $sql02MatrixDiagnostic = 'NO NECESARIO'
    try {
    $harden = $hardenSql.Replace('\','/')
    if ($harden.Contains("'")) { throw 'La ruta del SQL no se puede incluir de forma inequívoca.' }
    $afterHarden = Get-SqlGuard 'tfg_facturacion' 'postgres'
    $result = @(Invoke-Sql tfg_facturacion @"
BEGIN;
\i '$harden'
$afterHarden
SELECT CASE WHEN has_table_privilege('tfg_runtime','public."Customer"','SELECT')
                AND has_table_privilege('tfg_runtime','public."Customer"','INSERT')
                AND NOT has_table_privilege('tfg_runtime','public."Customer"','DELETE')
                AND (SELECT count(*)=3 FROM pg_class
                     WHERE oid IN ('public."Customer"'::regclass,'public."Organization"'::regclass,
                                   'public."OrganizationMembership"'::regclass)
                     AND relrowsecurity AND relforcerowsecurity)
            THEN 'HARDEN-OK' ELSE 'HARDEN-FAIL' END;
COMMIT;
"@)
    $sql02Marker = if ($result -ccontains 'HARDEN-OK') { 'ENCONTRADO' } else { 'AUSENTE' }
    $sql02Discrepancies = @($result | Where-Object { $_ -match '^[^|]+\|(?:SELECT|INSERT|UPDATE|DELETE|TRUNCATE|REFERENCES|TRIGGER)\|[tf]\|[tf]\|f$' })
    $sql02Check = if ($sql02Marker -eq 'AUSENTE') { 'Marcador HARDEN-OK de privilegios basicos y RLS' }
        else { 'Filas discrepantes de la matriz del SQL oficial' }
    if ($result -cnotcontains 'HARDEN-OK' -or $sql02Discrepancies.Count) {
        throw 'La validación posterior de privilegios o RLS detectó una discrepancia.'
    }
    # Completa las tablas ausentes de la consulta final del SQL oficial, sin alterar ese archivo.
    $sql02Check = 'Extraer contrato de privilegios y comprobar sus 25 tablas'
    $grants = [regex]::Matches(([IO.File]::ReadAllText($hardenSql) -replace '(?m)--[^\r\n]*',''),
        '(?is)GRANT\s+([A-Z,\s]+)\s+ON\s+TABLE\s+(.*?)\s+TO\s+tfg_runtime\s*;')
    $matrix = @{}
    foreach ($grant in $grants) {
        foreach ($table in [regex]::Matches($grant.Groups[2].Value, 'public\."([A-Za-z][A-Za-z0-9_]*)"')) {
            $matrix[$table.Groups[1].Value] = @($grant.Groups[1].Value.Split(',') | ForEach-Object { $_.Trim().ToUpperInvariant() })
        }
    }
    if ($matrix.Count -ne 25) { throw 'El contrato de privilegios cambió: revisar la matriz del lanzador.' }
    $values = @($matrix.Keys | Sort-Object | ForEach-Object {
        $table = $_
        foreach ($privilege in @('SELECT','INSERT','UPDATE','DELETE','TRUNCATE','REFERENCES','TRIGGER')) {
            $expectedPrivilege = if ($privilege -in $matrix[$table]) { 'true' } else { 'false' }
            "('public.""$table""','$privilege',$expectedPrivilege)"
        }
    }) -join ','
    $sql02Check = 'Comparar matriz completa de privilegios runtime'
    $actual = Invoke-Sql tfg_facturacion @"
SELECT bool_and(has_table_privilege('tfg_runtime',relation,privilege)=expected)
FROM (VALUES $values) AS contract(relation,privilege,expected);
"@
    if ($actual -cne 't') {
        # Solo si falla el agregado, consultar las filas que explican la discrepancia.
        try {
            $sql02Discrepancies = @(Invoke-Sql tfg_facturacion @"
SELECT relation, privilege, expected, has_table_privilege('tfg_runtime',relation,privilege),
       has_table_privilege('tfg_runtime',relation,privilege)=expected
FROM (VALUES $values) AS contract(relation,privilege,expected)
WHERE has_table_privilege('tfg_runtime',relation,privilege) IS DISTINCT FROM expected;
"@)
            $sql02MatrixDiagnostic = 'CONSULTADO'
        }
        catch { $sql02MatrixDiagnostic = 'NO DISPONIBLE; fallo al consultar las filas discrepantes' }
        throw 'Discrepancia en la matriz completa de privilegios runtime.'
    }
    $sql02Check = 'Comprobar propietarios, Customer.IsActive y RLS de tablas empresariales'
    $structure = Invoke-Sql tfg_facturacion @'
SELECT NOT EXISTS (SELECT FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                   WHERE n.nspname='public' AND c.relkind='r' AND pg_get_userbyid(c.relowner)<>'tfg_owner')
   AND EXISTS (SELECT FROM information_schema.columns
               WHERE table_schema='public' AND table_name='Customer' AND column_name='IsActive')
   AND NOT EXISTS (SELECT FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                   WHERE n.nspname='public' AND c.relkind='r' AND c.relname NOT LIKE 'AspNet%'
                     AND c.relname<>'__EFMigrationsHistory'
                     AND (NOT c.relrowsecurity OR NOT c.relforcerowsecurity
                       OR NOT EXISTS (SELECT FROM pg_policy p WHERE p.polrelid=c.oid)));
'@
    if ($structure -cne 't') { throw 'Discrepancia en propietarios, esquema o RLS de las tablas empresariales.' }
    Record $phase 'SUPERADO' 'SQL oficial, matriz de permisos y RLS/FORCE del alta y clientes verificados.'
    }
    catch {
        # Admitir solo nombres de tablas, privilegios y booleanos; nunca volcar la salida completa.
        $safeRows = @($sql02Discrepancies | Where-Object {
            $_ -cmatch '^(?:public\.)?(?:"[A-Za-z_][A-Za-z0-9_]*"|[A-Za-z_][A-Za-z0-9_]*)\|(?:SELECT|INSERT|UPDATE|DELETE|TRUNCATE|REFERENCES|TRIGGER)\|[tf]\|[tf]\|f$'
        })
        $rowDetails = if ($safeRows.Count) { $safeRows -join ' ; ' } else { 'NINGUNA FILA SEGURA DISPONIBLE' }
        Record 'Diagnostico SQL 02' 'FALLIDO' "Comprobacion=$sql02Check; HARDEN-OK=$sql02Marker; discrepancias=$($sql02Discrepancies.Count); filas (tabla|privilegio|esperado|efectivo|coincide)=$rowDetails; consulta adicional=$sql02MatrixDiagnostic."
        throw
    }

    $phase = 'Data Protection'
    $baselineKeys = @(Get-KeyInventory)
    $phase = 'HTTPS y autenticación'
    $httpsCheck = 'Generar certificado temporal'
    $pin = (Invoke-Checked $dotnet @($clientDll,'certificate',$pfx) @{ TFG_INSTALLATION_PFX_PASSWORD = $pfxSecret }).Trim()
    if ($pin -notmatch '^[0-9A-F]{64}$') { throw 'No se recibió la huella del certificado temporal.' }
    Assert-LocalPath $pfx
    $httpsCheck = 'Verificar cluster y disponibilidad del puerto HTTPS'
    Assert-Postmaster
    if (@(Get-Listeners | Where-Object LocalPort -eq $apiPort).Count) { throw 'El puerto HTTPS dejó de estar libre.' }
    $httpsCheck = 'Delimitar log antes del arranque de la API'
    $runtimeLogBeforeApi = Get-PgLog
    $apiAttempted = $true
    $httpsCheck = 'Lanzar supervisor de la API'
    $apiSupervisor = Start-Native $dotnet @($clientDll,'api',$dotnet,$apiDll,$apiPidFile) @{
        ASPNETCORE_ENVIRONMENT = 'InstallationVerification'
        ASPNETCORE_PREVENTHOSTINGSTARTUP = 'true'
        ASPNETCORE_URLS = "https://127.0.0.1:$apiPort"
        TFG_INSTALLATION_TEST_KEY_DIRECTORY = $keys
        Kestrel__Certificates__Default__Path = $pfx
        Kestrel__Certificates__Default__Password = $pfxSecret
        Database__Host = '127.0.0.1'
        Database__Port = "$pgPort"
        Database__Name = 'tfg_facturacion'
        Database__Username = 'tfg_runtime'
        Database__Password = $runtimeSecret
        Logging__EventLog__LogLevel__Default = 'None'
    }
    $httpsCheck = 'Esperar listener HTTPS y marcador PID de la API'
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($apiSupervisor.Process.HasExited) { throw 'La API no llegó a iniciar el listener protegido.' }
        $listeners = @(Get-Listeners | Where-Object LocalPort -eq $apiPort)
        if ($listeners.Count -and (Test-Path -LiteralPath $apiPidFile)) { break }
        Start-Sleep -Milliseconds 100
    } until ($timer.Elapsed.TotalSeconds -ge 30)
    $httpsCheck = 'Verificar identidad de la API y listener exclusivo'
    $verifiedApi = Get-OwnedApi
    Assert-OwnedListener $apiPort $verifiedApi.ProcessId
    $httpsCheck = 'Ejecutar cliente HTTPS autenticado'
    $http = Complete-Native (Start-Native $dotnet @($clientDll,'verify',"$apiPort",$pin)) 180
    $httpEvidence = @($http.Out -split '\r?\n' | Where-Object { $_ -match '^[\p{L}\p{N} +]+: HTTP [0-9]{3}(, esperado [0-9]{3})?\.$' })
    Record 'Evidencias HTTP' 'INFORMACION' "Codigo cliente=$($http.Code); reconocidas=$($httpEvidence.Count); esperadas=15."
    foreach ($check in $httpEvidence) { Write-Host $check }
    if ($http.Code -ne 0 -or $httpEvidence.Count -ne 15) { throw 'El flujo HTTPS autenticado no se completó.' }
    $httpsCheck = 'Verificar listeners y evidencia de conexion runtime'
    Assert-OwnedListener $apiPort $verifiedApi.ProcessId
    Assert-Postmaster
    $httpsCheck = 'Verificar conexiones runtime posteriores al arranque de la API'
    $runtimeLogAfterApi = Get-PgLog
    if (-not $runtimeLogAfterApi.StartsWith($runtimeLogBeforeApi, [StringComparison]::Ordinal)) {
        Record 'Evidencia conexion runtime' 'NO CONCLUYENTE' 'El log no conserva el prefijo anterior al arranque; coincidencias no evaluables.'
        throw 'El registro PostgreSQL cambio o se trunco; no se puede delimitar la evidencia runtime.'
    }
    $runtimeWindow = $runtimeLogAfterApi.Substring($runtimeLogBeforeApi.Length)
    # Una linea empezada antes del limite no acredita una conexion nueva.
    if ($runtimeLogBeforeApi.Length -gt 0 -and -not $runtimeLogBeforeApi.EndsWith("`n", [StringComparison]::Ordinal)) {
        $lineEnd = $runtimeWindow.IndexOf("`n", [StringComparison]::Ordinal)
        $runtimeWindow = if ($lineEnd -ge 0) { $runtimeWindow.Substring($lineEnd + 1) } else { '' }
    }
    # %c identifica la sesion; %a puede estar vacio o contener corchetes como [unknown].
    $runtimePrefix = '(?m)^\[[1-9][0-9]*\|[0-9a-fA-F]+\.[0-9a-fA-F]+\|tfg_runtime\|tfg_facturacion\|[^|\r\n]*\][ \t]+'
    $runtimePrefixCount = [regex]::Matches($runtimeWindow, $runtimePrefix).Count
    $runtimeMatches = [regex]::Matches($runtimeWindow, $runtimePrefix + 'LOG:[ \t]+connection authorized:(?=[ \t]|\r?$)')
    Record 'Evidencia conexion runtime' 'INFORMACION' "Caracteres previos=$($runtimeLogBeforeApi.Length); caracteres nuevos evaluados=$($runtimeWindow.Length); prefijos runtime=$runtimePrefixCount; conexiones autorizadas=$($runtimeMatches.Count)."
    if ($runtimeMatches.Count -eq 0) {
        throw 'No consta una sesión runtime en el clúster temporal.'
    }
    Record $phase 'SUPERADO' 'TLS con SAN y huella, antifalsificación, alta, sesión, cliente y cierre.'

    $phase = 'Data Protection'
    Assert-LocalPath $keys
    if (-not @(Get-ChildItem -LiteralPath $keys -File -Filter 'key-*.xml').Count) { throw 'No se observó el anillo temporal.' }
    if ((@(Get-KeyInventory) -join '|') -cne ($baselineKeys -join '|')) { throw 'Cambió el inventario del anillo habitual.' }
    Record $phase 'SUPERADO' 'Anillo temporal creado e inventario habitual idéntico.'
    $complete = $true
    if ($VerifySessionLoss) {
        $phase = 'Pérdida de sesión'
        Invoke-SessionLossVerification
    }
    }
    }
}
catch {
    $complete = $false
    if ($phase -eq 'HTTPS y autenticación') {
        Record 'Diagnostico HTTPS' 'FALLIDO' "Comprobacion=$httpsCheck; tipo=$($_.Exception.GetType().Name); HResult=$($_.Exception.HResult); linea=$($_.InvocationInfo.ScriptLineNumber)."
        Record-ApiSupervisorDiagnostic
    }
    $exitDescription = if ($null -eq $lastExitCode) { 'NO DISPONIBLE' } else { [string] $lastExitCode }
    Record $phase 'FALLIDO' "Categoría: $($_.CategoryInfo.Category). Último proceso: $lastExecutable, estado $lastProcessState, código $exitDescription. SQLSTATE: $lastSqlState."
    if ($phase -eq 'Pérdida de sesión' -and -not $preserveResources) {
        Record $phase 'NO CONCLUYENTE' 'No se obtuvo toda la evidencia del aborto tras la pérdida de sesión.'
    }
}
finally {
    $cleanupUncertain = $false
    $cleanupTarget = $runDirectory
    # Reintentar tambien si una excepcion impidio retirar la credencial en el bloque local.
    if ($created -and (Test-Path -LiteralPath $passwordFile)) {
        try {
            $cleanupStage = 'Validar y retirar archivo de contrasena temporal'
            $cleanupTarget = $passwordFile
            Assert-RunDirectory
            Assert-LocalPath $passwordFile
            Remove-Item -LiteralPath $passwordFile -Force
        }
        catch {
            Record-CleanupFailure $_
            $cleanupUncertain = $true
            $complete = $false
            Record 'Credencial temporal' 'FALLIDO' 'No se pudo eliminar el archivo privado de contrasena de esta ejecucion.'
        }
    }
    if ($apiAttempted) {
        try {
            if (-not $apiSupervisor -or $apiSupervisor.Process.HasExited) { throw 'No se puede consultar TLS antes del cierre.' }
            $verifiedApi = Get-OwnedApi
            $metadata = Read-PrivateTlsMetadata
            $tlsMetadataHash = (Get-FileHash -LiteralPath $tlsMetadataPath -Algorithm SHA256).Hash
            $tlsValidated = $true
            $tlsMetadataStatus = $metadata.Status
            if ($tlsMetadataStatus -ceq 'Identified') { $tlsBefore = Invoke-TlsKeyProbe }
            else { $tlsBefore = [pscustomobject]@{ State='UNIDENTIFIABLE'; Family='NONE'; Code=[int] $metadata.NativeError } }
        }
        catch {
            Record 'Diagnostico TLS previo' 'NO CONCLUYENTE' ('Consulta previa no acreditada; tipo=' + $_.Exception.GetType().Name)
        }
        try {
            $cleanupStage = 'Cierre y comprobacion de salida de la API'
            $cleanupTarget = 'Supervisor y listener de la API temporal'
            if (-not $apiSupervisor) { throw 'No se conoce el supervisor de la API.' }
            if (-not $apiSupervisor.Process.HasExited) {
                $verifiedApi = Get-OwnedApi
                $apiSupervisor.Process.StandardInput.WriteLine('stop')
                $apiSupervisor.Process.StandardInput.Close()
                $stopApi = Complete-Native $apiSupervisor 25
                if ($stopApi.Code -ne 0) { throw 'El cierre de la API no fue ordenado.' }
                Record 'Cierre ordenado de la API' 'SUPERADO' 'El supervisor confirmó la finalización ordenada.'
            }
            elseif ($apiSupervisor.Process.ExitCode -ne 0) { throw 'La API o su supervisor terminaron inesperadamente.' }
            if (-not $verifiedApi -or
                (Get-CimInstance Win32_Process -Filter "ProcessId = $($verifiedApi.ProcessId)") -or
                @(Get-Listeners | Where-Object LocalPort -eq $apiPort).Count) { throw 'No se acreditó la salida de la API.' }
            $apiClosed = $true
        }
        catch {
            Record-CleanupFailure $_
            $cleanupUncertain = $true
            Record 'Cierre ordenado de la API' 'NO CONCLUYENTE' 'No se pudo acreditar la finalización ordenada.'
        }
        Record-ApiSupervisorDiagnostic
        if ($tlsValidated -and $apiClosed -and $tlsMetadataStatus -ceq 'Identified') {
            try { $tlsAfter = Invoke-TlsKeyProbe }
            catch { Record 'Diagnostico TLS posterior' 'NO CONCLUYENTE' ('Consulta posterior no acreditada; tipo=' + $_.Exception.GetType().Name) }
        }
        $tlsClassification = Get-TlsCleanupClassification $tlsValidated $tlsMetadataStatus $tlsBefore.State $tlsAfter.State $apiClosed
        $tlsReportStatus = if ($tlsClassification -ceq 'ELIMINACION ACREDITADA') { 'SUPERADO' } else { $tlsClassification }
        Record 'Material TLS nativo' $tlsReportStatus "Resultado=$tlsClassification; familia=$($tlsBefore.Family); previo=$($tlsBefore.State); posterior=$($tlsAfter.State); codigo previo=$($tlsBefore.Code); codigo posterior=$($tlsAfter.Code); cierre acreditado=$apiClosed."
        if ($tlsValidated -and $tlsClassification -cne 'ELIMINACION ACREDITADA') {
            try {
                # Conservar la identidad tecnica en un artefacto privado si queda una comprobacion pendiente.
                $null = Read-PrivateTlsMetadata
                if ((Get-FileHash -LiteralPath $tlsMetadataPath).Hash -cne $tlsMetadataHash) { throw 'Metadatos TLS modificados.' }
                $auditParent = $project
                foreach ($part in @('artifacts','diagnostics')) {
                    Assert-LocalPath $auditParent
                    $auditParent = Join-Path $auditParent $part
                    if (-not (Test-Path -LiteralPath $auditParent)) { [void] [IO.Directory]::CreateDirectory($auditParent) }
                }
                Assert-LocalPath $auditParent
                $auditDirectory = Join-Path $auditParent ('tls-private-' + $runId)
                if (Test-Path -LiteralPath $auditDirectory) { throw 'El artefacto TLS ya existe.' }
                $auditAcl = [Security.AccessControl.DirectorySecurity]::new()
                $auditAcl.SetOwner($sid)
                $auditAcl.SetAccessRuleProtection($true,$false)
                $auditAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
                [IO.DirectoryInfo]::new($auditDirectory).Create($auditAcl)
                Assert-LocalPath $auditDirectory
                [IO.File]::Copy($tlsMetadataPath, (Join-Path $auditDirectory 'tls-key-metadata.json'), $false)
                Record 'Evidencia privada TLS' 'CONSERVADA' "Metadatos tecnicos privados en $auditDirectory; sin claves ni contrasenas."
            }
            catch { Record 'Evidencia privada TLS' 'NO CONCLUYENTE' ('No se pudo conservar el artefacto privado; tipo=' + $_.Exception.GetType().Name) }
        }
    }
    if ($pgStartAttempted) {
        try {
            $cleanupStage = 'Verificar identidad PostgreSQL antes de detener'
            $cleanupTarget = $pgData
            if (Test-Path -LiteralPath $pgPidFile) {
                $candidate = Get-Postmaster
                if ($verifiedPostmaster -and ($candidate.ProcessId -ne $verifiedPostmaster.ProcessId -or
                    $candidate.CreationDate -ne $verifiedPostmaster.CreationDate)) { throw 'Cambió el postmaster.' }
                $verifiedPostmaster = $candidate
                $cleanupStage = 'Ejecutar pg_ctl stop del cluster temporal'
                $null = Invoke-Checked $pgCtl @('stop','-D',$pgData,'-m','fast','-w','-t','30') -Seconds 40 -AllowPartialOutput
            }
            $cleanupStage = 'Acreditar salida de PostgreSQL y puerto libre'
            if (-not $verifiedPostmaster -or
                (Get-CimInstance Win32_Process -Filter "ProcessId = $($verifiedPostmaster.ProcessId)") -or
                @(Get-Listeners | Where-Object LocalPort -eq $pgPort).Count) { throw 'No se acreditó la salida de PostgreSQL.' }
            $cleanupStage = 'Actualizar inventario despues de detener PostgreSQL'
            Update-OwnedProcesses
            Record 'Detencion PostgreSQL temporal' 'SUPERADO' 'Salida del postmaster y puerto temporal libre acreditados.'
        }
        catch { Record-CleanupFailure $_; $cleanupUncertain = $true }
    }
    if ($null -ne $baselineKeys) {
        try {
            $cleanupStage = 'Comparar inventario habitual de Data Protection'
            $cleanupTarget = 'Inventario de claves; no se registra su contenido'
            if ((@(Get-KeyInventory) -join '|') -cne ($baselineKeys -join '|')) { throw 'Cambió el anillo habitual.' }
        }
        catch {
            Record-CleanupFailure $_
            $cleanupUncertain = $true
            $complete = $false
            Record 'Data Protection' 'FALLIDO' 'No se acreditó que el repositorio habitual permaneciera intacto.'
        }
    }
    if ($created) {
        try { Assert-OwnedProcessesExited }
        catch { Record-CleanupFailure $_; $cleanupUncertain = $true }
    }
    foreach ($child in $children) {
        $cleanupStage = 'Comprobar y disponer handle de proceso lanzado'
        $cleanupTarget = "PID $($child.ProcessNumber), ejecutable $([IO.Path]::GetFileName($child.Executable))"
        try {
            if (-not $child.Process.HasExited) {
                $cleanupUncertain = $true
                Record "Proceso activo $($child.ProcessNumber)" 'NO CONCLUYENTE' $cleanupTarget
            }
            $child.Process.StartInfo.EnvironmentVariables.Clear()
            $child.Process.Dispose()
        }
        catch { Record-CleanupFailure $_; $cleanupUncertain = $true }
    }
    if ($created) {
        try {
            $cleanupStage = 'Decidir si se permite retirar el directorio temporal'
            $cleanupTarget = $runDirectory
            if ($cleanupUncertain -or $preserveResources) { throw 'Quedan recursos de identidad o estado incierto.' }
            $cleanupStage = 'Validar identidad, marcador y ACL del directorio temporal'
            Assert-RunDirectory
            $cleanupStage = 'Comprobar arbol sin puntos de reanalisis'
            Assert-TreeWithoutLinks $runDirectory
            # El marcador se conserva hasta haber retirado los demás archivos.
            foreach ($item in Get-ChildItem -LiteralPath $runDirectory -Force | Where-Object FullName -ine $marker) {
                $cleanupStage = 'Validar recurso antes de retirarlo'
                $cleanupTarget = $item.FullName
                Assert-RunDirectory
                Assert-LocalPath $item.FullName
                if ($item.PSIsContainer) { Assert-TreeWithoutLinks $item.FullName }
                $cleanupStage = 'Retirar recurso propio'
                Remove-Item -LiteralPath $item.FullName -Recurse -Force
            }
            $cleanupStage = 'Validar raiz antes de retirar el marcador'
            $cleanupTarget = $runDirectory
            Assert-RunDirectory
            $cleanupStage = 'Retirar marcador de la ejecucion'
            $cleanupTarget = $marker
            Remove-Item -LiteralPath $marker -Force
            $cleanupStage = 'Eliminar raiz temporal vacia y comprobar su ausencia'
            $cleanupTarget = $runDirectory
            [IO.Directory]::Delete($runDirectory)
            if (Test-Path -LiteralPath $runDirectory) { throw 'La raíz temporal sigue existiendo.' }
            $clean = $true
            if (-not $partialVerification) {
                Record 'Eliminación del PFX' 'SUPERADO' 'El archivo PFX de esta ejecución ya no existe.'
            }
            $cleanupDetail = if ($partialVerification) { 'Verificacion parcial: sin procesos ni directorio propios.' }
                else { 'Sin procesos identificados ni directorio propios. El resultado criptográfico se informa por separado en Material TLS nativo.' }
            Record 'Limpieza' 'SUPERADO' $cleanupDetail
        }
        catch {
            Record-CleanupFailure $_
            if (-not $partialVerification) {
                Record 'Eliminación del PFX' 'NO CONCLUYENTE' 'La limpieza no se completó. No se acredita la retirada del archivo PFX.'
            }
            Record 'Limpieza' 'NO CONCLUYENTE' "Se conservan los recursos restantes en $runDirectory."
        }
    }
    $adminSecret = $migratorSecret = $runtimeSecret = $pfxSecret = $null
    $nativeResults = @($children | ForEach-Object {
        "NATIVO | $([IO.Path]::GetFileName($_.Executable)); PID $($_.ProcessNumber); estado $($_.State); codigo $(if ($null -eq $_.ExitCode) { 'NO DISPONIBLE' } else { $_.ExitCode })."
    })
    $children.Clear()
    Write-Host "FacturaFlow | $runId"
    foreach ($entry in $results.GetEnumerator()) { Write-Host "$($entry.Key) | $($entry.Value)" }
    try {
        $reportRoot = Join-Path $project 'artifacts'
        if (Test-Path -LiteralPath $reportRoot) { Assert-LocalPath $reportRoot }
        else { [void] [IO.Directory]::CreateDirectory($reportRoot) }
        $reportDirectory = Join-Path $reportRoot 'diagnostics'
        if (Test-Path -LiteralPath $reportDirectory) { Assert-LocalPath $reportDirectory }
        else { [void] [IO.Directory]::CreateDirectory($reportDirectory) }
        Assert-LocalPath $reportDirectory
        $report = Join-Path $reportDirectory ("full-installation-$runId.txt")
        $lines = @("FacturaFlow | $runId") + @($results.GetEnumerator() | ForEach-Object { "$($_.Key) | $($_.Value)" })
        $lines += $nativeResults
        $lines += @($ownedProcesses.Values | Sort-Object CreationDate,ProcessId | ForEach-Object {
            "PROCESO | PID $($_.ProcessId), padre $($_.ParentProcessId), creado $($_.CreationDate.ToString('o')), $($_.ExecutablePath), $($_.Relation), fin observado $($_.ExitedAt)."
        })
        $lines += @($processTrackingNotes | ForEach-Object { "SEGUIMIENTO | $_" })
        if ($InitializeOnly) { $lines += 'ALCANCE | Solo inicializacion y limpieza de un cluster nuevo; sin servidor, API, SQL ni migraciones.' }
        elseif ($ProvisioningOnly) { $lines += 'ALCANCE | Cluster nuevo, SQL 01 adaptado y controles de aprovisionamiento; sin compilacion, migraciones, SQL 02 ni API.' }
        else {
            $lines += 'LIMITACIÓN | TLS-01 comprueba solo el contenedor identificado de esta ejecucion; no elimina claves nativas ni audita todo el perfil criptografico. CAPI puede resultar no concluyente.'
            $lines += 'ALCANCE | Prueba HTTP de instalación. Las 29 pruebas de aislamiento RLS se ejecutan por separado.'
        }
        [IO.File]::WriteAllLines($report, $lines, [Text.UTF8Encoding]::new($false))
        Write-Host "Informe: $report"
    }
    catch { $complete = $false; Write-Warning 'No se pudo guardar el informe. Se conserva el resumen de consola.' }
}
if (-not $complete -or -not $clean) { throw 'La verificación integral no se completó.' }
