# ==============================================================================
# Sync OneClick USB Booting Helper Submodule (vendor/oneclick-usb-booting-helper)
# 원격 v2.0.0 태그의 C# Core 원본과 매니페스트를 대조한다.
# ==============================================================================
[CmdletBinding()]
param(
    [ValidateSet("v2.0.0")]
    [string]$Ref = "v2.0.0",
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
& $gitExe -C $subDir fetch --no-tags origin "refs/tags/$Ref"
if ($LASTEXITCODE -ne 0) { throw "원격 태그를 가져올 수 없습니다." }
$targetRef = $Ref
$commit = & $gitExe -C $subDir rev-parse 'FETCH_HEAD^{commit}'
if ($LASTEXITCODE -ne 0 -or $commit -ne "6f8b0bbccdfe470638b1559cfa384799795c81e4") {
    throw "검증된 OneClick v2.0.0 커밋과 일치하지 않습니다."
}
& $gitExe -C $subDir checkout --detach $commit
if ($LASTEXITCODE -ne 0) { throw "서브모듈 체크아웃 실패" }

$newSha = ([string](& $gitExe -C $subDir rev-parse --short HEAD)).Trim()
$manifestPath = Join-Path $subDir "engine-manifest.json"
if (-not (Test-Path -LiteralPath $manifestPath)) {
    throw "Missing engine-manifest.json after checkout of '$targetRef'"
}

$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json

$expectedEngineVersion = "2.0.0"

if ([string]$manifest.engineVersion -cne $expectedEngineVersion) {
    throw "engine-manifest.json engineVersion mismatch: expected '$expectedEngineVersion', got '$($manifest.engineVersion)'."
}
if ([string]$manifest.apiVersion -cne "2.0") {
    throw "engine-manifest.json apiVersion mismatch: expected '2.0', got '$($manifest.apiVersion)'."
}
if ([string]$manifest.coreRoot -cne "src/OneClickUsbBoot.Core") {
    throw "engine-manifest.json coreRoot mismatch: expected 'src/OneClickUsbBoot.Core', got '$($manifest.coreRoot)'."
}
if ([string]$manifest.targetFramework -cne "net48" -or [string]$manifest.language -cne "csharp") {
    throw "engine-manifest.json targetFramework/language mismatch: expected net48/csharp, got '$($manifest.targetFramework)/$($manifest.language)'."
}

$coreRootDir = Join-Path $subDir ($manifest.coreRoot -replace '/', '\')
if (-not (Test-Path -LiteralPath $coreRootDir -PathType Container)) {
    throw "Missing C# Core directory: $coreRootDir"
}

if ($manifest.rootNamespace -cne "OneClickUsbBoot.Core" -or
    $manifest.coreProject -cne "$($manifest.coreRoot)/OneClickUsbBoot.Core.csproj" -or
    $manifest.compileIncludeGlob -cne "$($manifest.coreRoot)/**/*.cs" -or
    ($manifest.bclReferences -join ',') -cne 'System,System.Core,System.Management,System.Web.Extensions') {
    throw "Core 네임스페이스, 프로젝트, 컴파일 경로 또는 기본 참조가 다릅니다."
}

$declaredCoreFiles = @($manifest.sourceFiles | Sort-Object)
$actualFiles = @(Get-ChildItem -LiteralPath $coreRootDir -Recurse -File -Filter '*.cs' |
    ForEach-Object { $_.FullName.Substring($subDir.Length + 1).Replace('\', '/') } |
    Where-Object { $_ -notmatch '/(obj|bin)/' } | Sort-Object)
if ($declaredCoreFiles.Count -ne 15 -or
    ($declaredCoreFiles -join '|') -cne (($manifest.coreFiles | Sort-Object) -join '|') -or
    ($declaredCoreFiles -join '|') -cne ($actualFiles -join '|')) {
    throw "매니페스트 sourceFiles/coreFiles와 실제 C# Core 파일이 일치하지 않습니다."
}

Write-Host "[SYNC OK] OneClick C# Core -> $targetRef ($prevSha -> $newSha) | engineVersion=$($manifest.engineVersion), apiVersion=$($manifest.apiVersion), coreRoot=$($manifest.coreRoot) ($($declaredCoreFiles.Count) files)" -ForegroundColor Green

if ($Rebuild) {
    $slnPath = Join-Path $repoRoot "AsanSidChangeTool.sln"
    if (-not (Test-Path -LiteralPath $slnPath)) {
        throw "Solution file not found: $slnPath"
    }
    $msbuild = (Get-Command MSBuild.exe -ErrorAction SilentlyContinue).Source
    if (-not $msbuild -and ${env:ProgramFiles(x86)}) {
        $vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
        if (Test-Path -LiteralPath $vswhere) {
            $msbuild = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' |
                Select-Object -First 1
        }
    }
    if (-not $msbuild) {
        $msbuild = @("Framework64", "Framework") | ForEach-Object {
            $cand = Join-Path $env:WINDIR "Microsoft.NET\$_\v4.0.30319\MSBuild.exe"
            if (Test-Path -LiteralPath $cand) { $cand }
        } | Select-Object -First 1
    }
    if (-not $msbuild) {
        throw "MSBuild.exe not found for .NET Framework 4.8 rebuild."
    }
    & $msbuild $slnPath /nologo /verbosity:minimal /target:Rebuild '/property:Configuration=Release;Platform=AnyCPU;TreatWarningsAsErrors=true'
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
} else {
    Write-Host "`nNext steps to build and verify the synced C# Core engine:" -ForegroundColor Yellow
    Write-Host "  1) MSBuild.exe AsanSidChangeTool.sln /t:Rebuild /p:Configuration=Release;Platform=AnyCPU;TreatWarningsAsErrors=true" -ForegroundColor White
    Write-Host "  2) .\tests\AsanSidChangeTool.Tests\bin\Release\AsanSidChangeTool.Tests.exe" -ForegroundColor White
    Write-Host "  3) git add vendor/oneclick-usb-booting-helper && git commit" -ForegroundColor White
}
