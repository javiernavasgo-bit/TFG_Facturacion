[CmdletBinding()]
param(
    [switch] $ApplyMigrations
)

$ErrorActionPreference = 'Stop'

# Por defecto, este script solo ejecuta el preflight de lectura. Con -ApplyMigrations
# aplica y verifica las migraciones oficiales exclusivamente en su propio clúster temporal.
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$migratorDll = Join-Path $repositoryRoot 'backend\TFG.Migrator\bin\Debug\net10.0\TFG.Migrator.dll'
$postgresBin = Join-Path $env:ProgramFiles 'PostgreSQL\17\bin'
$initdb = Join-Path $postgresBin 'initdb.exe'
$pgCtl = Join-Path $postgresBin 'pg_ctl.exe'
$psql = Join-Path $postgresBin 'psql.exe'
$postgres = Join-Path $postgresBin 'postgres.exe'
$testDatabase = 'tfg_rls_isolation_test'

if ($PSVersionTable.PSVersion.Major -ne 5 -or $PSVersionTable.PSVersion.Minor -lt 1) {
    throw 'Este procedimiento requiere Windows PowerShell 5.1.'
}

if (-not (Test-Path -LiteralPath $migratorDll -PathType Leaf)) {
    throw 'No se encuentra TFG.Migrator. Compile previamente la solución sin restaurar paquetes.'
}

foreach ($executable in @($initdb, $pgCtl, $psql, $postgres)) {
    if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) {
        throw "No se encuentra un ejecutable requerido de PostgreSQL 17: $executable"
    }

    $versionOutput = & $executable --version
    if ($LASTEXITCODE -ne 0 -or $versionOutput -notmatch '\b17\.') {
        throw "El ejecutable no acredita ser PostgreSQL 17: $executable"
    }
}

function New-TemporaryCredential {
    $bytes = New-Object byte[] 32
    $generator = [Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $generator.GetBytes($bytes)
        return [BitConverter]::ToString($bytes).Replace('-', '')
    }
    finally {
        [Array]::Clear($bytes, 0, $bytes.Length)
        $generator.Dispose()
    }
}

function Get-VerifiedTemporaryPostmaster {
    param(
        [Parameter(Mandatory = $true)][string] $DataDirectory,
        [Parameter(Mandatory = $true)][int] $Port,
        [Parameter(Mandatory = $true)][string] $PostgresExecutable
    )

    $pidFile = Join-Path $DataDirectory 'postmaster.pid'
    if (-not (Test-Path -LiteralPath $pidFile -PathType Leaf)) {
        throw 'No existe postmaster.pid; se aborta antes de conectar.'
    }

    $pidLines = Get-Content -LiteralPath $pidFile
    if ($pidLines.Count -lt 4 -or $pidLines[0] -notmatch '^\d+$' -or
        $pidLines[3] -notmatch '^\d+$') {
        throw 'postmaster.pid no tiene el formato esperado; se aborta antes de conectar.'
    }

    $serverPid = [int]$pidLines[0]
    $pidDataDirectory = [IO.Path]::GetFullPath($pidLines[1]).TrimEnd('\')
    $expectedDataDirectory = [IO.Path]::GetFullPath($DataDirectory).TrimEnd('\')
    if (-not [string]::Equals(
        $pidDataDirectory,
        $expectedDataDirectory,
        [StringComparison]::OrdinalIgnoreCase
    ) -or [int]$pidLines[3] -ne $Port) {
        throw 'El PID, la ruta de datos o el puerto no corresponden al clúster temporal.'
    }

    $cimProcess = Get-CimInstance Win32_Process -Filter "ProcessId = $serverPid"
    if ($null -eq $cimProcess -or $cimProcess.Name -ne 'postgres.exe' -or
        [string]::IsNullOrWhiteSpace($cimProcess.ExecutablePath) -or
        [string]::IsNullOrWhiteSpace($cimProcess.CommandLine)) {
        throw 'Windows no permite identificar inequívocamente el proceso PostgreSQL; no se conectará.'
    }

    if (-not [string]::Equals(
        [IO.Path]::GetFullPath($cimProcess.ExecutablePath),
        [IO.Path]::GetFullPath($PostgresExecutable),
        [StringComparison]::OrdinalIgnoreCase
    )) {
        throw 'El ejecutable del PID no corresponde a PostgreSQL 17 del proyecto.'
    }

    $normalizedCommandLine = $cimProcess.CommandLine.Replace('/', '\')
    if ($normalizedCommandLine.IndexOf($expectedDataDirectory, [StringComparison]::OrdinalIgnoreCase) -lt 0) {
        throw 'La línea de comandos del proceso no identifica el directorio temporal.'
    }

    # Se conserva un handle de este proceso concreto para esperar su finalización durante la limpieza
    # sin terminar otro proceso si Windows reutiliza después el PID.
    $processHandle = [Diagnostics.Process]::GetProcessById($serverPid)
    $cimProcessAgain = Get-CimInstance Win32_Process -Filter "ProcessId = $serverPid"
    if ($null -eq $cimProcessAgain -or
        $cimProcessAgain.CreationDate -ne $cimProcess.CreationDate -or
        $cimProcessAgain.Name -ne 'postgres.exe' -or
        [string]::IsNullOrWhiteSpace($cimProcessAgain.CommandLine) -or
        $cimProcessAgain.CommandLine -ne $cimProcess.CommandLine) {
        $processHandle.Dispose()
        throw 'La identidad del proceso cambió durante la comprobación; no se conectará.'
    }

    $listenerState = Get-TemporaryPortListeners -Port $Port
    if (-not $listenerState.CanVerify -or $listenerState.Listeners.Count -ne 1 -or
        $listenerState.Listeners[0].LocalAddress -ne '127.0.0.1' -or
        $listenerState.Listeners[0].OwningProcess -ne $serverPid) {
        $processHandle.Dispose()
        throw 'El listener no pertenece exclusivamente al postmaster temporal en 127.0.0.1.'
    }

    return $processHandle
}

function Get-TemporaryPostgresProcesses {
    param(
        [Parameter(Mandatory = $true)][string] $DataDirectory,
        [Parameter(Mandatory = $true)][int] $RootProcessId,
        [int[]] $KnownProcessIds = @()
    )

    try {
        $processes = @(Get-CimInstance Win32_Process -Filter "Name = 'postgres.exe'" -ErrorAction Stop)
    }
    catch {
        return [pscustomobject]@{ CanVerify = $false; Processes = @(); Reason = 'No se pudo consultar Win32_Process.' }
    }

    $normalizedDataDirectory = [IO.Path]::GetFullPath($DataDirectory).TrimEnd('\')
    $known = @{}
    $associated = @()

    if ($KnownProcessIds.Count -eq 0) {
        $root = @($processes | Where-Object { $_.ProcessId -eq $RootProcessId })
        if ($root.Count -ne 1 -or $root[0].Name -ne 'postgres.exe' -or
            [string]::IsNullOrWhiteSpace($root[0].CommandLine)) {
            return [pscustomobject]@{ CanVerify = $false; Processes = @(); Reason = 'No se identifica el proceso postmaster raíz.' }
        }

        $rootCommandLine = $root[0].CommandLine.Replace('/', '\')
        if ($rootCommandLine.IndexOf($normalizedDataDirectory, [StringComparison]::OrdinalIgnoreCase) -lt 0) {
            return [pscustomobject]@{ CanVerify = $false; Processes = @(); Reason = 'La línea de comandos del postmaster no contiene el directorio temporal.' }
        }

        $known[[int]$RootProcessId] = $true
        $associated += $root[0]
    }
    else {
        foreach ($processId in $KnownProcessIds) {
            $known[[int]$processId] = $true
        }
    }

    do {
        $addedProcess = $false
        foreach ($process in $processes) {
            $processId = [int]$process.ProcessId
            $parentProcessId = [int]$process.ParentProcessId
            if ($process.Name -eq 'postgres.exe' -and -not $known.ContainsKey($processId) -and
                $known.ContainsKey($parentProcessId)) {
                $known[$processId] = $true
                $associated += $process
                $addedProcess = $true
            }
        }
    } while ($addedProcess)

    if ($KnownProcessIds.Count -gt 0) {
        foreach ($process in $processes) {
            $processId = [int]$process.ProcessId
            if ($process.Name -eq 'postgres.exe' -and $known.ContainsKey($processId) -and
                -not (@($associated | Where-Object { $_.ProcessId -eq $processId }).Count -gt 0)) {
                $associated += $process
            }
        }
    }

    return [pscustomobject]@{ CanVerify = $true; Processes = $associated; Reason = $null }
}

function Get-TemporaryPortListeners {
    param([Parameter(Mandatory = $true)][int] $Port)

    $queryErrors = @()
    try {
        $listeners = @(Get-NetTCPConnection -State Listen -LocalPort $Port `
            -ErrorAction SilentlyContinue -ErrorVariable +queryErrors)
    }
    catch {
        return [pscustomobject]@{ CanVerify = $false; Listeners = @(); Reason = 'Falló la consulta de Get-NetTCPConnection.' }
    }

    $unexpectedErrors = @($queryErrors | Where-Object {
        -not ($_.CategoryInfo.Category -eq [Management.Automation.ErrorCategory]::ObjectNotFound -and
            ($_.FullyQualifiedErrorId -like 'CmdletizationQuery_NotFound*' -or
                $_.Exception.Message -like '*No MSFT_NetTCPConnection objects found*'))
    })
    if ($unexpectedErrors.Count -gt 0) {
        # Get-NetTCPConnection puede comunicar un resultado vacío normal como ObjectNotFound
        # en Windows PowerShell 5.1. En ese caso se consulta la tabla de solo lectura de IPGlobalProperties
        # para distinguirlo de una consulta de listeners que no está disponible.
        try {
            $endpoints = @([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners() |
                Where-Object { $_.Port -eq $Port } | ForEach-Object {
                    [pscustomobject]@{
                        LocalAddress = $_.Address.ToString()
                        LocalPort = $_.Port
                        OwningProcess = 0
                    }
                })
            return [pscustomobject]@{ CanVerify = $true; Listeners = $endpoints; Reason = $null }
        }
        catch {
            return [pscustomobject]@{ CanVerify = $false; Listeners = @(); Reason = 'Windows no pudo verificar los listeners.' }
        }
    }

    return [pscustomobject]@{ CanVerify = $true; Listeners = $listeners; Reason = $null }
}

function Restore-ProcessEnvironment {
    param([string[]] $Names, [hashtable] $PreviousValues)

    foreach ($name in $Names) {
        [Environment]::SetEnvironmentVariable($name, $PreviousValues[$name], 'Process')
    }
}

function Protect-PreflightOutput {
    param([string] $Text, [string[]] $Secrets)

    $safeText = $Text
    foreach ($secret in $Secrets) {
        if (-not [string]::IsNullOrEmpty($secret)) {
            $safeText = $safeText.Replace($secret, '[REDACTED]')
        }
    }

    $safeLines = foreach ($line in ($safeText -split '\r?\n')) {
        if ($line -match '(?i)(?:^|;)\s*(?:Host|Server|Data Source)\s*=' -and
            $line -match '(?i)(?:Database|Initial Catalog)\s*=') {
            '[REDACTED: connection string omitted]'
        }
        else {
            [regex]::Replace($line, '(?i)\b(Password|Pwd)\s*=\s*([^;\s]+)', '$1=[REDACTED]')
        }
    }

    return ($safeLines -join [Environment]::NewLine)
}

function Read-RedirectedText {
    param([Parameter(Mandatory = $true)][string] $Path)

    $bytes = [IO.File]::ReadAllBytes($Path)
    if ($bytes.Length -eq 0) { return '' }

    $offset = 0
    if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
        $offset = 3
    }
    elseif ($bytes.Length -ge 2 -and $bytes[0] -eq 0xFF -and $bytes[1] -eq 0xFE) {
        return [Text.UnicodeEncoding]::new($true, $true, $true).GetString($bytes, 2, $bytes.Length - 2)
    }
    elseif ($bytes.Length -ge 2 -and $bytes[0] -eq 0xFE -and $bytes[1] -eq 0xFF) {
        return [Text.UnicodeEncoding]::new($false, $true, $true).GetString($bytes, 2, $bytes.Length - 2)
    }

    $utf8 = [Text.UTF8Encoding]::new($false, $true)
    try {
        return $utf8.GetString($bytes, $offset, $bytes.Length - $offset)
    }
    catch [Text.DecoderFallbackException] {
        # .NET normalmente redirige la salida de Console en UTF-8. Si el proceso ha heredado
        # una página de códigos antigua de Windows, se descodifica explícitamente con ANSI y después con OEM.
        $codePages = @(
            [Text.Encoding]::Default.CodePage,
            [Globalization.CultureInfo]::CurrentCulture.TextInfo.OEMCodePage
        ) | Select-Object -Unique
        $firstFallback = $null
        foreach ($codePage in $codePages) {
            try {
                $legacyEncoding = [Text.Encoding]::GetEncoding(
                    [int]$codePage,
                    [Text.EncoderFallback]::ExceptionFallback,
                    [Text.DecoderFallback]::ExceptionFallback)
                $candidate = $legacyEncoding.GetString($bytes, $offset, $bytes.Length - $offset)
                if ($null -eq $firstFallback) { $firstFallback = $candidate }
                if ($candidate -match 'PREFLIGHT APTO\s*[—–-]\s*No se han ejecutado migraciones\.' -or
                    $candidate -match 'MIGRATE APTO\s*[—–-]\s*disponibles=\d+;\s*aplicadas_antes=\d+;\s*pendientes=\d+\.') {
                    return $candidate
                }
                if ($candidate -match 'Migración (?:disponible|ya aplicada|pendiente|aplicada):|Aplicando migración') {
                    return $candidate
                }
            }
            catch [Text.DecoderFallbackException] {
                # Se prueba la siguiente página de códigos de Windows.
            }
        }
        if ($null -ne $firstFallback) { return $firstFallback }
        throw 'No se pudo decodificar la salida del migrador con una codificación compatible.'
    }
}

function Get-MigrationAppliedIds {
    param([Parameter(Mandatory = $true)][string] $Text)

    # Se acepta el carácter acentuado correcto o uno o dos caracteres de sustitución por codificación,
    # pero se exige la línea completa del registro aplicado y el token ASCII.
    $pattern = '(?m)^Migraci[^\r\n]{0,2}n aplicada: (?<id>[^\r\n]+)\.\r?$'
    $lineMatches = [regex]::Matches($Text, $pattern)
    foreach ($match in $lineMatches) {
        $match.Groups['id'].Value
    }
}

function Assert-MigrationAppliedOutput {
    param(
        [Parameter(Mandatory = $true)][string] $Text,
        [Parameter(Mandatory = $true)][string[]] $ExpectedMigrations
    )

    $appliedIds = @(Get-MigrationAppliedIds -Text $Text)
    if ($appliedIds.Count -ne $ExpectedMigrations.Count) {
        throw "Se esperaban exactamente $($ExpectedMigrations.Count) líneas de aplicación; se encontraron $($appliedIds.Count)."
    }

    $unexpectedIds = @($appliedIds | Where-Object { -not ($ExpectedMigrations -ccontains $_) })
    if ($unexpectedIds.Count -gt 0) {
        throw ("La salida confirma identificadores de migración no esperados: " +
            ($unexpectedIds -join ', ') + '.')
    }

    foreach ($migrationId in $ExpectedMigrations) {
        $confirmationCount = @($appliedIds | Where-Object {
            [string]::Equals($_, $migrationId, [StringComparison]::Ordinal)
        }).Count
        if ($confirmationCount -ne 1) {
            throw "Se esperaba una confirmación individual de la migración $migrationId y se encontraron $confirmationCount."
        }
    }
}

function Test-MigrationAttemptOutput {
    param(
        [Parameter(Mandatory = $true)][string] $Text,
        [Parameter(Mandatory = $true)][string] $MigrationId
    )

    # Se busca la acción ASCII y el identificador de migración; la palabra intermedia en español
    # puede contener un carácter alterado por una codificación antigua de la consola.
    $pattern = '(?m)^Aplicando [^\r\n]*' + [regex]::Escape($MigrationId) + '\.\r?$'
    return [regex]::IsMatch($Text, $pattern)
}

function Normalize-MigratorOutput {
    param([Parameter(Mandatory = $true)][string] $Text)

    $normalized = $Text.Trim()
    $normalized = $normalized.Replace([string][char]13, ' ').Replace([string][char]10, ' ').Replace([string][char]9, ' ')
    $normalized = $normalized.Replace('—', '-').Replace('–', '-')
    $normalized = $normalized.Replace('â€”', '-').Replace('â€“', '-')
    return [regex]::Replace($normalized, '\s+', ' ')
}

function Invoke-TemporarySqlScalar {
    param([Parameter(Mandatory = $true)][string] $Query)

    # El SQL se envía por stdin en lugar de --command. Así se conservan los identificadores
    # entrecomillados de PostgreSQL (por ejemplo, public."__EFMigrationsHistory") al pasar
    # argumentos a procesos nativos desde Windows PowerShell 5.1.
    $output = $Query | & $psql -X --no-password --tuples-only --no-align --set ON_ERROR_STOP=1 --host 127.0.0.1 --port $temporaryPort --username postgres --dbname $testDatabase
    if ($LASTEXITCODE -ne 0) {
        throw 'Falló una comprobación SQL de la base temporal.'
    }
    return (@($output | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_.Length -gt 0 }) -join [Environment]::NewLine)
}
$temporaryEnvironmentNames = @(
    'TFG_MIGRATOR_MODE', 'TFG_MIGRATOR_HOST', 'TFG_MIGRATOR_PORT',
    'TFG_MIGRATOR_DATABASE', 'TFG_MIGRATOR_USERNAME',
    'TFG_MIGRATOR_EFFECTIVE_ROLE', 'TFG_MIGRATOR_CONNECTION_STRING',
    'TFG_MIGRATOR_OPTIONS', 'TFG_MIGRATIONS_PASSWORD',
    'TFG_RLS_TEST_MODE', 'TFG_RLS_TEST_CONNECTION',
    'TFG_RLS_TEST_MIGRATOR_PASSWORD', 'TFG_TMP_MIGRATOR_PASSWORD',
    'TFG_TMP_RUNTIME_PASSWORD', 'PGPASSWORD', 'PGHOST', 'PGHOSTADDR',
    'PGPORT', 'PGUSER', 'PGDATABASE', 'PGSERVICE', 'PGSERVICEFILE',
    'PGOPTIONS', 'PGSSLMODE', 'PGTARGETSESSIONATTRS'
)
$previousEnvironment = @{}
foreach ($name in $temporaryEnvironmentNames) {
    $previousEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}

$clusterDirectory = $null
$dataDirectory = $null
$adminPasswordFile = $null
$clusterDirectoryCreated = $false
$adminPassword = $null
$migratorPassword = $null
$runtimePassword = $null
$temporaryPort = 0
$postmasterProcess = $null
$temporaryPostmasterPid = 0
$associatedProcessIds = @()
$serverStartAttempted = $false
$preflightPassed = $false

try {
    foreach ($name in $temporaryEnvironmentNames) {
        [Environment]::SetEnvironmentVariable($name, $null, 'Process')
    }

    $tempRoot = [IO.Path]::GetFullPath((Resolve-Path -LiteralPath $env:TEMP).Path).TrimEnd('\')
    $tempRootItem = Get-Item -LiteralPath $tempRoot -Force
    if ($tempRootItem.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'El directorio TEMP es un punto de reanálisis; se aborta.'
    }

    $clusterDirectory = Join-Path $tempRoot "tfg-migrator-preflight-$([Guid]::NewGuid().ToString('N'))"
    if (Test-Path -LiteralPath $clusterDirectory) {
        throw 'La ruta aleatoria del clúster ya existe; no se reutilizará.'
    }
    $dataDirectory = Join-Path $clusterDirectory 'data'
    $adminPasswordFile = Join-Path $clusterDirectory 'initdb-password.tmp'

    # Se protegen las credenciales temporales y los archivos del clúster frente a las ACL heredadas del directorio.
    $directorySecurity = New-Object System.Security.AccessControl.DirectorySecurity
    $directorySecurity.SetAccessRuleProtection($true, $false)
    $currentUserSid = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $currentUserRule = New-Object System.Security.AccessControl.FileSystemAccessRule(
        $currentUserSid, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow'
    )
    $systemSid = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-18')
    $systemRule = New-Object System.Security.AccessControl.FileSystemAccessRule(
        $systemSid, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow'
    )
    [void]$directorySecurity.AddAccessRule($currentUserRule)
    [void]$directorySecurity.AddAccessRule($systemRule)
    [void][IO.Directory]::CreateDirectory($clusterDirectory, $directorySecurity)
    $clusterDirectoryCreated = $true

    $resolvedCluster = [IO.Path]::GetFullPath($clusterDirectory).TrimEnd('\')
    if ($resolvedCluster -notmatch 'tfg-migrator-preflight-[0-9a-f]{32}$' -or
        -not $resolvedCluster.StartsWith($tempRoot + '\', [StringComparison]::OrdinalIgnoreCase) -or
        ((Get-Item -LiteralPath $resolvedCluster -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'La ruta temporal no supera las verificaciones de aislamiento.'
    }

    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    try {
        $listener.Start()
        $temporaryPort = ([Net.IPEndPoint]$listener.LocalEndpoint).Port
    }
    finally {
        $listener.Stop()
    }
    if ($temporaryPort -in @(5432, 55432)) {
        throw 'El puerto seleccionado está reservado para otro entorno; se aborta.'
    }

    $adminPassword = New-TemporaryCredential
    $migratorPassword = New-TemporaryCredential
    $runtimePassword = New-TemporaryCredential
    [IO.File]::WriteAllText($adminPasswordFile, $adminPassword, [Text.Encoding]::ASCII)

    & $initdb -D $dataDirectory --username=postgres "--pwfile=$adminPasswordFile" `
        --auth-local=scram-sha-256 --auth-host=scram-sha-256 --encoding=UTF8 --no-locale
    if ($LASTEXITCODE -ne 0) {
        throw 'initdb falló; no se intentará conectar.'
    }
    Remove-Item -LiteralPath $adminPasswordFile -Force

    $serverOptions = "-h 127.0.0.1 -p $temporaryPort -c listen_addresses=127.0.0.1"
    $serverStartAttempted = $true
    & $pgCtl start -D $dataDirectory -l (Join-Path $clusterDirectory 'postgresql.log') `
        -o $serverOptions -w -t 45
    if ($LASTEXITCODE -ne 0) {
        throw 'pg_ctl no pudo iniciar el clúster temporal; no se intentará conectar.'
    }

    & $pgCtl status -D $dataDirectory *> $null
    if ($LASTEXITCODE -ne 0) {
        throw 'pg_ctl no confirma que el clúster temporal esté activo.'
    }
    $postmasterProcess = Get-VerifiedTemporaryPostmaster `
        -DataDirectory $dataDirectory -Port $temporaryPort -PostgresExecutable $postgres
    $temporaryPostmasterPid = $postmasterProcess.Id
    $associatedProcessIds = @($temporaryPostmasterPid)

    # La primera conexión se abre después de verificar el PID, el ejecutable, la ruta de datos y el puerto en escucha.
    $env:PGPASSWORD = $adminPassword
    $serverIdentity = & $psql -X --no-password --quiet --tuples-only --no-align `
        --field-separator '|' --set ON_ERROR_STOP=1 `
        --host 127.0.0.1 --port $temporaryPort --username postgres --dbname postgres `
        --command "SELECT current_database(),current_user,COALESCE(inet_server_addr()::text,''),current_setting('port'),current_setting('server_version_num'),current_setting('data_directory')"
    if ($LASTEXITCODE -ne 0) {
        throw 'No se pudo verificar la identidad SQL del clúster temporal.'
    }

    $identityLines = @($serverIdentity | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_.Length -gt 0 })
    if ($identityLines.Count -ne 1) {
        throw "Identidad SQL: se esperaba una fila; psql devolvió $($identityLines.Count). No se continuará."
    }

    $identityFields = $identityLines[0].Split([char[]]@('|'))
    if ($identityFields.Count -ne 6) {
        throw "Identidad SQL: se esperaban 6 campos separados por '|'; se recibieron $($identityFields.Count). No se continuará."
    }
    for ($index = 0; $index -lt $identityFields.Count; $index++) {
        $identityFields[$index] = $identityFields[$index].Trim()
    }

    $parsedPort = 0
    $portIsValid = [int]::TryParse(
        $identityFields[3],
        [Globalization.NumberStyles]::Integer,
        [Globalization.CultureInfo]::InvariantCulture,
        [ref]$parsedPort
    )
    $serverVersionNumber = 0
    $versionIsValid = [int]::TryParse(
        $identityFields[4],
        [Globalization.NumberStyles]::Integer,
        [Globalization.CultureInfo]::InvariantCulture,
        [ref]$serverVersionNumber
    )

    $expectedDataDirectory = [IO.Path]::GetFullPath($dataDirectory).TrimEnd([char[]]@('\', '/'))
    $actualDataDirectory = $identityFields[5]
    $actualDataDirectoryNormalized = $null
    try {
        $actualDataDirectoryNormalized = [IO.Path]::GetFullPath($actualDataDirectory).TrimEnd([char[]]@('\', '/'))
    }
    catch {
        # Se conserva el campo tal como se recibe para poder informar de la discrepancia más adelante.
    }

    $serverAddressParts = $identityFields[2].Split([char[]]@('/'))
    $serverAddressText = $null
    $serverAddressPrefixIsValid = $false
    if ($serverAddressParts.Count -eq 1) {
        $serverAddressText = $serverAddressParts[0]
        $serverAddressPrefixIsValid = $true
    }
    elseif ($serverAddressParts.Count -eq 2 -and $serverAddressParts[1] -ceq '32') {
        $serverAddressText = $serverAddressParts[0]
        $serverAddressPrefixIsValid = $true
    }
    $parsedServerAddress = $null
    $serverAddressMatchesLoopback = $serverAddressPrefixIsValid -and
        [Net.IPAddress]::TryParse($serverAddressText, [ref]$parsedServerAddress) -and
        $parsedServerAddress.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetwork -and
        $parsedServerAddress.Equals([Net.IPAddress]::Loopback)

    $identityChecks = @(
        [pscustomobject]@{ Field = 'base'; Expected = 'postgres'; Actual = $identityFields[0]; Matches = ($identityFields[0] -ceq 'postgres') },
        [pscustomobject]@{ Field = 'usuario'; Expected = 'postgres'; Actual = $identityFields[1]; Matches = ($identityFields[1] -ceq 'postgres') },
        [pscustomobject]@{ Field = 'dirección'; Expected = '127.0.0.1'; Actual = $identityFields[2]; Matches = $serverAddressMatchesLoopback },
        [pscustomobject]@{ Field = 'puerto'; Expected = [string]$temporaryPort; Actual = $identityFields[3]; Matches = ($portIsValid -and $parsedPort -eq $temporaryPort) },
        [pscustomobject]@{ Field = 'versión principal'; Expected = '17'; Actual = $(if ($versionIsValid) { [string][math]::Floor($serverVersionNumber / 10000) } else { $identityFields[4] }); Matches = ($versionIsValid -and [math]::Floor($serverVersionNumber / 10000) -eq 17) },
        [pscustomobject]@{ Field = 'directorio de datos'; Expected = $expectedDataDirectory; Actual = $actualDataDirectory; Matches = ($null -ne $actualDataDirectoryNormalized -and [string]::Equals($actualDataDirectoryNormalized, $expectedDataDirectory, [StringComparison]::OrdinalIgnoreCase)) }
    )
    $identityMismatches = @($identityChecks | Where-Object { -not $_.Matches })
    if ($identityMismatches.Count -gt 0) {
        $diagnostics = @($identityMismatches | ForEach-Object {
            $actual = ([string]$_.Actual) -replace '[\r\n\t]', ' '
            "{0}: esperado='{1}', recibido='{2}'" -f $_.Field, $_.Expected, $actual
        })
        throw ('La identidad SQL no coincide con el clúster temporal: ' + ($diagnostics -join '; ') + '. No se continuará.')
    }

    $env:TFG_TMP_MIGRATOR_PASSWORD = $migratorPassword
    $env:TFG_TMP_RUNTIME_PASSWORD = $runtimePassword
    $provisioningSql = @'
\getenv migrator_password TFG_TMP_MIGRATOR_PASSWORD
\getenv runtime_password TFG_TMP_RUNTIME_PASSWORD
CREATE ROLE tfg_owner NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
CREATE ROLE tfg_migrator LOGIN PASSWORD :'migrator_password' NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
GRANT tfg_owner TO tfg_migrator WITH INHERIT TRUE, SET TRUE;
CREATE ROLE tfg_runtime LOGIN PASSWORD :'runtime_password' NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
CREATE DATABASE tfg_rls_isolation_test OWNER tfg_owner;
GRANT CONNECT ON DATABASE tfg_rls_isolation_test TO tfg_migrator, tfg_runtime;
REVOKE TEMP ON DATABASE tfg_rls_isolation_test FROM PUBLIC;
'@
    $provisioningSql | & $psql -X --no-password --set ON_ERROR_STOP=1 `
        --host 127.0.0.1 --port $temporaryPort --username postgres --dbname postgres
    if ($LASTEXITCODE -ne 0) {
        throw 'No se pudieron crear roles y base en el clúster temporal.'
    }

    $schemaSql = @'
ALTER SCHEMA public OWNER TO tfg_owner;
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
GRANT USAGE ON SCHEMA public TO tfg_runtime;
'@
    $schemaSql | & $psql -X --no-password --set ON_ERROR_STOP=1 `
        --host 127.0.0.1 --port $temporaryPort --username postgres --dbname $testDatabase
    if ($LASTEXITCODE -ne 0) {
        throw 'No se pudo configurar public en la base temporal.'
    }

    Remove-Item Env:PGPASSWORD,Env:TFG_TMP_MIGRATOR_PASSWORD,Env:TFG_TMP_RUNTIME_PASSWORD `
        -ErrorAction SilentlyContinue
    $env:TFG_MIGRATOR_MODE = 'test'
    $env:TFG_RLS_TEST_MODE = 'native'
    $env:TFG_MIGRATOR_HOST = '127.0.0.1'
    $env:TFG_MIGRATOR_PORT = [string]$temporaryPort
    $env:TFG_MIGRATOR_DATABASE = $testDatabase
    $env:TFG_MIGRATOR_USERNAME = 'tfg_migrator'
    $env:TFG_MIGRATOR_EFFECTIVE_ROLE = 'tfg_owner'
    $env:TFG_RLS_TEST_MIGRATOR_PASSWORD = $migratorPassword

    # La salida nativa stdout/stderr se captura en archivos protegidos. En Windows PowerShell 5.1,
    # redirigir stderr de un proceso nativo con 2>&1 puede generar registros NativeCommandError
    # que se convierten en errores de terminación con ErrorActionPreference=Stop.
    # No se ejecuta dotnet test ni ningún lanzador de pruebas de integración PostgreSQL/RLS.
    $preflightStdoutFile = Join-Path $clusterDirectory 'migrator-preflight.stdout.tmp'
    $preflightStderrFile = Join-Path $clusterDirectory 'migrator-preflight.stderr.tmp'
    $dotnetCommand = Get-Command dotnet.exe -ErrorAction Stop
    $dotnetArguments = '"{0}"' -f $migratorDll
    $preflightProcess = Start-Process -FilePath $dotnetCommand.Source `
        -ArgumentList $dotnetArguments -WorkingDirectory $repositoryRoot `
        -RedirectStandardOutput $preflightStdoutFile -RedirectStandardError $preflightStderrFile `
        -Wait -PassThru
    $preflightExitCode = $preflightProcess.ExitCode
    $stdoutText = if (Test-Path -LiteralPath $preflightStdoutFile -PathType Leaf) {
        Read-RedirectedText -Path $preflightStdoutFile
    }
    else { '' }
    $stderrText = if (Test-Path -LiteralPath $preflightStderrFile -PathType Leaf) {
        Read-RedirectedText -Path $preflightStderrFile
    }
    else { '' }

    $safeStdout = Protect-PreflightOutput -Text $stdoutText `
        -Secrets @($adminPassword, $migratorPassword, $runtimePassword)
    $safeStderr = Protect-PreflightOutput -Text $stderrText `
        -Secrets @($adminPassword, $migratorPassword, $runtimePassword)
    if (-not [string]::IsNullOrWhiteSpace($safeStdout)) {
        Write-Host $safeStdout.TrimEnd()
    }
    if (-not [string]::IsNullOrWhiteSpace($safeStderr)) {
        Write-Host $safeStderr.TrimEnd()
    }

    $combinedPreflightOutput = $safeStdout + [Environment]::NewLine + $safeStderr
    # Solo se normalizan diferencias de presentación. Se compara el mensaje completo para que
    # ningún diagnóstico inesperado (incluido PREFLIGHT NO APTO) pase inadvertido junto al esperado.
    $normalizedPreflightOutput = Normalize-MigratorOutput -Text $combinedPreflightOutput
        $successMessage = 'PREFLIGHT APTO - No se han ejecutado migraciones.'
    if ($preflightExitCode -ne 0 -or
        -not [string]::Equals($normalizedPreflightOutput, $successMessage, [StringComparison]::Ordinal)) {
        throw "El preflight no fue aprobado (código $preflightExitCode)."
    }

    $preflightPassed = $true
    Write-Host 'Resultado: PREFLIGHT APTO — No se han ejecutado migraciones.'

    if ($ApplyMigrations) {
        $expectedMigrations = @(
            '20261102103234_InitialIdentityAndOrganization',
            '20261102123832_EnableOrganizationRls',
            '20261102142620_AddOrganizationPermissionGrants',
            '20261103120000_RestrictOrganizationMembershipRead',
            '20261103155133_AddCustomer',
            '20261103161726_AddProduct',
            '20261103163720_AddBillingRulesAndInvoiceSeries',
            '20261103183201_AddInvoiceDrafts',
            '20261105172729_TransactionalInvoiceIssuance',
            '20261105182639_InvoiceRectificationAndCancellation',
            '20261105200545_AddInvoiceImportPersistence',
            '20261107175927_AddImportResultFailures',
            '20261108121921_AddImportResultErrorDetails',
            '20261111094651_AddCustomerActivation',
            '20261123083747_AddImportBatchInitiatedByUserId',
            '20261124083217_AddAuditEventIntegrity',
            '20261124125202_AddInvoiceIntegrity'
        )

        foreach ($run in @(
            [pscustomobject]@{ Name = 'first'; ExpectedSummary = 'MIGRATE APTO - disponibles=17; aplicadas_antes=0; pendientes=17.' },
            [pscustomobject]@{ Name = 'repeat'; ExpectedSummary = 'MIGRATE APTO - disponibles=17; aplicadas_antes=17; pendientes=0.' }
        )) {
            $migrateStdoutFile = Join-Path $clusterDirectory ("migrator-migrate-$($run.Name).stdout.tmp")
            $migrateStderrFile = Join-Path $clusterDirectory ("migrator-migrate-$($run.Name).stderr.tmp")
            $migrateArguments = '"{0}" migrate' -f $migratorDll
            $migrateProcess = Start-Process -FilePath $dotnetCommand.Source -ArgumentList $migrateArguments -WorkingDirectory $repositoryRoot -RedirectStandardOutput $migrateStdoutFile -RedirectStandardError $migrateStderrFile -Wait -PassThru
            $migrateStdout = if (Test-Path -LiteralPath $migrateStdoutFile -PathType Leaf) {
                Read-RedirectedText -Path $migrateStdoutFile
            } else { '' }
            $migrateStderr = if (Test-Path -LiteralPath $migrateStderrFile -PathType Leaf) {
                Read-RedirectedText -Path $migrateStderrFile
            } else { '' }
            $safeMigrateStdout = Protect-PreflightOutput -Text $migrateStdout -Secrets @($adminPassword, $migratorPassword, $runtimePassword)
            $safeMigrateStderr = Protect-PreflightOutput -Text $migrateStderr -Secrets @($adminPassword, $migratorPassword, $runtimePassword)
            if (-not [string]::IsNullOrWhiteSpace($safeMigrateStdout)) { Write-Host $safeMigrateStdout.TrimEnd() }
            if (-not [string]::IsNullOrWhiteSpace($safeMigrateStderr)) { Write-Host $safeMigrateStderr.TrimEnd() }

            $combinedMigrateOutput = $safeMigrateStdout + [Environment]::NewLine + $safeMigrateStderr
            $normalizedMigrateOutput = Normalize-MigratorOutput -Text $combinedMigrateOutput
            $summaryPattern = [regex]::Escape($run.ExpectedSummary).Replace('\-', '[-—–]')
            if ($migrateProcess.ExitCode -ne 0 -or $normalizedMigrateOutput -notmatch $summaryPattern -or
                $normalizedMigrateOutput -match 'MIGRATE NO APTO') {
                throw "Migrate no obtuvo el resultado esperado en la ejecución $($run.Name) (código $($migrateProcess.ExitCode))."
            }

            if ($run.Name -eq 'first') {
                Assert-MigrationAppliedOutput -Text $safeMigrateStdout -ExpectedMigrations $expectedMigrations
            }
            else {
                foreach ($migrationId in $expectedMigrations) {
                    if (Test-MigrationAttemptOutput -Text $safeMigrateStdout -MigrationId $migrationId) {
                        throw "La segunda ejecución intentó aplicar la migración ya registrada $migrationId."
                    }
                }
            }
        }

        $env:PGPASSWORD = $adminPassword
        $historyText = Invoke-TemporarySqlScalar -Query @'
SELECT COALESCE(string_agg("MigrationId", E'\n' ORDER BY "MigrationId"), '')
FROM public."__EFMigrationsHistory";
'@
        # Invoke-TemporarySqlScalar vuelve a unir las líneas de salida de psql con el salto de línea
        # de la plataforma. Se separan CRLF y LF de forma uniforme para que Windows no deje
        # un retorno de carro al final de cada identificador de migración.
        $actualMigrations = @($historyText -split '\r?\n' | Where-Object { $_.Length -gt 0 })
        if (-not [string]::Equals(($actualMigrations -join '|'), ($expectedMigrations -join '|'), [StringComparison]::Ordinal)) {
            throw 'El historial PostgreSQL no contiene exactamente las 17 migraciones oficiales.'
        }

        $requiredTables = @(
            'AspNetRoleClaims', 'AspNetRoles', 'AspNetUserClaims', 'AspNetUserLogins',
            'AspNetUserRoles', 'AspNetUsers', 'AspNetUserTokens',
            'Organization', 'OrganizationMembership',
            'OrganizationPermissionGrant', 'Customer', 'Product', 'BillingRuleVersion',
            'VatRule', 'ExemptionReason', 'WithholdingRule', 'InvoiceSeries', 'Invoice',
            'InvoiceLine', 'InvoiceTaxBreakdown', 'InvoiceWithholdingBreakdown',
            'OrganizationSubscription', 'AuditEvent', 'InvoiceRelation', 'ImportBatch',
            'ImportResult', 'ImportedInvoiceFingerprint'
        )
        $tableArray = ($requiredTables | ForEach-Object { "'$_'" }) -join ','
        $missingTables = [int](Invoke-TemporarySqlScalar -Query (
            "SELECT count(*) FROM unnest(ARRAY[$tableArray]::text[]) AS expected(name) WHERE to_regclass(format('public.%I', expected.name)) IS NULL;"
        ))
        if ($missingTables -ne 0) { throw "Faltan $missingTables tablas principales esperadas." }

        $constraintsVerified = Invoke-TemporarySqlScalar -Query @'
SELECT (
    EXISTS (SELECT 1 FROM pg_constraint WHERE contype = 'f' AND conrelid = 'public."InvoiceLine"'::regclass)
    AND EXISTS (SELECT 1 FROM pg_constraint WHERE contype = 'f' AND conrelid = 'public."InvoiceTaxBreakdown"'::regclass)
    AND EXISTS (SELECT 1 FROM pg_constraint WHERE contype = 'c' AND conname = 'CK_ImportResult_Status')
    AND EXISTS (SELECT 1 FROM pg_constraint WHERE contype = 'c' AND conname = 'CK_InvoiceSeries_NextNumber_NotBeforeInitial')
    AND EXISTS (SELECT 1 FROM pg_constraint WHERE conrelid = 'public."AuditEvent"'::regclass
                AND conname = 'CK_AuditEvent_Integrity' AND convalidated)
    AND (SELECT count(*) FROM pg_trigger WHERE tgrelid = 'public."AuditEvent"'::regclass
         AND NOT tgisinternal AND tgenabled = 'O'
         AND tgname IN ('TR_AuditEvent_AppendOnly', 'TR_AuditEvent_RequireIntegrity')) = 2
    AND (SELECT NOT prosecdef FROM pg_proc WHERE oid = 'public.tfg_guard_audit_event_integrity()'::regprocedure)
)::text;
'@
        if ($constraintsVerified -ne 'true') { throw 'No se encontraron claves foráneas o restricciones principales esperadas.' }

        $rlsVerified = Invoke-TemporarySqlScalar -Query @'
WITH tenant_tables AS (
    SELECT c.oid, c.relrowsecurity, c.relforcerowsecurity
    FROM pg_class c
    JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p')
      AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid
                  AND a.attname = 'OrganizationId' AND NOT a.attisdropped)
)
SELECT (
    EXISTS (SELECT 1 FROM tenant_tables)
    AND NOT EXISTS (
        SELECT 1 FROM tenant_tables t
        WHERE NOT t.relrowsecurity OR NOT t.relforcerowsecurity
           OR NOT EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = t.oid
                          AND (SELECT oid FROM pg_roles WHERE rolname = 'tfg_owner') = ANY(p.polroles))
           OR NOT EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = t.oid
                          AND (SELECT oid FROM pg_roles WHERE rolname = 'tfg_runtime') = ANY(p.polroles))
    )
)::text;
'@
        if ($rlsVerified -ne 'true') { throw 'Faltan políticas o FORCE RLS en tablas con OrganizationId.' }

        $ownershipAndRuntimeVerified = Invoke-TemporarySqlScalar -Query @'
SELECT (
    NOT EXISTS (
        SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
        JOIN pg_roles owner_role ON owner_role.oid = c.relowner
        WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p', 'S', 'v', 'm', 'f')
          AND owner_role.rolname <> 'tfg_owner'
    )
    AND EXISTS (
        SELECT 1 FROM pg_roles r JOIN pg_roles owner_role ON owner_role.rolname = 'tfg_owner'
        WHERE r.rolname = 'tfg_runtime'
          AND NOT r.rolsuper AND NOT r.rolcreatedb AND NOT r.rolcreaterole
          AND NOT r.rolreplication AND NOT r.rolbypassrls
          AND NOT pg_has_role(r.oid, owner_role.oid, 'MEMBER')
    )
    AND has_database_privilege('tfg_runtime', current_database(), 'CONNECT')
    AND NOT has_database_privilege('tfg_runtime', current_database(), 'CREATE')
    AND NOT has_database_privilege('tfg_runtime', current_database(), 'TEMP')
    AND has_schema_privilege('tfg_runtime', 'public', 'USAGE')
    AND NOT has_schema_privilege('tfg_runtime', 'public', 'CREATE')
)::text;
'@
        if ($ownershipAndRuntimeVerified -ne 'true') {
            throw 'La propiedad de objetos o los privilegios mínimos de tfg_runtime no coinciden con lo esperado.'
        }

        Write-Host 'Validación de migraciones: 17 aplicadas, estructura/RLS/propiedad verificadas y segunda ejecución idempotente.'
    }
}
finally {
    # Se eliminan los secretos de este proceso antes de la limpieza y después se restauran los valores del proceso que lo invocó.
    foreach ($secretName in @(
        'PGPASSWORD', 'TFG_TMP_MIGRATOR_PASSWORD', 'TFG_TMP_RUNTIME_PASSWORD',
        'TFG_RLS_TEST_MIGRATOR_PASSWORD'
    )) {
        [Environment]::SetEnvironmentVariable($secretName, $null, 'Process')
    }

    $cleanupSafe = $false
    if ($clusterDirectoryCreated -and (Test-Path -LiteralPath $dataDirectory -PathType Container)) {
        & $pgCtl status -D $dataDirectory *> $null
        $status = $LASTEXITCODE
        $associatedHandles = @()
        $processQueryVerified = $true

        if ($status -eq 0) {
            if ($null -eq $postmasterProcess) {
                Write-Warning "No se verificó la identidad del servidor; no se detendrá ni eliminará. Se conserva: $clusterDirectory"
            }
            else {
                # Se vuelve a verificar la identidad del proceso y la pertenencia del listener antes de detener este directorio de datos.
                try {
                    $processState = Get-TemporaryPostgresProcesses `
                        -DataDirectory $dataDirectory -RootProcessId $temporaryPostmasterPid
                    if (-not $processState.CanVerify -or
                        -not (@($processState.Processes | Where-Object { $_.ProcessId -eq $postmasterProcess.Id }).Count -eq 1)) {
                        throw 'No se pudo atribuir el postmaster al directorio temporal.'
                    }
                    $associatedProcessIds = @($processState.Processes | ForEach-Object { [int]$_.ProcessId })

                    $listenerState = Get-TemporaryPortListeners -Port $temporaryPort
                    if (-not $listenerState.CanVerify -or $listenerState.Listeners.Count -ne 1 -or
                        $listenerState.Listeners[0].LocalAddress -ne '127.0.0.1' -or
                        $listenerState.Listeners[0].OwningProcess -ne $postmasterProcess.Id) {
                        throw 'No se pudo confirmar la propiedad loopback del listener temporal.'
                    }

                    foreach ($associatedProcess in $processState.Processes) {
                        if ($associatedProcess.ProcessId -eq $postmasterProcess.Id) {
                            $associatedHandles += $postmasterProcess
                        }
                        else {
                            $childHandle = [Diagnostics.Process]::GetProcessById([int]$associatedProcess.ProcessId)
                            $childCimAgain = Get-CimInstance Win32_Process `
                                -Filter "ProcessId = $([int]$associatedProcess.ProcessId)" -ErrorAction Stop
                            if ($null -eq $childCimAgain -or $childCimAgain.Name -ne 'postgres.exe' -or
                                $childCimAgain.ParentProcessId -ne $associatedProcess.ParentProcessId -or
                                $childCimAgain.CreationDate -ne $associatedProcess.CreationDate) {
                                $childHandle.Dispose()
                                throw 'La identidad de un proceso PostgreSQL hijo cambió durante la comprobación.'
                            }
                            $associatedHandles += $childHandle
                        }
                    }

                    & $pgCtl stop -D $dataDirectory -m fast -w -t 30 *> $null
                    if ($LASTEXITCODE -ne 0) {
                        throw 'pg_ctl no confirmó la parada del clúster temporal.'
                    }

                    foreach ($processHandle in $associatedHandles) {
                        if (-not $processHandle.WaitForExit(30000) -or -not $processHandle.HasExited) {
                            throw 'Un proceso PostgreSQL asociado no terminó tras pg_ctl stop.'
                        }
                    }
                }
                catch {
                    $processQueryVerified = $false
                    Write-Warning "No se pudo confirmar la parada segura; se conserva el clúster: $clusterDirectory"
                }
            }
        }

        & $pgCtl status -D $dataDirectory *> $null
        $statusAfterStop = $LASTEXITCODE
        $pidFileAfterStop = Join-Path $dataDirectory 'postmaster.pid'
        if ($statusAfterStop -eq 0) {
            Write-Warning 'PostgreSQL temporal continúa activo; se conservará el directorio.'
        }
        elseif ($statusAfterStop -ne 3) {
            Write-Warning "No se pudo determinar el estado de pg_ctl (código $statusAfterStop); se conservará el directorio."
        }
        if (Test-Path -LiteralPath $pidFileAfterStop) {
            Write-Warning 'postmaster.pid todavía existe; se conservará el directorio.'
        }
        $listenerStateAfterStop = [pscustomobject]@{ CanVerify = ($temporaryPort -eq 0); Listeners = @(); Reason = $null }
        if ($temporaryPort -gt 0) {
            $listenerStateAfterStop = Get-TemporaryPortListeners -Port $temporaryPort
            if (-not $listenerStateAfterStop.CanVerify) {
                Write-Warning ("No se pudo verificar el listener ({0}); se conserva: {1}" -f `
                    $listenerStateAfterStop.Reason, $clusterDirectory)
            }
        }

        $processStateAfterStop = Get-TemporaryPostgresProcesses `
            -DataDirectory $dataDirectory -RootProcessId $temporaryPostmasterPid `
            -KnownProcessIds $associatedProcessIds
        if (-not $processStateAfterStop.CanVerify) {
            $processQueryVerified = $false
            Write-Warning ("No se pudo verificar la lista de procesos ({0}); se conserva: {1}" -f `
                $processStateAfterStop.Reason, $clusterDirectory)
        }
        elseif ($processStateAfterStop.Processes.Count -gt 0) {
            $processQueryVerified = $false
            Write-Warning 'Quedan procesos PostgreSQL asociados al directorio temporal; se conservarán sus archivos.'
        }
        if ($listenerStateAfterStop.CanVerify -and $listenerStateAfterStop.Listeners.Count -gt 0) {
            Write-Warning 'Quedan listeners en el puerto temporal; se conservarán los archivos.'
        }

        # Si se intentó arrancar, el proceso asociado al handle verificado del postmaster debe haber terminado.
        $processEnded = -not $serverStartAttempted
        if ($serverStartAttempted -and $null -ne $postmasterProcess) {
            try {
                if (-not $postmasterProcess.HasExited) {
                    $processEnded = $postmasterProcess.WaitForExit(30000) -and $postmasterProcess.HasExited
                }
                else {
                    $processEnded = $true
                }
            }
            catch {
                $processEnded = $false
            }
        }

        $cleanupSafe = $statusAfterStop -eq 3 -and
            -not (Test-Path -LiteralPath $pidFileAfterStop) -and
            $listenerStateAfterStop.CanVerify -and $listenerStateAfterStop.Listeners.Count -eq 0 -and
            $processQueryVerified -and $processStateAfterStop.CanVerify -and
            $processStateAfterStop.Processes.Count -eq 0 -and $processEnded
    }

    $postmasterProcessId = -1
    if ($postmasterProcess) {
        $postmasterProcessId = $postmasterProcess.Id
    }
    foreach ($processHandle in $associatedHandles) {
        if ($null -ne $processHandle -and $processHandle.Id -ne $postmasterProcessId) {
            $processHandle.Dispose()
        }
    }
    if ($postmasterProcess) {
        $postmasterProcess.Dispose()
    }

    if ($clusterDirectoryCreated -and $cleanupSafe) {
        try {
            $tempRootForCleanup = [IO.Path]::GetFullPath((Resolve-Path -LiteralPath $env:TEMP).Path).TrimEnd('\')
            $resolvedCluster = [IO.Path]::GetFullPath($clusterDirectory).TrimEnd('\')
            $expectedPrefix = [regex]::Escape((Join-Path $tempRootForCleanup 'tfg-migrator-preflight-'))
            $expectedPattern = '^' + $expectedPrefix + '[0-9a-f]{32}$'
            $reparsePoints = @(
                Get-Item -LiteralPath $resolvedCluster -Force
                Get-ChildItem -LiteralPath $resolvedCluster -Force -Recurse
            ) | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }

            if ($resolvedCluster -notmatch $expectedPattern -or $reparsePoints.Count -gt 0) {
                throw 'La ruta o su contenido no supera las verificaciones de limpieza.'
            }

            if (Test-Path -LiteralPath $adminPasswordFile) {
                Remove-Item -LiteralPath $adminPasswordFile -Force
            }
            Remove-Item -LiteralPath $resolvedCluster -Recurse -Force
            Write-Host 'Clúster temporal detenido, proceso finalizado y directorio propio eliminado.'
        }
        catch {
            Write-Warning "No se completó la limpieza; conserva y revisa solo el clúster temporal: $clusterDirectory"
        }
    }
    elseif ($clusterDirectoryCreated) {
        Write-Warning "No se confirmó que el servidor y sus listeners hayan terminado; se conserva: $clusterDirectory"
    }

    if ($clusterDirectoryCreated -and -not $serverStartAttempted -and
        -not (Test-Path -LiteralPath $dataDirectory) -and
        (Test-Path -LiteralPath $clusterDirectory -PathType Container)) {
        try {
            $tempRootForCleanup = [IO.Path]::GetFullPath((Resolve-Path -LiteralPath $env:TEMP).Path).TrimEnd('\')
            $resolvedCluster = [IO.Path]::GetFullPath($clusterDirectory).TrimEnd('\')
            $expectedPrefix = [regex]::Escape((Join-Path $tempRootForCleanup 'tfg-migrator-preflight-'))
            $expectedPattern = '^' + $expectedPrefix + '[0-9a-f]{32}$'
            $rootItem = Get-Item -LiteralPath $resolvedCluster -Force
            $rootChildren = @(Get-ChildItem -LiteralPath $resolvedCluster -Force)
            if ($resolvedCluster -notmatch $expectedPattern -or
                ($rootItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                $rootChildren.Count -gt 0) {
                throw 'La carpeta temporal vacía no supera las verificaciones de limpieza.'
            }
            Remove-Item -LiteralPath $resolvedCluster -Force
        }
        catch {
            Write-Warning "No se pudo retirar la carpeta temporal vacía; revísela manualmente: $clusterDirectory"
        }
    }

    Restore-ProcessEnvironment -Names $temporaryEnvironmentNames -PreviousValues $previousEnvironment
    $adminPassword = $null
    $migratorPassword = $null
    $runtimePassword = $null
}

if (-not $preflightPassed) {
    throw 'El preflight no obtuvo resultado aprobado.'
}
