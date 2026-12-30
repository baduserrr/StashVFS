# Build StashVFS (-Jellyfin 12 | 10.11 | 10.10): .\build.ps1 [-InstallSdk] [-PluginsDir <path>]
param(
    [switch]$InstallSdk,
    [ValidateSet('12', '10.11', '10.10')][string]$Jellyfin = '12',
    [string]$PluginsDir
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$local = Join-Path $root '.dotnet'
$dotnet = Join-Path $local 'dotnet.exe'

if (-not (Test-Path $dotnet)) {
    $hasSdk10 = (Get-Command dotnet -ErrorAction SilentlyContinue) -and (@(& dotnet --list-sdks) -match '^10\.')
    if ($hasSdk10) {
        $dotnet = 'dotnet'
    } elseif ($InstallSdk) {
        # Microsoft's official installer script; installs into .\.dotnet only
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $installer = Join-Path $env:TEMP 'dotnet-install.ps1'
        Invoke-WebRequest 'https://dot.net/v1/dotnet-install.ps1' -OutFile $installer -UseBasicParsing
        & powershell -NoProfile -ExecutionPolicy Bypass -File $installer -Channel 10.0 -InstallDir $local
        if (-not (Test-Path $dotnet)) { throw 'SDK download failed' }
    } else {
        throw 'The .NET 10 SDK is missing. Run with -InstallSdk.'
    }
}

# Jellyfin translates ${...} in settings pages, which silently breaks scripts written there
$page = Join-Path $root 'Jellyfin.Plugin.StashVFS\config.html'
if ([IO.File]::ReadAllText($page).Contains('${')) { throw 'config.html must not contain ${ - put script code in config.js' }

# Stale output from older .NET versions must not linger
foreach ($old in 'bin', 'obj') {
    $folder = Join-Path $root "Jellyfin.Plugin.StashVFS\$old"
    if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }
}

$versionNumber = @{ '12' = '12.0.0'; '10.11' = '10.11.0'; '10.10' = '10.10.0' }[$Jellyfin]
$dist = Join-Path $root 'dist'
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
& $dotnet publish (Join-Path $root 'Jellyfin.Plugin.StashVFS') -c Release "-p:JellyfinVersion=$versionNumber" -o $dist
if ($LASTEXITCODE -ne 0) { throw 'Build failed. Read the lines containing "error" above.' }

$dll = Join-Path $dist 'Jellyfin.Plugin.StashVFS.dll'
Compress-Archive -Path $dll -DestinationPath (Join-Path $dist 'StashVFS.zip') -Force
Write-Host "Built $dll"

if ($PluginsDir) {
    $target = Join-Path $PluginsDir 'StashVFS'
    New-Item -ItemType Directory -Force $target | Out-Null
    Copy-Item $dll $target -Force
    Write-Host "Copied to $target. Restart Jellyfin."
}
