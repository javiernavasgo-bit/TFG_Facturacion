[CmdletBinding()]
param(
    [switch] $VerifyImportInitiatorMigration,
    [switch] $VerifyCanonicalPersistence,
    [switch] $VerifyAuditIntegrity,
    [switch] $VerifyInvoiceIntegrity
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (([int][bool]$VerifyImportInitiatorMigration + [int][bool]$VerifyCanonicalPersistence + [int][bool]$VerifyAuditIntegrity + [int][bool]$VerifyInvoiceIntegrity) -gt 1) {
    throw 'Las campañas histórica, canónica, de auditoría y de facturas no se pueden combinar.'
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

function Invoke-IsolatedProcess(
    [string] $Phase, [string] $Executable, [string[]] $Arguments,
    [hashtable] $Environment = @{}, [string] $InputText, [switch] $ReturnResult,
    [ValidateRange(1, 1800)] [int] $TimeoutSeconds = 120
) {
    $name = Split-Path -Leaf $Executable
    Write-Host "[$Phase] $name"
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $Executable
    # Las rutas y opciones de este ejecutor no incluyen comillas internas.
    $start.Arguments = ($Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
    $start.WorkingDirectory = $runDirectory
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.RedirectStandardInput = $true
    foreach ($key in @($start.EnvironmentVariables.Keys)) {
        if ($key -match '^(PG|TFG_|((ASPNETCORE|DOTNET)_)?(Database|ConnectionStrings)(__|:))') {
            $start.EnvironmentVariables.Remove($key)
        }
    }
    foreach ($key in $Environment.Keys) { $start.EnvironmentVariables[$key] = $Environment[$key] }
    $process = [Diagnostics.Process]::Start($start)
    $elapsed = [Diagnostics.Stopwatch]::StartNew()
    $streams = @()
    try {
        $streams = @(
            @{ Name = 'stdout'; Pipe = $process.StandardOutput.BaseStream; Buffer = [byte[]]::new(4096); Output = [IO.MemoryStream]::new(); Read = $null }
            @{ Name = 'stderr'; Pipe = $process.StandardError.BaseStream; Buffer = [byte[]]::new(4096); Output = [IO.MemoryStream]::new(); Read = $null }
        )
        foreach ($stream in $streams) {
            $stream.Read = $stream.Pipe.ReadAsync($stream.Buffer, 0, $stream.Buffer.Length)
        }
        try {
            if ($InputText) {
                # El SQL fijo es ASCII. Escribir bytes evita introducir el BOM de la consola.
                $inputBytes = [Text.Encoding]::ASCII.GetBytes($InputText)
                $process.StandardInput.BaseStream.Write($inputBytes, 0, $inputBytes.Length)
            }
        }
        finally { $process.StandardInput.Close() }
        $outputByStream = @{}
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
                # Un descendiente puede mantener una tubería abierta cuando termina pg_ctl.
                $drain = [Diagnostics.Stopwatch]::StartNew()
            }
            elseif (-not $drain -and $elapsed.Elapsed.TotalSeconds -ge $TimeoutSeconds) {
                if ($process.HasExited) { $drain = [Diagnostics.Stopwatch]::StartNew() }
                else {
                    $script:nativeProcessTimedOut = $true
                    throw "[$Phase] $name agotó $TimeoutSeconds segundos; PID propio $($process.Id) todavía activo. Se conservan los recursos."
                }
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
            $safeOutput = Protect-Diagnostic $output
            $outputByStream[$stream.Name] = $safeOutput
            if ($safeOutput) {
                Write-Host "[$Phase] $name $($stream.Name): $safeOutput"
            }
        }
        if ($ReturnResult) {
            return [pscustomobject]@{ ExitCode = $code; StandardOutput = $outputByStream['stdout'] }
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

function Protect-Diagnostic([string] $Text) {
    foreach ($secret in $temporarySecrets) {
        $Text = $Text.Replace($secret, '[credencial omitida]')
    }
    $Text
}

function New-TemporaryCredential {
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $bytes = [byte[]]::new(32)
        $random.GetBytes($bytes)
        [BitConverter]::ToString($bytes).Replace('-', '')
    }
    finally { $random.Dispose() }
}

function Get-TestResult([string] $Path) {
    Assert-RunDirectory
    Assert-LocalPath $Path
    $settings = [Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $reader = [Xml.XmlReader]::Create($Path, $settings)
    try {
        $report = [Xml.XmlDocument]::new()
        $report.XmlResolver = $null
        $report.Load($reader)
    }
    finally { $reader.Dispose() }

    $namespaces = [Xml.XmlNamespaceManager]::new($report.NameTable)
    $namespaces.AddNamespace('trx', 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
    $counters = $report.SelectSingleNode('/trx:TestRun/trx:ResultSummary/trx:Counters', $namespaces)
    if (-not $counters) { throw 'El informe TRX no contiene contadores de ejecución.' }
    $counts = @{}
    foreach ($field in @('total', 'executed', 'passed', 'failed', 'notExecuted')) {
        $value = 0
        if (-not [int]::TryParse($counters.GetAttribute($field), [ref] $value) -or $value -lt 0) {
            throw "El contador TRX $field no es válido."
        }
        $counts[$field] = $value
    }
    $counts
}

function Save-TestEvidence([string] $Path) {
    Assert-RunDirectory
    Assert-LocalPath $Path
    $settings = [Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $reader = [Xml.XmlReader]::Create($Path, $settings)
    try { $report = [Xml.XmlDocument]::new(); $report.Load($reader) }
    finally { $reader.Dispose() }
    $ns = [Xml.XmlNamespaceManager]::new($report.NameTable)
    $uri = 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010'
    $ns.AddNamespace('t', $uri)
    $destination = $repositoryRoot
    foreach ($part in @('artifacts', 'diagnostics', $runId)) {
        Assert-LocalPath $destination
        $destination = Join-Path $destination $part
        if (-not (Test-Path -LiteralPath $destination)) { New-Item -ItemType Directory -Path $destination | Out-Null }
        Assert-LocalPath $destination
    }
    $evidencePath = Join-Path $destination $resultName
    if (Test-Path -LiteralPath $evidencePath) { throw 'No se sobrescribe evidencia anterior.' }
    $writerSettings = [Xml.XmlWriterSettings]::new()
    $writerSettings.Encoding = [Text.UTF8Encoding]::new($false)
    $writerSettings.Indent = $true
    $writer = [Xml.XmlWriter]::Create($evidencePath, $writerSettings)
    try {
        # Se conservan resultados y contadores, no rutas, volcados, credenciales ni trazas completas.
        $writer.WriteStartDocument()
        $writer.WriteStartElement('TestRun', $uri)
        $writer.WriteStartElement('Results', $uri)
        foreach ($result in $report.SelectNodes('/t:TestRun/t:Results/t:UnitTestResult', $ns)) {
            $writer.WriteStartElement('UnitTestResult', $uri)
            foreach ($attribute in @('testName', 'outcome', 'duration')) {
                $writer.WriteAttributeString($attribute, $result.GetAttribute($attribute))
            }
            $writer.WriteStartElement('Output', $uri)
            $safeLines = @($result.SelectNodes('.//t:StdOut', $ns) | ForEach-Object {
                $_.InnerText -split '\r?\n' | Where-Object { $_ -cmatch '^HISTORY-RLS\|[A-Z0-9]+\|[A-Z]+\|[A-Za-z0-9=; .-]+$' }
            })
            $writer.WriteElementString('StdOut', $uri, ($safeLines -join [Environment]::NewLine))
            foreach ($line in $safeLines) { Write-Host $line }
            $writer.WriteEndElement()
            $writer.WriteEndElement()
        }
        $writer.WriteEndElement()
        $summary = $report.SelectSingleNode('/t:TestRun/t:ResultSummary', $ns)
        $writer.WriteStartElement('ResultSummary', $uri)
        $writer.WriteAttributeString('outcome', $summary.GetAttribute('outcome'))
        $writer.WriteStartElement('Counters', $uri)
        foreach ($attribute in @('total', 'executed', 'passed', 'failed', 'notExecuted')) {
            $writer.WriteAttributeString($attribute, $summary.SelectSingleNode('t:Counters', $ns).GetAttribute($attribute))
        }
        $writer.WriteEndElement()
        $writer.WriteEndElement()
        $writer.WriteEndElement()
        $writer.WriteEndDocument()
    }
    finally { $writer.Dispose() }
    Write-Host "Evidencia TRX saneada conservada: $evidencePath"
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
    # Enumerar primero permite distinguir un puerto libre de una consulta fallida.
    Get-NetTCPConnection -State Listen -ErrorAction Stop |
        Where-Object { $_.LocalPort -eq $port }
}

function Assert-CleanupRunDirectory {
    try { Assert-RunDirectory }
    catch { throw "Identidad del directorio no verificada: $($_.Exception.Message)" }
}

function Get-RunProcessState($Known, $Current) {
    if ($null -eq $Current) { return 'Finalizado' }
    if ($Known.CreationDate -isnot [datetime] -or $Current.CreationDate -isnot [datetime]) {
        return 'Indeterminado'
    }
    # Una fecha posterior acredita que el PID ya corresponde a otro proceso.
    if ($Current.CreationDate -gt $Known.CreationDate) { return 'Finalizado' }
    if ($Known.Exited -or $Current.CreationDate -ne $Known.CreationDate -or $Known.UncertainParent -or
        -not $Current.ExecutablePath) { return 'Indeterminado' }
    try { $actual = ConvertTo-CanonicalLocalPath $Current.ExecutablePath }
    catch { return 'Indeterminado' }
    if (-not [string]::Equals($actual, $Known.ExecutablePath, [StringComparison]::OrdinalIgnoreCase)) {
        return 'Indeterminado'
    }
    return 'Activo'
}

function Register-RunProcess($Process, [bool] $UncertainParent = $false) {
    $existing = @($script:runProcessRegistry | Where-Object {
        $_.ProcessId -eq $Process.ProcessId -and $_.CreationDate -eq $Process.CreationDate
    })
    if ($existing.Count -eq 0) {
        $script:runProcessRegistry.Add([pscustomobject]@{
            ProcessId = $Process.ProcessId
            CreationDate = $Process.CreationDate
            ExecutablePath = ConvertTo-CanonicalLocalPath $postgres
            UncertainParent = $UncertainParent
            Exited = $false
            ExitObservedAt = $null
        })
    }
}

function Test-RunProcessArguments($Process) {
    if (-not $Process.CommandLine) { return $false }
    $runArgument = '(?:^|\s)cluster_name=' + [regex]::Escape($runId) + '(?=\s|$)'
    if ($Process.CommandLine -cmatch $runArgument) { return $true }
    $arguments = [regex]::Matches($Process.CommandLine, '(?:^|\s)-D\s+(?:"([^"]+)"|([^\s"]+))(?=\s|$)')
    if ($arguments.Count -ne 1) { return $false }
    try {
        $actual = ConvertTo-CanonicalLocalPath ($arguments[0].Groups[1].Value + $arguments[0].Groups[2].Value)
        return [string]::Equals($actual, (ConvertTo-CanonicalLocalPath $dataDirectory), [StringComparison]::OrdinalIgnoreCase)
    }
    catch { return $false }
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
    # Incluir los PID conocidos permite detectar su reutilización incluso por otro ejecutable.
    $filter = "Name = 'postgres.exe'"
    foreach ($knownId in @($script:runProcessRegistry | Select-Object -ExpandProperty ProcessId -Unique)) {
        $filter += ' OR ProcessId = ' + [int]$knownId
    }
    try { $snapshot = @(Get-CimInstance Win32_Process -Filter $filter -ErrorAction Stop) }
    catch { throw "Error de consulta de procesos (CIM): $($_.Exception.Message)" }
    $byId = @{}
    foreach ($item in $snapshot) { $byId[[int]$item.ProcessId] = $item }
    if ($verifiedServer) { Register-RunProcess $verifiedServer }
    foreach ($item in $snapshot) {
        if ($item.Name -ieq 'postgres.exe' -and (Test-RunProcessArguments $item)) {
            Register-RunProcess $item
        }
    }
    # El parentesco solo se usa con un padre previamente identificado, no por proximidad temporal.
    do {
        $previousCount = $script:runProcessRegistry.Count
        foreach ($item in $snapshot) {
            if ($item.Name -ine 'postgres.exe') { continue }
            foreach ($parent in @($script:runProcessRegistry | Where-Object { $_.ProcessId -eq $item.ParentProcessId })) {
                if ($parent.CreationDate -isnot [datetime] -or
                    ($item.CreationDate -is [datetime] -and $item.CreationDate -lt $parent.CreationDate)) { continue }
                if ($parent.Exited -and $item.CreationDate -is [datetime] -and
                    $item.CreationDate -gt $parent.ExitObservedAt) { continue }
                $currentParent = $byId[[int]$parent.ProcessId]
                if ($currentParent -and $currentParent.CreationDate -is [datetime] -and
                    $currentParent.CreationDate -gt $parent.CreationDate -and
                    ($item.CreationDate -isnot [datetime] -or $item.CreationDate -ge $currentParent.CreationDate)) { continue }
                $parentState = Get-RunProcessState $parent $currentParent
                Register-RunProcess $item ($parentState -ne 'Activo')
            }
        }
    } while ($script:runProcessRegistry.Count -gt $previousCount)
    foreach ($known in $script:runProcessRegistry) {
        $state = Get-RunProcessState $known $byId[[int]$known.ProcessId]
        if ($state -eq 'Finalizado') {
            if (-not $known.Exited) { $known.ExitObservedAt = Get-Date }
            $known.Exited = $true
        }
        else {
            $current = $byId[[int]$known.ProcessId]
            $detail = 'Identidad coincidente'
            if ($state -eq 'Indeterminado') {
                if ($known.CreationDate -isnot [datetime] -or $current.CreationDate -isnot [datetime]) {
                    $detail = 'Fecha de creacion no disponible'
                }
                elseif ($known.Exited) { $detail = 'Observaciones de salida contradictorias' }
                elseif ($current.CreationDate -ne $known.CreationDate) { $detail = 'Fecha de creacion incompatible' }
                elseif ($known.UncertainParent) { $detail = 'Parentesco no acreditado' }
                else { $detail = 'Ejecutable no verificable' }
            }
            [pscustomobject]@{ ProcessId = $known.ProcessId; State = $state; Detail = $detail }
        }
    }
}

function Wait-RunProcessesExited([int] $TimeoutSeconds = 10) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        $remaining = @(Get-RunProcesses)
        try { $listeners = @(Get-Listeners) }
        catch { throw "Error de consulta de listeners: $($_.Exception.Message)" }
        try { $hasPidFile = Test-Path -LiteralPath $pidFile -ErrorAction Stop }
        catch { throw "Error de consulta de postmaster.pid: $($_.Exception.Message)" }
        $reasons = @()
        if ($hasPidFile) { $reasons += 'postmaster.pid presente; estado no resuelto' }
        foreach ($item in $remaining) {
            if ($item.State -eq 'Activo') { $reasons += "Proceso propio todavía activo: PID $($item.ProcessId)" }
            else { $reasons += "Proceso propio con estado indeterminado: PID $($item.ProcessId); $($item.Detail)" }
        }
        if ($listeners.Count -ne 0) { $reasons += "Listener todavía presente en el puerto temporal $port" }
        if ($reasons.Count -eq 0) { return }
        if ($watch.Elapsed.TotalSeconds -ge $TimeoutSeconds) { throw ($reasons -join '; ') }
        Start-Sleep -Milliseconds 200
    } while ($true)
}

$bin = 'C:\Program Files\PostgreSQL\17\bin'
$initdb = Join-Path $bin 'initdb.exe'
$pgCtl = Join-Path $bin 'pg_ctl.exe'
$postgres = Join-Path $bin 'postgres.exe'
$psql = Join-Path $bin 'psql.exe'
$dotnet = (Get-Command dotnet.exe -CommandType Application).Source
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$testProject = Join-Path $repositoryRoot 'backend\TFG.Tests\TFG.Tests.csproj'
$testDatabase = 'tfg_rls_isolation_test'
# Cada campaña mantiene su selección y su recuento obligatorio.
$expectedTests = if ($VerifyImportInitiatorMigration) { 1 } elseif ($VerifyCanonicalPersistence) { 4 } elseif ($VerifyAuditIntegrity -or $VerifyInvoiceIntegrity) { 1 } else { 29 }
$testFilter = 'FullyQualifiedName~PostgresRlsIntegrationTests&' + $(
    if ($VerifyImportInitiatorMigration) { 'Category=ImportInitiatorMigration' }
    elseif ($VerifyCanonicalPersistence) { 'Category=CanonicalPersistence' }
    elseif ($VerifyAuditIntegrity) { 'Category=AuditIntegrity' }
    elseif ($VerifyInvoiceIntegrity) { 'Category=InvoiceIntegrity' }
    else { 'Category!=ImportInitiatorMigration&Category!=CanonicalPersistence&Category!=AuditIntegrity&Category!=InvoiceIntegrity' }
)
foreach ($binary in @($initdb, $pgCtl, $postgres, $psql)) {
    Assert-LocalPath $binary
    if ((Get-Item -LiteralPath $binary).VersionInfo.FileMajorPart -ne 17) {
        throw "El ejecutable no pertenece a PostgreSQL 17: $binary"
    }
}

$privateRoot = [Environment]::GetFolderPath('LocalApplicationData')
Assert-LocalPath $privateRoot
$runId = 'tfg-rls-native-' + [Guid]::NewGuid().ToString('N')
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
$script:runProcessRegistry = [Collections.Generic.List[object]]::new()
$cleanupFailed = $false
$nativeProcessTimedOut = $false
$testEvidencePreserved = $false
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
$phase = 'Preparación'
$password = New-TemporaryCredential
$runtimePassword = New-TemporaryCredential
$migratorPassword = New-TemporaryCredential
$temporarySecrets = @($password, $runtimePassword, $migratorPassword)
$resultName = 'rls-results.trx'

# Comprobar CIM antes de iniciar un proceso que luego haya que detener.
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
    try {
        [IO.File]::WriteAllText($passwordFile, $password, [Text.Encoding]::ASCII)
        $initializedAt = (Get-Date).AddSeconds(-1)
        $initializationAttempted = $true
        Invoke-IsolatedProcess $phase $initdb @(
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
    Invoke-IsolatedProcess $phase $pgCtl @(
        'start', '-D', $dataDirectory, '-p', $postgres, '-l', $logFile,
        '-o', "-h 127.0.0.1 -p $port -c cluster_name=$runId -c log_min_error_statement=panic", '-w', '-t', '45')

    $phase = 'Verificación del proceso'
    $verifiedServer = Get-OwnedPostmaster
    Register-RunProcess $verifiedServer
    @(Get-RunProcesses) | Out-Null
    $sockets = @(Get-NetTCPConnection -State Listen |
        Where-Object { $_.LocalPort -eq $port -or $_.OwningProcess -eq $verifiedServer.ProcessId })
    if ($sockets.Count -ne 1 -or $sockets[0].LocalAddress -ne '127.0.0.1' -or
        $sockets[0].LocalPort -ne $port -or $sockets[0].OwningProcess -ne $verifiedServer.ProcessId) {
        throw 'El proceso no tiene exactamente el listener de loopback esperado.'
    }
    Write-Host "[$phase] PID $($verifiedServer.ProcessId), 127.0.0.1:$port, ejecución $runId."

    $phase = 'Verificación administrativa y aprovisionamiento'
    # La condición y las escrituras comparten la misma conexión de psql.
    # Si falla la consulta o la identidad no coincide, no se alcanza el DDL.
    $provisioning = @'
SELECT (
    current_database() = 'postgres'
    AND session_user = 'postgres' AND current_user = 'postgres'
    AND host(inet_server_addr()) = '127.0.0.1'
    AND inet_server_port() = :'expected_port'::integer
    AND current_setting('port')::integer = :'expected_port'::integer
    AND current_setting('server_version_num')::integer BETWEEN 170000 AND 179999
    AND lower(replace(current_setting('data_directory'), chr(92), '/') COLLATE "C")
        = lower(:'expected_data'::text COLLATE "C")
    AND current_setting('cluster_name') = :'expected_cluster'
) IS TRUE AS expected_instance \gset
\if :expected_instance
  \getenv runtime_password TFG_RLS_TEST_RUNTIME_PASSWORD
  \getenv migrator_password TFG_RLS_TEST_MIGRATOR_PASSWORD
  CREATE ROLE tfg_owner NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS;
  CREATE ROLE tfg_migrator LOGIN PASSWORD :'migrator_password' NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS;
  GRANT tfg_owner TO tfg_migrator;
  CREATE ROLE tfg_runtime LOGIN PASSWORD :'runtime_password' NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS;
  CREATE DATABASE tfg_rls_isolation_test OWNER tfg_owner;
  GRANT CONNECT ON DATABASE tfg_rls_isolation_test TO tfg_migrator, tfg_runtime;
  \echo TFG_RLS_PROVISIONED
\else
  \echo TFG_RLS_INSTANCE_REJECTED
  \quit
\endif
'@
    $connectionArgs = @('-X', '--no-password', '--set', 'ON_ERROR_STOP=1', '--host', '127.0.0.1', '--port', [string] $port)
    $identityArgs = @(
        '--set', "expected_port=$port",
        '--set', "expected_data=$($dataDirectory.Replace('\', '/'))",
        '--set', "expected_cluster=$runId")
    $adminResult = Invoke-IsolatedProcess $phase $psql ($connectionArgs + $identityArgs +
        @('--username', 'postgres', '--dbname', 'postgres', '--file', '-')) -Environment @{
        PGPASSWORD = $password
        PGCONNECT_TIMEOUT = '10'
        TFG_RLS_TEST_RUNTIME_PASSWORD = $runtimePassword
        TFG_RLS_TEST_MIGRATOR_PASSWORD = $migratorPassword
    } -InputText ($provisioning + [Environment]::NewLine) -ReturnResult
    if ($adminResult.ExitCode -ne 0 -or $adminResult.StandardOutput -cnotmatch '(?m)^TFG_RLS_PROVISIONED\r?$') {
        throw 'El aprovisionamiento no confirmó su éxito. Se omiten las pruebas.'
    }

    $phase = 'Verificación de la conexión runtime'
    $runtimeCheck = @'
SELECT (
    current_database() = 'tfg_rls_isolation_test'
    AND session_user = 'tfg_runtime' AND current_user = 'tfg_runtime'
    AND host(inet_server_addr()) = '127.0.0.1'
    AND inet_server_port() = :'expected_port'::integer
    AND current_setting('server_version_num')::integer BETWEEN 170000 AND 179999
    AND current_setting('cluster_name') = :'expected_cluster'
) IS TRUE;
'@
    $runtimeResult = Invoke-IsolatedProcess $phase $psql ($connectionArgs + $identityArgs +
        @('--username', 'tfg_runtime', '--dbname', $testDatabase, '-At', '--file', '-')) -Environment @{
        PGPASSWORD = $runtimePassword
        PGCONNECT_TIMEOUT = '10'
    } -InputText ($runtimeCheck + [Environment]::NewLine) -ReturnResult
    if ($runtimeResult.ExitCode -ne 0 -or $runtimeResult.StandardOutput -cne 't') {
        throw 'La conexión runtime no coincide con el clúster temporal esperado.'
    }

    $phase = 'Pruebas PostgreSQL/RLS'
    $testResult = Invoke-IsolatedProcess $phase $dotnet @(
        'test', $testProject, '--no-restore', '--filter', $testFilter,
        '--results-directory', $runDirectory, '--logger', 'console;verbosity=minimal',
        '--logger', "trx;LogFileName=$resultName") -Environment @{
        TFG_RLS_TEST_CONNECTION = "Host=127.0.0.1;Port=$port;Database=$testDatabase;Username=tfg_runtime;Password=$runtimePassword;Pooling=true;Maximum Pool Size=1;Timeout=10"
        TFG_RLS_TEST_MIGRATOR_PASSWORD = $migratorPassword
        TFG_RLS_TEST_MODE = 'native'
        TFG_RLS_TEST_CLUSTER_NAME = $runId
    } -ReturnResult -TimeoutSeconds 1200

    $resultFile = Join-Path $runDirectory $resultName
    if (-not (Test-Path -LiteralPath $resultFile -PathType Leaf)) {
        throw "dotnet terminó con código $($testResult.ExitCode) sin generar un informe TRX. No se pueden acreditar los casos ejecutados."
    }
    $counts = Get-TestResult $resultFile
    Save-TestEvidence $resultFile
    $testEvidencePreserved = $true
    Write-Host "Ejecutadas: $($counts.executed). Satisfactorias: $($counts.passed). Fallidas: $($counts.failed). Omitidas: $($counts.notExecuted)."
    if ($testResult.ExitCode -ne 0 -or $counts.total -ne $expectedTests -or
        $counts.executed -ne $expectedTests -or $counts.passed -ne $expectedTests -or
        $counts.failed -ne 0 -or $counts.notExecuted -ne 0) {
        throw "Se esperaban $expectedTests casos ejecutados y satisfactorios (dotnet: $($testResult.ExitCode))."
    }
}
catch {
    if ($startAttempted) {
        $logDiagnosticPhase = 'IdentidadDirectorio'
        try {
            Assert-RunDirectory
            $logDiagnosticPhase = 'ExistenciaRegistro'
            if (Test-Path -LiteralPath $logFile -PathType Leaf) {
                $logDiagnosticPhase = 'ValidacionRuta'
                Assert-LocalPath $logFile
                $logDiagnosticPhase = 'LecturaArchivo'
                $logBytes = [IO.File]::ReadAllBytes($logFile)
                $logDiagnosticPhase = 'Decodificacion'
                $logText = ConvertFrom-PostgresOutput $logBytes
                $logDiagnosticPhase = 'SaneamientoSalida'
                $logText -split '\r?\n' |
                    Select-Object -Last 20 |
                    ForEach-Object { Write-Host "[$phase] PostgreSQL: $(Protect-Diagnostic $_)" }
            }
        }
        catch {
            # Solo se publican metadatos técnicos; el mensaje puede contener rutas u otros datos.
            $logException = $_.Exception
            $logCause = $logException.GetBaseException()
            $logHResult = '0x{0:X8}' -f $logException.HResult
            $logCauseHResult = '0x{0:X8}' -f $logCause.HResult
            Write-Warning ("[{0}] No se pudo leer el registro temporal de forma segura. Fase={1}; Tipo={2}; HResult={3}; CausaTipo={4}; CausaHResult={5}." -f `
                $phase, $logDiagnosticPhase, $logException.GetType().FullName, $logHResult, `
                $logCause.GetType().FullName, $logCauseHResult)
        }
    }
    throw "[$phase] $($_.Exception.Message)"
}
finally {
    if ($nativeProcessTimedOut) {
        Write-Error "Se conserva ${runDirectory}: un proceso propio agotó el tiempo máximo y no se ha acreditado su salida." -ErrorAction Continue
        $cleanupFailed = $true
    }
    elseif ($created) {
        $cleanupPhase = 'Detención'
        try {
            Assert-CleanupRunDirectory
            if ($startAttempted -and (Test-Path -LiteralPath $pidFile)) {
                $server = Get-OwnedPostmaster
                if ($verifiedServer -and ($server.ProcessId -ne $verifiedServer.ProcessId -or
                    $server.CreationDate -ne $verifiedServer.CreationDate)) {
                    throw 'La identidad del postmaster cambió después de su verificación.'
                }
                Register-RunProcess $server
                @(Get-RunProcesses) | Out-Null
                Invoke-IsolatedProcess $cleanupPhase $pgCtl @('stop', '-D', $dataDirectory, '-m', 'fast', '-w', '-t', '30')
            }
            elseif ($verifiedServer) {
                Write-Host '[Detención] No hay postmaster.pid; se comprobará la salida del proceso verificado.'
            }

            $cleanupPhase = 'Limpieza'
            if ($phase -eq 'Pruebas PostgreSQL/RLS' -and -not $testEvidencePreserved -and
                (Test-Path -LiteralPath (Join-Path $runDirectory $resultName))) {
                throw 'No se pudo conservar la evidencia TRX; se conserva el directorio temporal.'
            }
            if ($initializationAttempted) { Wait-RunProcessesExited }
            Assert-CleanupRunDirectory
            # Revisar cada directorio antes de recorrerlo para evitar seguir enlaces.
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
            if ($initializationAttempted) { Wait-RunProcessesExited -TimeoutSeconds 0 }
            Assert-CleanupRunDirectory
            Remove-Item -LiteralPath $runDirectory -Recurse -Force
            Write-Host '[Limpieza] Directorio temporal eliminado.'
        }
        catch {
            # Informar de la limpieza sin sustituir un posible error de arranque.
            Write-Error "[$cleanupPhase] $($_.Exception.Message) Se conserva el directorio: $runDirectory" -ErrorAction Continue
            $cleanupFailed = $true
        }
    }
}
if ($cleanupFailed) {
    throw 'La ejecución no completó la detención o la limpieza verificadas.'
}
Write-Host 'Pruebas PostgreSQL/RLS completadas y clúster temporal eliminado.'
