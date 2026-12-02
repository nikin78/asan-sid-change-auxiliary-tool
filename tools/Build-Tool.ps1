# ==============================================================================
# Build & Verification Script for SID_Change_Aux_Tool.bat
# Combines OneClick USB Boot Engine (SSOT) + local SID modules/ into a single
# 100% pure-ASCII CRLF hybrid .bat deliverable and runs static/safety checks.
# ==============================================================================
[CmdletBinding()]
param(
    [string]$OutputName = "SID_Change_Aux_Tool.bat",
    [string]$OneClickEngineDir = "",
    [switch]$VerifyOnly,
    [ValidateSet("", "Major", "Minor", "Patch")]
    [string]$Bump = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$modulesDir = Join-Path $repoRoot "modules"
$versionFile = Join-Path $repoRoot "VERSION"
$outputPath = Join-Path $repoRoot $OutputName
$engineDir = if ([string]::IsNullOrWhiteSpace($OneClickEngineDir)) {
    Join-Path $repoRoot "vendor\oneclick-usb-booting-helper"
} else {
    $OneClickEngineDir
}

if (-not (Test-Path -LiteralPath $versionFile)) {
    throw "Missing VERSION file at $versionFile"
}
$toolVersion = ([System.IO.File]::ReadAllText($versionFile)).Trim()
if ($toolVersion -notmatch '^(\d+)\.(\d+)\.(\d+)$') {
    throw "Invalid SemVer in VERSION file: '$toolVersion' (expected MAJOR.MINOR.PATCH)"
}
if ($Bump -and -not $VerifyOnly) {
    $maj = [int]$matches[1]; $min = [int]$matches[2]; $pat = [int]$matches[3]
    switch ($Bump) {
        "Major" { $maj++; $min = 0; $pat = 0 }
        "Minor" { $min++; $pat = 0 }
        "Patch" { $pat++ }
    }
    $toolVersion = "$maj.$min.$pat"
    $asciiEncTmp = New-Object System.Text.ASCIIEncoding
    [System.IO.File]::WriteAllText($versionFile, ($toolVersion + "`r`n"), $asciiEncTmp)
    Write-Host "[VERSION] Bumped VERSION ($Bump) -> v$toolVersion" -ForegroundColor Yellow
}

function Test-PureAsciiBytes {
    param([byte[]]$Bytes, [string]$Label)
    $violations = @()
    $line = 1
    $col = 1
    for ($i = 0; $i -lt $Bytes.Length; $i++) {
        $b = $Bytes[$i]
        if ($b -gt 127) {
            $violations += "${Label}: line $line col $col has non-ASCII byte 0x$($b.ToString('X2'))"
            if ($violations.Count -ge 10) { break }
        }
        if ($b -eq 10) {
            $line++
            $col = 1
        } else {
            $col++
        }
    }
    return $violations
}

function Test-StrictCrlf {
    param([byte[]]$Bytes, [string]$Label)
    $violations = @()
    $line = 1
    for ($i = 0; $i -lt $Bytes.Length; $i++) {
        $b = $Bytes[$i]
        if ($b -eq 10) {
            if ($i -eq 0 -or $Bytes[$i - 1] -ne 13) {
                $violations += "${Label}: bare LF at line $line (offset $i)"
                if ($violations.Count -ge 10) { break }
            }
            $line++
        } elseif ($b -eq 13) {
            if (($i + 1) -ge $Bytes.Length -or $Bytes[$i + 1] -ne 10) {
                $violations += "${Label}: bare CR at line $line (offset $i)"
                if ($violations.Count -ge 10) { break }
            }
        }
    }
    return $violations
}

function ConvertTo-NormalizedCrlf {
    param([string]$Text)
    $norm = $Text -replace "`r`n", "`n"
    $norm = $norm -replace "`r", "`n"
    $norm = $norm.TrimEnd("`n")
    return ($norm -replace "`n", "`r`n")
}

# Validate OneClick USB Boot Engine SSOT directory & manifest
if (-not (Test-Path -LiteralPath $engineDir)) {
    throw "Missing OneClick engine directory at '$engineDir'. Run 'git submodule update --init --recursive' or tools\Sync-OneClickEngine.ps1."
}
$manifestPath = Join-Path $engineDir "engine-manifest.json"
if (-not (Test-Path -LiteralPath $manifestPath)) {
    throw "Missing OneClick engine-manifest.json at '$manifestPath'."
}
$manifestBytes = [System.IO.File]::ReadAllBytes($manifestPath)
$manifestErrs = @()
if ($manifestBytes.Length -ge 3 -and $manifestBytes[0] -eq 0xEF -and $manifestBytes[1] -eq 0xBB -and $manifestBytes[2] -eq 0xBF) {
    $manifestErrs += "engine-manifest.json: UTF-8 BOM detected"
}
$manifestErrs += Test-PureAsciiBytes -Bytes $manifestBytes -Label "engine-manifest.json"
$manifestErrs += Test-StrictCrlf -Bytes $manifestBytes -Label "engine-manifest.json"
if ($manifestErrs.Count -gt 0) {
    throw ("Invalid engine-manifest.json formatting:`r`n - " + ($manifestErrs -join "`r`n - "))
}

$manifest = ([System.Text.Encoding]::ASCII.GetString($manifestBytes)) | ConvertFrom-Json
$oneClickEngineVersion = ([string]$manifest.engineVersion).Trim()
$oneClickApiVersion = ([string]$manifest.apiVersion).Trim()
if ($oneClickEngineVersion -notmatch '^\d+\.\d+\.\d+$') {
    throw "Invalid engineVersion '$oneClickEngineVersion' in $manifestPath"
}
if ($oneClickApiVersion -notmatch '^1\.\d+$') {
    throw "Unsupported OneClick engine apiVersion '$oneClickApiVersion' (expected 1.x) in $manifestPath"
}

$manifestModules = @($manifest.modules | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_ })
$requiredEngineModules = @(
    "02_Disk_And_Usb_Classifier.ps1",
    "03_Vendor_Bios_Diagnostics.ps1",
    "04_Usb_Boot_Engine.ps1"
)
foreach ($reqMod in $requiredEngineModules) {
    $matchedEntry = $manifestModules | Where-Object { ([System.IO.Path]::GetFileName($_)) -ieq $reqMod } | Select-Object -First 1
    if (-not $matchedEntry) {
        throw "OneClick engine-manifest.json does not declare required module '$reqMod'"
    }
}
$manifestPublicFunctions = @($manifest.publicFunctions | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_ })

$buildDate = (Get-Date).ToString("yyyy-MM-dd")
$buildCommit = "local"
$gitExe = Join-Path $env:ProgramFiles "Git\cmd\git.exe"
if (-not (Test-Path -LiteralPath $gitExe)) {
    $gCmd = Get-Command git -ErrorAction SilentlyContinue
    if ($gCmd) { $gitExe = $gCmd.Source } else { $gitExe = "" }
}
if ($gitExe) {
    try {
        $sha = (& $gitExe -C $repoRoot rev-parse --short HEAD 2>$null)
        if ($sha -and $sha.Trim() -match '^[0-9a-fA-F]{6,12}$') { $buildCommit = $sha.Trim() }
    } catch {}
}

$sourcePlan = New-Object System.Collections.ArrayList
[void]$sourcePlan.Add([PSCustomObject]@{
    Label = "modules/01_Bootstrap_And_Helpers.bat"
    Path  = (Join-Path $modulesDir "01_Bootstrap_And_Helpers.bat")
})
foreach ($relMod in $manifestModules) {
    $normRel = $relMod -replace '/', '\'
    [void]$sourcePlan.Add([PSCustomObject]@{
        Label = ("oneclick/" + $relMod)
        Path  = (Join-Path $engineDir $normRel)
    })
}
$localAdapterModules = @(
    "02_Bootloader_Conflict_Module.ps1",
    "03_Vendor_Bios_Diagnostics.ps1",
    "04_Usb_Matching_And_Reboot.ps1",
    "05_PostSid_Spooler_Module.ps1",
    "06_Gui_WinForms.ps1",
    "07_Main_Entry.ps1"
)
foreach ($modName in $localAdapterModules) {
    [void]$sourcePlan.Add([PSCustomObject]@{
        Label = ("modules/" + $modName)
        Path  = (Join-Path $modulesDir $modName)
    })
}

$allErrors = @()
$chunks = @()
foreach ($src in $sourcePlan) {
    if (-not (Test-Path -LiteralPath $src.Path)) {
        throw "Missing required source module [$($src.Label)]: $($src.Path)"
    }
    $rawBytes = [System.IO.File]::ReadAllBytes($src.Path)
    if ($rawBytes.Length -ge 3 -and $rawBytes[0] -eq 0xEF -and $rawBytes[1] -eq 0xBB -and $rawBytes[2] -eq 0xBF) {
        $allErrors += "$($src.Label): UTF-8 BOM detected (must be pure ASCII without BOM)"
    }
    $allErrors += Test-PureAsciiBytes -Bytes $rawBytes -Label $src.Label
    $allErrors += Test-StrictCrlf -Bytes $rawBytes -Label $src.Label

    if (-not $VerifyOnly) {
        $rawText = [System.Text.Encoding]::ASCII.GetString($rawBytes)
        $chunks += (ConvertTo-NormalizedCrlf -Text $rawText)
    }
}

if (-not $VerifyOnly -and $allErrors.Count -eq 0) {
    $finalText = ($chunks -join "`r`n") + "`r`n"
    $finalText = $finalText.Replace("__TOOL_VERSION__", $toolVersion)
    $finalText = $finalText.Replace("__BUILD_DATE__", $buildDate)
    $finalText = $finalText.Replace("__BUILD_COMMIT__", $buildCommit)
    $finalText = $finalText.Replace("__ONECLICK_ENGINE_VERSION__", $oneClickEngineVersion)
    $asciiEnc = New-Object System.Text.ASCIIEncoding
    [System.IO.File]::WriteAllText($outputPath, $finalText, $asciiEnc)
    Write-Host "[BUILD] Generated $outputPath v$toolVersion (OneClick Engine v$oneClickEngineVersion, api $oneClickApiVersion | $buildDate / $buildCommit, $($finalText.Length) chars)" -ForegroundColor Cyan
}

if (-not (Test-Path -LiteralPath $outputPath)) {
    throw "Target file not found: $outputPath"
}

# 1. Byte-level pure ASCII & no BOM check
$outBytes = [System.IO.File]::ReadAllBytes($outputPath)
if ($outBytes.Length -ge 3 -and $outBytes[0] -eq 0xEF -and $outBytes[1] -eq 0xBB -and $outBytes[2] -eq 0xBF) {
    $allErrors += "${OutputName}: UTF-8 BOM detected"
}
$allErrors += Test-PureAsciiBytes -Bytes $outBytes -Label $OutputName

# 2. Strict CRLF line ending check
$allErrors += Test-StrictCrlf -Bytes $outBytes -Label $OutputName

# 3. Polyglot Batch Wrapper integrity check
$outText = [System.Text.Encoding]::ASCII.GetString($outBytes)
if (-not $outText.StartsWith("<# :`r`n@echo off`r`n")) {
    $allErrors += "${OutputName}: Missing polyglot header '<# :`r`n@echo off'"
}
if ($outText -notmatch 'set "SELF_PATH=%~f0"') {
    $allErrors += "${OutputName}: Missing SELF_PATH=%~f0 wrapper line"
}
if ($outText -notmatch 'cd /d "%SystemRoot%\\System32"') {
    $allErrors += "${OutputName}: Missing System32 working directory lock"
}
if ($outText -notmatch 'net session >nul 2>&1') {
    $allErrors += "${OutputName}: Missing UAC admin check"
}
if ($outText -notmatch '(?m)^#>\r?$') {
    $allErrors += "${OutputName}: Missing closing '#>' comment marker for batch header"
}

# 4. PowerShell AST Syntax & Engine Public Surface Check
$tokens = $null
$parseErrors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseInput($outText, [ref]$tokens, [ref]$parseErrors)
if ($parseErrors -and $parseErrors.Count -gt 0) {
    foreach ($pe in $parseErrors) {
        $allErrors += "${OutputName} PS syntax error at line $($pe.Extent.StartLineNumber) col $($pe.Extent.StartColumnNumber): $($pe.Message)"
    }
}
$definedFunctions = @($ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false) | ForEach-Object { $_.Name })
foreach ($fnName in $manifestPublicFunctions) {
    if ($fnName -notin $definedFunctions) {
        $allErrors += "${OutputName}: Missing OneClick engine public function '$fnName'"
    }
}

# 5. Unicode escape check inside U "..." string literals
$uLiterals = [regex]::Matches($outText, '\bU\s+"([^"]+)"')
foreach ($um in $uLiterals) {
    $inner = $um.Groups[1].Value
    if ($inner -match '\\u(?![0-9a-fA-F]{4})') {
        $lineNum = ($outText.Substring(0, $um.Index) -split "`r`n").Count
        $allErrors += "${OutputName}: Malformed \u escape inside U(...) at line $lineNum"
    }
}

# 6. Safety rule checks (HANDOVER.md rule #4)
if ($outText -match '(?i)\bdelete\s+partition\b') {
    $allErrors += "${OutputName}: Forbidden destructive command 'delete partition' detected!"
}
if ($outText -match '(?i)\bformat\s+(fs=|quick|[a-z]:)') {
    $allErrors += "${OutputName}: Forbidden destructive command 'format' detected!"
}

# 7. Version & OneClick Engine injection parity check
if ($outText -match '__TOOL_VERSION__|__BUILD_DATE__|__BUILD_COMMIT__|__ONECLICK_ENGINE_VERSION__') {
    $allErrors += "${OutputName}: Unreplaced version/build/engine placeholder detected!"
}
if ($outText -notmatch ('\$script:ToolVersion\s*=\s*"' + [regex]::Escape($toolVersion) + '"')) {
    $allErrors += "${OutputName}: Built ToolVersion does not match VERSION file (expected v$toolVersion). Re-run Build-Tool.ps1."
}
if ($outText -notmatch ('\$script:OneClickEngineVersion\s*=\s*"' + [regex]::Escape($oneClickEngineVersion) + '"')) {
    $allErrors += "${OutputName}: Built OneClickEngineVersion does not match engine-manifest.json (expected v$oneClickEngineVersion). Re-run Build-Tool.ps1."
}

$lineCount = ($outText -split "`r`n").Count
if ($allErrors.Count -gt 0) {
    Write-Host "`n[VERIFY FAILED] $($allErrors.Count) error(s) found:" -ForegroundColor Red
    foreach ($e in $allErrors) {
        Write-Host "  - $e" -ForegroundColor Red
    }
    exit 1
} else {
    Write-Host "[VERIFY OK] ${OutputName} v${toolVersion} (OneClick Engine v${oneClickEngineVersion}): $($outBytes.Length) bytes, $lineCount lines | Pure ASCII | Strict CRLF | PS AST OK | Engine API ${oneClickApiVersion} OK | Safety Rules OK" -ForegroundColor Green
    exit 0
}
