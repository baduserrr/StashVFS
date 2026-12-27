# Release StashVFS to GitHub and Gitea. No Docker, no CI.
#   .\release.ps1 -DryRun       build, zip, checksum and manifest into dist\ only
#   .\release.ps1               release the version in the csproj
#   .\release.ps1 0.1.1         release a new version
#   .\release.ps1 -CleanSlate   replace all history, tags and releases with one commit
#   .\release.ps1 -PushOnly     push again after a failed push
#   .\release.ps1 -VerifyOnly   only check the published URLs
param(
    [string]$Version,
    [switch]$InstallSdk,
    [switch]$DryRun,
    [switch]$CleanSlate,
    [switch]$PushOnly,
    [switch]$VerifyOnly
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
Set-Location $root
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$utf8 = New-Object Text.UTF8Encoding($false)   # no BOM: Jellyfin reads the manifest as JSON

function Invoke-Git {
    & git @args
    if ($LASTEXITCODE -ne 0) { throw "git $args failed" }
}
function Step($text) { Write-Host "`n== $text" -ForegroundColor Cyan }

# Turns a remote URL into the public address of files on main. Any user or token is dropped.
function Get-RawBase([string]$url) {
    $clean = $url -replace '/$', '' -replace '\.git$', ''
    if ($clean -match '^(https?)://(?:[^@/]+@)?(.+?)/([^/]+)/([^/]+)$') {
        $scheme = $Matches[1]; $server = $Matches[2]; $owner = $Matches[3]; $repo = $Matches[4]
    } elseif ($clean -match '^(?:ssh://)?[^@/]+@([^/:]+)(?::\d+/|[:/])([^/]+)/([^/]+)$') {
        $scheme = 'https'; $server = $Matches[1]; $owner = $Matches[2]; $repo = $Matches[3]
    } else {
        throw "Cannot read the remote URL: $url"
    }
    if ($server -eq 'github.com') { return "https://raw.githubusercontent.com/$owner/$repo/main" }
    return "${scheme}://$server/$owner/$repo/raw/branch/main"
}

# ---------------------------------------------------------------- checks
Step 'Checks'
if (-not (Get-Command git -ErrorAction SilentlyContinue)) { throw 'Git is not installed.' }
if (-not (Test-Path (Join-Path $root '.git'))) { throw 'Not a Git repository. Run: git init -b main' }

$csproj = Join-Path $root 'Jellyfin.Plugin.StashVFS\Jellyfin.Plugin.StashVFS.csproj'
$original = [IO.File]::ReadAllText($csproj)
if (-not $Version) { $Version = [regex]::Match($original, '<Version>(\d+\.\d+\.\d+)\.').Groups[1].Value }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Use three numbers, for example 0.1.1' }
$tag = "v$Version"
$zipName = "StashVFS_$Version.zip"

$targets = @()
foreach ($remote in @(Invoke-Git remote)) {
    $base = Get-RawBase (Invoke-Git remote get-url $remote)
    $isGitHub = $base -like 'https://raw.githubusercontent.com/*'
    $targets += [pscustomobject]@{
        Remote = $remote; Base = $base
        Manifest = $(if ($isGitHub) { 'manifest.json' } else { 'manifest-gitea.json' })
    }
}
if (-not $targets) { throw 'No remote. Run: git remote add github https://github.com/OWNER/StashVFS.git' }
if (@($targets.Manifest | Select-Object -Unique).Count -ne $targets.Count) {
    throw 'Keep at most one GitHub remote and one Gitea remote (git remote -v).'
}
$targets | ForEach-Object { Write-Host "$($_.Remote): $($_.Base)/$($_.Manifest)" }
if (-not $CleanSlate -and -not $DryRun -and -not $VerifyOnly -and (Invoke-Git branch --show-current) -ne 'main') {
    throw 'Switch to the main branch first.'
}

# ---------------------------------------------------------------- verify published files
function Test-Published {
    Step 'Verify the published URLs'
    $failed = $false
    foreach ($t in $targets) {
        $url = "$($t.Base)/$($t.Manifest)"
        $problem = ''
        for ($try = 1; $try -le 6; $try++) {
            try {
                $parsed = (Invoke-WebRequest "$url`?t=$(Get-Random)" -UseBasicParsing).Content | ConvertFrom-Json
                $entry = @(@($parsed)[0].versions) | Where-Object { $_.version -eq "$Version.0" }
                if (-not $entry) { throw "version $Version.0 is not listed yet" }
                $temp = Join-Path $env:TEMP $zipName
                Invoke-WebRequest $entry.sourceUrl -OutFile $temp -UseBasicParsing
                $hash = (Get-FileHash $temp -Algorithm MD5).Hash.ToLower()
                if ($hash -ne $entry.checksum) { throw "checksum differs: $hash, expected $($entry.checksum)" }
                $problem = ''
                break
            } catch {
                $problem = $_.Exception.Message
                if ($try -lt 6) { Start-Sleep -Seconds 10 }
            }
        }
        if ($problem) {
            Write-Host "FAIL $url : $problem (is the repository public?)" -ForegroundColor Red
            $failed = $true
        } else {
            Write-Host "OK   $url" -ForegroundColor Green
        }
    }
    if ($failed) { throw 'Some URLs failed. If GitHub was only slow, run: .\release.ps1 -VerifyOnly' }
    Write-Host "`nAdd one of the OK addresses in Jellyfin: Dashboard, Plugins, Repositories."
}

function Send-Release {
    Step 'Push'
    foreach ($t in $targets) {
        Invoke-Git push --atomic $t.Remote main "refs/tags/$tag"
    }
}

if ($VerifyOnly) { Test-Published; return }
if ($PushOnly) {
    if (-not (Invoke-Git tag --list $tag)) { throw "There is no local $tag to push." }
    Send-Release; Test-Published; return
}

if (-not $DryRun) {
    if (-not (git config user.name) -or -not (git config user.email)) { throw 'Set git config user.name and user.email.' }
    if ($CleanSlate) {
        Write-Host 'This replaces main on every remote with ONE commit and deletes all other tags.' -ForegroundColor Yellow
        if ((Read-Host 'Type ERASE to continue') -ne 'ERASE') { return }
    } else {
        if (Invoke-Git tag --list $tag) { throw "$tag already exists. Use a higher version." }
        foreach ($t in $targets) {
            if (Invoke-Git ls-remote --tags $t.Remote "refs/tags/$tag") { throw "$tag is already on $($t.Remote)." }
        }
    }
}

# ---------------------------------------------------------------- build, zip, manifest
$out = if ($DryRun) { Join-Path $root 'dist' } else { $root }
try {
    Step "Build $Version"
    [IO.File]::WriteAllText($csproj, ($original -replace '<Version>[\d.]+</Version>', "<Version>$Version.0</Version>"), $utf8)
    & (Join-Path $root 'build.ps1') -InstallSdk:$InstallSdk

    Step 'Zip and checksum'
    if ($CleanSlate -and -not $DryRun) {
        Remove-Item releases, manifest.json, manifest-gitea.json -Recurse -Force -ErrorAction SilentlyContinue
    }
    $releases = Join-Path $out 'releases'
    New-Item -ItemType Directory -Force $releases | Out-Null
    $zip = Join-Path $releases $zipName
    Copy-Item (Join-Path $root 'dist\StashVFS.zip') $zip -Force
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    $names = @($archive.Entries | ForEach-Object { $_.FullName })
    $archive.Dispose()
    if ($names -notcontains 'Jellyfin.Plugin.StashVFS.dll') { throw "The zip has no plugin DLL: $names" }
    $checksum = (Get-FileHash $zip -Algorithm MD5).Hash.ToLower()
    Write-Host "$zipName  MD5 $checksum"

    Step 'Manifest'
    foreach ($t in $targets) {
        $path = Join-Path $out $t.Manifest
        $old = @()
        if (Test-Path $path) {
            $parsed = [IO.File]::ReadAllText($path) | ConvertFrom-Json
            $old = @(@(@($parsed)[0].versions) | Where-Object { $_ -and $_.version -ne "$Version.0" })
        }
        $entry = [ordered]@{
            version   = "$Version.0"
            changelog = "Release $Version"
            targetAbi = '12.4.0.0'
            sourceUrl = "$($t.Base)/releases/$zipName"
            checksum  = $checksum
            timestamp = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
        }
        $plugin = [ordered]@{
            guid        = '6f0c2b1e-8a4d-4f7a-9c53-2d1b7e90a4c8'
            name        = 'StashVFS'
            overview    = 'Stash as one series library'
            description = 'A virtual file system using Stash as the metadata source. Inspired by Shokofin, Shoko, Stash and Jellyfin.Plugin.Stash.'
            owner       = 'baduserrr'
            category    = 'Metadata'
            versions    = @($entry) + $old
        }
        [IO.File]::WriteAllText($path, (ConvertTo-Json -InputObject @($plugin) -Depth 6), $utf8)
        $check = [IO.File]::ReadAllText($path) | ConvertFrom-Json
        if (-not @(@($check)[0].versions)[0].checksum) { throw "$path was written wrongly" }
        Write-Host "Wrote $path"
    }
} catch {
    [IO.File]::WriteAllText($csproj, $original, $utf8)
    throw
}

if ($DryRun) {
    [IO.File]::WriteAllText($csproj, $original, $utf8)
    Write-Host "`nDry run finished. Nothing was committed or pushed." -ForegroundColor Green
    return
}

# ---------------------------------------------------------------- commit, tag, push
Step 'Commit and tag'
if ($CleanSlate) {
    if (git rev-parse --verify --quiet HEAD) {
        $backup = "backup-$(Get-Date -Format yyyyMMdd-HHmmss)"
        Invoke-Git branch $backup
        Write-Host "Old local history kept on branch $backup"
    }
    Invoke-Git checkout --orphan clean-slate
    Invoke-Git add -A
    Invoke-Git commit -m "StashVFS $Version"
    Invoke-Git branch -M main
    foreach ($oldTag in @(Invoke-Git tag --list)) { Invoke-Git tag -d $oldTag }
    Invoke-Git tag $tag
    Step 'Push and clean the remotes'
    foreach ($t in $targets) {
        Invoke-Git push --atomic --force $t.Remote main "refs/tags/$tag"
        foreach ($line in @(Invoke-Git ls-remote --tags --refs $t.Remote)) {
            $ref = ($line -split "`t")[1]
            if ($ref -ne "refs/tags/$tag") { Invoke-Git push $t.Remote --delete $ref }
        }
        if (Invoke-Git ls-remote --heads $t.Remote refs/heads/manifest) {
            Invoke-Git push $t.Remote --delete refs/heads/manifest
        }
    }
} else {
    Invoke-Git add -A
    Invoke-Git commit -m "Release $tag"
    Invoke-Git tag $tag
    Send-Release
}

Test-Published
