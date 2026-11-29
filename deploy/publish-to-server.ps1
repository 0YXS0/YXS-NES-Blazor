#requires -Version 5.1
<#
.SYNOPSIS
    Deploys the newest YXS-NES-Blazor publish output to the Linux server.

.DESCRIPTION
    Runs after a Visual Studio publish (or directly from the command line).
    It builds a tar.gz of the publish output (data/ excluded), uploads it with
    scp, and asks the server-side remote-deploy.sh to stop the systemd service,
    swap the application directory while keeping data/, start the service and
    verify health. On failure the remote script rolls back automatically.

    Server connection settings live in deploy/deploy.settings.json, which is
    gitignored.

.PARAMETER WhatIf
    Performs the read-only server preflight and exits without changing the
    server application or restarting the service.

.PARAMETER Rollback
    Rolls the server back to the latest retained previous version. No publish
    output is needed.

.PARAMETER KeepUploads
    Keeps the temporary upload files on both the local machine and the server
    for debugging.
#>
param(
    [string]$ProjectDir = (Get-Location).Path,
    [string]$PublishUrl = '',
    [string]$PublishDir = '',
    [string]$SettingsPath = (Join-Path $PSScriptRoot 'deploy.settings.json'),
    [switch]$WhatIf,
    [switch]$Rollback,
    [switch]$KeepUploads
)

$ErrorActionPreference = 'Stop'
$script:ExitCode = 0

function Fail {
    param(
        [string]$Message,
        [int]$Code = 1
    )
    $script:ExitCode = $Code
    throw $Message
}

function Write-Step {
    param([string]$Message)
    Write-Host ''
    Write-Host ("==> {0}" -f $Message) -ForegroundColor Cyan
}

function Quote-Remote {
    param([string]$Value)
    if ($null -eq $Value) { return "''" }
    return "'" + ($Value -replace "'", "'\''") + "'"
}

function Invoke-Capture {
    param(
        [string]$Exe,
        [string[]]$Arguments
    )
    $output = & $Exe @Arguments 2>&1
    $code = $LASTEXITCODE
    return [pscustomobject]@{
        ExitCode = $code
        Output   = (($output | ForEach-Object { "$_" }) -join "`n")
    }
}

function Invoke-Stream {
    param(
        [string]$Exe,
        [string[]]$Arguments
    )
    & $Exe @Arguments 2>&1 | ForEach-Object { Write-Host $_ }
    $code = $LASTEXITCODE
    return $code
}

function Resolve-PublishSource {
    param(
        [string]$ProjectDir,
        [string]$PublishUrl,
        [string]$PublishDir
    )
    $items = New-Object System.Collections.ArrayList
    foreach ($candidate in @($PublishUrl, $PublishDir)) {
        if ([string]::IsNullOrWhiteSpace($candidate)) { continue }
        $full = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($ProjectDir, $candidate))
        $dll = Join-Path $full 'YXS-NES-Blazor.Web.dll'
        $www = Join-Path $full 'wwwroot'
        if ((Test-Path -LiteralPath $dll -PathType Leaf) -and (Test-Path -LiteralPath $www -PathType Container)) {
            [void]$items.Add([pscustomobject]@{
                Path      = $full.TrimEnd('\')
                LastWrite = (Get-Item -LiteralPath $dll).LastWriteTimeUtc
            })
        }
    }
    if ($items.Count -eq 0) { return $null }
    $sorted = $items | Sort-Object -Property LastWrite -Descending
    return @($sorted)[0]
}

$sshBase = @()
$sshTarget = ''
$scpBase = @()
$remoteScriptName = ''
$remoteArchiveName = ''
$localScript = ''
$localArchive = ''
$remoteScriptUploaded = $false
$remoteArchiveUploaded = $false
$deployOk = $false

try {
    # ------------------------------------------------------------------
    # Settings
    # ------------------------------------------------------------------
    Write-Step 'Reading deploy settings'
    if (-not (Test-Path -LiteralPath $SettingsPath -PathType Leaf)) {
        Fail ("Deploy settings not found: {0}`nCopy deploy/deploy.settings.example.json to deploy/deploy.settings.json and fill it in." -f $SettingsPath) 2
    }
    $settingsRaw = Get-Content -LiteralPath $SettingsPath -Raw -Encoding UTF8
    $settingsRaw = $settingsRaw.TrimStart([char]0xFEFF)
    try {
        $settings = $settingsRaw | ConvertFrom-Json
    }
    catch {
        Fail ("Invalid settings JSON: {0}" -f $_.Exception.Message) 2
    }
    if ($null -eq $settings.Ssh -or $null -eq $settings.Deploy) {
        Fail "Settings must contain 'Ssh' and 'Deploy' objects." 2
    }

    $sshHost = [string]$settings.Ssh.Host
    $sshUser = [string]$settings.Ssh.User
    $sshPort = 22
    if ($null -ne $settings.Ssh.Port -and "$($settings.Ssh.Port)" -ne '') {
        $sshPort = [int]$settings.Ssh.Port
    }
    $keyPath = [string]$settings.Ssh.KeyPath
    $extraOptions = @()
    if ($null -ne $settings.Ssh.ExtraOptions) {
        $extraOptions = @($settings.Ssh.ExtraOptions | ForEach-Object { [string]$_ } | Where-Object { $_ -ne '' })
    }

    $appDir = ([string]$settings.Deploy.AppDir).Trim().TrimEnd('/')
    $serviceName = [string]$settings.Deploy.ServiceName
    $healthUrl = [string]$settings.Deploy.HealthUrl
    $keepReleases = 3
    if ($null -ne $settings.Deploy.KeepReleases -and "$($settings.Deploy.KeepReleases)" -ne '') {
        $keepReleases = [int]$settings.Deploy.KeepReleases
    }
    $healthTimeout = 90
    if ($null -ne $settings.Deploy.HealthTimeoutSeconds -and "$($settings.Deploy.HealthTimeoutSeconds)" -ne '') {
        $healthTimeout = [int]$settings.Deploy.HealthTimeoutSeconds
    }
    $backupData = $false
    if ($null -ne $settings.Deploy.BackupDataBeforeDeploy) {
        $backupData = [bool]$settings.Deploy.BackupDataBeforeDeploy
    }
    $deployRoot = ([string]$settings.Deploy.DeployRoot).Trim().TrimEnd('/')

    if ([string]::IsNullOrWhiteSpace($sshHost)) { Fail 'Ssh.Host is required.' 2 }
    if ([string]::IsNullOrWhiteSpace($sshUser)) { Fail 'Ssh.User is required.' 2 }
    if ($sshPort -lt 1 -or $sshPort -gt 65535) { Fail 'Ssh.Port is invalid.' 2 }
    if ([string]::IsNullOrWhiteSpace($appDir) -or -not $appDir.StartsWith('/')) {
        Fail 'Deploy.AppDir must be an absolute Linux path.' 2
    }
    if ([string]::IsNullOrWhiteSpace($serviceName) -or $serviceName -notmatch '^[A-Za-z0-9_.@-]+$') {
        Fail 'Deploy.ServiceName is invalid.' 2
    }
    if ([string]::IsNullOrWhiteSpace($healthUrl) -or $healthUrl -notmatch '^https?://') {
        Fail 'Deploy.HealthUrl is invalid.' 2
    }
    if ($keepReleases -lt 1) { Fail 'Deploy.KeepReleases must be >= 1.' 2 }
    if ($healthTimeout -lt 10 -or $healthTimeout -gt 600) {
        Fail 'Deploy.HealthTimeoutSeconds must be between 10 and 600.' 2
    }
    if ([string]::IsNullOrWhiteSpace($deployRoot)) {
        $slash = $appDir.LastIndexOf('/')
        $parent = '/'
        if ($slash -gt 0) { $parent = $appDir.Substring(0, $slash) }
        $deployRoot = "$parent/.yxs-nes-deploy"
    }
    $deployRoot = $deployRoot.TrimEnd('/')
    if (-not $deployRoot.StartsWith('/')) { Fail 'Deploy.DeployRoot must be an absolute Linux path.' 2 }
    foreach ($value in @($appDir, $serviceName, $healthUrl, $deployRoot)) {
        if ($value -match "[\r\n]") { Fail 'Settings values must not contain newlines.' 2 }
    }

    if (-not [string]::IsNullOrWhiteSpace($keyPath)) {
        if ($keyPath.StartsWith('~')) {
            $rest = $keyPath.Substring(1).TrimStart('\', '/')
            $keyPath = Join-Path $HOME $rest
        }
        $keyPath = [Environment]::ExpandEnvironmentVariables($keyPath)
        if (-not (Test-Path -LiteralPath $keyPath -PathType Leaf)) {
            Fail ("SSH key not found: {0}" -f $keyPath) 2
        }
    }

    foreach ($tool in @('ssh', 'scp', 'tar')) {
        if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
            Fail ("Required local command not found: {0}" -f $tool) 2
        }
    }

    $sshBase = @(
        '-o', 'BatchMode=yes',
        '-o', 'ConnectTimeout=10',
        '-o', 'StrictHostKeyChecking=accept-new',
        '-o', 'ServerAliveInterval=15',
        '-o', 'ServerAliveCountMax=3'
    )
    if ($sshPort -ne 22) { $sshBase += @('-p', "$sshPort") }
    if (-not [string]::IsNullOrWhiteSpace($keyPath)) { $sshBase += @('-i', $keyPath) }
    if ($extraOptions.Count -gt 0) { $sshBase += $extraOptions }

    $scpBase = @(
        '-o', 'BatchMode=yes',
        '-o', 'ConnectTimeout=10',
        '-o', 'StrictHostKeyChecking=accept-new'
    )
    if ($sshPort -ne 22) { $scpBase += @('-P', "$sshPort") }
    if (-not [string]::IsNullOrWhiteSpace($keyPath)) { $scpBase += @('-i', $keyPath) }
    if ($extraOptions.Count -gt 0) { $scpBase += $extraOptions }

    $sshTarget = "$sshUser@$sshHost"
    $stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssZ') + '-' + ([guid]::NewGuid().ToString('N').Substring(0, 6))
    $remoteScriptName = ".yxs-nes-remote-$stamp.sh"
    $remoteArchiveName = ".yxs-nes-upload-$stamp.tar.gz"
    $localScript = Join-Path ([System.IO.Path]::GetTempPath()) $remoteScriptName
    $localArchive = Join-Path ([System.IO.Path]::GetTempPath()) $remoteArchiveName

    $remoteDeployPath = Join-Path $PSScriptRoot 'remote-deploy.sh'
    if (-not (Test-Path -LiteralPath $remoteDeployPath -PathType Leaf)) {
        Fail ("Remote deploy script not found: {0}" -f $remoteDeployPath) 2
    }

    Write-Host ("Server : {0}" -f $sshTarget)
    Write-Host ("AppDir : {0}" -f $appDir)
    Write-Host ("Service: {0}" -f $serviceName)
    Write-Host ("Health : {0}" -f $healthUrl)

    # ------------------------------------------------------------------
    # SSH connectivity and remote helper upload
    # ------------------------------------------------------------------
    Write-Step ("Checking SSH connectivity to {0}" -f $sshTarget)
    $result = Invoke-Capture -Exe 'ssh' -Arguments ($sshBase + @($sshTarget, 'true'))
    if ($result.ExitCode -ne 0) {
        Fail ("Cannot SSH to {0}. Check the key, known_hosts and the address.`n{1}" -f $sshTarget, $result.Output) 4
    }

    Write-Step 'Uploading the remote deploy script'
    $scriptText = (Get-Content -LiteralPath $remoteDeployPath -Raw -Encoding UTF8)
    $scriptText = $scriptText.TrimStart([char]0xFEFF).Replace("`r`n", "`n")
    [System.IO.File]::WriteAllText($localScript, $scriptText, (New-Object System.Text.UTF8Encoding($false)))

    $result = Invoke-Capture -Exe 'scp' -Arguments ($scpBase + @($localScript, ("{0}:{1}" -f $sshTarget, $remoteScriptName)))
    if ($result.ExitCode -ne 0) {
        Fail ("Failed to upload the remote deploy script.`n{0}" -f $result.Output) 4
    }
    $remoteScriptUploaded = $true

    $commonArgs = @($appDir, $serviceName, $healthUrl, $deployRoot, "$keepReleases", "$healthTimeout")

    if ($Rollback) {
        Write-Step 'Running server rollback'
        $rollbackArgs = @('rollback') + $commonArgs
        $remoteCommand = "bash $remoteScriptName " + (($rollbackArgs | ForEach-Object { Quote-Remote $_ }) -join ' ')
        $code = Invoke-Stream -Exe 'ssh' -Arguments ($sshBase + @($sshTarget, $remoteCommand))
        if ($code -ne 0) { Fail ("Rollback failed (exit {0})." -f $code) 1 }
        $deployOk = $true
        Write-Host ''
        Write-Host 'Rollback completed.' -ForegroundColor Green
        $script:ExitCode = 0
    }
    elseif ($WhatIf) {
        Write-Step 'Running server preflight (WhatIf)'
        $preflightArgs = @('preflight') + $commonArgs
        $remoteCommand = "bash $remoteScriptName " + (($preflightArgs | ForEach-Object { Quote-Remote $_ }) -join ' ')
        $code = Invoke-Stream -Exe 'ssh' -Arguments ($sshBase + @($sshTarget, $remoteCommand))
        if ($code -ne 0) { Fail ("Server preflight failed (exit {0})." -f $code) 4 }
        $deployOk = $true
        Write-Host ''
        Write-Host 'WhatIf: preflight passed. No files were changed and the service was not restarted.' -ForegroundColor Green
        $script:ExitCode = 0
    }
    else {
        Write-Step 'Preparing the application archive'
        $source = Resolve-PublishSource -ProjectDir $ProjectDir -PublishUrl $PublishUrl -PublishDir $PublishDir
        if ($null -eq $source) {
            Fail ("No publish output found. Checked PublishUrl='{0}' and PublishDir='{1}'." -f $PublishUrl, $PublishDir) 3
        }
        Write-Host ("Using publish output: {0} ({1:O})" -f $source.Path, $source.LastWrite)

        $tarArgs = @(
            '-czf', $localArchive,
            '--exclude=./data',
            '--exclude=./data/*',
            '-C', $source.Path,
            '.'
        )
        $result = Invoke-Capture -Exe 'tar' -Arguments $tarArgs
        if ($result.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $localArchive -PathType Leaf)) {
            Fail ("Failed to create the archive.`n{0}" -f $result.Output) 3
        }
        $sizeMb = [math]::Round((Get-Item -LiteralPath $localArchive).Length / 1MB, 1)
        Write-Host ("Archive size: {0} MB" -f $sizeMb)

        Write-Step 'Uploading the application archive'
        $result = Invoke-Capture -Exe 'scp' -Arguments ($scpBase + @($localArchive, ("{0}:{1}" -f $sshTarget, $remoteArchiveName)))
        if ($result.ExitCode -ne 0) {
            Fail ("Failed to upload the application archive.`n{0}" -f $result.Output) 4
        }
        $remoteArchiveUploaded = $true

        Write-Step 'Running server preflight'
        $preflightArgs = @('preflight') + $commonArgs + @($remoteArchiveName)
        $remoteCommand = "bash $remoteScriptName " + (($preflightArgs | ForEach-Object { Quote-Remote $_ }) -join ' ')
        $code = Invoke-Stream -Exe 'ssh' -Arguments ($sshBase + @($sshTarget, $remoteCommand))
        if ($code -ne 0) { Fail ("Server preflight failed (exit {0})." -f $code) 4 }

        Write-Step 'Deploying on the server'
        $backupFlag = '0'
        if ($backupData) { $backupFlag = '1' }
        $deployArgs = @('deploy') + $commonArgs + @($remoteArchiveName, $backupFlag)
        $remoteCommand = "bash $remoteScriptName " + (($deployArgs | ForEach-Object { Quote-Remote $_ }) -join ' ')
        $started = Get-Date
        $code = Invoke-Stream -Exe 'ssh' -Arguments ($sshBase + @($sshTarget, $remoteCommand))
        if ($code -ne 0) { Fail ("Deployment failed (exit {0})." -f $code) 1 }

        $elapsed = (Get-Date) - $started
        $deployOk = $true
        $script:ExitCode = 0
        Write-Host ''
        Write-Host ("Deploy completed in {0:N1}s." -f $elapsed.TotalSeconds) -ForegroundColor Green
        Write-Host ("Server: {0}  AppDir: {1}  Service: {2}" -f $sshTarget, $appDir, $serviceName)
        Write-Host ("Health: {0}" -f $healthUrl)
    }
}
catch {
    if ($script:ExitCode -eq 0) { $script:ExitCode = 1 }
    Write-Host ''
    Write-Host ("DEPLOY FAILED: {0}" -f $_.Exception.Message) -ForegroundColor Red
}
finally {
    if (-not $KeepUploads) {
        if ($remoteScriptUploaded -and $sshBase.Count -gt 0) {
            try {
                $cleanupCommand = "rm -f " + (Quote-Remote $remoteScriptName)
                & ssh @sshBase $sshTarget $cleanupCommand 2>&1 | Out-Null
            }
            catch {
                # Cleanup is best effort.
            }
        }
        if ($remoteArchiveUploaded -and $deployOk -and $sshBase.Count -gt 0) {
            try {
                $cleanupCommand = "rm -f " + (Quote-Remote $remoteArchiveName)
                & ssh @sshBase $sshTarget $cleanupCommand 2>&1 | Out-Null
            }
            catch {
                # Cleanup is best effort.
            }
        }
        if (-not [string]::IsNullOrEmpty($localScript) -and (Test-Path -LiteralPath $localScript)) {
            Remove-Item -LiteralPath $localScript -Force -ErrorAction SilentlyContinue
        }
        if (-not [string]::IsNullOrEmpty($localArchive) -and (Test-Path -LiteralPath $localArchive)) {
            Remove-Item -LiteralPath $localArchive -Force -ErrorAction SilentlyContinue
        }
        if ($remoteArchiveUploaded -and -not $deployOk) {
            Write-Host ("Remote archive kept for diagnosis: {0}:~/{1}" -f $sshTarget, $remoteArchiveName)
        }
    }
    else {
        if (-not [string]::IsNullOrEmpty($localScript)) {
            Write-Host ("Uploads kept (local): {0}" -f $localScript)
        }
        if (-not [string]::IsNullOrEmpty($localArchive)) {
            Write-Host ("Uploads kept (local): {0}" -f $localArchive)
        }
    }
}

exit $script:ExitCode
