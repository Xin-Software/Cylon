#Requires -Version 7.0
param([Parameter(Mandatory)][string]$ArtifactDirectory)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$repositoryRoot = Resolve-Path "$PSScriptRoot/../.."
$rid = if ($IsWindows) { 'win-x64' } else { 'linux-x64' }
$archiveName = "cylon-$rid.tar.gz"
$artifact = Join-Path (Resolve-Path $ArtifactDirectory) $archiveName
$originalEnvironment = @{
    PATH = $env:PATH
    LOCALAPPDATA = $env:LOCALAPPDATA
    HOME = $env:HOME
    XDG_DATA_HOME = $env:XDG_DATA_HOME
    CYLON_FIXTURE = $env:CYLON_FIXTURE
    CYLON_HOME = $env:CYLON_HOME
    CYLON_API_PORT = $env:CYLON_API_PORT
    CYLON_TELEMETRY_STORAGE_PORT = $env:CYLON_TELEMETRY_STORAGE_PORT
    DOTNET_HOST_PATH = $env:DOTNET_HOST_PATH
}
$originalUserPath = if ($IsWindows) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Environment')
    try {
        $key.GetValue('Path', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
    } finally {
        $key.Dispose()
    }
}
$originalUserPathKind = if ($IsWindows -and $null -ne $originalUserPath) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment')
    try { $key.GetValueKind('Path') } finally { $key.Dispose() }
}
$root = Join-Path ([IO.Path]::GetTempPath()) ("cylon-smoke-" + [Guid]::NewGuid().ToString('N'))
$fixture = Join-Path $root 'fixtures'
$prior = Join-Path $fixture 'v0.0.0'
$unpacked = Join-Path $root 'unpacked'
$shim = Join-Path $root 'commands'
$isolatedPath = Join-Path $root 'empty-path'
$operation = 'initialize'
$current = $null
$testReleaseRoot = $null

function Write-Step([string]$Message) {
    Write-Host "[smoke] $Message"
}

function Invoke-BoundedProcess([string]$File, [string[]]$Arguments, [int]$TimeoutSeconds = 30) {
    Write-Step "Run '$File $($Arguments -join ' ')' (timeout ${TimeoutSeconds}s)."
    $startInfo = [Diagnostics.ProcessStartInfo]::new($File)
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    foreach ($argument in $Arguments) { $startInfo.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $startInfo
    $stdoutBuilder = [Text.StringBuilder]::new()
    $stderrBuilder = [Text.StringBuilder]::new()
    $stdoutLock = [object]::new()
    $stderrLock = [object]::new()
    $stdoutClosed = [Threading.Tasks.TaskCompletionSource[bool]]::new(
        [Threading.Tasks.TaskCreationOptions]::RunContinuationsAsynchronously)
    $stderrClosed = [Threading.Tasks.TaskCompletionSource[bool]]::new(
        [Threading.Tasks.TaskCreationOptions]::RunContinuationsAsynchronously)
    $stdoutHandler = [Diagnostics.DataReceivedEventHandler]({
        param($sender, $eventArgs)
        if ($null -eq $eventArgs.Data) {
            [void]$stdoutClosed.TrySetResult($true)
            return
        }
        [Threading.Monitor]::Enter($stdoutLock)
        try { [void]$stdoutBuilder.AppendLine($eventArgs.Data) }
        finally { [Threading.Monitor]::Exit($stdoutLock) }
    }.GetNewClosure())
    $stderrHandler = [Diagnostics.DataReceivedEventHandler]({
        param($sender, $eventArgs)
        if ($null -eq $eventArgs.Data) {
            [void]$stderrClosed.TrySetResult($true)
            return
        }
        [Threading.Monitor]::Enter($stderrLock)
        try { [void]$stderrBuilder.AppendLine($eventArgs.Data) }
        finally { [Threading.Monitor]::Exit($stderrLock) }
    }.GetNewClosure())
    if (!$process.Start()) { throw "Could not start '$File'." }
    $process.add_OutputDataReceived($stdoutHandler)
    $process.add_ErrorDataReceived($stderrHandler)
    $process.BeginOutputReadLine()
    $process.BeginErrorReadLine()
    if (!$process.WaitForExit($TimeoutSeconds * 1000)) {
        try { $process.Kill($true) } catch { }
        [void]$process.WaitForExit(5000)
        [void]$stdoutClosed.Task.Wait(2000)
        [void]$stderrClosed.Task.Wait(2000)
        [Threading.Monitor]::Enter($stdoutLock)
        try { $output = $stdoutBuilder.ToString() }
        finally { [Threading.Monitor]::Exit($stdoutLock) }
        [Threading.Monitor]::Enter($stderrLock)
        try { $errorOutput = $stderrBuilder.ToString() }
        finally { [Threading.Monitor]::Exit($stderrLock) }
        if (!$stdoutClosed.Task.IsCompleted) { try { $process.CancelOutputRead() } catch { } }
        if (!$stderrClosed.Task.IsCompleted) { try { $process.CancelErrorRead() } catch { } }
        $state = "PID=$($process.Id); exited=$($process.HasExited); exitCode=$(if ($process.HasExited) { $process.ExitCode } else { 'unknown' }); stdout=$output; stderr=$errorOutput"
        $process.Dispose()
        throw "'$File $($Arguments -join ' ')' exceeded ${TimeoutSeconds}s. $state"
    }
    [void]$stdoutClosed.Task.Wait(2000)
    [void]$stderrClosed.Task.Wait(2000)
    [Threading.Monitor]::Enter($stdoutLock)
    try { $output = $stdoutBuilder.ToString() }
    finally { [Threading.Monitor]::Exit($stdoutLock) }
    [Threading.Monitor]::Enter($stderrLock)
    try { $errorOutput = $stderrBuilder.ToString() }
    finally { [Threading.Monitor]::Exit($stderrLock) }
    if (!$stdoutClosed.Task.IsCompleted) { try { $process.CancelOutputRead() } catch { } }
    if (!$stderrClosed.Task.IsCompleted) { try { $process.CancelErrorRead() } catch { } }
    $result = [pscustomobject]@{ ExitCode = $process.ExitCode; Output = $output; Error = $errorOutput; Id = $process.Id }
    $process.Dispose()
    Write-Step "Process $($result.Id) exited with code $($result.ExitCode)."
    if ($result.ExitCode -ne 0) {
        throw "'$File $($Arguments -join ' ')' exited $($result.ExitCode). stdout: $output stderr: $errorOutput"
    }
    return $result
}

function Get-TestProcesses {
    if (!$script:testReleaseRoot) { return }
    $releaseRoot = $script:testReleaseRoot
    foreach ($process in [Diagnostics.Process]::GetProcesses()) {
        try {
            $path = $process.MainModule.FileName
            if ($path -and $path.StartsWith($releaseRoot, [StringComparison]::OrdinalIgnoreCase)) {
                [pscustomobject]@{ Id = $process.Id; Name = $process.ProcessName; Path = $path; Exited = $process.HasExited; ExitCode = if ($process.HasExited) { $process.ExitCode } else { $null } }
            }
        } catch { }
        finally { $process.Dispose() }
    }
}

function Stop-TestProcesses {
    foreach ($item in @(Get-TestProcesses)) {
        Write-Step "Force stop test process $($item.Name), PID $($item.Id), path '$($item.Path)'."
        $process = $null
        try {
            $process = [Diagnostics.Process]::GetProcessById($item.Id)
            $process.Kill($true)
            [void]$process.WaitForExit(5000)
        } catch { Write-Warning "Could not stop test process $($item.Id): $_" }
        finally { if ($process) { $process.Dispose() } }
    }
    $remaining = @(Get-TestProcesses)
    if ($remaining.Count -gt 0) {
        $details = $remaining | ForEach-Object { "$($_.Name) PID $($_.Id) ($($_.Path))" }
        throw "Test processes remain after cleanup: $($details -join '; ')."
    }
}

function Write-FailureDiagnostics {
    Write-Host "[smoke] Failed during: $operation"
    Write-Host "[smoke] Process state:"
    Get-TestProcesses | Format-Table -AutoSize | Out-String | Write-Host
    if ($cylon) {
        try {
            $status = Invoke-BoundedProcess $cylon @('status', '--host') 20
            Write-Host "[smoke] Cylon status (exit $($status.ExitCode)):`n$($status.Output)"
            if ($status.Error) { Write-Host "[smoke] Cylon status stderr:`n$($status.Error)" }
        } catch { Write-Host "[smoke] Cylon status failed: $_" }
    }
    if (Test-Path -LiteralPath $env:CYLON_HOME) {
        Get-ChildItem -LiteralPath $env:CYLON_HOME -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Extension -in '.log', '.txt', '.json', '.yaml' } |
            ForEach-Object {
                Write-Host "[smoke] Log '$($_.FullName)':"
                Get-Content -LiteralPath $_.FullName -Tail 80 -ErrorAction SilentlyContinue | Write-Host
            }
    }
}

function Get-FreePort {
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    try {
        $listener.Start()
        $listener.LocalEndpoint.Port
    } finally {
        $listener.Stop()
    }
}

function Assert-NativeSuccess {
    if ($LASTEXITCODE -ne 0) { throw "Native command failed with exit code $LASTEXITCODE." }
}

function Write-FixtureChecksum([string]$File) {
    $hash = (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -LiteralPath "$File.sha256" -Value "$hash *$archiveName"
}

function gh {
    $global:LASTEXITCODE = 0
    if ($args[0] -ne 'release') { throw 'Unexpected fixture command.' }
    switch ($args[1]) {
        'view' { Get-Content -LiteralPath "$fixture/latest" }
        'download' {
            $tag = $args[2]
            $destination = $args[[array]::IndexOf($args, '--dir') + 1]
            Copy-Item -LiteralPath "$fixture/$tag/$archiveName", "$fixture/$tag/$archiveName.sha256" -Destination $destination
        }
        default { throw 'Unexpected fixture command.' }
    }
}

function Install-Cylon([string]$Version) {
    $script:operation = "install version '$Version'"
    Write-Step "Install Cylon version '$Version'."
    if ($IsWindows) {
        $pwsh = (Get-Command pwsh -ErrorAction Stop).Source
        $arguments = @('-NoProfile', '-NonInteractive', '-File', "$repositoryRoot/scripts/install.ps1")
        if ($Version) { $arguments += @('-Version', $Version) }
        $result = Invoke-BoundedProcess $pwsh $arguments 90
        if ($result.Output) { Write-Host $result.Output.TrimEnd() }
        if ($result.Error) { Write-Host $result.Error.TrimEnd() }
        $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment')
        try { $userPath = $key.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) }
        finally { $key.Dispose() }
        $prefix = "$env:LOCALAPPDATA\Cylon\releases\"
        $processEntries = $env:PATH -split ';' | Where-Object { $_ -and !$_.StartsWith($prefix, 'OrdinalIgnoreCase') }
        $env:PATH = ((@($userPath -split ';' | Where-Object { $_ }) + $processEntries) -join ';')
    } else {
        $arguments = @()
        if ($Version) { $arguments = @('--version', $Version) }
        $result = Invoke-BoundedProcess '/bin/bash' (@("$repositoryRoot/scripts/install.sh") + $arguments) 90
        if ($result.Output) { Write-Host $result.Output.TrimEnd() }
        if ($result.Error) { Write-Host $result.Error.TrimEnd() }
    }
}

function Get-InstalledDirectory {
    if ($IsWindows) {
        $paths = $env:PATH -split ';'
        return $paths[0]
    }
    $link = Get-Item -LiteralPath "$env:XDG_DATA_HOME/cylon/current"
    return $link.LinkTarget
}

$cylon = $null
$failure = $null
$cleanupFailure = $null
try {
    $env:CYLON_FIXTURE = $fixture
    $env:CYLON_HOME = Join-Path $root 'data'
    New-Item -ItemType Directory -Path $prior, $unpacked, $shim, $isolatedPath, "$env:CYLON_HOME/telemetry" | Out-Null
    $operation = 'unpack package archive'
    $tar = if ($IsWindows) { 'tar.exe' } else { 'tar' }
    Invoke-BoundedProcess $tar @('-xzf', $artifact, '-C', $unpacked) 60 | Out-Null
    $version = (Get-Content -LiteralPath "$unpacked/version.txt" -Raw).Trim()
    if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$' -or $version -eq '0.0.0') {
        throw 'The package version cannot be used with the smoke fixture.'
    }
    $tag = "v$version"
    $latest = Join-Path $fixture $tag
    New-Item -ItemType Directory -Path $latest | Out-Null
    Copy-Item -LiteralPath $artifact, "$artifact.sha256" -Destination $latest
    Set-Content -LiteralPath "$fixture/latest" -Value $tag

    Set-Content -LiteralPath "$unpacked/version.txt" -Value '0.0.0'
    $operation = 'create prior-version fixture archive'
    Invoke-BoundedProcess $tar @('-czf', "$prior/$archiveName", '-C', $unpacked, '.') 60 | Out-Null
    Write-FixtureChecksum "$prior/$archiveName"
    Remove-Item -LiteralPath $unpacked -Recurse -Force
    if ($IsWindows) {
        $env:LOCALAPPDATA = Join-Path $root 'local-app-data'
        $testReleaseRoot = Join-Path $env:LOCALAPPDATA 'Cylon/releases'
        @'
@echo off
if /i "%~1"=="release" if /i "%~2"=="view" goto view
if /i "%~1"=="release" if /i "%~2"=="download" goto download
exit /b 2
:view
type "%CYLON_FIXTURE%\latest"
exit /b 0
:download
set "tag=%~3"
shift
shift
shift
:finddir
if "%~1"=="" exit /b 2
if /i "%~1"=="--dir" goto copy
shift
goto finddir
:copy
set "destination=%~2"
copy /y "%CYLON_FIXTURE%\%tag%\cylon-win-x64.tar.gz" "%destination%\cylon-win-x64.tar.gz" >nul
if errorlevel 1 exit /b 1
copy /y "%CYLON_FIXTURE%\%tag%\cylon-win-x64.tar.gz.sha256" "%destination%\cylon-win-x64.tar.gz.sha256" >nul
exit /b %errorlevel%
'@ | Set-Content -LiteralPath "$shim/gh.cmd"
        $env:PATH = "$shim;$env:PATH"
    } else {
        $env:HOME = Join-Path $root 'home'
        $env:XDG_DATA_HOME = "$env:HOME/.local/share"
        $testReleaseRoot = Join-Path $env:XDG_DATA_HOME 'cylon/releases'
        $env:PATH = "${shim}:${env:PATH}"
        @'
#!/usr/bin/env bash
set -euo pipefail
[[ "$1" == release ]]
if [[ "$2" == view ]]; then
    cat "$CYLON_FIXTURE/latest"
elif [[ "$2" == download ]]; then
    cp -- "$CYLON_FIXTURE/$3/cylon-linux-x64.tar.gz" "$CYLON_FIXTURE/$3/cylon-linux-x64.tar.gz.sha256" "${@: -1}"
else
    exit 2
fi
'@ | Set-Content -LiteralPath "$shim/gh"
        chmod +x "$shim/gh"
        Assert-NativeSuccess
        $env:PATH = "${shim}:${env:PATH}"
    }

    Install-Cylon '0.0.0'
    $previous = Get-InstalledDirectory
    if ((Get-Content -LiteralPath "$previous/version.txt" -Raw).Trim() -ne '0.0.0') {
        throw 'The installer did not use the requested version.'
    }
    Set-Content -LiteralPath "$env:CYLON_HOME/upgrade-marker" -Value 'retain this data'
    Install-Cylon
    $current = Get-InstalledDirectory
    if ($current -eq $previous -or (Get-Content -LiteralPath "$current/version.txt" -Raw).Trim() -ne $version) {
        throw 'The installer did not activate the latest version.'
    }
    if ((Get-Content -LiteralPath "$env:CYLON_HOME/upgrade-marker" -Raw).Trim() -ne 'retain this data') {
        throw 'The upgrade lost user data.'
    }

    Set-Content -LiteralPath "$latest/$archiveName.sha256" -Value (('0' * 64) + " *$archiveName")
    try {
        Install-Cylon
        $rejected = $false
    } catch {
        $rejected = $true
    }
    if (!$rejected -or (Get-InstalledDirectory) -ne $current) {
        throw 'The installer changed the active release after a checksum failure.'
    }

    $cylon = if ($IsWindows) { "$current/cylon.exe" } else { "$env:HOME/.local/bin/cylon" }
    $env:CYLON_API_PORT = Get-FreePort
    $env:CYLON_TELEMETRY_STORAGE_PORT = Get-FreePort
    @{enabled = $true; receiverPort = (Get-FreePort)} | ConvertTo-Json -Compress |
        Set-Content -LiteralPath "$env:CYLON_HOME/telemetry/config.json"
    $env:PATH = $isolatedPath
    $env:DOTNET_HOST_PATH = Join-Path $isolatedPath 'missing-dotnet'
    if (Get-Command dotnet -ErrorAction SilentlyContinue) { throw 'Remove dotnet from PATH for the smoke test.' }

    $operation = 'check initial host status'
    $before = (Invoke-BoundedProcess $cylon @('status', '--host')).Output
    if ($before -match "^Cylon host is running\.") { throw "Use an isolated account for the host smoke test." }
    $operation = 'start host and API'
    $start = (Invoke-BoundedProcess $cylon @('start', '--host') 60).Output
    if ($start -notmatch "API is ready at '(http://127\.0\.0\.1:\d+)'") { throw $start }
    $api = $Matches[1]
    $operation = 'check API frontend response'
    $page = (Invoke-WebRequest -Uri "$api/" -TimeoutSec 10).Content
    if ($page -notmatch 'src="(_framework/blazor\.webassembly[^"]+\.js)"' -or $page.Contains('#[.{fingerprint}]')) {
        throw 'The API did not serve the published frontend.'
    }
    $operation = 'check Blazor bootstrap response'
    $blazorScript = Invoke-WebRequest -Uri "$api/$($Matches[1])" -TimeoutSec 10
    if ($blazorScript.Headers['Content-Type'] -notmatch 'javascript') {
        throw 'The API did not serve the Blazor bootstrap script.'
    }
    $operation = 'restart telemetry storage'
    Invoke-BoundedProcess $cylon @('service', 'restart', 'telemetry-storage') 75 | Out-Null
    $wait = [Diagnostics.Stopwatch]::StartNew()
    do {
        $operation = 'wait for telemetry health'
        $status = (Invoke-BoundedProcess $cylon @('status', '--host') 20).Output
        $ready = $status -match 'Telemetry storage is running' -and $status -match 'Collector is running'
        if (!$ready) { Start-Sleep -Milliseconds 250 }
    } until ($ready -or $wait.Elapsed.TotalSeconds -ge 15)
    if (!$ready) { throw $status }
    Write-Output "Standalone install, upgrade, checksum rejection, API, frontend, and telemetry passed for $rid."
} catch {
    Write-FailureDiagnostics
    $failure = $_
} finally {
    try {
        if ($cylon) {
            Write-Step 'Stop the test host.'
            try { Invoke-BoundedProcess $cylon @('stop') 25 | Out-Null }
            catch { Write-Warning "The host stop command failed: $_" }
        }
        Stop-TestProcesses
    } catch {
        $cleanupFailure = $_
        Write-Warning "Test cleanup failed: $_"
    } finally {
        foreach ($entry in $originalEnvironment.GetEnumerator()) {
            if ($null -eq $entry.Value) {
                Remove-Item -LiteralPath "Env:$($entry.Key)" -ErrorAction SilentlyContinue
            } else {
                [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value, 'Process')
            }
        }
        if ($IsWindows) {
            $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Environment')
            try {
                if ($null -eq $originalUserPath) { $key.DeleteValue('Path', $false) }
                else { $key.SetValue('Path', $originalUserPath, $originalUserPathKind) }
            } finally {
                $key.Dispose()
            }
        }
        Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
    }
}
if ($failure -and $cleanupFailure) { throw "Smoke test failed: $failure Cleanup also failed: $cleanupFailure" }
if ($failure) { throw $failure }
if ($cleanupFailure) { throw "Smoke test cleanup failed: $cleanupFailure" }
