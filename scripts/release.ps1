<#
.SYNOPSIS
    Automated self-tracking release script for Night Lite.
.DESCRIPTION
    Reads pending notes from CHANGELOG.md (under "## [Unreleased]"), bumps <Version> in
    NightLite.App.csproj, rolls CHANGELOG.md over (and resets "## [Unreleased]" for future work),
    runs the Release build + unit tests, commits, creates an annotated vX.Y.Z tag, and pushes
    both 'main' and the tag to GitHub to trigger the automated installer & portable ZIP release.
.EXAMPLE
    .\scripts\release.ps1             # First release uses 1.0.0; subsequent releases bump patch (1.0.1)
    .\scripts\release.ps1 minor       # Bump minor version (e.g. 1.0.0 -> 1.1.0)
    .\scripts\release.ps1 major       # Bump major version (e.g. 1.1.0 -> 2.0.0)
    .\scripts\release.ps1 -DryRun     # Preview version & notes without modifying files or pushing
#>
param(
    [Parameter(Position = 0)]
    [ValidateSet('auto', 'patch', 'minor', 'major')]
    [string]$Bump = 'auto',

    [string]$Version = '',

    [switch]$DryRun,

    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$csprojPath = Join-Path $repoRoot 'src\NightLite.App\NightLite.App.csproj'
$changelogPath = Join-Path $repoRoot 'CHANGELOG.md'
$slnPath = Join-Path $repoRoot 'NightLite.sln'
$testsProj = Join-Path $repoRoot 'tests\NightLite.Core.Tests\NightLite.Core.Tests.csproj'

Push-Location $repoRoot
try {
    # 1. Verify branch
    $branch = (git branch --show-current).Trim()
    if ($branch -ne 'main') {
        throw "Releases must be run from 'main' (currently on '$branch')."
    }

    # 2. Read current version from NightLite.App.csproj
    $csprojText = [System.IO.File]::ReadAllText($csprojPath)
    $verMatch = [regex]::Match($csprojText, '<Version>(\d+\.\d+\.\d+)</Version>')
    if (-not $verMatch.Success) {
        throw "Could not find <Version>X.Y.Z</Version> in $csprojPath"
    }
    $currentVersion = $verMatch.Groups[1].Value
    $parts = $currentVersion.Split('.')
    [int]$maj = $parts[0]
    [int]$min = $parts[1]
    [int]$pat = $parts[2]

    # 3. Determine next version
    $existingTags = @(git tag --list 'v*' | Where-Object { $_ })
    $hasAnyReleaseTag = $existingTags.Count -gt 0

    if (-not [string]::IsNullOrWhiteSpace($Version)) {
        $nextVersion = $Version.Trim().TrimStart('v', 'V')
        if ($nextVersion -notmatch '^\d+\.\d+\.\d+$') {
            throw "Version '$nextVersion' must be in X.Y.Z format (e.g. 1.1.0)."
        }
    } elseif ($Bump -eq 'major') {
        $nextVersion = "$($maj + 1).0.0"
    } elseif ($Bump -eq 'minor') {
        $nextVersion = "$maj.$($min + 1).0"
    } elseif ($Bump -eq 'patch') {
        $nextVersion = "$maj.$min.$($pat + 1)"
    } else {
        # 'auto': use current .csproj version (e.g. 1.0.0) if not yet tagged; otherwise bump patch
        if (-not $hasAnyReleaseTag -and ($existingTags -notcontains "v$currentVersion")) {
            $nextVersion = $currentVersion
        } else {
            $nextVersion = "$maj.$min.$($pat + 1)"
        }
    }

    $nextTag = "v$nextVersion"
    if ($existingTags -contains $nextTag) {
        throw "Git tag '$nextTag' already exists! Pass 'patch', 'minor', 'major', or -Version X.Y.Z."
    }

    # 4. Extract release notes from CHANGELOG.md ## [Unreleased]
    if (-not (Test-Path $changelogPath)) {
        throw "CHANGELOG.md not found at $changelogPath"
    }
    $changelogRaw = [System.IO.File]::ReadAllText($changelogPath)
    $unreleasedPattern = '(?ms)(^## \[Unreleased\][ \t]*\r?\n)(.*?)(?=^## \[|\z)'
    $clMatch = [regex]::Match($changelogRaw, $unreleasedPattern)
    if (-not $clMatch.Success) {
        throw "Could not find a '## [Unreleased]' section in CHANGELOG.md."
    }

    $rawUnreleasedBody = $clMatch.Groups[2].Value
    # Strip HTML comments to check for real release notes
    $notesClean = ([regex]::Replace($rawUnreleasedBody, '(?s)<!--.*?-->', '')).Trim()
    if ([string]::IsNullOrWhiteSpace($notesClean)) {
        throw "CHANGELOG.md '## [Unreleased]' has no notes yet. Add changes under '## [Unreleased]' before releasing."
    }

    $todayIso = (Get-Date).ToString('yyyy-MM-dd')

    Write-Host ''
    Write-Host "=== Night Lite Release Plan ===" -ForegroundColor Cyan
    Write-Host "  Current version : v$currentVersion" -ForegroundColor Gray
    Write-Host "  Next release    : $nextTag ($todayIso)" -ForegroundColor Green
    Write-Host "  Branch          : $branch" -ForegroundColor Gray
    Write-Host ''
    Write-Host "Release notes extracted from CHANGELOG.md:" -ForegroundColor Yellow
    Write-Host $notesClean
    Write-Host ''

    if ($DryRun) {
        Write-Host "[DryRun] Stopping here -- no files modified, no commit/tag created, nothing pushed." -ForegroundColor Magenta
        return
    }

    # 5. Build & Test gate BEFORE mutating version / changelog
    Write-Host "[1/5] Stopping Night Lite & verifying Release build + tests..." -ForegroundColor Yellow
    Stop-Process -Name 'NightLite' -Force -ErrorAction SilentlyContinue
    dotnet build $slnPath -c Release
    if ($LASTEXITCODE -ne 0) { throw "Release build failed. Release aborted." }

    if (-not $SkipTests) {
        dotnet test $testsProj --no-build -c Release
        if ($LASTEXITCODE -ne 0) { throw "Unit tests failed. Release aborted." }
    }

    # 6. Update <Version> in NightLite.App.csproj
    Write-Host "`n[2/5] Updating NightLite.App.csproj to v$nextVersion..." -ForegroundColor Yellow
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    if ($nextVersion -ne $currentVersion) {
        $updatedCsproj = [regex]::Replace(
            $csprojText,
            '<Version>\d+\.\d+\.\d+</Version>',
            "<Version>$nextVersion</Version>",
            1)
        [System.IO.File]::WriteAllText($csprojPath, $updatedCsproj, $utf8NoBom)

        # Quick incremental rebuild so local Release NightLite.exe also carries the new version
        dotnet build $slnPath --no-restore -c Release
        if ($LASTEXITCODE -ne 0) { throw "Post-bump Release build failed." }
    }

    # 7. Roll over CHANGELOG.md & reset ## [Unreleased] fresh
    Write-Host "[3/5] Rolling over CHANGELOG.md and resetting ## [Unreleased]..." -ForegroundColor Yellow
    $nl = if ($changelogRaw.Contains("`r`n")) { "`r`n" } else { "`n" }
    $replacement =
        "## [Unreleased]$nl$nl" +
        "<!-- New changes are automatically logged here and rolled into the next release by .\scripts\release.ps1 -->$nl$nl" +
        "## [$nextVersion] - $todayIso$nl$nl" +
        ($notesClean -replace "`r?`n", $nl) + "$nl$nl"

    $updatedChangelog = $changelogRaw.Substring(0, $clMatch.Index) +
                        $replacement +
                        $changelogRaw.Substring($clMatch.Index + $clMatch.Length)
    [System.IO.File]::WriteAllText($changelogPath, $updatedChangelog, $utf8NoBom)

    # 8. Commit, tag, and push to GitHub
    Write-Host "[4/5] Committing and tagging $nextTag..." -ForegroundColor Yellow
    $commitMsgFile = [System.IO.Path]::GetTempFileName()
    $tagMsgFile = [System.IO.Path]::GetTempFileName()
    try {
        $commitMsg = "Release $nextTag`n`n$notesClean"
        $tagMsg = "Night Lite $nextTag`n`n$notesClean"
        [System.IO.File]::WriteAllText($commitMsgFile, $commitMsg, $utf8NoBom)
        [System.IO.File]::WriteAllText($tagMsgFile, $tagMsg, $utf8NoBom)

        git add -A
        git commit -F $commitMsgFile
        if ($LASTEXITCODE -ne 0) { throw "git commit failed." }

        git tag -a $nextTag -F $tagMsgFile
        if ($LASTEXITCODE -ne 0) { throw "git tag failed." }

        Write-Host "`n[5/5] Pushing 'main' and tag '$nextTag' to GitHub..." -ForegroundColor Yellow
        git push origin main
        if ($LASTEXITCODE -ne 0) { throw "git push origin main failed." }

        git push origin $nextTag
        if ($LASTEXITCODE -ne 0) { throw "git push origin $nextTag failed." }
    } finally {
        Remove-Item $commitMsgFile, $tagMsgFile -Force -ErrorAction SilentlyContinue
    }

    Write-Host ''
    Write-Host "Release $nextTag pushed! CHANGELOG.md is reset and ready for future updates." -ForegroundColor Green
    Write-Host "  Actions  : https://github.com/Jonathonathon/Night-Lite/actions" -ForegroundColor Cyan
    Write-Host "  Releases : https://github.com/Jonathonathon/Night-Lite/releases" -ForegroundColor Cyan
} finally {
    Pop-Location
}
