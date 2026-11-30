#Requires -Version 7.0
param([string]$Version)

$ErrorActionPreference = 'Stop'

if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
    throw 'This installer requires Windows x64.'
}
$repository = 'Xin-Software/Cylon'
$archiveName = 'cylon-win-x64.tar.gz'

if (!$Version) {
    try {
        $tag = (Invoke-RestMethod -Uri "https://api.github.com/repos/$repository/releases/latest" -Headers @{ 'User-Agent' = 'Cylon-installer' }).tag_name
    } catch { throw "Could not find the latest Cylon release: $_" }
} else {
    $tag = if ($Version.StartsWith('v')) { $Version } else { "v$Version" }
}
if ($tag -cnotmatch '^v[0-9]+\.[0-9]+\.[0-9]+$') {
    throw "Invalid Cylon release tag '$tag'."
}

# Notify Explorer so new terminals can inherit the new user PATH.
if (!('Cylon.EnvironmentChange' -as [type])) {
    Add-Type -Namespace Cylon -Name EnvironmentChange -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
public static extern System.IntPtr SendMessageTimeout(System.IntPtr window, uint message, System.UIntPtr wParam,
    string lParam, uint flags, uint timeout, out System.UIntPtr result);
'@
}

$root = Join-Path $env:LOCALAPPDATA 'Cylon'
$releases = Join-Path $root 'releases'
$nonce = [Guid]::NewGuid().ToString('N')
$stage = Join-Path $root ".install-$nonce"
$app = Join-Path $stage 'app'
$release = Join-Path $releases "$tag-$nonce"
New-Item -ItemType Directory -Path $releases, $app -Force | Out-Null

try {
    foreach ($asset in $archiveName, "$archiveName.sha256") {
        try {
            Invoke-WebRequest -Uri "https://github.com/$repository/releases/download/$tag/$asset" -OutFile (Join-Path $stage $asset)
        } catch { throw "Could not download Cylon ${tag}: $asset. $_" }
    }

    $archive = Join-Path $stage $archiveName
    $checksum = (Get-Content -LiteralPath "$archive.sha256" -Raw).Trim()
    $escapedName = [regex]::Escape($archiveName)
    if ($checksum -cnotmatch "^([0-9a-f]{64}) [ *]$escapedName$") {
        throw "Invalid checksum file for $archiveName."
    }
    $expected = $Matches[1]
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ine $expected) {
        throw "Checksum verification failed for $archiveName."
    }

    tar.exe -xzf $archive -C $app
    if ($LASTEXITCODE -ne 0) { throw "Could not extract $archiveName." }
    $installedVersion = (Get-Content -LiteralPath (Join-Path $app 'version.txt') -Raw).Trim()
    if ("v$installedVersion" -cne $tag) { throw 'The archive version does not match the selected release.' }
    foreach ($executable in 'cylon.exe', 'api/Cylon.Api.exe', 'telemetry/Cylon.Telemetry.exe', 'collector/windows-amd64/otelcol.exe') {
        if (!(Test-Path -LiteralPath (Join-Path $app $executable) -PathType Leaf)) {
            throw "Missing executable '$executable'."
        }
    }

    $installPrefix = "$releases\"
    $registry = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Environment')
    try {
        $userPath = $registry.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        $pathKind = if ($registry.GetValueNames() -icontains 'Path') { $registry.GetValueKind('Path') } else { 'ExpandString' }
        $userEntries = $userPath -split ';' | Where-Object { $_ -and !$_.StartsWith($installPrefix, 'OrdinalIgnoreCase') }
        $processEntries = $env:Path -split ';' | Where-Object { $_ -and !$_.StartsWith($installPrefix, 'OrdinalIgnoreCase') }
        $newUserPath = (@($release) + @($userEntries)) -join ';'
        $newProcessPath = (@($release) + @($processEntries)) -join ';'

        Move-Item -LiteralPath $app -Destination $release
        $previousProcessPath = $env:PATH
        $env:PATH = $newProcessPath
        try {
            $registry.SetValue('Path', $newUserPath, $pathKind)
        } catch {
            $env:PATH = $previousProcessPath
            throw
        }
    } finally {
        $registry.Dispose()
    }
} finally {
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
}

try {
    $result = [UIntPtr]::Zero
    [void][Cylon.EnvironmentChange]::SendMessageTimeout([IntPtr]0xffff, 0x1a, [UIntPtr]::Zero, 'Environment', 2, 1000, [ref]$result)
} catch {
    Write-Warning 'Open a new Windows session to refresh PATH.'
}

Write-Output "Installed Cylon $installedVersion at $release."
