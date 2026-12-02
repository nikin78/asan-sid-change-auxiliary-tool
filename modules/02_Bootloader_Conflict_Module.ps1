# ==============================================================================
# Module 02: Internal Bootloader Conflict Guard (GPT EFI + MBR Active)
#            Thin Adapter over OneClick 02_Disk_And_Usb_Classifier.ps1
#            Preserves SID-Specific Non-Destructive Rename & WinPE Recovery
# ==============================================================================

# Pure helper: Guard against modifying OS partitions or WinPE/installer media
function Test-PartitionMediaGuard([string]$rootPath) {
 $root = $rootPath.TrimEnd('\')
 $hasOs = Test-FsEntryExists "$root\Windows\System32\ntoskrnl.exe"
 $hasWinPE = $false
 $reason = ""

 if ((Test-FsEntryExists "$root\sources\boot.wim") -or (Test-FsEntryExists "$root\sources\install.wim") -or (Test-FsEntryExists "$root\sources\install.esd")) {
  $hasWinPE = $true
  $reason = "sources\boot.wim/install"
 } elseif ((Test-FsEntryExists "$root\ventoy\ventoy.json") -or (Test-FsEntryExists "$root\ventoy.dat") -or (Test-FsEntryExists "$root\EFI\Rufus") -or (Test-FsEntryExists "$root\EFI\Ventoy") -or (Test-FsEntryExists "$root\PhoenixPE.cfg") -or (Test-FsEntryExists "$root\PhoenixPE.ini") -or (Test-FsEntryExists "$root\HBCD_PE.ini")) {
  $hasWinPE = $true
  $reason = "WinPE/Ventoy/Rufus marker"
 } elseif ((Test-FsEntryExists "$root\boot\boot.sdi") -and (Test-FsEntryExists "$root\sources")) {
  $hasWinPE = $true
  $reason = "WinPE boot.sdi"
 } elseif (((Test-FsEntryExists "$root\EFI\BOOT\BOOTX64.EFI") -or (Test-FsEntryExists "$root\EFI\BOOT\BOOTAA64.EFI")) -and (-not (Test-FsEntryExists "$root\EFI\Microsoft"))) {
  $hasWinPE = $true
  $reason = "EFI\BOOT without EFI\Microsoft"
 }

 return [PSCustomObject]@{
  HasOs = $hasOs
  HasWinPE = $hasWinPE
  Reason = $reason
 }
}

# Pure helper: Inspect partition root (drive letter or \\?\Volume{GUID}\) for GPT EFI or MBR bootloader state
function Inspect-BootloaderPartition([string]$rootPath, [string]$bootType, [bool]$isActiveFlag) {
 $root = $rootPath.TrimEnd('\')
 $guard = Test-PartitionMediaGuard $root
 if ($guard.HasWinPE) { return "WINPE_BLOCKED" }

 if ($bootType -eq "GPT_EFI") {
  if ($guard.HasOs) { return "OS_BLOCKED" }
  $hasEfi = Test-FsEntryExists "$root\EFI"
  $hasOld = Test-FsEntryExists "$root\EFI_OLD"
  if ($hasEfi -and $hasOld) { return "BOTH" }
  elseif ($hasEfi) { return "ACTIVE" }
  elseif ($hasOld) { return "DISABLED" }
  else { return "EMPTY" }
 }

 if ($bootType -eq "MBR_ACTIVE") {
  $hasBootmgr = Test-FsEntryExists "$root\bootmgr"
  $hasBootBcd = Test-FsEntryExists "$root\Boot\BCD"
  $hasActiveFiles = $hasBootmgr -or $hasBootBcd
  $hasOldBootmgr = Test-FsEntryExists "$root\bootmgr_OLD"
  $hasOldBootDir = Test-FsEntryExists "$root\Boot_OLD"
  $hasOldFiles = $hasOldBootmgr -or $hasOldBootDir

  if ($guard.HasOs) {
   if ($isActiveFlag -and $hasActiveFiles) { return "MBR_OS_BLOCKED" }
   return "OS_BLOCKED"
  }
  if ($hasActiveFiles -and $hasOldFiles) { return "BOTH" }
  elseif ($hasActiveFiles -and $isActiveFlag) { return "ACTIVE" }
  elseif ($hasOldFiles) { return "DISABLED" }
  else { return "EMPTY" }
 }

 return "NO_BOOTLOADER"
}

function Clear-SpecialAttributes([string]$targetPath) {
 try {
  $item = Get-Item -LiteralPath $targetPath -Force -ErrorAction Stop
  $mask = [System.IO.FileAttributes]::ReadOnly -bor [System.IO.FileAttributes]::System -bor [System.IO.FileAttributes]::Hidden
  $item.Attributes = ($item.Attributes -band (-bnot $mask))
 } catch {}
}

# Pure helper: Perform non-destructive bootloader rename on a mounted root path
function Invoke-BootloaderRenameInRoot([string]$rootPath, [string]$bootType, [string]$mode) {
 $root = $rootPath.TrimEnd('\')
 $guard = Test-PartitionMediaGuard $root
 if ($guard.HasOs) { return [PSCustomObject]@{ Success = $false; Status = "BLOCKED"; Error = "OS_BLOCKED" } }
 if ($guard.HasWinPE) { return [PSCustomObject]@{ Success = $false; Status = "BLOCKED"; Error = "WINPE_BLOCKED" } }

 if ($bootType -eq "GPT_EFI") {
  try {
   if ($mode -eq "DISABLE") {
    if ((Test-Path "$root\EFI_OLD") -or -not (Test-Path "$root\EFI")) {
     return [PSCustomObject]@{ Success = $false; Status = "BLOCKED"; Error = "TARGET_STATE_CONFLICT" }
    }
    Clear-SpecialAttributes "$root\EFI"
    Rename-Item -LiteralPath "$root\EFI" -NewName "EFI_OLD" -Force -ErrorAction Stop
   } else {
    if ((Test-Path "$root\EFI") -or -not (Test-Path "$root\EFI_OLD")) {
     return [PSCustomObject]@{ Success = $false; Status = "BLOCKED"; Error = "TARGET_STATE_CONFLICT" }
    }
    Clear-SpecialAttributes "$root\EFI_OLD"
    Rename-Item -LiteralPath "$root\EFI_OLD" -NewName "EFI" -Force -ErrorAction Stop
   }
   return [PSCustomObject]@{ Success = $true; Status = "CHANGED"; Error = "" }
  } catch {
   return [PSCustomObject]@{ Success = $false; Status = "FAILED"; Error = $_.Exception.Message }
  }
 }

 if ($bootType -eq "MBR_ACTIVE") {
  $renamedBootmgr = $false
  try {
   if ($mode -eq "DISABLE") {
    if ((Test-Path "$root\bootmgr_OLD") -or (Test-Path "$root\Boot_OLD")) {
     return [PSCustomObject]@{ Success = $false; Status = "BLOCKED"; Error = "TARGET_STATE_CONFLICT" }
    }
    if (Test-Path "$root\bootmgr") {
     Clear-SpecialAttributes "$root\bootmgr"
     Rename-Item -LiteralPath "$root\bootmgr" -NewName "bootmgr_OLD" -Force -ErrorAction Stop
     $renamedBootmgr = $true
    }
    if (Test-Path "$root\Boot\BCD") {
     Clear-SpecialAttributes "$root\Boot"
     Rename-Item -LiteralPath "$root\Boot" -NewName "Boot_OLD" -Force -ErrorAction Stop
    }
   } else {
    if ((Test-Path "$root\bootmgr") -or (Test-Path "$root\Boot\BCD")) {
     return [PSCustomObject]@{ Success = $false; Status = "BLOCKED"; Error = "TARGET_STATE_CONFLICT" }
    }
    if (Test-Path "$root\bootmgr_OLD") {
     Clear-SpecialAttributes "$root\bootmgr_OLD"
     Rename-Item -LiteralPath "$root\bootmgr_OLD" -NewName "bootmgr" -Force -ErrorAction Stop
     $renamedBootmgr = $true
    }
    if (Test-Path "$root\Boot_OLD") {
     Clear-SpecialAttributes "$root\Boot_OLD"
     Rename-Item -LiteralPath "$root\Boot_OLD" -NewName "Boot" -Force -ErrorAction Stop
    }
   }
   return [PSCustomObject]@{ Success = $true; Status = "CHANGED"; Error = "" }
  } catch {
   if ($renamedBootmgr) {
    try {
     if ($mode -eq "DISABLE" -and (Test-Path "$root\bootmgr_OLD") -and -not (Test-Path "$root\bootmgr")) {
      Rename-Item -LiteralPath "$root\bootmgr_OLD" -NewName "bootmgr" -Force -ErrorAction SilentlyContinue
     } elseif ($mode -eq "RESTORE" -and (Test-Path "$root\bootmgr") -and -not (Test-Path "$root\bootmgr_OLD")) {
      Rename-Item -LiteralPath "$root\bootmgr" -NewName "bootmgr_OLD" -Force -ErrorAction SilentlyContinue
     }
    } catch {}
   }
   return [PSCustomObject]@{ Success = $false; Status = "FAILED"; Error = $_.Exception.Message }
  }
 }

 return [PSCustomObject]@{ Success = $false; Status = "SKIPPED"; Error = "UNSUPPORTED_TYPE" }
}

# Helper: Probe bootloader state via fast \\?\Volume{GUID}\ first (zero diskpart mount!), falling back to engine Invoke-WithEspMount
function Get-PartitionBootloaderProbeState([int]$diskNum, $partObj, [string]$bootType, [bool]$isActiveFlag) {
 if ($partObj.DriveLetter -and [System.IO.Directory]::Exists("$($partObj.DriveLetter):\")) {
  return (Inspect-BootloaderPartition "$($partObj.DriveLetter):\" $bootType $isActiveFlag)
 }
 if ($partObj.PSObject.Properties["VolumePath"] -and $partObj.VolumePath -and [System.IO.Directory]::Exists($partObj.VolumePath)) {
  return (Inspect-BootloaderPartition $partObj.VolumePath $bootType $isActiveFlag)
 }
 return (Invoke-WithEspMount $diskNum $partObj.PartitionNumber $partObj.DriveLetter {
  param($drv)
  return (Inspect-BootloaderPartition "$($drv):\" $bootType $isActiveFlag)
 })
}

# Scan all internal online disks for GPT EFI and MBR Active bootloader conflicts using OneClick classification engine
function Get-InternalBootloaderReport([bool]$isWinPE) {
 $inventory = Get-DiskInventory
 $classified = Get-ClassifiedDisks $isWinPE $inventory
 Add-Member -InputObject $classified -NotePropertyName Inventory -NotePropertyValue $inventory -Force
 $internalDisks = @($classified.InternalDisks)
 $useFallback = [bool]$classified.UsedFallback

 $bootDisk = $null
 $sysDisk = $null
 $protected = @()
 $sysDrvLetter = if ($env:SystemDrive -and $env:SystemDrive -match "^([A-Za-z]):") { $matches[1].ToUpper() } else { "C" }
 if (-not $isWinPE) {
  foreach ($od in @(Get-DiskNumbersForPath ($sysDrvLetter + ":\") $inventory)) {
   if ($null -eq $bootDisk) { $bootDisk = [int]$od }
   if ($protected -notcontains [int]$od) { $protected += [int]$od }
  }
  try {
   $systemDevice = (Get-ItemProperty -LiteralPath "HKLM:\SYSTEM\Setup" -Name SystemPartition -ErrorAction Stop).SystemPartition
   if ($systemDevice -match '^\\Device\\HarddiskVolume\d+$') {
    foreach ($sd in @(Get-DiskNumbersForPath $systemDevice $inventory)) {
     if ($null -eq $sysDisk) { $sysDisk = [int]$sd }
     if ($protected -notcontains [int]$sd) { $protected += [int]$sd }
    }
   }
  } catch {}
  if (-not $useFallback -and (Test-StorageCmdletsAvailable)) {
   foreach ($p in @(Get-Partition -ErrorAction SilentlyContinue)) {
    if ($p.IsBoot) {
     if ($null -eq $bootDisk) { $bootDisk = [int]$p.DiskNumber }
     if ($protected -notcontains [int]$p.DiskNumber) { $protected += [int]$p.DiskNumber }
    }
    if ($p.IsSystem) {
     if ($null -eq $sysDisk) { $sysDisk = [int]$p.DiskNumber }
     if ($protected -notcontains [int]$p.DiskNumber) { $protected += [int]$p.DiskNumber }
    }
    if ($p.DriveLetter -and ([string]$p.DriveLetter).ToUpper() -eq $sysDrvLetter) {
     if ($null -eq $bootDisk) { $bootDisk = [int]$p.DiskNumber }
     if ($protected -notcontains [int]$p.DiskNumber) { $protected += [int]$p.DiskNumber }
    }
   }
  }
 }

 $diskPartsMap = @{}
 foreach ($d in $internalDisks) {
  $parts = @(Get-DiskPartitionsNormalized $d.Number $inventory)
  $diskPartsMap[$d.Number] = $parts
  if (-not $isWinPE) {
   if ([bool]$d.IsBoot -or [bool]$d.IsSystem) {
    if ([bool]$d.IsBoot -and $null -eq $bootDisk) { $bootDisk = [int]$d.Number }
    if ([bool]$d.IsSystem -and $null -eq $sysDisk) { $sysDisk = [int]$d.Number }
    if ($protected -notcontains $d.Number) { $protected += [int]$d.Number }
   } elseif ($protected -notcontains $d.Number) {
    foreach ($p in $parts) {
     if ($p.DriveLetter -and ([string]$p.DriveLetter).ToUpperInvariant() -eq $sysDrvLetter) {
      if ($null -eq $bootDisk) { $bootDisk = [int]$d.Number }
      $protected += [int]$d.Number
      break
     }
    }
   }
  }
 }

 $splitBoot = (-not $isWinPE -and $null -ne $bootDisk -and $null -ne $sysDisk -and $bootDisk -ne $sysDisk)
 $items = @()

 foreach ($d in $internalDisks) {
  $parts = @($diskPartsMap[$d.Number])
  $isProt = ($protected -contains $d.Number)
  $isDiskReadOnly = [bool]$d.IsReadOnly
  $isVirtualDisk = ($null -ne $d.PSObject.Properties["IsVirtualDisk"] -and [bool]$d.IsVirtualDisk)
  $isWinPEMediaDisk = (-not $isProt) -and (-not $isVirtualDisk) -and (Test-SiblingPartitionsForWinPE $parts)
  $style = if ($d.PartitionStyle) { [string]$d.PartitionStyle } else { "Unknown" }

  $bootType = "NONE"
  $targetPartNum = 0
  $targetLtr = ""
  $state = "NO_BOOTLOADER"
  $rankMap = @{ "ACTIVE" = 70; "BOTH" = 60; "MBR_OS_BLOCKED" = 55; "WINPE_BLOCKED" = 50; "OS_BLOCKED" = 45; "DISABLED" = 40; "EMPTY" = 20; "MOUNT_FAIL" = 10; "NO_BOOTLOADER" = 0 }

  if ($isVirtualDisk -and -not $isProt) {
   $state = "VIRTUAL_PROTECTED"
  } elseif ($isWinPEMediaDisk) {
   $state = "WINPE_MEDIA"
  } elseif ($isDiskReadOnly -and -not $isProt) {
   $state = "READONLY_PROTECTED"
  } else {
   $espParts = @($parts | Where-Object { $_.IsEsp })
   if ($espParts.Count -gt 0) {
    if ($isProt) {
     $bootType = "GPT_EFI"
     $targetPartNum = $espParts[0].PartitionNumber
     $targetLtr = $espParts[0].DriveLetter
     $state = "PROTECTED"
    } else {
     $bestRank = -1
     foreach ($ep in $espParts) {
      $probeState = Get-PartitionBootloaderProbeState $d.Number $ep "GPT_EFI" $false
      $curRank = if ($rankMap.ContainsKey($probeState)) { $rankMap[$probeState] } else { 5 }
      if ($targetPartNum -eq 0 -or $curRank -gt $bestRank) {
       $bestRank = $curRank
       $bootType = "GPT_EFI"
       $targetPartNum = $ep.PartitionNumber
       $targetLtr = $ep.DriveLetter
       $state = $probeState
      }
      if ($state -in @("ACTIVE","BOTH","WINPE_BLOCKED")) { break }
     }
    }
   } elseif ($style -eq "MBR" -and -not $isProt) {
    $mbrCandidates = @($parts | Where-Object { $_.IsActive }) + @($parts | Where-Object {
     (-not $_.IsActive) -and ($_.PartitionNumber -ge 1 -and $_.PartitionNumber -le 4) -and
     ($null -eq $_.MbrType -or [int]$_.MbrType -notin @(0, 5, 15, 133)) -and
     ($_.DriveLetter -or ($_.Size -gt 0 -and $_.Size -le 2GB))
    })
    $bestMbrRank = 0
    foreach ($mp in $mbrCandidates) {
     $probeState = Get-PartitionBootloaderProbeState $d.Number $mp "MBR_ACTIVE" $mp.IsActive
     $curRank = if ($rankMap.ContainsKey($probeState)) { $rankMap[$probeState] } else { 0 }
     if ($probeState -in @("ACTIVE","BOTH","DISABLED","MBR_OS_BLOCKED","WINPE_BLOCKED") -and $curRank -gt $bestMbrRank) {
      $bestMbrRank = $curRank
      $bootType = "MBR_ACTIVE"
      $targetPartNum = $mp.PartitionNumber
      $targetLtr = $mp.DriveLetter
      $state = $probeState
      if ($state -in @("ACTIVE","BOTH","MBR_OS_BLOCKED","WINPE_BLOCKED")) { break }
     } elseif ($mp.IsActive -and $probeState -eq "EMPTY" -and $bestMbrRank -eq 0) {
      $bestMbrRank = 20
      $bootType = "MBR_ACTIVE"
      $targetPartNum = $mp.PartitionNumber
      $targetLtr = $mp.DriveLetter
      $state = "EMPTY"
     }
    }
   } elseif ($isProt) {
    $state = "PROTECTED_OS"
   }
  }

  $sizeGB = if ($d.Size -gt 0) { [math]::Round($d.Size / 1GB, 1) } else { 0.0 }
  $modelLabel = if ($d.FriendlyName -and $d.FriendlyName.Trim() -ne "") { $d.FriendlyName.Trim() } else { U "\uB0B4\uC7A5 \uB514\uC2A4\uD06C" }
  $items += [PSCustomObject]@{
   DiskNumber = $d.Number
   Model = $modelLabel
   SizeGB = $sizeGB
   PartitionStyle = $style
   IsProtected = ($isProt -or $isWinPEMediaDisk -or $isDiskReadOnly -or $isVirtualDisk)
   IsWinPEMedia = $isWinPEMediaDisk
   IsReadOnly = $isDiskReadOnly
   BootType = $bootType
   TargetPart = $targetPartNum
   TargetLetter = $targetLtr
   State = $state
  }
 }

 $actionable = @($items | Where-Object { $_.State -eq "ACTIVE" })
 $manualWarn = @($items | Where-Object { $_.State -in @("BOTH","MBR_OS_BLOCKED") })
 $allConflicts = @($items | Where-Object { $_.State -in @("ACTIVE","BOTH","MBR_OS_BLOCKED") })

 return [PSCustomObject]@{
  UsedFallback = [bool]$inventory.UsedFallback
  ClassifiedDisks = $classified
  BootDisk = $bootDisk
  SysDisk = $sysDisk
  SplitBoot = $splitBoot
  Items = $items
  ActionableConflictItems = $actionable
  ManualWarningItems = $manualWarn
  ConflictItems = $allConflicts
  HasBlockingRisk = ($splitBoot -or $allConflicts.Count -gt 0)
 }
}

function Format-BootloaderStateText($item) {
 switch ($item.State) {
  "PROTECTED"          { return (U "[\uBCF4\uD638\uB428: \uD604\uC7AC OS/\uBD80\uD305 EFI]") }
  "PROTECTED_OS"       { return (U "[\uBCF4\uD638\uB428: \uD604\uC7AC OS \uB514\uC2A4\uD06C]") }
  "WINPE_MEDIA"        { return (U "[\uBCF4\uD638\uB428: WinPE/\uC124\uCE58 \uB9E4\uCCB4]") }
  "VIRTUAL_PROTECTED"  { return (U "[\uBCF4\uD638\uB428: \uAC00\uC0C1 \uB514\uC2A4\uD06C]") }
  "READONLY_PROTECTED" { return (U "[\uBCF4\uD638\uB428: \uC77D\uAE30 \uC804\uC6A9(\uC4F0\uAE30 \uAE08\uC9C0) \uB514\uC2A4\uD06C]") }
  "ACTIVE"         {
   if ($item.BootType -eq "MBR_ACTIVE") { return (U "[\uCDA9\uB3CC \uC704\uD5D8: MBR \uD65C\uC131 \uBD80\uD2B8\uB85C\uB354 \uBC1C\uACAC!]") }
   return (U "[\uCDA9\uB3CC \uC704\uD5D8: GPT \uD65C\uC131 EFI \uBC1C\uACAC!]")
  }
  "BOTH"           { return (U "[\uC8FC\uC758: \uD65C\uC131/\uBE44\uD65C\uC131 \uACF5\uC874 - \uC218\uB3D9 \uD655\uC778]") }
  "MBR_OS_BLOCKED" { return (U "[\uC8FC\uC758: \uAD6C\uD615 OS+MBR \uACF5\uC874 - \uC790\uB3D9 \uBCC0\uACBD \uCC28\uB2E8]") }
  "DISABLED"       {
   if ($item.BootType -eq "MBR_ACTIVE") { return (U "[\uC870\uCE58\uB428: MBR \uBD80\uD2B8\uB85C\uB354 \uBE44\uD65C\uC131(_OLD)]") }
   return (U "[\uC870\uCE58\uB428: GPT EFI \uBE44\uD65C\uC131(EFI_OLD)]")
  }
  "OS_BLOCKED"     { return (U "[\uCC28\uB2E8: OS \uD30C\uD2F0\uC158]") }
  "WINPE_BLOCKED"  { return (U "[\uCC28\uB2E8: WinPE/\uC124\uCE58 \uB9E4\uCCB4]") }
  "EMPTY"          { return (U "[\uC548\uC804: \uBE48 \uBD80\uD305 \uD30C\uD2F0\uC158]") }
  "NO_BOOTLOADER"  { return (U "[\uC548\uC804: \uC794\uC874 \uBD80\uD2B8\uB85C\uB354 \uC5C6\uC74C]") }
  "MOUNT_FAIL"     { return (U "[\uB9C8\uC6B4\uD2B8 \uC2E4\uD328]") }
  default          { return ("[" + $item.State + "]") }
 }
}

function Get-BootloaderStateColor($item) {
 if ($item.State -in @("ACTIVE","BOTH","MBR_OS_BLOCKED")) { return "Red" }
 if ($item.IsProtected) { return "Green" }
 if ($item.State -eq "DISABLED") { return "Cyan" }
 if ($item.State -in @("OS_BLOCKED","WINPE_BLOCKED","MOUNT_FAIL")) { return "Yellow" }
 return "Gray"
}

# Clean commercial UX status text, semantic category, and hover tooltip for WinForms GUI
function Format-BootloaderGuiStatus($item) {
 switch ($item.State) {
  "PROTECTED"          { return [PSCustomObject]@{ Text = (U "\uD604\uC7AC Windows \uBCF4\uD638\uB428"); Kind = "OK"; Tip = (U "\uD604\uC7AC Windows\uAC00 \uC2E4\uD589 \uC911\uC778 \uB514\uC2A4\uD06C\uC774\uBBC0\uB85C \uBCC0\uACBD \uB300\uC0C1\uC5D0\uC11C \uC790\uB3D9 \uC81C\uC678\uB429\uB2C8\uB2E4.") } }
  "PROTECTED_OS"       { return [PSCustomObject]@{ Text = (U "\uD604\uC7AC Windows \uBCF4\uD638\uB428"); Kind = "OK"; Tip = (U "\uD604\uC7AC Windows\uAC00 \uC2E4\uD589 \uC911\uC778 \uB514\uC2A4\uD06C\uC774\uBBC0\uB85C \uBCC0\uACBD \uB300\uC0C1\uC5D0\uC11C \uC790\uB3D9 \uC81C\uC678\uB429\uB2C8\uB2E4.") } }
  "WINPE_MEDIA"        { return [PSCustomObject]@{ Text = (U "WinPE \uB9E4\uCCB4 \uBCF4\uD638\uB428"); Kind = "Info"; Tip = (U "WinPE \uB610\uB294 \uC124\uCE58 \uB9E4\uCCB4\uB85C \uAC10\uC9C0\uB418\uC5B4 \uC790\uB3D9\uC73C\uB85C \uBCF4\uD638\uB429\uB2C8\uB2E4.") } }
  "VIRTUAL_PROTECTED"  { return [PSCustomObject]@{ Text = (U "\uAC00\uC0C1 \uB514\uC2A4\uD06C \uBCF4\uD638\uB428"); Kind = "Info"; Tip = (U "\uB9C8\uC6B4\uD2B8\uB41C \uAC00\uC0C1 \uB514\uC2A4\uD06C \uC774\uBBF8\uC9C0\uC774\uBBC0\uB85C \uBCC0\uACBD \uB300\uC0C1\uC5D0\uC11C \uC790\uB3D9 \uC81C\uC678\uB429\uB2C8\uB2E4.") } }
  "READONLY_PROTECTED" { return [PSCustomObject]@{ Text = (U "\uC77D\uAE30 \uC804\uC6A9 \uBCF4\uD638\uB428"); Kind = "Info"; Tip = (U "\uC4F0\uAE30 \uAE08\uC9C0 \uB514\uC2A4\uD06C\uC774\uBBC0\uB85C \uBCC0\uACBD \uB300\uC0C1\uC5D0\uC11C \uC790\uB3D9\uC73C\uB85C \uBCF4\uD638\uB429\uB2C8\uB2E4.") } }
  "ACTIVE"             {
   if ($item.BootType -eq "MBR_ACTIVE") {
    return [PSCustomObject]@{ Text = (U "\uCDA9\uB3CC \uC704\uD5D8 \u00B7 \uC794\uC874 MBR"); Kind = "Error"; Tip = (U "\uBCF4\uC870 \uB514\uC2A4\uD06C\uC5D0 \uD65C\uC131 MBR \uBD80\uD2B8\uB85C\uB354\uAC00 \uB0A8\uC544 \uC788\uC2B5\uB2C8\uB2E4. SID \uBCC0\uACBD \uD6C4 \uBD80\uD305 \uCDA9\uB3CC\uC744 \uB9C9\uAE30 \uC704\uD574 \uC815\uB9AC\uAC00 \uD544\uC694\uD569\uB2C8\uB2E4.") }
   }
   return [PSCustomObject]@{ Text = (U "\uCDA9\uB3CC \uC704\uD5D8 \u00B7 \uC794\uC874 EFI"); Kind = "Error"; Tip = (U "\uBCF4\uC870 \uB514\uC2A4\uD06C\uC5D0 \uC794\uC874 EFI \uBD80\uD2B8\uB85C\uB354\uAC00 \uB0A8\uC544 \uC788\uC2B5\uB2C8\uB2E4. SID \uBCC0\uACBD \uD6C4 \uBD80\uD305 \uCDA9\uB3CC\uC744 \uB9C9\uAE30 \uC704\uD574 \uC815\uB9AC\uAC00 \uD544\uC694\uD569\uB2C8\uB2E4.") }
  }
  "BOTH"               { return [PSCustomObject]@{ Text = (U "\uC218\uB3D9 \uD655\uC778 \uD544\uC694"); Kind = "Warn"; Tip = (U "\uD65C\uC131 \uBD80\uD2B8\uB85C\uB354\uC640 \uBE44\uD65C\uC131 \uBC31\uC5C5 \uD3F4\uB354\uAC00 \uD568\uAED8 \uC788\uC5B4 \uC790\uB3D9 \uBCC0\uACBD\uC744 \uC911\uB2E8\uD588\uC2B5\uB2C8\uB2E4.") } }
  "MBR_OS_BLOCKED"     { return [PSCustomObject]@{ Text = (U "\uAD6C\uD615 OS \uACF5\uC874 \uC8FC\uC758"); Kind = "Warn"; Tip = (U "\uAD6C\uD615 Windows\uC640 \uBD80\uD2B8\uB85C\uB354\uAC00 \uAC19\uC740 \uD30C\uD2F0\uC158\uC5D0 \uD568\uAED8 \uC788\uC5B4 \uC790\uB3D9 \uBCC0\uACBD\uC744 \uCC28\uB2E8\uD588\uC2B5\uB2C8\uB2E4.") } }
  "DISABLED"           { return [PSCustomObject]@{ Text = (U "\uC815\uB9AC \uC644\uB8CC \u00B7 \uBCF5\uAD6C \uAC00\uB2A5"); Kind = "Info"; Tip = (U "\uC794\uC874 \uBD80\uD2B8\uB85C\uB354\uAC00 \uBE44\uD30C\uAD34 \uBC29\uC2DD\uC73C\uB85C \uBE44\uD65C\uC131\uD654\uB418\uC5C8\uC2B5\uB2C8\uB2E4. \uD544\uC694 \uC2DC \uC5B8\uC81C\uB4E0 \uC6D0\uB798\uB300\uB85C \uBCF5\uAD6C\uD560 \uC218 \uC788\uC2B5\uB2C8\uB2E4.") } }
  "OS_BLOCKED"         { return [PSCustomObject]@{ Text = (U "OS \uD30C\uD2F0\uC158 \uBCF4\uD638\uB428"); Kind = "Info"; Tip = (U "Windows \uC2DC\uC2A4\uD15C \uD30C\uC77C\uC774 \uD655\uC778\uB418\uC5B4 \uBCC0\uACBD\uC744 \uCC28\uB2E8\uD588\uC2B5\uB2C8\uB2E4.") } }
  "WINPE_BLOCKED"      { return [PSCustomObject]@{ Text = (U "WinPE \uB9E4\uCCB4 \uBCF4\uD638\uB428"); Kind = "Info"; Tip = (U "WinPE \uB610\uB294 \uC124\uCE58 \uB9E4\uCCB4\uB85C \uAC10\uC9C0\uB418\uC5B4 \uBCC0\uACBD\uC744 \uCC28\uB2E8\uD588\uC2B5\uB2C8\uB2E4.") } }
  "EMPTY"              { return [PSCustomObject]@{ Text = (U "\uC774\uC0C1 \uC5C6\uC74C"); Kind = "Neutral"; Tip = (U "\uBE48 \uBD80\uD2B8 \uD30C\uD2F0\uC158\uC73C\uB85C \uBD80\uD305 \uCDA9\uB3CC \uC704\uD5D8\uC774 \uC5C6\uC2B5\uB2C8\uB2E4.") } }
  "NO_BOOTLOADER"      { return [PSCustomObject]@{ Text = (U "\uC774\uC0C1 \uC5C6\uC74C"); Kind = "Neutral"; Tip = (U "\uCDA9\uB3CC\uC744 \uC77C\uC73C\uD0AC \uC794\uC874 \uBD80\uD2B8\uB85C\uB354\uAC00 \uBC1C\uACAC\uB418\uC9C0 \uC54A\uC558\uC2B5\uB2C8\uB2E4.") } }
  "MOUNT_FAIL"         { return [PSCustomObject]@{ Text = (U "\uC811\uADFC \uBD88\uAC00"); Kind = "Warn"; Tip = (U "\uBD80\uD2B8 \uD30C\uD2F0\uC158\uC5D0 \uC784\uC2DC\uB85C \uC811\uADFC\uD558\uC9C0 \uBABB\uD588\uC2B5\uB2C8\uB2E4. \uB514\uC2A4\uD06C \uC0C1\uD0DC\uB97C \uD655\uC778\uD574 \uC8FC\uC138\uC694.") } }
  default              { return [PSCustomObject]@{ Text = [string]$item.State; Kind = "Neutral"; Tip = "" } }
 }
}

# Headless helper: Inspect root folder listing of target partition (for GUI confirmation preview)
function Get-PartitionPreviewListing($item) {
 if (-not $item -or $item.TargetPart -le 0 -or $item.BootType -eq "NONE") { return "" }
 $res = Invoke-WithEspMount $item.DiskNumber $item.TargetPart $item.TargetLetter {
  param($drv)
  $entries = @(Get-ChildItem -Path "$($drv):\" -Force -ErrorAction SilentlyContinue | Select-Object -First 12)
  if ($entries.Count -eq 0) { return "(empty)" }
  return (($entries | ForEach-Object {
   $tag = if ($_.PSIsContainer) { "[DIR] " } else { "      " }
   $tag + $_.Name
  }) -join "`r`n")
 }
 if ($res -eq "MOUNT_FAIL") { return (U "[\uB9C8\uC6B4\uD2B8 \uC2E4\uD328]") }
 return [string]$res
}

# Headless non-destructive bootloader action (used by both WinForms GUI and Console TUI)
# $mode: "DISABLE" | "RESTORE"
function Invoke-BootloaderAction($item, [string]$mode) {
 if (-not $item) {
  return [PSCustomObject]@{ Success = $false; Status = "SKIPPED"; Message = (U "\uB300\uC0C1 \uB514\uC2A4\uD06C \uC5C6\uC74C"); Warning = "" }
 }
 if ($item.IsWinPEMedia) {
  return [PSCustomObject]@{ Success = $false; Status = "BLOCKED"; Message = ("Disk " + $item.DiskNumber + " : " + (U "WinPE \uB610\uB294 \uC124\uCE58 \uB9E4\uCCB4 \uB514\uC2A4\uD06C\uB85C \uAC10\uC9C0\uB418\uC5B4 \uBCF4\uD638\uB429\uB2C8\uB2E4.")); Warning = "" }
 }
 if ($item.IsReadOnly) {
  return [PSCustomObject]@{ Success = $false; Status = "BLOCKED"; Message = ("Disk " + $item.DiskNumber + " : " + (U "\uC77D\uAE30 \uC804\uC6A9 \uB514\uC2A4\uD06C\uB85C \uBCF4\uD638\uB418\uC5B4 \uC788\uC2B5\uB2C8\uB2E4.")); Warning = "" }
 }
 if ($item.IsProtected) {
  return [PSCustomObject]@{ Success = $false; Status = "BLOCKED"; Message = ("Disk " + $item.DiskNumber + " : " + (U "\uD604\uC7AC Windows \uBD80\uD305 \uB514\uC2A4\uD06C\uB85C \uBCF4\uD638\uB418\uC5B4 \uC788\uC2B5\uB2C8\uB2E4.")); Warning = "" }
 }
 if ($item.TargetPart -le 0 -or $item.BootType -eq "NONE") {
  return [PSCustomObject]@{ Success = $false; Status = "SKIPPED"; Message = ("Disk " + $item.DiskNumber + " : " + (U "\uC870\uCE58 \uB300\uC0C1 \uBD80\uD2B8\uB85C\uB354 \uD30C\uD2F0\uC158\uC774 \uC5C6\uC2B5\uB2C8\uB2E4.")); Warning = "" }
 }

 $actRes = Invoke-WithEspMount $item.DiskNumber $item.TargetPart $item.TargetLetter {
  param($drv)
  $root = "$($drv):\"
  $guard = Test-PartitionMediaGuard $root
  if ($guard.HasOs) {
   return [PSCustomObject]@{ Success = $false; Status = "BLOCKED"; Message = (U "Windows \uC2DC\uC2A4\uD15C \uD30C\uC77C\uC774 \uAC10\uC9C0\uB418\uC5B4 \uC790\uB3D9 \uBCC0\uACBD\uC744 \uC911\uB2E8\uD588\uC2B5\uB2C8\uB2E4."); Warning = "" }
  }
  if ($guard.HasWinPE) {
   return [PSCustomObject]@{ Success = $false; Status = "BLOCKED"; Message = (U "WinPE \uB610\uB294 \uC124\uCE58 \uB9E4\uCCB4\uAC00 \uAC10\uC9C0\uB418\uC5B4 \uC790\uB3D9 \uBCC0\uACBD\uC744 \uC911\uB2E8\uD588\uC2B5\uB2C8\uB2E4."); Warning = "" }
  }

  if ($item.BootType -eq "GPT_EFI") {
   $hasEfi = Test-Path "$($drv):\EFI"
   $hasOld = Test-Path "$($drv):\EFI_OLD"
   if ($hasEfi -and $hasOld) {
    return [PSCustomObject]@{ Success = $false; Status = "BLOCKED"; Message = ("Disk " + $item.DiskNumber + " : " + (U "\uD65C\uC131 \uBD80\uD2B8\uB85C\uB354\uC640 \uBE44\uD65C\uC131 \uBC31\uC5C5 \uD3F4\uB354\uAC00 \uD568\uAED8 \uC788\uC5B4 \uC218\uB3D9 \uD655\uC778\uC774 \uD544\uC694\uD569\uB2C8\uB2E4.")); Warning = "" }
   }
   $r = Invoke-BootloaderRenameInRoot $root "GPT_EFI" $mode
   if ($r.Success) {
    $msg = if ($mode -eq "DISABLE") {
     "Disk " + $item.DiskNumber + (U "\uC758 \uC794\uC874 EFI \uBD80\uD2B8\uB85C\uB354\uB97C \uBE44\uD65C\uC131\uD654\uD588\uC2B5\uB2C8\uB2E4.")
    } else {
     "Disk " + $item.DiskNumber + (U "\uC758 EFI \uBD80\uD2B8\uB85C\uB354\uB97C \uC6D0\uB798\uB300\uB85C \uBCF5\uAD6C\uD588\uC2B5\uB2C8\uB2E4.")
    }
    return [PSCustomObject]@{ Success = $true; Status = "CHANGED"; Message = $msg; Warning = "" }
   }
   return [PSCustomObject]@{ Success = $false; Status = $r.Status; Message = ((U "\uC774\uB984 \uBCC0\uACBD \uC2E4\uD328: ") + $r.Error); Warning = "" }
  }

  if ($item.BootType -eq "MBR_ACTIVE") {
   $hasActive = (Test-Path "$($drv):\bootmgr") -or (Test-Path "$($drv):\Boot\BCD")
   $hasOld = (Test-Path "$($drv):\bootmgr_OLD") -or (Test-Path "$($drv):\Boot_OLD")
   if ($hasActive -and $hasOld) {
    return [PSCustomObject]@{ Success = $false; Status = "BLOCKED"; Message = ("Disk " + $item.DiskNumber + " : " + (U "\uD65C\uC131 \uBD80\uD2B8\uB85C\uB354\uC640 \uBE44\uD65C\uC131 \uBC31\uC5C5 \uD3F4\uB354\uAC00 \uD568\uAED8 \uC788\uC5B4 \uC218\uB3D9 \uD655\uC778\uC774 \uD544\uC694\uD569\uB2C8\uB2E4.")); Warning = "" }
   }
   $r = Invoke-BootloaderRenameInRoot $root "MBR_ACTIVE" $mode
   if ($r.Success) {
    $dpCmd = if ($mode -eq "DISABLE") { "inactive" } else { "active" }
    $dpRes = Invoke-NativeOem "diskpart.exe" "" ("select disk " + $item.DiskNumber + "`r`nselect partition " + $item.TargetPart + "`r`n" + $dpCmd + "`r`nexit`r`n")
    $warn = ""
    if ($dpRes.ExitCode -ne 0) {
     $warn = if ($mode -eq "DISABLE") {
      U "\uD30C\uC77C \uC774\uB984 \uBCC0\uACBD\uC740 \uC644\uB8CC\uD588\uC73C\uB098 diskpart inactive \uC124\uC815\uC5D0 \uC2E4\uD328\uD588\uC2B5\uB2C8\uB2E4."
     } else {
      U "\uD30C\uC77C \uBCF5\uAD6C\uB294 \uC644\uB8CC\uD588\uC73C\uB098 diskpart active \uC124\uC815\uC5D0 \uC2E4\uD328\uD588\uC2B5\uB2C8\uB2E4."
     }
    }
    $msg = if ($mode -eq "DISABLE") {
     "Disk " + $item.DiskNumber + (U "\uC758 \uC794\uC874 MBR \uBD80\uD2B8\uB85C\uB354\uB97C \uBE44\uD65C\uC131\uD654\uD588\uC2B5\uB2C8\uB2E4.")
    } else {
     "Disk " + $item.DiskNumber + (U "\uC758 MBR \uBD80\uD2B8\uB85C\uB354\uB97C \uC6D0\uB798\uB300\uB85C \uBCF5\uAD6C\uD588\uC2B5\uB2C8\uB2E4.")
    }
    return [PSCustomObject]@{ Success = $true; Status = "CHANGED"; Message = $msg; Warning = $warn }
   }
   return [PSCustomObject]@{ Success = $false; Status = $r.Status; Message = ((U "MBR \uBD80\uD2B8\uB85C\uB354 \uC804\uD658 \uC2E4\uD328: ") + $r.Error); Warning = "" }
  }
  return [PSCustomObject]@{ Success = $false; Status = "SKIPPED"; Message = "UNSUPPORTED_TYPE"; Warning = "" }
 }

 if ($actRes -eq "MOUNT_FAIL") {
  return [PSCustomObject]@{ Success = $false; Status = "FAILED"; Message = ("Disk " + $item.DiskNumber + (U "\uC758 \uBD80\uD2B8 \uD30C\uD2F0\uC158\uC5D0 \uC811\uADFC\uD558\uC9C0 \uBABB\uD588\uC2B5\uB2C8\uB2E4.")); Warning = "" }
 }
 return $actRes
}

# Interactive Console non-destructive toggle for GPT EFI or MBR Active bootloader
# Returns: "CHANGED" | "CANCELLED" | "BLOCKED" | "SKIPPED" | "FAILED"
function Invoke-BootloaderToggle($item, [bool]$disableOnly) {
 if ($item.IsWinPEMedia) {
  Write-Host (" [" + (U "\uCC28\uB2E8") + "] Disk " + $item.DiskNumber + " : " + (U "WinPE/\uC124\uCE58 \uB9E4\uCCB4 \uB514\uC2A4\uD06C\uB85C \uAC10\uC9C0\uB418\uC5B4 \uBCF4\uD638\uB429\uB2C8\uB2E4.")) -ForegroundColor Red
  return "BLOCKED"
 }
 if ($item.IsReadOnly) {
  Write-Host (" [" + (U "\uCC28\uB2E8") + "] Disk " + $item.DiskNumber + " : " + (U "\uC77D\uAE30 \uC804\uC6A9(\uC4F0\uAE30 \uAE08\uC9C0) \uB514\uC2A4\uD06C\uB85C \uBCF4\uD638\uB429\uB2C8\uB2E4.")) -ForegroundColor Red
  return "BLOCKED"
 }
 if ($item.IsProtected) {
  Write-Host (" [" + (U "\uCC28\uB2E8") + "] Disk " + $item.DiskNumber + " (" + (U "\uD604\uC7AC OS/\uBD80\uD305 \uB514\uC2A4\uD06C") + ") " + (U "\uBCF4\uD638\uB418\uC5B4 \uC788\uC2B5\uB2C8\uB2E4.")) -ForegroundColor Red
  return "BLOCKED"
 }
 if ($item.TargetPart -le 0 -or $item.BootType -eq "NONE") {
  Write-Host (" [" + (U "\uC548\uB0B4") + "] Disk " + $item.DiskNumber + " : " + (U "\uC870\uCE58 \uB300\uC0C1 \uBD80\uD2B8\uB85C\uB354 \uD30C\uD2F0\uC158\uC774 \uC5C6\uC2B5\uB2C8\uB2E4.")) -ForegroundColor Yellow
  return "SKIPPED"
 }

 $preview = Get-PartitionPreviewListing $item
 Write-Host ("`n--- Disk " + $item.DiskNumber + " (" + $item.Model + ") | " + $item.BootType + " Part #" + $item.TargetPart + " ---") -ForegroundColor Cyan
 if ($preview) { Write-Host $preview -ForegroundColor Gray }

 $mode = ""
 $promptText = ""
 if ($item.State -eq "ACTIVE") {
  $mode = "DISABLE"
  $promptText = if ($item.BootType -eq "MBR_ACTIVE") {
   "Disk " + $item.DiskNumber + " " + (U "MBR \uD65C\uC131 \uBD80\uD2B8\uB85C\uB354(bootmgr/Boot)\uB97C \uBE44\uD65C\uC131\uD654(_OLD + inactive)\uD560\uAE4C\uC694? (Y/N)")
  } else {
   "Disk " + $item.DiskNumber + " [EFI -> EFI_OLD] " + (U "\uBE44\uD65C\uC131\uD654\uD560\uAE4C\uC694? (Y/N)")
  }
 } elseif ($item.State -eq "DISABLED" -and -not $disableOnly) {
  $mode = "RESTORE"
  $promptText = if ($item.BootType -eq "MBR_ACTIVE") {
   "Disk " + $item.DiskNumber + " " + (U "MBR \uBE44\uD65C\uC131 \uBD80\uD2B8\uB85C\uB354(_OLD)\uB97C \uBCF5\uAD6C(+ active)\uD560\uAE4C\uC694? (Y/N)")
  } else {
   "Disk " + $item.DiskNumber + " [EFI_OLD -> EFI] " + (U "\uBCF5\uAD6C\uD560\uAE4C\uC694? (Y/N)")
  }
 } elseif ($item.State -eq "BOTH") {
  Write-Host (" [" + (U "\uC911\uB2E8") + "] Disk " + $item.DiskNumber + " : " + (U "\uD30C\uD2F0\uC158\uC5D0 \uD65C\uC131/\uBE44\uD65C\uC131 \uBD80\uD2B8\uB85C\uB354\uAC00 \uACF5\uC874\uD569\uB2C8\uB2E4. \uC218\uB3D9 \uD655\uC778 \uD544\uC694.")) -ForegroundColor Yellow
  return "BLOCKED"
 } else {
  return "SKIPPED"
 }

 $yn = (Read-Host $promptText).Trim()
 if ($yn -notmatch "^[yY]$") {
  Write-Host (U " \uC791\uC5C5\uC744 \uCDE8\uC18C\uD588\uC2B5\uB2C8\uB2E4.") -ForegroundColor Gray
  return "CANCELLED"
 }

 $res = Invoke-BootloaderAction $item $mode
 if ($res.Success) {
  Write-Host (" [" + (U "\uC131\uACF5") + "] " + $res.Message) -ForegroundColor Green
  if ($res.Warning) { Write-Host (" [" + (U "\uACBD\uACE0") + "] " + $res.Warning) -ForegroundColor Yellow }
 } else {
  Write-Host (" [" + (U "\uC2E4\uD328") + "] " + $res.Message) -ForegroundColor Red
 }
 return [string]$res.Status
}

# Interactive Bootloader Manager (used in WinPE emergency mode or [E] menu)
function Show-BootloaderManager([bool]$isWinPE) {
 while ($true) {
  $rep = Get-InternalBootloaderReport $isWinPE
  Write-Host ("`n==================== [" + (U "\uB0B4\uC7A5 \uB514\uC2A4\uD06C \uBD80\uD2B8\uB85C\uB354 \uAD00\uB9AC (GPT EFI / MBR)") + "] ====================") -ForegroundColor Cyan
  if ($rep.UsedFallback) {
   Write-Host (U " [\uC548\uB0B4] \uD604\uC7AC \uC2DC\uC2A4\uD15C\uC5D0 Storage \uBAA8\uB4C8\uC774 \uC5C6\uC5B4 diskpart \uD638\uD658 \uBAA8\uB4DC\uB85C \uC2A4\uCE94\uD569\uB2C8\uB2E4.") -ForegroundColor Yellow
  }
  foreach ($it in $rep.Items) {
   $stText = Format-BootloaderStateText $it
   $col = Get-BootloaderStateColor $it
   $partTag = if ($it.TargetPart -gt 0) { " | " + $it.BootType + " #" + $it.TargetPart } else { "" }
   Write-Host (" - Disk " + $it.DiskNumber + " : " + $it.Model + " [" + $it.SizeGB + " GB, " + $it.PartitionStyle + $partTag + "] -> " + $stText) -ForegroundColor $col
  }
  Write-Host "------------------------------------------------------------------" -ForegroundColor DarkGray
  Write-Host (U " [\uB514\uC2A4\uD06C \uBC88\uD638] \uBD80\uD2B8\uB85C\uB354 \uBE44\uD65C\uC131\uD654/\uBCF5\uAD6C \uC804\uD658 | [R] \uC0C8\uB85C\uACE0\uCE68 | [Q/Enter] \uB3CC\uC544\uAC00\uAE30") -ForegroundColor White
  $c = (Read-Host (U "\uC120\uD0DD")).Trim()
  if ($c -match "^[rR]$") {
   continue
  } elseif ($c -match "^\d+$") {
   $target = $rep.Items | Where-Object { $_.DiskNumber -eq [int]$c } | Select-Object -First 1
   if ($target) { $null = Invoke-BootloaderToggle $target $false }
  } else {
   break
  }
 }
}
