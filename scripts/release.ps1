<#
.SYNOPSIS
  Publishes a new version of ProjectsManager and installs it for the current user.

.DESCRIPTION
  1. Bumps <Version> in Directory.Build.props (patch by default).
  2. Runs the tests (optionally rebuilds the editor bundle first).
  3. Publishes a Release build to artifacts\publish\v<version>.
  4. Commits the version bump and makes an annotated tag v<version>. With -Push it pushes
     both, and GitHub Actions builds the release download from the tag.
  5. Closes the installed app (it saves first), copies the new build to
     %LOCALAPPDATA%\Programs\ProjectsManager, updates the Start menu shortcut and the
     "start with Windows" entry, then starts it.

  If a step fails before the commit, the version file is put back as it was.

.EXAMPLE
  .\scripts\release.ps1                 # 0.1.0 -> 0.1.1, test, publish, tag, install
.EXAMPLE
  .\scripts\release.ps1 -Bump minor -Push   # 0.1.1 -> 0.2.0, and publish it on GitHub
.EXAMPLE
  .\scripts\release.ps1 -Bump none      # reinstall the current version, no commit or tag
.EXAMPLE
  .\scripts\release.ps1 -Version 1.0.0 -Yes
#>
[CmdletBinding()]
param(
    [ValidateSet('patch', 'minor', 'major', 'none')]
    [string]$Bump = 'patch',
    # An exact version instead of a bump, e.g. 1.0.0.
    [string]$Version,
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\ProjectsManager'),
    # Rebuild editor-src into src\ProjectsManager\EditorAssets first.
    [switch]$BuildEditor,
    # Include the .NET runtime (bigger, but runs without .NET installed).
    [switch]$SelfContained,
    [switch]$SkipTests,
    # Push the commit and tag (GitHub Actions then builds the release download).
    [switch]$Push,
    # No commit and no tag.
    [switch]$NoGit,
    # Publish only.
    [switch]$NoInstall,
    [switch]$NoLaunch,
    # Don't ask for confirmation.
    [switch]$Yes
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$propsPath = Join-Path $root 'Directory.Build.props'
$appProject = Join-Path $root 'src\ProjectsManager\ProjectsManager.csproj'

function Step([string]$text) { Write-Host "`n== $text" -ForegroundColor Cyan }
function Info([string]$text) { Write-Host "   $text" -ForegroundColor DarkGray }
function Fail([string]$text) { Write-Host "`n$text" -ForegroundColor Red; exit 1 }

function Invoke-Checked([string]$what, [scriptblock]$command) {
    & $command
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)." }
}

function Get-GitOutput { & git -C $root @args 2>$null }

# ------------------------------------------------------------------ version ---

if (-not (Test-Path $propsPath)) { Fail "Directory.Build.props not found in $root." }
$propsOriginal = [IO.File]::ReadAllText($propsPath)
$match = [regex]::Match($propsOriginal, '<Version>\s*(\d+)\.(\d+)\.(\d+)\s*</Version>')
if (-not $match.Success) { Fail 'No <Version>x.y.z</Version> in Directory.Build.props.' }
$current = '{0}.{1}.{2}' -f $match.Groups[1].Value, $match.Groups[2].Value, $match.Groups[3].Value
$major, $minor, $patch = [int]$match.Groups[1].Value, [int]$match.Groups[2].Value, [int]$match.Groups[3].Value

if ($Version) {
    if ($Version -notmatch '^\d+\.\d+\.\d+$') { Fail "-Version must look like 1.2.3, not '$Version'." }
    $new = $Version
} else {
    $new = switch ($Bump) {
        'major' { '{0}.0.0' -f ($major + 1) }
        'minor' { '{0}.{1}.0' -f $major, ($minor + 1) }
        'patch' { '{0}.{1}.{2}' -f $major, $minor, ($patch + 1) }
        'none' { $current }
    }
}
$bumping = $new -ne $current
$tag = "v$new"

# ---------------------------------------------------------------------- git ---

$doGit = $false
$gitNote = 'no commit or tag (-NoGit)'
if (-not $NoGit) {
    if (-not (Get-GitOutput rev-parse --verify -q HEAD)) {
        $gitNote = 'no commit or tag: the repository has no commits yet'
    } elseif (-not $bumping) {
        $gitNote = 'no commit or tag: the version does not change'
    } elseif (Get-GitOutput status --porcelain) {
        Fail "There are uncommitted changes. Commit or stash them first, so the release tag matches the code, or run with -NoGit.`n$(Get-GitOutput status --short | Out-String)"
    } elseif (Get-GitOutput tag --list $tag) {
        Fail "Tag $tag already exists. Choose another version with -Bump or -Version."
    } else {
        $doGit = $true
        $gitNote = "commit 'Release $tag' and tag $tag $(if ($Push) { 'and push them' } else { '(not pushed)' })"
    }
}

$publishDir = Join-Path $root "artifacts\publish\$tag"

Write-Host ''
Write-Host "ProjectsManager $current -> $new" -ForegroundColor White
Info "Tests:   $(if ($SkipTests) { 'skipped' } else { 'dotnet test' })"
Info "Editor:  $(if ($BuildEditor) { 'rebuild editor-src' } else { 'use the bundle in EditorAssets' })"
Info "Publish: $publishDir$(if ($SelfContained) { ' (self-contained)' })"
Info "Git:     $gitNote"
Info "Install: $(if ($NoInstall) { 'skipped' } else { $InstallDir })"

if (-not $Yes) {
    $answer = Read-Host "`nContinue? [Y/n]"
    if ($answer -and $answer -notmatch '^(y|yes|j|ja)$') { Write-Host 'Cancelled.'; exit 0 }
}

$started = Get-Date
$committed = $false
try {
    if ($bumping) {
        Step "Version $new"
        $updated = $propsOriginal.Substring(0, $match.Index) + "<Version>$new</Version>" + $propsOriginal.Substring($match.Index + $match.Length)
        [IO.File]::WriteAllText($propsPath, $updated)
        Info 'Directory.Build.props updated'
    }

    if ($BuildEditor) {
        Step 'Editor bundle'
        Push-Location (Join-Path $root 'editor-src')
        try {
            if (-not (Test-Path 'node_modules')) { Invoke-Checked 'npm install' { npm install --no-audit --no-fund } }
            # Calls vite directly: `npm run build` can trip over Node version managers.
            Invoke-Checked 'Editor build' { node node_modules/vite/bin/vite.js build }
        } finally { Pop-Location }
    }

    if (-not $SkipTests) {
        Step 'Tests'
        Invoke-Checked 'dotnet test' { dotnet test (Join-Path $root 'ProjectsManager.slnx') --nologo -v q }
    }

    Step 'Publish'
    if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
    $publishArgs = @($appProject, '-c', 'Release', '-r', 'win-x64', '-o', $publishDir, '--nologo', '-v', 'q',
        "--self-contained=$(if ($SelfContained) { 'true' } else { 'false' })")
    Invoke-Checked 'dotnet publish' { dotnet publish @publishArgs }
    $exeName = 'ProjectsManager.exe'
    if (-not (Test-Path (Join-Path $publishDir $exeName))) { throw "The publish folder has no $exeName." }
    Info $publishDir

    if ($doGit) {
        Step "Commit and tag $tag"
        Invoke-Checked 'git commit' { git -C $root commit -q -m "Release $tag" -- Directory.Build.props }
        $committed = $true
        Invoke-Checked 'git tag' { git -C $root tag -a $tag -m "Release $tag" }
        if ($Push) {
            Step "Push $tag"
            # A failed push must not stop the install: the release is committed and tagged already.
            git -C $root push --follow-tags
            if ($LASTEXITCODE -eq 0) { Info "Pushed. GitHub Actions builds the download: https://github.com/lieven121/ProjectsManager/releases" }
            else { Write-Warning "Push failed (exit code $LASTEXITCODE). Push later with: git push --follow-tags" }
        } else {
            Info "Push when ready: git push --follow-tags"
        }
    }
} catch {
    if ($bumping -and -not $committed) {
        [IO.File]::WriteAllText($propsPath, $propsOriginal)
        Write-Host "`nDirectory.Build.props was put back to $current." -ForegroundColor Yellow
    }
    Fail $_.Exception.Message
}

if ($NoInstall) {
    Write-Host "`nPublished $tag to $publishDir in $([int]((Get-Date) - $started).TotalSeconds)s." -ForegroundColor Green
    exit 0
}

# ------------------------------------------------------------------ install ---

Step 'Install'
$installedExe = Join-Path $InstallDir $exeName

# Ask the installed app to save and exit (ProjectsManager.exe --quit waits until it has).
if (Test-Path $installedExe) {
    $quit = Start-Process -FilePath $installedExe -ArgumentList '--quit' -Wait -PassThru
    if ($quit.ExitCode -ne 0) { Fail "ProjectsManager did not close. Exit it from the tray icon and run the script again with -Bump none." }
}
$deadline = (Get-Date).AddSeconds(10)
while ($true) {
    $running = @(Get-Process -Name 'ProjectsManager' -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase) })
    if ($running.Count -eq 0) { break }
    if ((Get-Date) -gt $deadline) { Fail "ProjectsManager is still running from $InstallDir (pid $($running.Id -join ', ')). Exit it from the tray icon and run the script again with -Bump none." }
    Start-Sleep -Milliseconds 300
}

# Mirror the build into the install folder. Settings, notes and browser data live elsewhere (AppData).
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
& robocopy $publishDir $InstallDir /MIR /R:3 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { Fail "Copying to $InstallDir failed (robocopy exit code $LASTEXITCODE)." }
Info "Copied to $InstallDir"

# Start menu shortcut.
$shortcutPath = Join-Path ([Environment]::GetFolderPath('Programs')) 'ProjectsManager.lnk'
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $installedExe
$shortcut.WorkingDirectory = $InstallDir
$shortcut.IconLocation = "$installedExe,0"
$shortcut.Description = 'Projects, notes, git and Claude Code sessions'
$shortcut.Save()
Info "Start menu: $shortcutPath"

# "Start with Windows" (set in the app's settings) points at whichever exe enabled it: move it here.
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runValue = (Get-Item -Path $runKey).GetValue('ProjectsManager')
if ($runValue) {
    $newRun = "`"$installedExe`"" + $(if ($runValue -match '--tray') { ' --tray' } else { '' })
    if ($runValue -ne $newRun) {
        Set-ItemProperty -Path $runKey -Name 'ProjectsManager' -Value $newRun
        Info "Start with Windows now uses $installedExe"
    }
}

if (-not $NoLaunch) {
    Start-Process -FilePath $installedExe -WorkingDirectory $InstallDir
    Info 'Started'
}

Write-Host "`nProjectsManager $new is installed ($([int]((Get-Date) - $started).TotalSeconds)s)." -ForegroundColor Green
