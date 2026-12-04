#Requires -Version 7.0
param(
    [Parameter(Mandatory)][string]$ArtifactDirectory,
    [ValidateSet('linux-x64', 'linux-arm64', 'win-x64')][string]$RuntimeIdentifier
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$repositoryRoot = Resolve-Path "$PSScriptRoot/../.."
$architecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture
$rid = if ($IsWindows -and $architecture -eq 'X64') { 'win-x64' }
elseif ($IsLinux -and $architecture -eq 'X64') { 'linux-x64' }
elseif ($IsLinux -and $architecture -eq 'Arm64') { 'linux-arm64' }
else { throw "Unsupported smoke test host architecture '$architecture'." }
if ($RuntimeIdentifier -and $RuntimeIdentifier -ne $rid) {
    throw "Package target '$RuntimeIdentifier' requires a matching native runner. This runner is '$rid'."
}
$archiveName = "cylon-$rid.tar.gz"
$artifact = Join-Path (Resolve-Path $ArtifactDirectory) $archiveName
$originalEnvironment = @{
    PATH = $env:PATH
    LOCALAPPDATA = $env:LOCALAPPDATA
    HOME = $env:HOME
    XDG_DATA_HOME = $env:XDG_DATA_HOME
    CYLON_INSTALL_SCRIPT = $env:CYLON_INSTALL_SCRIPT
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

function Get-CapturedProcessOutput([Threading.Tasks.Task]$ReadTask, [Threading.CancellationTokenSource]$Cancellation, [IO.MemoryStream]$Capture, [Text.Encoding]$Encoding) {
    $completed = $false
    try { $completed = $ReadTask.Wait(2000) }
    catch [AggregateException] { $completed = $true }
    if (!$completed) {
        $Cancellation.Cancel()
        try { $completed = $ReadTask.Wait(2000) }
        catch [AggregateException] { $completed = $true }
    }
    if (!$completed) { throw 'The process output reader did not stop after cancellation.' }
    try { [void]$ReadTask.GetAwaiter().GetResult() }
    catch [OperationCanceledException] { }
    catch [IO.IOException] { }
    return $Encoding.GetString($Capture.ToArray())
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
    $stdoutCapture = [IO.MemoryStream]::new()
    $stderrCapture = [IO.MemoryStream]::new()
    $stdoutCancellation = [Threading.CancellationTokenSource]::new()
    $stderrCancellation = [Threading.CancellationTokenSource]::new()
    try {
        if (!$process.Start()) { throw "Could not start '$File'." }
        $stdoutEncoding = $process.StandardOutput.CurrentEncoding
        $stderrEncoding = $process.StandardError.CurrentEncoding
        $stdoutRead = $process.StandardOutput.BaseStream.CopyToAsync(
            $stdoutCapture, 81920, $stdoutCancellation.Token)
        $stderrRead = $process.StandardError.BaseStream.CopyToAsync(
            $stderrCapture, 81920, $stderrCancellation.Token)
        $timedOut = !$process.WaitForExit($TimeoutSeconds * 1000)
        if ($timedOut) {
            try { $process.Kill($true) } catch { }
            [void]$process.WaitForExit(5000)
        }
        $output = Get-CapturedProcessOutput $stdoutRead $stdoutCancellation $stdoutCapture $stdoutEncoding
        $errorOutput = Get-CapturedProcessOutput $stderrRead $stderrCancellation $stderrCapture $stderrEncoding
        $state = "PID=$($process.Id); exited=$($process.HasExited); exitCode=$(if ($process.HasExited) { $process.ExitCode } else { 'unknown' }); stdout=$output; stderr=$errorOutput"
        $result = [pscustomobject]@{ ExitCode = $process.ExitCode; Output = $output; Error = $errorOutput; Id = $process.Id }
        if ($timedOut) { throw "'$File $($Arguments -join ' ')' exceeded ${TimeoutSeconds}s. $state" }
        Write-Step "Process $($result.Id) exited with code $($result.ExitCode)."
        if ($result.ExitCode -ne 0) {
            throw "'$File $($Arguments -join ' ')' exited $($result.ExitCode). stdout: $output stderr: $errorOutput"
        }
        return $result
    } finally {
        $process.Dispose()
        $stdoutCapture.Dispose()
        $stderrCapture.Dispose()
        $stdoutCancellation.Dispose()
        $stderrCancellation.Dispose()
    }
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

function Install-Cylon([string]$Version) {
    $script:operation = "install version '$Version'"
    Write-Step "Install Cylon version '$Version'."
    if ($IsWindows) {
        $pwsh = (Get-Command pwsh -ErrorAction Stop).Source
        $arguments = @('-NoProfile', '-NonInteractive', '-File', "$shim/install-fixture.ps1")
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
    if (!(Test-Path -LiteralPath "$unpacked/LICENSE" -PathType Leaf)) {
        throw 'The package does not contain the license.'
    }
    $sqlite = if ($IsWindows) { 'e_sqlite3.dll' } else { 'libe_sqlite3.so' }
    foreach ($directory in @($unpacked, "$unpacked/api", "$unpacked/telemetry")) {
        if (!(Test-Path -LiteralPath "$directory/$sqlite" -PathType Leaf)) {
            throw "The package does not contain the native SQLite library in '$directory'."
        }
    }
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
param([string]$Version)
function Invoke-RestMethod {
    param($Uri, $Headers)
    if ($Uri -ne 'https://api.github.com/repos/Xin-Software/Cylon/releases/latest') { throw "Unexpected URL: $Uri" }
    return @{ tag_name = (Get-Content -LiteralPath "$env:CYLON_FIXTURE/latest" -Raw).Trim() }
}
function Invoke-WebRequest {
    param($Uri, $OutFile)
    if ($Uri -notmatch '^https://github.com/Xin-Software/Cylon/releases/download/(v[0-9]+\.[0-9]+\.[0-9]+)/([^/]+)$') { throw "Unexpected URL: $Uri" }
    Copy-Item -LiteralPath "$env:CYLON_FIXTURE/$($Matches[1])/$($Matches[2])" -Destination $OutFile
}
& "$env:CYLON_INSTALL_SCRIPT" -Version $Version
'@ | Set-Content -LiteralPath "$shim/install-fixture.ps1"
        $env:CYLON_INSTALL_SCRIPT = "$repositoryRoot/scripts/install.ps1"
        $env:PATH = "$shim;$env:PATH"
    } else {
        $env:HOME = Join-Path $root 'home'
        $env:XDG_DATA_HOME = "$env:HOME/.local/share"
        $testReleaseRoot = Join-Path $env:XDG_DATA_HOME 'cylon/releases'
        $env:PATH = "${shim}:${env:PATH}"
        @'
#!/usr/bin/env bash
set -euo pipefail
url=${@: -1}
if [[ "$url" == https://github.com/Xin-Software/Cylon/releases/latest ]]; then
    printf 'https://github.com/Xin-Software/Cylon/releases/tag/%s' "$(cat "$CYLON_FIXTURE/latest")"
elif [[ "$url" =~ ^https://github.com/Xin-Software/Cylon/releases/download/(v[0-9]+\.[0-9]+\.[0-9]+)/([^/]+)$ ]]; then
    cp -- "$CYLON_FIXTURE/${BASH_REMATCH[1]}/${BASH_REMATCH[2]}" "$2"
else
    exit 2
fi
'@ | Set-Content -LiteralPath "$shim/curl"
        chmod +x "$shim/curl"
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

    Set-Content -LiteralPath "$fixture/latest" -Value 'invalid-tag'
    try { Install-Cylon; $rejected = $false } catch { $rejected = $true }
    if (!$rejected -or (Get-InstalledDirectory) -ne $current) {
        throw 'The installer accepted an invalid tag or changed the active release.'
    }
    Set-Content -LiteralPath "$fixture/latest" -Value $tag
    Move-Item -LiteralPath "$latest/$archiveName.sha256" -Destination "$latest/missing-checksum"
    try { Install-Cylon; $rejected = $false } catch { $rejected = $true }
    if (!$rejected -or (Get-InstalledDirectory) -ne $current) {
        throw 'The installer accepted a missing download or changed the active release.'
    }
    Move-Item -LiteralPath "$latest/missing-checksum" -Destination "$latest/$archiveName.sha256"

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
    $operation = 'write a project to SQLite through the API'
    $projectName = 'Standalone smoke project'
    $request = @{ name = $projectName; attribution = @{ kind = 'human' } } | ConvertTo-Json -Compress
    $created = Invoke-RestMethod -Uri "$api/api/projects" -Method Post -ContentType 'application/json' `
        -Headers @{ Origin = $api } -Body $request -TimeoutSec 15
    $operation = 'read back the stored project through the API'
    $projects = Invoke-RestMethod -Uri "$api/api/projects" -TimeoutSec 15
    if (!$created.id -or !($projects.items | Where-Object { $_.id -eq $created.id -and $_.name -eq $projectName })) {
        throw 'The project write did not round-trip through SQLite.'
    }
    $operation = 'query telemetry storage through the API'
    Invoke-WebRequest -Uri "$api/api/telemetry/traces" -TimeoutSec 15 | Out-Null
    Write-Output "Standalone install, upgrade, checksum rejection, API, frontend, SQLite, and telemetry passed for $rid."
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
