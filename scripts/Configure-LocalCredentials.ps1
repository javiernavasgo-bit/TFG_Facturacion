[CmdletBinding()]
param(
    [switch] $SoloMigraciones
)

$ErrorActionPreference = 'Stop'

$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$apiProjectPath = Join-Path $repositoryRoot 'backend\TFG.Api\TFG.Api.csproj'
$runtimeSecretKey = 'Database:Password'
$migrationPasswordName = 'TFG_MIGRATIONS_PASSWORD'

function ConvertTo-PlainText([Security.SecureString] $SecureValue) {
    $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($SecureValue)
    try {
        return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer)
    }
    finally {
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer)
    }
}

function Invoke-UserSecretsCommand(
    [string] $Arguments,
    [AllowNull()][string] $StandardInputText = $null
) {
    $process = $null
    try {
        $startInfo = [System.Diagnostics.ProcessStartInfo]::new()
        $startInfo.FileName = $script:dotnetPath
        $startInfo.Arguments = $Arguments
        $startInfo.UseShellExecute = $false
        $startInfo.CreateNoWindow = $true
        $startInfo.RedirectStandardOutput = $true
        $startInfo.RedirectStandardError = $true
        $startInfo.RedirectStandardInput = ($null -ne $StandardInputText)

        $process = [System.Diagnostics.Process]::new()
        $process.StartInfo = $startInfo
        if (-not $process.Start()) {
            throw 'No se pudo iniciar dotnet user-secrets.'
        }

        # Capturar la salida evita mostrar el inventario o los valores de secretos.
        $standardOutputTask = $process.StandardOutput.ReadToEndAsync()
        $standardErrorTask = $process.StandardError.ReadToEndAsync()

        if ($null -ne $StandardInputText) {
            # El secreto viaja por stdin, nunca como argumento del proceso.
            $inputBytes = [System.Text.Encoding]::UTF8.GetBytes($StandardInputText + [Environment]::NewLine)
            $inputStream = $process.StandardInput.BaseStream
            $inputStream.Write($inputBytes, 0, $inputBytes.Length)
            $inputStream.Flush()
            $process.StandardInput.Close()
            $inputBytes = $null
        }

        $process.WaitForExit()
        $output = $standardOutputTask.GetAwaiter().GetResult()
        $errorOutput = $standardErrorTask.GetAwaiter().GetResult()

        return [pscustomobject]@{
            ExitCode = $process.ExitCode
            StandardOutput = $output
            StandardError = $errorOutput
        }
    }
    catch {
        return [pscustomobject]@{
            ExitCode = -1
            StandardOutput = ''
            StandardError = ''
        }
    }
    finally {
        if ($process) { $process.Dispose() }
    }
}

function Get-RuntimeSecretFromOutput([string] $Output) {
    foreach ($line in ($Output -split "`r?`n")) {
        if ($line -match '^\s*Database:Password\s*=\s*(.*)$') {
            return [pscustomobject]@{ Found = $true; Value = $Matches[1] }
        }
    }

    return [pscustomobject]@{ Found = $false; Value = $null }
}

$runtimeSecure = $null
$migrationSecure = $null
$runtimePassword = $null
$migrationPassword = $null
$previousRuntimeSecret = $null
$previousMigrationPassword = $null
$runtimeSecretWasPresent = $false
$runtimeSecretUpdateAttempted = $false
$migrationVariableChangeAttempted = $false
$failureMessage = 'No se pudo configurar las credenciales locales.'
$script:dotnetPath = $null

try {
    if ($SoloMigraciones) {
        Write-Host 'Introduce la contraseña de tfg_migrator. Deja la entrada vacía para cancelar sin cambios.'
        $migrationSecure = Read-Host 'Contraseña de tfg_migrator para el usuario Windows' -AsSecureString
        if ($migrationSecure.Length -eq 0) {
            Write-Host 'Operación cancelada; no se realizaron cambios.'
            return
        }

        $migrationPassword = ConvertTo-PlainText $migrationSecure
        $previousMigrationPassword = [Environment]::GetEnvironmentVariable(
            $migrationPasswordName, [EnvironmentVariableTarget]::User)

        try {
            $migrationVariableChangeAttempted = $true
            [Environment]::SetEnvironmentVariable(
                $migrationPasswordName,
                $migrationPassword,
                [EnvironmentVariableTarget]::User)

            $savedMigrationPassword = [Environment]::GetEnvironmentVariable(
                $migrationPasswordName, [EnvironmentVariableTarget]::User)
            $migrationCredentialValid = -not [string]::IsNullOrEmpty($savedMigrationPassword) -and
                ($savedMigrationPassword -ceq $migrationPassword)
            $savedMigrationPassword = $null

            if (-not $migrationCredentialValid) {
                throw 'La validación local de la variable no se completó.'
            }
        }
        catch {
            if ($migrationVariableChangeAttempted) {
                [Environment]::SetEnvironmentVariable(
                    $migrationPasswordName,
                    $previousMigrationPassword,
                    [EnvironmentVariableTarget]::User)
            }
            throw 'No se pudo configurar la variable de entorno de usuario.'
        }

        Write-Host 'Variable de entorno de usuario configurada y validada; su valor no se muestra.'
        Write-Host 'Abre una terminal nueva para que los procesos hereden la variable.'
        return
    }

    if (-not (Test-Path -LiteralPath $apiProjectPath -PathType Leaf)) {
        throw 'No se encontró el proyecto API esperado.'
    }

    [xml] $apiProject = Get-Content -LiteralPath $apiProjectPath -Raw
    $userSecretsIds = @(
        $apiProject.Project.PropertyGroup |
            Where-Object { $_.UserSecretsId } |
            ForEach-Object { [string]$_.UserSecretsId }
    )
    $secretsIdGuid = [Guid]::Empty
    if ($userSecretsIds.Count -ne 1 -or
        -not [Guid]::TryParse($userSecretsIds[0], [ref]$secretsIdGuid)) {
        throw 'El proyecto API no tiene un UserSecretsId único y válido.'
    }

    $dotnetCommand = Get-Command dotnet -ErrorAction Stop
    $script:dotnetPath = $dotnetCommand.Source

    Write-Host 'Introduce ambas contraseñas. Deja una entrada vacía para cancelar sin cambios.'
    $runtimeSecure = Read-Host 'Contraseña de tfg_runtime para TFG.Api' -AsSecureString
    if ($runtimeSecure.Length -eq 0) {
        Write-Host 'Operación cancelada; no se realizaron cambios.'
        return
    }

    $migrationSecure = Read-Host 'Contraseña de tfg_migrator para el usuario Windows' -AsSecureString
    if ($migrationSecure.Length -eq 0) {
        Write-Host 'Operación cancelada; no se realizaron cambios.'
        return
    }

    # No se persiste nada hasta que ambas entradas estén completas.
    $runtimePassword = ConvertTo-PlainText $runtimeSecure
    $migrationPassword = ConvertTo-PlainText $migrationSecure

    $projectArgument = '"' + $apiProjectPath + '"'
    $listArguments = 'user-secrets list --project ' + $projectArgument
    $previousSecretsResult = Invoke-UserSecretsCommand $listArguments
    if ($previousSecretsResult.ExitCode -ne 0) {
        throw 'No se pudo comprobar el almacén previo de User Secrets.'
    }

    $previousSecret = Get-RuntimeSecretFromOutput $previousSecretsResult.StandardOutput
    $runtimeSecretWasPresent = $previousSecret.Found
    $previousRuntimeSecret = $previousSecret.Value
    $previousSecretsResult.StandardOutput = ''
    $previousSecretsResult.StandardError = ''
    $previousSecretsResult = $null
    $previousSecret = $null

    $previousMigrationPassword = [Environment]::GetEnvironmentVariable(
        $migrationPasswordName, [EnvironmentVariableTarget]::User)

    try {
        # El CLI oficial acepta JSON por stdin y asocia el secreto al proyecto
        # indicado. Se conserva cualquier otro secreto de ese proyecto.
        $secretJson = ConvertTo-Json -InputObject ([ordered]@{
            'Database:Password' = $runtimePassword
        }) -Compress
        $setArguments = 'user-secrets set --project ' + $projectArgument
        $runtimeSecretUpdateAttempted = $true
        $setResult = Invoke-UserSecretsCommand $setArguments $secretJson
        $secretJson = $null
        if ($setResult.ExitCode -ne 0) {
            throw 'dotnet user-secrets terminó con error.'
        }
        $setResult.StandardOutput = ''
        $setResult.StandardError = ''
        $setResult = $null

        # Persistir solamente en el ámbito User de Windows, no en Process/Machine.
        $migrationVariableChangeAttempted = $true
        [Environment]::SetEnvironmentVariable(
            $migrationPasswordName,
            $migrationPassword,
            [EnvironmentVariableTarget]::User)

        $validationResult = Invoke-UserSecretsCommand $listArguments
        if ($validationResult.ExitCode -ne 0) {
            throw 'No se pudo validar el secreto de la API.'
        }
        $savedSecret = Get-RuntimeSecretFromOutput $validationResult.StandardOutput
        $runtimeCredentialValid = $savedSecret.Found -and
            ($savedSecret.Value -ceq $runtimePassword)
        $validationResult.StandardOutput = ''
        $validationResult.StandardError = ''
        $validationResult = $null
        $savedSecret = $null

        $savedMigrationPassword = [Environment]::GetEnvironmentVariable(
            $migrationPasswordName, [EnvironmentVariableTarget]::User)
        $migrationCredentialValid = $savedMigrationPassword -ceq $migrationPassword
        $savedMigrationPassword = $null

        if (-not $runtimeCredentialValid -or -not $migrationCredentialValid) {
            throw 'La validación local de credenciales no se completó.'
        }
    }
    catch {
        $rollbackSucceeded = $true

        if ($migrationVariableChangeAttempted) {
            try {
                [Environment]::SetEnvironmentVariable(
                    $migrationPasswordName,
                    $previousMigrationPassword,
                    [EnvironmentVariableTarget]::User)
            }
            catch {
                $rollbackSucceeded = $false
            }
        }

        if ($runtimeSecretUpdateAttempted) {
            if ($runtimeSecretWasPresent) {
                $restoreJson = ConvertTo-Json -InputObject ([ordered]@{
                    'Database:Password' = $previousRuntimeSecret
                }) -Compress
                $rollbackResult = Invoke-UserSecretsCommand $setArguments $restoreJson
                $restoreJson = $null
            }
            else {
                $removeArguments = 'user-secrets remove "Database:Password" --project ' + $projectArgument
                $rollbackResult = Invoke-UserSecretsCommand $removeArguments
            }

            if ($rollbackResult.ExitCode -ne 0) {
                $rollbackSucceeded = $false
            }
            $rollbackResult.StandardOutput = ''
            $rollbackResult.StandardError = ''
            $rollbackResult = $null
        }

        if ($rollbackSucceeded) {
            $failureMessage = 'Falló la configuración; se restauró el estado local anterior.'
        }
        else {
            $failureMessage = 'Falló la configuración y no se pudo confirmar la restauración completa. Revisa el estado local de credenciales.'
        }
        throw 'Credential configuration failed.'
    }

    Write-Host 'Credenciales configuradas y validadas; sus valores no se muestran.'
    Write-Host 'Abre una terminal nueva para que los procesos hereden la variable de entorno de usuario.'
}
catch {
    Write-Error $failureMessage -ErrorAction Continue
    exit 1
}
finally {
    if ($runtimeSecure) { $runtimeSecure.Dispose() }
    if ($migrationSecure) { $migrationSecure.Dispose() }
    $runtimePassword = $null
    $migrationPassword = $null
    $previousRuntimeSecret = $null
    $previousMigrationPassword = $null
    $script:dotnetPath = $null
}
