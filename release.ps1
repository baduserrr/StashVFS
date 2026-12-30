# Private (not in Git). Commits, tags and pushes; GitHub / Gitea Actions build and publish.
#   .\release.ps1              release the <Version> in the csproj
#   .\release.ps1 0.1.4.4      set the version first
#   .\release.ps1 -PushOnly    push again after a failed push
param([string]$Version, [switch]$PushOnly)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$utf8 = New-Object Text.UTF8Encoding($false)
function Invoke-Git {
    & git @args
    if ($LASTEXITCODE -ne 0) { throw "git $args failed" }
}

$csproj = Join-Path $PSScriptRoot 'Jellyfin.Plugin.StashVFS\Jellyfin.Plugin.StashVFS.csproj'
$original = [IO.File]::ReadAllText($csproj)
if (-not $Version) { $Version = [regex]::Match($original, '<Version>([^<]+)</Version>').Groups[1].Value.Trim() }
if ($Version -notmatch '^\d+\.\d+\.\d+\.\d+$') { throw "Use four numbers (got '$Version')" }
$tag = "v$Version"
$urls = @()
foreach ($remote in @(Invoke-Git remote)) { $urls += @(Invoke-Git remote get-url --push --all $remote) }
$urls = @($urls | Select-Object -Unique)
if (-not $urls) { throw 'No remote. Run: git remote add github https://github.com/OWNER/StashVFS.git' }
if ((Invoke-Git branch --show-current) -ne 'main') { throw 'Switch to main first.' }

if (-not $PushOnly) {
    if (Invoke-Git tag --list $tag) { throw "$tag already exists. Raise the version." }
    $pattern = '(?m)^## ' + [regex]::Escape($Version) + '[ \t]*\r?$'
    if (-not ([IO.File]::ReadAllText("$PSScriptRoot\CHANGELOG.md") -match $pattern)) {
        throw "Add a '## $Version' section to CHANGELOG.md first."
    }
    [IO.File]::WriteAllText($csproj, ($original -replace '<Version>[\d.]+</Version>', "<Version>$Version</Version>"), $utf8)
    Invoke-Git add -A
    if (Invoke-Git status --porcelain) { Invoke-Git commit -m "Release $tag" }
    # Each server's Actions committed its manifest; bring those in before pushing
    foreach ($url in $urls) {
        if (-not (Invoke-Git ls-remote --heads $url refs/heads/main)) { continue }
        Invoke-Git fetch $url main
        & git merge -m "Release $tag" FETCH_HEAD
        if ($LASTEXITCODE -ne 0) { git merge --abort; throw 'Merge failed. Resolve main with that server first.' }
    }
    Invoke-Git tag $tag
}
foreach ($url in $urls) { Invoke-Git push --atomic $url main "refs/tags/$tag" }
Write-Host "Pushed $tag. Watch the Actions page of each server." -ForegroundColor Green
