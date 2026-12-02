# ==============================================================================
# Sync OneClick USB Booting Helper Submodule (vendor/oneclick-usb-booting-helper)
# Fetches upstream tags/branches, checks out the latest SemVer release tag (or
# requested ref/branch), validates engine-manifest.json, and guides rebuild.
# ==============================================================================
[CmdletBinding()]
param(
    [string]$Ref = "",
    [switch]$FollowMain,
    [switch]$Rebuild
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$subRelPath = "vendor/oneclick-usb-booting-helper"
$subDir = Join-Path $repoRoot "vendor\oneclick-usb-booting-helper"

$gitExe = Join-Path $env:ProgramFiles "Git\cmd\git.exe"
if (-not (Test-Path -LiteralPath $gitExe)) {
    $gCmd = Get-Command git -ErrorAction SilentlyContinue
    if ($gCmd) { $gitExe = $gCmd.Source } else { throw "git executable not found in PATH." }
}

if (-not (Test-Path -LiteralPath (Join-Path $subDir ".git"))) {
    Write-Host "[SYNC] Initializing submodule $subRelPath..." -ForegroundColor Cyan
    & $gitExe -C $repoRoot submodule update --init --recursive -- $subRelPath
    if ($LASTEXITCODE -ne 0) { throw "Failed to initialize submodule $subRelPath" }
}

$dirty = @(& $gitExe -C $subDir status --porcelain)
if ($dirty.Count -gt 0) {
    throw "Submodule '$subRelPath' has uncommitted local changes. Clean or stash inside submodule before syncing."
}

$prevSha = ([string](& $gitExe -C $subDir rev-parse --short HEAD)).Trim()
Write-Host "[SYNC] Fetching origin and tags in $subRelPath..." -ForegroundColor Cyan
& $gitExe -C $subDir fetch origin --tags --prune
if ($LASTEXITCODE -ne 0) { throw "git fetch failed in $subRelPath" }

$targetRef = $Ref.Trim()
if (-not $targetRef) {
    if ($FollowMain) {
        $targetRef = "origin/main"
    } else {
        $tags = @(& $gitExe -C $subDir tag -l "v*" | Where-Object { $_ -match '^v(\d+)\.(\d+)\.(\d+)$' })
        if ($tags.Count -eq 0) {
            throw "No SemVer v* tags found in $subRelPath. Pass -FollowMain or -Ref <commit/branch>."
        }
        $sortedTags = @($tags | Sort-Object {
            $v = ($_ -replace '^v', '') -split '\.'
            [version]::new([int]$v[0], [int]$v[1], [int]$v[2])
        })
        $targetRef = [string]$sortedTags[$sortedTags.Count - 1]
    }
}

& $gitExe -C $subDir checkout $targetRef
if ($LASTEXITCODE -ne 0) { throw "Failed to checkout '$targetRef' in $subRelPath" }

$newSha = ([string](& $gitExe -C $subDir rev-parse --short HEAD)).Trim()
$manifestPath = Join-Path $subDir "engine-manifest.json"
if (-not (Test-Path -LiteralPath $manifestPath)) {
    throw "Missing engine-manifest.json after checkout of '$targetRef'"
}
$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding ASCII | ConvertFrom-Json
Write-Host "[SYNC OK] OneClick Engine -> $targetRef ($prevSha -> $newSha) | engineVersion=v$($manifest.engineVersion), apiVersion=$($manifest.apiVersion)" -ForegroundColor Green

if ($Rebuild) {
    $buildScript = Join-Path $PSScriptRoot "Build-Tool.ps1"
    & $buildScript
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
} else {
    Write-Host "`nNext steps to bundle and verify the synced engine:" -ForegroundColor Yellow
    Write-Host "  1) powershell -STA -NoProfile -ExecutionPolicy Bypass -File tools\Build-Tool.ps1" -ForegroundColor White
    Write-Host "  2) powershell -STA -NoProfile -ExecutionPolicy Bypass -File tools\Test-Tool.ps1" -ForegroundColor White
    Write-Host "  3) git add vendor/oneclick-usb-booting-helper SID_Change_Aux_Tool.bat && git commit" -ForegroundColor White
}
