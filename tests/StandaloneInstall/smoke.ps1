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
    if ($IsWindows) {
        if ($Version) { & "$repositoryRoot/scripts/install.ps1" -Version $Version }
        else { & "$repositoryRoot/scripts/install.ps1" }
    } else {
        $arguments = @()
        if ($Version) { $arguments = @('--version', $Version) }
        & "$repositoryRoot/scripts/install.sh" @arguments
        Assert-NativeSuccess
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
$started = $false
try {
    $env:CYLON_FIXTURE = $fixture
    $env:CYLON_HOME = Join-Path $root 'data'
    New-Item -ItemType Directory -Path $prior, $unpacked, $shim, $isolatedPath, "$env:CYLON_HOME/telemetry" | Out-Null
    tar -xzf $artifact -C $unpacked
    Assert-NativeSuccess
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
    tar -czf "$prior/$archiveName" -C $unpacked .
    Assert-NativeSuccess
    Write-FixtureChecksum "$prior/$archiveName"
    Remove-Item -LiteralPath $unpacked -Recurse -Force
    if ($IsWindows) {
        $env:LOCALAPPDATA = Join-Path $root 'local-app-data'
    } else {
        $env:HOME = Join-Path $root 'home'
        $env:XDG_DATA_HOME = "$env:HOME/.local/share"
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

    $before = & $cylon status --host
    Assert-NativeSuccess
    if ($before -match "^Cylon host is running\.") { throw "Use an isolated account for the host smoke test." }
    $started = $true
    $start = (& $cylon start --host | Out-String)
    Assert-NativeSuccess
    if ($start -notmatch "API is ready at '(http://127\.0\.0\.1:\d+)'") { throw $start }
    $api = $Matches[1]
    $page = (Invoke-WebRequest -Uri "$api/" -TimeoutSec 10).Content
    if ($page -notmatch 'src="(_framework/blazor\.webassembly[^"]+\.js)"' -or $page.Contains('#[.{fingerprint}]')) {
        throw 'The API did not serve the published frontend.'
    }
    $blazorScript = Invoke-WebRequest -Uri "$api/$($Matches[1])" -TimeoutSec 10
    if ($blazorScript.Headers['Content-Type'] -notmatch 'javascript') {
        throw 'The API did not serve the Blazor bootstrap script.'
    }
    & $cylon service restart telemetry-storage
    Assert-NativeSuccess
    $wait = [Diagnostics.Stopwatch]::StartNew()
    do {
        $status = (& $cylon status --host | Out-String)
        Assert-NativeSuccess
        $ready = $status -match 'Telemetry storage is running' -and $status -match 'Collector is running'
        if (!$ready) { Start-Sleep -Milliseconds 250 }
    } until ($ready -or $wait.Elapsed.TotalSeconds -ge 15)
    if (!$ready) { throw $status }
    Write-Output "Standalone install, upgrade, checksum rejection, API, frontend, and telemetry passed for $rid."
} finally {
    if ($started) { & $cylon stop }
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
