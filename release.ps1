# Release StashVFS. By default GitHub / Gitea Actions build and publish.
#   .\release.ps1              commit, tag and push; Actions does the rest
#   .\release.ps1 0.1.5.0      set a new version first
#   .\release.ps1 -Local       backup: build and publish from this PC
#   .\release.ps1 -DryRun      backup: build, zip and manifest into dist\ only
#   .\release.ps1 -CleanSlate  backup: replace all remote history with one commit (implies -Local)
#   .\release.ps1 -PushOnly    push again after a failed push
#   .\release.ps1 -VerifyOnly  check the published URLs (add -Local for local releases)
#   .\release.ps1 -UploadOnly  backup: attach releases\ zip to the Releases page
#   .\release.ps1 -Check       show the servers and test the sign-in
param(
    [string]$Version,
    [switch]$InstallSdk,
    [switch]$DryRun,
    [switch]$CleanSlate,
    [switch]$PushOnly,
    [switch]$VerifyOnly,
    [switch]$UploadOnly,
    [switch]$Check,
    [switch]$Local
)
$ErrorActionPreference = 'Stop'
if ($CleanSlate -or $UploadOnly) { $Local = $true }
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
if (-not $Version) { $Version = [regex]::Match($original, '<Version>([^<]+)</Version>').Groups[1].Value.Trim() }
if ($Version -notmatch '^\d+\.\d+\.\d+\.\d+$') { throw "Use four numbers, for example 0.1.4.0 (got '$Version')" }
$tag = "v$Version"

# Notes for this version come from CHANGELOG.md
$changelog = Join-Path $root 'CHANGELOG.md'
$text = if (Test-Path $changelog) { [IO.File]::ReadAllText($changelog) } else { "# Changelog`n" }
# single quotes: in double quotes PowerShell would run "$(...)" as a command
$pattern = '(?ms)^## ' + [regex]::Escape($Version) + '[ \t]*\r?$(.*?)(?=^## |\z)'
$notes = [regex]::Match($text, $pattern).Groups[1].Value.Trim()
if (-not $notes) {
    if ($VerifyOnly -or $UploadOnly -or $PushOnly) {
        $notes = "StashVFS $Version"
    } else {
        $last = git describe --tags --abbrev=0
        $range = if ($last) { "$last..HEAD" } else { 'HEAD' }
        $draft = (@(git log $range --pretty=format:"- %s") -join "`n")
        if (-not $draft) { $draft = '- Describe what changed' }
        $entry = "## $Version`n`n$draft`n`n"
        $at = $text.IndexOf("`n## ")
        $text = if ($at -ge 0) { $text.Insert($at + 1, $entry) } else { "$($text.TrimEnd())`n`n$entry" }
        [IO.File]::WriteAllText($changelog, $text, $utf8)
        throw "Added a draft for $Version to CHANGELOG.md. Edit it, save, and run the release again."
    }
}
$zipName = "StashVFS_$Version.zip"

$targets = @()
foreach ($remote in @(Invoke-Git remote)) {
    foreach ($url in @(Invoke-Git remote get-url --push --all $remote)) {
        $base = Get-RawBase $url
        if ($targets | Where-Object { $_.Base -eq $base }) { continue }
        $isGitHub = $base -like 'https://raw.githubusercontent.com/*'
        $targets += [pscustomobject]@{
            Name = $remote; Url = $url; Base = $base
            Manifest = $(if ($isGitHub) { 'manifest.json' } else { 'manifest-gitea.json' })
        }
    }
}
if (-not $targets) { throw 'No remote. Run: git remote add github https://github.com/OWNER/StashVFS.git' }
if (@($targets.Manifest | Select-Object -Unique).Count -ne $targets.Count) {
    throw 'Keep at most one GitHub remote and one Gitea remote (git remote -v).'
}
$targets | ForEach-Object { Write-Host "$($_.Name): $($_.Base)/$($_.Manifest)" }
if (-not ($targets | Where-Object { $_.Manifest -eq 'manifest-gitea.json' })) {
    Write-Host 'No Gitea address found. To add one: git remote add gitea https://HOST/OWNER/StashVFS.git' -ForegroundColor Yellow
}
if (-not $CleanSlate -and -not $DryRun -and -not $VerifyOnly -and (Invoke-Git branch --show-current) -ne 'main') {
    throw 'Switch to the main branch first.'
}

# ---------------------------------------------------------------- verify published files
function Get-ManifestUrl($t) {
    return "$($t.Base)/$($t.Manifest)"
}

# Actions commits the manifest on each server; bring those commits in before pushing
function Sync-Remotes([string]$message) {
    Step 'Get the manifest commits from the servers'
    foreach ($t in $targets) {
        if (-not (Invoke-Git ls-remote --heads $t.Url refs/heads/main)) { continue }
        Invoke-Git fetch $t.Url main
        & git merge -m $message FETCH_HEAD
        if ($LASTEXITCODE -ne 0) {
            git merge --abort
            throw "Cannot merge main from $($t.Name). To overwrite that server: git push --force $($t.Name) main"
        }
    }
}

function Test-Published {
    Step 'Verify the published URLs'
    $failed = $false
    foreach ($t in $targets) {
        $url = Get-ManifestUrl $t
        $problem = ''
        for ($try = 1; $try -le 6; $try++) {
            try {
                $parsed = (Invoke-WebRequest "$url`?t=$(Get-Random)" -UseBasicParsing).Content | ConvertFrom-Json
                $entry = @(@($parsed)[0].versions) | Where-Object { $_.version -eq "$Version" }
                if (-not $entry) { throw "version $Version is not listed yet" }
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
        Invoke-Git push --atomic $t.Url main "refs/tags/$tag"
    }
}

# ---------------------------------------------------------------- the Releases page
# GITHUB_TOKEN / GITEA_TOKEN if set, otherwise the sign-in Git already uses for pushing.
# Git may hold an account password for Gitea, which only works as Basic auth, not as a token.
function Get-Server($t) {
    if ($t.Base -match '^https://raw\.githubusercontent\.com/([^/]+)/([^/]+)/main$') {
        $github = $true; $variable = 'GITHUB_TOKEN'
        $api = "https://api.github.com/repos/$($Matches[1])/$($Matches[2])"
        $signIn = [uri]'https://github.com'
    } elseif ($t.Base -match '^(https?)://(.+)/([^/]+)/([^/]+)/raw/branch/main$') {
        $github = $false; $variable = 'GITEA_TOKEN'
        $api = "$($Matches[1])://$($Matches[2])/api/v1/repos/$($Matches[3])/$($Matches[4])"
        $signIn = [uri]$api
    } else { throw "Unknown server: $($t.Base)" }

    $token = [Environment]::GetEnvironmentVariable($variable)
    if ($token) {
        $auth = "token $token"
    } else {
        $lines = @("protocol=$($signIn.Scheme)", "host=$($signIn.Authority)", '') | git credential fill
        $user = ($lines | Where-Object { $_ -like 'username=*' } | Select-Object -First 1) -replace '^username=', ''
        $secret = ($lines | Where-Object { $_ -like 'password=*' } | Select-Object -First 1) -replace '^password=', ''
        if (-not $secret) { throw "No sign-in saved. Set `$env:$variable" }
        if ($github) { $auth = "token $secret" }
        else { $auth = 'Basic ' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("${user}:$secret")) }
    }
    return [pscustomobject]@{ GitHub = $github; Api = $api; Headers = @{ Authorization = $auth; 'User-Agent' = 'StashVFS-release' } }
}

function Test-Servers {
    Step 'Server access'
    foreach ($t in $targets) {
        try {
            $server = Get-Server $t
            $repo = Invoke-RestMethod $server.Api -Headers $server.Headers
            if (-not $repo.permissions.push) { throw 'signed in, but without write access' }
            Write-Host "OK   $($server.Api)" -ForegroundColor Green
        } catch {
            Write-Host "FAIL $($t.Base): $($_.Exception.Message)" -ForegroundColor Red
        }
    }
}

# Attaches the zip and the manifest to the release of this tag
function Publish-Assets {
    Step 'Releases page'
    $zip = Join-Path $root "releases\$zipName"
    if (-not (Test-Path $zip)) { throw "Missing $zip" }
    $failed = $false
    foreach ($t in $targets) {
        try {
            $server = Get-Server $t
            $api = $server.Api
            try {
                $release = Invoke-RestMethod "$api/releases/tags/$tag" -Headers $server.Headers
            } catch {
                $body = @{ tag_name = $tag; name = $tag; body = $notes; prerelease = $Version.StartsWith('0.') } | ConvertTo-Json
                $release = Invoke-RestMethod "$api/releases" -Method Post -Headers $server.Headers -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($body))
            }
            foreach ($file in @($zip, (Join-Path $root $t.Manifest))) {
                if (-not (Test-Path $file)) { throw "Missing $file. Release a new version to create it." }
                $name = Split-Path $file -Leaf
                if (@($release.assets) | Where-Object { $_.name -eq $name }) {
                    Write-Host "OK   $($t.Name): $name is already attached"
                    continue
                }
                if ($server.GitHub) {
                    $upload = ($release.upload_url -replace '\{.*$', '') + "?name=$name"
                    Invoke-RestMethod $upload -Method Post -Headers $server.Headers -ContentType 'application/octet-stream' -InFile $file | Out-Null
                } else {
                    $reply = Join-Path $env:TEMP 'stashvfs-upload.txt'
                    $code = & curl.exe -sS -o $reply -w '%{http_code}' -X POST -H "Authorization: $($server.Headers.Authorization)" -F "attachment=@$file" "$api/releases/$($release.id)/assets?name=$name"
                    if ($code -ne '201') { throw "Upload of $name failed, HTTP $code $(Get-Content $reply -Raw -ErrorAction SilentlyContinue)" }
                }
                Write-Host "OK   $($t.Name): $name attached to $tag" -ForegroundColor Green
            }
        } catch {
            Write-Host "FAIL $($t.Name) releases page: $($_.Exception.Message) $($_.ErrorDetails.Message)" -ForegroundColor Red
            $failed = $true
        }
    }
    if ($failed) { Write-Host 'Fix the FAIL lines, then run: .\release.ps1 -UploadOnly' -ForegroundColor Yellow }
}

if ($Check) { Test-Servers; return }
if ($VerifyOnly) { Test-Published; return }
if ($UploadOnly) { Publish-Assets; return }
if ($PushOnly) {
    if (-not (Invoke-Git tag --list $tag)) { throw "There is no local $tag to push." }
    Send-Release
    if ($Local) { Publish-Assets; Test-Published }
    return
}

if (-not $DryRun) {
    if (-not (git config user.name) -or -not (git config user.email)) { throw 'Set git config user.name and user.email.' }
    if ($CleanSlate) {
        Write-Host 'This replaces main on every remote with ONE commit and deletes all other tags.' -ForegroundColor Yellow
        if ((Read-Host 'Type ERASE to continue') -ne 'ERASE') { return }
    } else {
        if (Invoke-Git tag --list $tag) { throw "$tag already exists. Use a higher version." }
        if ((Test-Path manifest.json) -and ([IO.File]::ReadAllText("$root\manifest.json") -match [regex]::Escape("`"$Version`""))) {
            throw "manifest.json already lists $Version. Jellyfin would not see an update: raise <Version> in the csproj."
        }
        foreach ($t in $targets) {
            if (Invoke-Git ls-remote --tags $t.Url "refs/tags/$tag") { throw "$tag is already on $($t.Name)." }
        }
    }
}

# ---------------------------------------------------------------- default: Actions builds and publishes
if (-not $Local -and -not $DryRun) {
    Step "Commit, tag and push $tag"
    [IO.File]::WriteAllText($csproj, ($original -replace '<Version>[\d.]+</Version>', "<Version>$Version</Version>"), $utf8)
    Invoke-Git add -A
    if (Invoke-Git status --porcelain) { Invoke-Git commit -m "Release $tag" }
    Sync-Remotes "Release $tag"
    Invoke-Git tag $tag
    Send-Release
    Write-Host "`nActions is now building. When it is green, add this URL in Jellyfin:" -ForegroundColor Green
    foreach ($t in $targets) {
        Write-Host "  $(Get-ManifestUrl $t)"
        Write-Host "  progress: $(($t.Url -replace '\.git$', '') -replace '^git@([^:]+):', 'https://$1/' -replace '//[^@/]+@', '//')/actions"
    }
    Write-Host 'Check it afterwards with: .\release.ps1 -VerifyOnly'
    return
}

# ---------------------------------------------------------------- build, zip, manifest
$out = if ($DryRun) { Join-Path $root 'dist' } else { $root }
try {
    Step "Build $Version"
    [IO.File]::WriteAllText($csproj, ($original -replace '<Version>[\d.]+</Version>', "<Version>$Version</Version>"), $utf8)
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
            $old = @(@(@($parsed)[0].versions) | Where-Object { $_ -and $_.version -ne "$Version" })
        }
        $entry = [ordered]@{
            version   = "$Version"
            changelog = $notes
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
    Invoke-Git commit -m "StashVFS $Version [local]"
    Invoke-Git branch -M main
    foreach ($oldTag in @(Invoke-Git tag --list)) { Invoke-Git tag -d $oldTag }
    Invoke-Git tag $tag
    Step 'Push and clean the remotes'
    foreach ($t in $targets) {
        Invoke-Git push --atomic --force $t.Url main "refs/tags/$tag"
        foreach ($line in @(Invoke-Git ls-remote --tags --refs $t.Url)) {
            $ref = ($line -split "`t")[1]
            if ($ref -ne "refs/tags/$tag") { Invoke-Git push $t.Url --delete $ref }
        }
        if (Invoke-Git ls-remote --heads $t.Url refs/heads/manifest) {
            Invoke-Git push $t.Url --delete refs/heads/manifest
        }
    }
} else {
    Invoke-Git add -A
    Invoke-Git commit --allow-empty -m "Release $tag [local]"
    Sync-Remotes "Release $tag [local]"
    Invoke-Git tag $tag
    Send-Release
}

Publish-Assets
Test-Published
