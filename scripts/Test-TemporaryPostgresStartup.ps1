[CmdletBinding()]
param(
    [switch] $ConfirmStartup,
    [switch] $VerifyInitialProvisioning
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $ConfirmStartup) {
    throw 'El arranque temporal requiere autorización expresa y el parámetro -ConfirmStartup.'
}

function ConvertTo-CanonicalLocalPath([string] $Path) {
    $Path = $Path.Replace('/', '\')
    if ($Path -notmatch '^[A-Za-z]:\\' -or $Path -match '[%"!]' -or
        $Path.Substring(2).Contains(':')) {
        throw "Ruta local no canónica: $Path"
    }
    $fullPath = [IO.Path]::GetFullPath($Path)
    if (-not [string]::Equals($fullPath, $Path, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Ruta local no canónica: $Path"
    }
    $fullPath
}

function Assert-LocalPath([string] $Path) {
    $Path = ConvertTo-CanonicalLocalPath $Path
    for ($current = $Path; $current; $current = [IO.Path]::GetDirectoryName($current)) {
        $item = Get-Item -LiteralPath $current -Force
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Punto de reanálisis en la ruta: $current"
        }
        if ($current -eq [IO.Path]::GetPathRoot($current)) { break }
    }
}

function ConvertFrom-PostgresOutput([byte[]] $Bytes) {
    try { return [Text.UTF8Encoding]::new($false, $true).GetString($Bytes).TrimStart([char]0xFEFF) }
    catch [Text.DecoderFallbackException] {
        $oem = [Globalization.CultureInfo]::CurrentCulture.TextInfo.OEMCodePage
        return [Text.Encoding]::GetEncoding($oem).GetString($Bytes)
    }
}

function Invoke-PostgresPhase([string] $Phase, [string] $Executable, [string[]] $Arguments) {
    $name = Split-Path -Leaf $Executable
    Write-Host "[$Phase] $name"
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $Executable
    # Estos argumentos fijos no contienen comillas internas ni barras inversas al final.
    $start.Arguments = ($Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
    $start.WorkingDirectory = $runDirectory
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($key in @($start.EnvironmentVariables.Keys)) {
        if ($key -like 'PG*') { $start.EnvironmentVariables.Remove($key) }
    }
    $process = [Diagnostics.Process]::Start($start)
    $streams = @()
    try {
        $streams = @(
            @{ Name = 'stdout'; Pipe = $process.StandardOutput.BaseStream; Buffer = [byte[]]::new(4096); Output = [IO.MemoryStream]::new(); Read = $null }
            @{ Name = 'stderr'; Pipe = $process.StandardError.BaseStream; Buffer = [byte[]]::new(4096); Output = [IO.MemoryStream]::new(); Read = $null }
        )
        foreach ($stream in $streams) {
            $stream.Read = $stream.Pipe.ReadAsync($stream.Buffer, 0, $stream.Buffer.Length)
        }
        $drain = $null
        do {
            foreach ($stream in $streams) {
                if ($stream.Read -and $stream.Read.IsCompleted) {
                    $count = $stream.Read.GetAwaiter().GetResult()
                    $stream.Read = $null
                    if ($count -gt 0) {
                        $stream.Output.Write($stream.Buffer, 0, $count)
                        $stream.Read = $stream.Pipe.ReadAsync($stream.Buffer, 0, $stream.Buffer.Length)
                    }
                }
            }
            if (-not $drain -and $process.WaitForExit(20)) {
                # Un proceso descendiente puede mantener abierta una tubería redirigida después de que termine pg_ctl.
                $drain = [Diagnostics.Stopwatch]::StartNew()
            }
            elseif ($drain) { Start-Sleep -Milliseconds 10 }
        } until ($drain -and (($null -eq $streams[0].Read -and $null -eq $streams[1].Read) -or
            $drain.ElapsedMilliseconds -ge 250))

        $code = $process.ExitCode
        Write-Host "[$Phase] $name código de salida: $code"
        foreach ($stream in $streams) {
            if ($stream.Read -and $stream.Read.IsCompleted) {
                $count = $stream.Read.GetAwaiter().GetResult()
                $stream.Output.Write($stream.Buffer, 0, $count)
                if ($count -eq 0) { $stream.Read = $null }
            }
            if ($stream.Read) {
                Write-Warning "[$Phase] $name $($stream.Name): captura parcial tras finalizar el proceso."
            }
            $output = (ConvertFrom-PostgresOutput ($stream.Output.ToArray())).Trim()
            if ($output) {
                Write-Host "[$Phase] $name $($stream.Name): $($output.Replace($password, '[credencial omitida]'))"
            }
        }
        if ($code -ne 0) { throw "[$Phase] $name falló (código de salida $code)." }
    }
    finally {
        foreach ($stream in $streams) {
            $stream.Pipe.Dispose()
            $stream.Output.Dispose()
        }
        $process.Dispose()
    }
}

function Assert-RunDirectory {
    Assert-LocalPath $runDirectory
    if ([IO.Path]::GetDirectoryName($runDirectory) -ine $privateRoot -or
        (Split-Path -Leaf $runDirectory) -cne $runId) {
        throw 'La ruta no corresponde a esta ejecución.'
    }
    if ((Get-Acl -LiteralPath $runDirectory).GetOwner([Security.Principal.SecurityIdentifier]) -ne $sid) {
        throw 'El propietario del directorio temporal no coincide con la cuenta de ejecución.'
    }
    Assert-LocalPath $marker
    if ([IO.File]::ReadAllText($marker) -cne $runId) {
        throw 'La marca de ejecución no coincide.'
    }
}

function Get-Listeners {
    # Se enumera primero para distinguir un puerto libre de una consulta CIM fallida.
    Get-NetTCPConnection -State Listen -ErrorAction Stop |
        Where-Object { $_.LocalPort -eq $port }
}

function Assert-PostmasterExited([int] $ServerPid) {
    if ((Get-CimInstance Win32_Process -Filter "ProcessId = $ServerPid") -or
        @(Get-NetTCPConnection -State Listen -ErrorAction Stop |
            Where-Object OwningProcess -eq $ServerPid).Count -ne 0) {
        throw 'No se pudo confirmar la salida del PID y de todos sus listeners.'
    }
}

function Get-OwnedPostmaster {
    Assert-RunDirectory
    Assert-LocalPath $dataDirectory
    Assert-LocalPath $pidFile
    $lines = [IO.File]::ReadAllLines($pidFile)
    $serverPid = 0
    $serverPort = 0
    if ($lines.Count -lt 4) { throw 'postmaster.pid está incompleto: se esperaban al menos cuatro líneas.' }
    if ($lines[0] -notmatch '^[0-9]+$' -or -not [int]::TryParse($lines[0], [ref] $serverPid) -or $serverPid -le 0) {
        throw 'postmaster.pid contiene un PID inválido en la línea 1.'
    }
    $expectedData = ConvertTo-CanonicalLocalPath $dataDirectory
    try { $recordedData = ConvertTo-CanonicalLocalPath $lines[1] }
    catch { throw 'postmaster.pid contiene un directorio no válido en la línea 2.' }
    if (-not [string]::Equals($recordedData, $expectedData, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'El directorio de la línea 2 de postmaster.pid no pertenece a esta ejecución.'
    }
    if ($lines[3] -notmatch '^[0-9]+$' -or -not [int]::TryParse($lines[3], [ref] $serverPort) -or
        $serverPort -lt 1 -or $serverPort -gt 65535) {
        throw 'postmaster.pid contiene un puerto inválido en la línea 4.'
    }
    if ($serverPort -ne $port) {
        throw "El puerto de la línea 4 de postmaster.pid no coincide con el puerto esperado ($port)."
    }
    $server = Get-CimInstance Win32_Process -Filter "ProcessId = $serverPid"
    $runArgument = '(?:^|\s)cluster_name=' + [regex]::Escape($runId) + '(?=\s|$)'
    $portArgument = '(?:^|\s)-p\s+' + $port + '(?=\s|$)'
    if (-not $server -or $server.CreationDate -isnot [datetime] -or -not $server.ExecutablePath -or
        $server.ProcessId -ne $serverPid -or $server.CreationDate -lt $startedAt -or
        $server.CommandLine -cnotmatch $runArgument -or $server.CommandLine -notmatch $portArgument) {
        throw 'El PID, el ejecutable o los argumentos no acreditan la identidad del proceso.'
    }
    $actualExecutable = ConvertTo-CanonicalLocalPath $server.ExecutablePath
    if (-not [string]::Equals($actualExecutable, (ConvertTo-CanonicalLocalPath $postgres), [StringComparison]::OrdinalIgnoreCase)) {
        throw 'El ejecutable del postmaster no coincide con la instalación esperada.'
    }
    $dataArguments = [regex]::Matches($server.CommandLine, '(?:^|\s)-D\s+(?:"([^"]+)"|([^\s"]+))(?=\s|$)')
    if ($dataArguments.Count -ne 1) { throw 'CIM no identifica un único argumento -D del postmaster.' }
    $dataMatch = $dataArguments[0]
    $actualData = ConvertTo-CanonicalLocalPath ($dataMatch.Groups[1].Value + $dataMatch.Groups[2].Value)
    if (-not [string]::Equals($actualData, $expectedData, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'El argumento -D del postmaster no pertenece a esta ejecución.'
    }
    $server
}

function Get-RunProcesses {
    Get-CimInstance Win32_Process -Filter "Name = 'postgres.exe'" |
        Where-Object {
            ($_.CreationDate -isnot [datetime] -or $_.CreationDate -ge $initializedAt) -and (
                -not $_.CommandLine -or $_.CommandLine.Contains($runId) -or
                $_.CommandLine.Replace('/', '\').IndexOf($dataDirectory, [StringComparison]::OrdinalIgnoreCase) -ge 0
            )
        }
}

function Test-InitialProvisioning {
    Assert-RunDirectory
    $wrapper = Join-Path $runDirectory 'verify-initial-provisioning.psql'
    $confirmation = Join-Path $runDirectory 'initial-provisioning-confirmed.txt'
    # psql comprueba el destino en la misma sesión en la que incluye el archivo original.
    $verificationSql = @'
SELECT (
    current_database() = 'postgres'
    AND session_user = 'postgres' AND current_user = 'postgres'
    AND current_setting('server_version_num')::int BETWEEN 170000 AND 179999
    AND host(inet_server_addr()) = '127.0.0.1'
    AND inet_server_port() = :'expected_port'::int
    AND current_setting('cluster_name') = :'expected_cluster'
    AND lower(replace(current_setting('data_directory'), chr(92), '/') COLLATE "C")
        = lower(:'expected_data'::text COLLATE "C")
    AND NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = 'tfg_facturacion')
    AND NOT EXISTS (
        SELECT 1 FROM pg_roles WHERE rolname IN ('tfg_owner', 'tfg_migrator', 'tfg_runtime')
    )
) IS TRUE AS initial_target_ok \gset
\if :initial_target_ok
    \i :initial_sql
\else
    \echo Destino inicial rechazado; no se ejecuta el aprovisionamiento.
    \quit
\endif

SELECT (
    current_database() = 'tfg_facturacion'
    AND session_user = 'postgres' AND current_user = 'postgres'
    AND current_setting('server_version_num')::int BETWEEN 170000 AND 179999
    AND host(inet_server_addr()) = '127.0.0.1'
    AND inet_server_port() = :'expected_port'::int
    AND current_setting('cluster_name') = :'expected_cluster'
    AND lower(replace(current_setting('data_directory'), chr(92), '/') COLLATE "C")
        = lower(:'expected_data'::text COLLATE "C")
) IS TRUE AS provisioned_target_ok \gset
\if :provisioned_target_ok
\else
    \echo La reconexion no corresponde a la base temporal prevista.
    \quit
\endif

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
) IS TRUE AS provisioning_ok \gset
\if :provisioning_ok
    \o :confirmation_file
    SELECT :'expected_cluster';
    \o
\else
    \echo Fallo en los controles de propiedad, roles, membresias o privilegios efectivos.
    \quit
\endif
'@
    [IO.File]::WriteAllText($wrapper, $verificationSql + [Environment]::NewLine, [Text.Encoding]::ASCII)
    Assert-LocalPath $wrapper
    $arguments = @(
        '-X', '--no-password', '--set=ON_ERROR_STOP=1', '--no-align', '--tuples-only',
        '--host=127.0.0.1', "--port=$port", '--username=postgres', '--dbname=postgres',
        "--set=expected_port=$port", "--set=expected_cluster=$runId",
        "--set=expected_data=$($dataDirectory.Replace('\', '/'))",
        "--set=initial_sql=$($initialSql.Replace('\', '/'))",
        "--set=confirmation_file=$($confirmation.Replace('\', '/'))", "--file=$wrapper"
    )
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $psql
    $start.Arguments = ($arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
    $start.WorkingDirectory = $runDirectory
    $start.UseShellExecute = $false
    foreach ($key in @($start.EnvironmentVariables.Keys)) {
        if ($key -like 'PG*') { $start.EnvironmentVariables.Remove($key) }
    }
    $start.EnvironmentVariables['PGPASSWORD'] = $password
    $start.EnvironmentVariables['PGCONNECT_TIMEOUT'] = '10'

    # La consola permite que \password lea las dos contraseñas sin mostrarlas.
    Write-Host 'Introduce dos contraseñas temporales distintas cuando psql las solicite.'
    $process = [Diagnostics.Process]::Start($start)
    try {
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) {
            throw "psql terminó con código $($process.ExitCode) durante el aprovisionamiento."
        }
    }
    finally { $process.Dispose() }

    if (-not (Test-Path -LiteralPath $confirmation -PathType Leaf)) {
        throw 'psql no confirmó que se completaran el SQL inicial y sus comprobaciones.'
    }
    Assert-RunDirectory
    Assert-LocalPath $confirmation
    if ([IO.File]::ReadAllText($confirmation).Trim() -cne $runId) {
        throw 'La confirmación del aprovisionamiento no corresponde a esta ejecución.'
    }
    Write-Host 'SQL inicial verificado: propietarios, atributos, membresías y privilegios efectivos.'
}

$bin = 'C:\Program Files\PostgreSQL\17\bin'
$initdb = Join-Path $bin 'initdb.exe'
$pgCtl = Join-Path $bin 'pg_ctl.exe'
$postgres = Join-Path $bin 'postgres.exe'
foreach ($binary in @($initdb, $pgCtl, $postgres)) {
    Assert-LocalPath $binary
    if ((Get-Item -LiteralPath $binary).VersionInfo.FileMajorPart -ne 17) {
        throw "El ejecutable no pertenece a PostgreSQL 17: $binary"
    }
}

if ($VerifyInitialProvisioning) {
    if ([Console]::IsInputRedirected) {
        throw 'La verificación del SQL inicial requiere una consola interactiva.'
    }
    $psql = Join-Path $bin 'psql.exe'
    Assert-LocalPath $psql
    if ((Get-Item -LiteralPath $psql).VersionInfo.FileMajorPart -ne 17) {
        throw "El ejecutable no pertenece a PostgreSQL 17: $psql"
    }
    $initialSql = Join-Path $PSScriptRoot '01-create-roles-and-database.sql'
    Assert-LocalPath $initialSql
    if (-not (Test-Path -LiteralPath $initialSql -PathType Leaf)) {
        throw 'No se encuentra el archivo SQL inicial del proyecto.'
    }
}

$privateRoot = [Environment]::GetFolderPath('LocalApplicationData')
Assert-LocalPath $privateRoot
$runId = 'tfg-pg-startup-' + [Guid]::NewGuid().ToString('N')
$runDirectory = Join-Path $privateRoot $runId
$dataDirectory = Join-Path $runDirectory 'data'
$marker = Join-Path $runDirectory 'execution-id'
$passwordFile = Join-Path $runDirectory 'initdb-password.txt'
$logFile = Join-Path $runDirectory 'postgresql.log'
$pidFile = Join-Path $dataDirectory 'postmaster.pid'
$created = $false
$initializationAttempted = $false
$startAttempted = $false
$verifiedServer = $null
$cleanupFailed = $false
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
$phase = 'Preparación'

# Se comprueba el proveedor de inspección antes de iniciar procesos que puedan requerir limpieza.
$currentProcess = Get-CimInstance Win32_Process -Filter "ProcessId = $PID"
if (-not $currentProcess -or -not $currentProcess.ExecutablePath -or
    -not $currentProcess.CommandLine -or $currentProcess.CreationDate -isnot [datetime]) {
    throw 'CIM no proporciona los datos necesarios para verificar procesos de esta sesión.'
}

try {
    New-Item -ItemType Directory -Path $runDirectory | Out-Null
    $created = $true
    Assert-LocalPath $runDirectory
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetOwner($sid)
    $acl.SetAccessRuleProtection($true, $false)
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        $sid, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
    Set-Acl -LiteralPath $runDirectory -AclObject $acl
    [IO.File]::WriteAllText($marker, $runId)
    Assert-RunDirectory

    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    try {
        $listener.Start()
        $port = ([Net.IPEndPoint] $listener.LocalEndpoint).Port
    }
    finally { $listener.Stop() }
    if ($port -in 5432, 55432) { throw "El puerto $port está reservado." }

    $phase = 'Inicialización'
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $bytes = [byte[]]::new(32)
        $random.GetBytes($bytes)
        $password = [BitConverter]::ToString($bytes).Replace('-', '')
    }
    finally { $random.Dispose() }
    try {
        [IO.File]::WriteAllText($passwordFile, $password, [Text.Encoding]::ASCII)
        $initializedAt = (Get-Date).AddSeconds(-1)
        $initializationAttempted = $true
        Invoke-PostgresPhase $phase $initdb @(
            '-D', $dataDirectory, '--username=postgres', "--pwfile=$passwordFile",
            '--auth-local=scram-sha-256', '--auth-host=scram-sha-256', '--encoding=UTF8', '--no-locale')
    }
    finally {
        if (Test-Path -LiteralPath $passwordFile) {
            Assert-RunDirectory
            Assert-LocalPath $passwordFile
            Remove-Item -LiteralPath $passwordFile -Force
        }
    }

    $phase = 'Arranque'
    Assert-RunDirectory
    Assert-LocalPath $dataDirectory
    if (@(Get-Listeners).Count -ne 0) { throw "El puerto $port ya está ocupado." }
    $startedAt = (Get-Date).AddSeconds(-1)
    $startAttempted = $true
    Invoke-PostgresPhase $phase $pgCtl @(
        'start', '-D', $dataDirectory, '-p', $postgres, '-l', $logFile,
        '-o', "-h 127.0.0.1 -p $port -c cluster_name=$runId", '-w', '-t', '45')

    $phase = 'Verificación del proceso'
    $verifiedServer = Get-OwnedPostmaster
    $sockets = @(Get-NetTCPConnection -State Listen |
        Where-Object { $_.LocalPort -eq $port -or $_.OwningProcess -eq $verifiedServer.ProcessId })
    if ($sockets.Count -ne 1 -or $sockets[0].LocalAddress -ne '127.0.0.1' -or
        $sockets[0].LocalPort -ne $port -or $sockets[0].OwningProcess -ne $verifiedServer.ProcessId) {
        throw 'El proceso no tiene exactamente el listener de loopback esperado.'
    }
    Write-Host "[$phase] PID $($verifiedServer.ProcessId), 127.0.0.1:$port, ejecución $runId."
    if ($VerifyInitialProvisioning) {
        $phase = 'Verificación del aprovisionamiento inicial'
        Test-InitialProvisioning
    }
}
catch {
    if ($startAttempted) {
        try {
            Assert-RunDirectory
            if (Test-Path -LiteralPath $logFile -PathType Leaf) {
                Assert-LocalPath $logFile
                (ConvertFrom-PostgresOutput ([IO.File]::ReadAllBytes($logFile))) -split '\r?\n' |
                    Select-Object -Last 20 |
                    ForEach-Object { Write-Host "[$phase] PostgreSQL: $($_.Replace($password, '[credencial omitida]'))" }
            }
        }
        catch { Write-Warning "[$phase] No se pudo leer el registro temporal de forma segura." }
    }
    throw "[$phase] $($_.Exception.Message)"
}
finally {
    if ($created) {
        $cleanupPhase = 'Detención'
        try {
            Assert-RunDirectory
            if ($startAttempted -and (Test-Path -LiteralPath $pidFile)) {
                $server = Get-OwnedPostmaster
                if ($verifiedServer -and ($server.ProcessId -ne $verifiedServer.ProcessId -or
                    $server.CreationDate -ne $verifiedServer.CreationDate)) {
                    throw 'La identidad del postmaster cambió después de su verificación.'
                }
                Invoke-PostgresPhase $cleanupPhase $pgCtl @('stop', '-D', $dataDirectory, '-m', 'fast', '-w', '-t', '30')
                Assert-PostmasterExited $server.ProcessId
            }
            elseif ($verifiedServer) {
                Assert-PostmasterExited $verifiedServer.ProcessId
                Write-Host '[Detención] El postmaster verificado ya había terminado.'
            }

            $cleanupPhase = 'Limpieza'
            if ($initializationAttempted -and ((Test-Path -LiteralPath $pidFile) -or @(Get-RunProcesses).Count -ne 0)) {
                throw 'Queda un PID registrado o un proceso PostgreSQL cuya identidad no se puede descartar.'
            }
            Assert-RunDirectory
            # Revisa cada entrada antes de recorrerla para evitar seguir enlaces.
            $pending = [Collections.Generic.Stack[string]]::new()
            $pending.Push($runDirectory)
            while ($pending.Count -gt 0) {
                foreach ($item in Get-ChildItem -LiteralPath ($pending.Pop()) -Force) {
                    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                        throw "Se encontró un punto de reanálisis: $($item.FullName)"
                    }
                    if ($item.PSIsContainer) { $pending.Push($item.FullName) }
                }
            }
            Assert-RunDirectory
            Remove-Item -LiteralPath $runDirectory -Recurse -Force
            Write-Host '[Limpieza] Directorio temporal eliminado.'
        }
        catch {
            # Se informa por separado, sin sustituir un fallo anterior de initdb o del arranque.
            Write-Error "[$cleanupPhase] $($_.Exception.Message) Se conserva el directorio: $runDirectory" -ErrorAction Continue
            $cleanupFailed = $true
        }
    }
}
if ($cleanupFailed) {
    throw 'La ejecución no completó la detención o la limpieza verificadas.'
}
Write-Host 'Inicialización, arranque, verificación, detención y limpieza completados.'
