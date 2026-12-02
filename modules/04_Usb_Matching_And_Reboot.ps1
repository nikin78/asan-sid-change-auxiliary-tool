# ==============================================================================
# Module 04: Thin Pre-SID STEP 2 Adapter over OneClick 04_Usb_Boot_Engine.ps1
#            Delegates USB inspection, 4-Tier NVRAM matching, BootMediaProfile,
#            and Verified Native NVRAM / BCD / MBR+GPT UEFI BootNext pipeline.
# ==============================================================================

function Format-NvramMatchTierLabel($entry) {
 if (-not $entry) { return "" }
 $tier = if ($entry.PSObject.Properties["MatchTier"] -and $null -ne $entry.MatchTier) { [int]$entry.MatchTier } else { 0 }
 switch ($tier) {
  1 { return (U "\uC815\uD655 \uC77C\uCE58 \u00B7 \uB4DC\uB77C\uC774\uBE0C") }
  2 { return (U "\uC815\uD655 \uC77C\uCE58 \u00B7 \uBAA8\uB378\uBA85") }
  3 { return (U "\uD30C\uD2F0\uC158 \uC77C\uCE58") }
  4 { return (U "\uBC94\uC6A9 UEFI \uD56D\uBAA9") }
  default { return [string]$entry.MatchTag }
 }
}

# Resolve which physical USB disk in $usbList owns a matched NVRAM entry
function Find-OwnerUsbDiskForNvramEntry($nvramEntry, [array]$usbList) {
 if (-not $nvramEntry -or -not $usbList -or $usbList.Count -eq 0) { return $null }
 $devStr = ([string]$nvramEntry.Device).Trim()
 $descStr = [string]$nvramEntry.Description
 if ($devStr) {
  $deviceOwners = @($usbList | Where-Object {
   $devRe = (@($_.DevicePatterns | ForEach-Object { ConvertTo-SafeDeviceRegex ([string]$_) } | Where-Object { $_ }) | Select-Object -Unique) -join "|"
   $devRe -and $devStr -match $devRe
  })
  if ($deviceOwners.Count -eq 1) { return $deviceOwners[0] }
  if ($deviceOwners.Count -gt 1 -or $devStr -match '^(partition=|unknown$)') { return $null }
 }
 if ($descStr -and $nvramEntry.IsExact) {
  $modelOwners = @($usbList | Where-Object {
   $modelRe = (@($_.ModelPatterns | Where-Object { $_ } | Select-Object -Unique | ForEach-Object { "(?<![A-Za-z0-9])(?:" + $_ + ")(?![A-Za-z0-9])" })) -join "|"
   ($modelRe -and $descStr -match $modelRe) -or ($_.Model -and $descStr -match [regex]::Escape([string]$_.Model))
  })
  if ($modelOwners.Count -eq 1) { return $modelOwners[0] }
  if ($modelOwners.Count -gt 1) { return $null }
 }
 $bootableOnly = @($usbList | Where-Object { $_.IsBootable -or $_.IsEfiReady })
 if ($bootableOnly.Count -eq 1) { return $bootableOnly[0] }
 return $null
}

# Shared snapshot collector for STEP 2 (used by both WinForms GUI and Console TUI)
function Get-PreSidStep2Snapshot($sysInfo, $preClassifiedDisks = $null, [bool]$probeHidden = $true) {
 $null = Add-SidSystemDisplayProperties $sysInfo
 $bcdRes = Invoke-NativeOem "bcdedit.exe" "/enum firmware"
 $bcdEnumOk = ($bcdRes.ExitCode -eq 0)
 $bcdOutput = @($bcdRes.Lines)
 $entries = @(if ($bcdEnumOk) { Parse-BcdFirmwareLines $bcdOutput })

 $inventory = if ($null -ne $preClassifiedDisks -and $preClassifiedDisks.PSObject.Properties["Inventory"] -and $preClassifiedDisks.Inventory) {
  $preClassifiedDisks.Inventory
 } else {
  Get-DiskInventory
 }
 $diskSplit = if ($null -ne $preClassifiedDisks) { $preClassifiedDisks } else { Get-ClassifiedDisks $false $inventory }
 $usbDisks = @($diskSplit.UsbDisks)
 $internalDisks = @($diskSplit.InternalDisks)

 $internalDrivePatterns = @()
 $internalModelPatterns = @()
 $intSkipNoiseRe = "^(?i)(SATA|NVMe|PCIe|SCSI|ATA|Gen\d|3\.2Gen\d|\d+(\.\d+)?|\d+\s*[KMGT]B|\d+G|SSD|HDD|Disk|Drive|Device)$"
 foreach ($idisk in $internalDisks) {
  if ($idisk -and $idisk.FriendlyName) {
   $iClean = (([string]$idisk.FriendlyName) -replace "(?i)\s+(SCSI|USB|SATA|NVMe|ATA)?\s*Disk\s+Device$", "").Trim()
   if ($iClean.Length -ge 4) { $internalModelPatterns += [regex]::Escape($iClean) }
   foreach ($itok in ($iClean -split "[\s_-]+")) {
    if ($itok.Length -ge 5 -and $itok -match "\d" -and ($itok -notmatch $intSkipNoiseRe)) {
     $internalModelPatterns += [regex]::Escape($itok)
    }
   }
  }
  foreach ($part in @(Get-DiskPartitionsNormalized $idisk.Number $inventory)) {
   $internalDrivePatterns += @(Get-PartitionDevicePatterns $part)
  }
 }

 $usbInfo = Get-PhysicalUsbInfo $usbDisks $internalDisks $probeHidden $inventory
 $matchedEntries = @()
 if ($usbDisks.Count -gt 0) {
  $bootOnlyUsbs = @($usbInfo.PhysicalUsbList | Where-Object { $_.IsBootable })
  $matchDrvPats = if ($bootOnlyUsbs.Count -eq 1) { $bootOnlyUsbs[0].DevicePatterns } else { $usbInfo.UsbDrivePatterns }
  $matchModPats = if ($bootOnlyUsbs.Count -eq 1) { $bootOnlyUsbs[0].ModelPatterns } else { $usbInfo.UsbStrictModelPatterns }
  $matchPrtPats = if ($bootOnlyUsbs.Count -eq 1 -and $bootOnlyUsbs[0].PSObject.Properties["PartPatterns"]) { $bootOnlyUsbs[0].PartPatterns } else { $usbInfo.UsbPartPatterns }
  $allowGenericFallback = [bool]$usbInfo.AnyEfiReadyUsb
  $matchedEntries = @(Find-MatchedUsbNvramEntries `
   $entries `
   $internalDrivePatterns `
   $matchDrvPats `
   $matchModPats `
   $matchPrtPats `
   $allowGenericFallback `
   $internalModelPatterns)

  if ($bootOnlyUsbs.Count -eq 1) {
   if (Test-PreviousDirectBootBounceBack $entries $bootOnlyUsbs[0] $matchedEntries.Count) {
    $bootOnlyUsbs[0].PreviousDirectBootSkipped = $true
   }
  }
 }

 $diag = Get-BiosDiagnostics $sysInfo $usbDisks $entries $matchedEntries.Count $bcdEnumOk $inventory
 if (-not $diag.PSObject.Properties["SecureBootSignals"]) {
  $sbSignals = @($diag.Evidence | Where-Object { [string]$_ -like "SecureBoot:*" })
  if ($sbSignals.Count -eq 0) { $sbSignals = @("SecureBoot = " + $diag.SecureBootState + " (" + $diag.SecureBootConfidence + ")") }
  Add-Member -InputObject $diag -NotePropertyName SecureBootSignals -NotePropertyValue $sbSignals -Force
 }
 $decision = Resolve-UsbBootDecision $sysInfo $diag $usbInfo $matchedEntries $usbDisks.Count

 return [PSCustomObject]@{
  BcdOutput = $bcdOutput
  BcdEntries = $entries
  UsbDisks = $usbDisks
  InternalDisks = $internalDisks
  InternalDriveLetters = $internalDrivePatterns
  InternalModelPatterns = $internalModelPatterns
  UsbInfo = $usbInfo
  MatchedEntries = $matchedEntries
  BiosDiag = $diag
  Decision = $decision
 }
}

# Delegate confirmed Step 2 boot registration directly into OneClick BootNext pipeline
# Covers: Native NVRAM -> BcdStore 0x1010000A (/addlast + read-back) -> Raw UEFI Variable (GPT & MBR)
function Invoke-SidUsbBootNextPipeline($sysInfo, $snap, $targetUsb = $null, $preferredEntry = $null) {
 if ($snap.BiosDiag.IsConfirmedBlocked -or ($snap.BiosDiag.BootMode -and -not $snap.BiosDiag.BootMode.IsUefi)) {
  return [PSCustomObject]@{ Success = $false; Method = ""; UnsafeToReboot = $false; Error = "USB_FIRMWARE_BOOT_UNAVAILABLE" }
 }
 $usbList = @($snap.UsbInfo.PhysicalUsbList)
 $selectedEntry = if ($preferredEntry.Identifier) {
  $snap.MatchedEntries | Where-Object { $_.Identifier -eq $preferredEntry.Identifier } | Select-Object -First 1
 }
 $selectedOwner = Find-OwnerUsbDiskForNvramEntry $selectedEntry $usbList
 if (-not $targetUsb) { $targetUsb = $selectedOwner }

 if ($targetUsb -and $targetUsb.DiskNumber -in @($usbList | ForEach-Object { $_.DiskNumber }) -and
     $targetUsb.DiskNumber -notin @($snap.InternalDisks | ForEach-Object { $_.Number })) {
  $diskMatches = @(if ($preferredEntry) {
   if ($selectedOwner -and $selectedOwner.DiskNumber -eq $targetUsb.DiskNumber) { $selectedEntry }
  } else {
   foreach ($me in $snap.MatchedEntries) {
    if (-not $me.Identifier) { continue }
    $owner = Find-OwnerUsbDiskForNvramEntry $me $usbList
    if ($owner -and $owner.DiskNumber -eq $targetUsb.DiskNumber) { $me }
   }
  })

  $execDecision = [PSCustomObject]@{
   Rule = 2
   Action = "DIRECT_USB_BOOT"
   TargetUsb = $targetUsb
   MatchedNvram = @($diskMatches)
  }
  $engRes = Invoke-OneClickDirectUsbBoot $sysInfo $execDecision
  if ($engRes.Registered) {
   return [PSCustomObject]@{
    Success = $true
    Method = [string]$engRes.Method
    UnsafeToReboot = $false
    Error = ""
   }
  }
  if ($engRes.UnsafeToReboot) {
   return [PSCustomObject]@{
    Success = $false
    Method = ""
    UnsafeToReboot = $true
    Error = [string]$engRes.Error
   }
  }
  # Unverified physical USB fallback: attempt hidden-ESP probe via engine Invoke-DirectUsbEfiBootSetup
  if (-not $targetUsb.CanDirectEfiBoot) {
   $allowNonFatFb = (-not ($sysInfo -and $sysInfo.HintVendor -in @("HP", "Dell", "Lenovo", "LG", "Surface")))
   $probeSet = Invoke-DirectUsbEfiBootSetup $targetUsb $allowNonFatFb
   if ($probeSet.Success) {
    return [PSCustomObject]@{
     Success = $true
     Method = "BCD"
     UnsafeToReboot = $false
     Error = ""
    }
   }
   return [PSCustomObject]@{
    Success = $false
    Method = ""
    UnsafeToReboot = [bool]$probeSet.UnsafeToReboot
    Error = [string]$probeSet.Error
   }
  }
  return [PSCustomObject]@{
   Success = $false
   Method = ""
   UnsafeToReboot = $false
   Error = [string]$engRes.Error
  }
 }

 return [PSCustomObject]@{
  Success = $false
  Method = ""
  UnsafeToReboot = $false
  Error = "NO_BOOT_TARGET"
 }
}

function Invoke-PreSidUsbBootStep($sysInfo, [bool]$step1Bypassed) {
 $gate1Ignored = $false

 while ($true) {
  Clear-Host
  Write-Host "==================================================================" -ForegroundColor Cyan
  Write-Host (U " [\uC0AC\uC804 \uC791\uC5C5 - STEP 2/2] BIOS \uCC28\uB2E8 \uC694\uC18C \uC810\uAC80 \uBC0F USB \uBD80\uD305 (OneClick Engine v") -NoNewline -ForegroundColor Cyan
  Write-Host ($script:OneClickEngineVersion + ")") -ForegroundColor Cyan
  Write-Host ("   System : [" + $sysInfo.Vendor + "] (" + $sysInfo.ModelName + ")") -ForegroundColor DarkCyan
  Write-Host "==================================================================" -ForegroundColor Cyan

  $snap = Get-PreSidStep2Snapshot $sysInfo
  $bcdOutput = $snap.BcdOutput
  $usbDisks = $snap.UsbDisks
  $usbInfo = $snap.UsbInfo
  $matchedEntries = $snap.MatchedEntries
  $diag = $snap.BiosDiag
  $decision = $snap.Decision

  Show-BiosStatusDashboard $diag $step1Bypassed

  if (-not $gate1Ignored) {
   $isVty = ($null -ne $usbInfo.PSObject.Properties["IsVentoy"] -and [bool]$usbInfo.IsVentoy)
   $hasDirBoot = ($null -ne $usbInfo.PSObject.Properties["AnyDirectBootUsb"] -and [bool]$usbInfo.AnyDirectBootUsb)
   $g1 = Invoke-Gate1Check $diag $bcdOutput $matchedEntries.Count $isVty $hasDirBoot $decision
   if ($g1 -eq "RETURN_MAIN") { return }
   $gate1Ignored = $true
  }

  if ($usbDisks.Count -eq 0) {
   Write-Host (U "`n[\uC624\uB958] \uD604\uC7AC \uBB3C\uB9AC\uC801\uC73C\uB85C \uC5F0\uACB0\uB41C \uC678\uC7A5 USB \uC800\uC7A5\uC7A5\uCE58\uAC00 \uC5C6\uC2B5\uB2C8\uB2E4.") -ForegroundColor Red
   Write-Host (U "(\uB0B4\uC7A5 SSD/HDD \uBC0F NVRAM \uACFC\uAC70 \uC720\uB839 \uAE30\uB85D\uC740 \uC790\uB3D9 \uC81C\uC678\uB429\uB2C8\uB2E4.)") -ForegroundColor Gray
   $rescanNow = $false
   while ($true) {
    Write-Host (U "`n[R] \uB2E4\uC2DC \uC2A4\uCE94 | [B] BIOS \uC124\uC815 | [E] \uB0B4\uC7A5 \uBD80\uD2B8\uB85C\uB354 \uAD00\uB9AC | [D] NVRAM \uC6D0\uBCF8 | [L] \uB514\uC2A4\uD06C \uC9C4\uB2E8 | [M/Enter] \uBA54\uC778 \uBA54\uB274") -ForegroundColor DarkGray
    $noUsbChoice = (Read-Host (U "\uC120\uD0DD")).Trim()
    if ($noUsbChoice -match "^[rR]$") { $rescanNow = $true; break }
    elseif ($noUsbChoice -match "^[bB]$") { $null = Invoke-SafeReboot "/r /fw /f /t 0" "BIOS Setup" }
    elseif ($noUsbChoice -match "^[eE]$") { Show-BootloaderManager $false }
    elseif ($noUsbChoice -match "^[dD]$") { Show-BcdDebug $bcdOutput }
    elseif ($noUsbChoice -match "^[lL]$") { Show-DiskDebug }
    elseif ($noUsbChoice -eq "" -or $noUsbChoice -match "^[mMqQ]$") { return }
   }
   if ($rescanNow) { continue }
   return
  }

  Write-Host (U "`n[STEP 2-1] \uD604\uC7AC \uC5F0\uACB0\uB41C \uBB3C\uB9AC USB \uB514\uC2A4\uD06C \uBAA9\uB85D:") -ForegroundColor Cyan
  foreach ($u in $usbInfo.PhysicalUsbList) {
   $profLbl = Format-UsbBootMediaProfileLabel $u
   $efiTag = if ($u.IsEfiReady) { U "UEFI \uBD80\uD305 \uAC00\uB2A5" } else { U "EFI \uD30C\uD2F0\uC158 \uBBF8\uD655\uC778" }
   $selfTag = if ($u.PSObject.Properties["IsSelfHostUsb"] -and $u.IsSelfHostUsb) { " [" + (U "\uD604\uC7AC \uC2E4\uD589 \uC911\uC778 USB") + "]" } else { "" }
   $roTag = if ($u.IsReadOnly) { " [" + (U "\uC77D\uAE30 \uC804\uC6A9") + "]" } else { "" }
   $lblName = if ($u.PSObject.Properties["DisplayLabel"] -and $u.DisplayLabel) { $u.DisplayLabel } else { $u.Model }
   Write-Host (" - Disk " + $u.DiskNumber + " : " + $lblName + " [" + $u.SizeGB + "]" + $selfTag + $roTag + " | " + $u.Partitions + " -> (" + $profLbl + " / " + $efiTag + ")") -ForegroundColor White
  }

  if ($matchedEntries.Count -eq 0) {
   $directTargetUsb = $usbInfo.PhysicalUsbList | Where-Object { $_.IsEfiReady } | Select-Object -First 1
   $isNonBootUsb = (-not [bool]$usbInfo.AnyEfiReadyUsb)
   $rescanNow = $false
   while ($true) {
    Write-Host "`n==================================================================" -ForegroundColor Yellow
    if ($directTargetUsb -and -not $diag.IsConfirmedBlocked) {
     $dLbl = if ($directTargetUsb.DisplayLabel) { $directTargetUsb.DisplayLabel } else { $directTargetUsb.Model }
     $dProf = Format-UsbBootMediaProfileLabel $directTargetUsb
     $dPathInfo = if ($directTargetUsb.BestEfiRelPath) { $directTargetUsb.BestBootPartDisplay + $directTargetUsb.BestEfiRelPath } else { $directTargetUsb.BestBootPartDisplay }
     Write-Host ((U " [\uC900\uBE44 \uC644\uB8CC] ") + $dProf + (U " USB\uC758 EFI \uBD80\uD305 \uC601\uC5ED\uC744 \uD655\uC778\uD588\uC2B5\uB2C8\uB2E4 (OneClick BootNext \uC9C0\uC6D0).")) -ForegroundColor Green
     Write-Host (" - Disk " + $directTargetUsb.DiskNumber + " : " + $dLbl + " [" + $dProf + "] | EFI: " + $dPathInfo) -ForegroundColor Cyan
     Write-Host ""
     Write-Host (U " [Enter \uB610\uB294 1] \uC704 USB\uB85C \uBC14\uB85C 1\uD68C\uC131 \uC7AC\uBD80\uD305 (\uAD8C\uC7A5 - OneClick BootNext)") -ForegroundColor Green
     Write-Host (U " [O] Windows \uACE0\uAE09 \uBD80\uD305(\uC7A5\uCE58 \uC0AC\uC6A9) \uD654\uBA74\uC73C\uB85C \uC7AC\uBD80\uD305") -ForegroundColor White
     Write-Host (U " [B] BIOS \uD38C\uC6E8\uC5B4 \uC124\uC815\uC73C\uB85C \uC7AC\uBD80\uD305") -ForegroundColor Cyan
    } elseif ($isNonBootUsb) {
     Write-Host (U " [\uC8FC\uC758] \uC5F0\uACB0\uB41C USB\uC5D0\uC11C UEFI \uBD80\uD305 \uD30C\uC77C\uC774 \uD655\uC778\uB418\uC9C0 \uC54A\uC558\uC2B5\uB2C8\uB2E4.") -ForegroundColor Yellow
     Write-Host (U " - \uC228\uAE40 \uD30C\uD2F0\uC158 \uD0D0\uC0C9 \uBD80\uD305\uC740 [1], Windows \uACE0\uAE09 \uBD80\uD305\uC740 [O]\uB97C \uC120\uD0DD\uD558\uC138\uC694.") -ForegroundColor Gray
     Write-Host ""
     Write-Host (U " [1] \uC228\uAE40 EFI \uD30C\uD2F0\uC158 \uD0D0\uC0C9 \uBC0F \uC9C1\uC811 \uBD80\uD305 \uC2DC\uB3C4") -ForegroundColor Green
     Write-Host (U " [O] Windows \uACE0\uAE09 \uBD80\uD305(\uC7A5\uCE58 \uC0AC\uC6A9) \uD654\uBA74\uC73C\uB85C \uC7AC\uBD80\uD305") -ForegroundColor Green
     Write-Host (U " [B] BIOS \uD38C\uC6E8\uC5B4 \uC124\uC815\uC73C\uB85C \uC7AC\uBD80\uD305") -ForegroundColor Cyan
    } else {
     Write-Host (U " [\uACBD\uACE0] BIOS\uC5D0\uC11C USB \uBD80\uD305\uC774 \uCC28\uB2E8\uB418\uC5C8\uAC70\uB098 NVRAM \uBAA9\uB85D\uC5D0 \uC5C6\uC2B5\uB2C8\uB2E4.") -ForegroundColor Red
     Write-Host (" - " + $diag.BiosHint) -ForegroundColor Yellow
     Write-Host ""
     Write-Host (U " [Enter \uB610\uB294 B] \uC989\uC2DC BIOS \uD38C\uC6E8\uC5B4 \uC124\uC815\uC73C\uB85C \uC7AC\uBD80\uD305 (\uAD8C\uC7A5)") -ForegroundColor Cyan
     Write-Host (U " [O] Windows \uACE0\uAE09 \uBD80\uD305(\uC7A5\uCE58 \uC0AC\uC6A9) \uD654\uBA74\uC73C\uB85C \uC7AC\uBD80\uD305") -ForegroundColor Green
    }
    Write-Host (U " [R] \uB2E4\uC2DC \uC2A4\uCE94 | [E] \uB0B4\uC7A5 \uBD80\uD2B8\uB85C\uB354 \uAD00\uB9AC | [D] NVRAM \uC6D0\uBCF8 | [L] \uB514\uC2A4\uD06C \uC9C4\uB2E8 | [M] \uBA54\uC778 \uBA54\uB274") -ForegroundColor Gray
    Write-Host "------------------------------------------------------------------" -ForegroundColor DarkGray

    $defaultHint = if ($directTargetUsb -and -not $diag.IsConfirmedBlocked) { U "Enter=USB \uC9C1\uC811 \uBD80\uD305" } elseif ($isNonBootUsb) { "O/1/B" } else { U "Enter=BIOS \uC9C4\uC785" }
    $fbChoice = (Read-Host ((U "\uC791\uC5C5\uC744 \uC120\uD0DD\uD558\uC138\uC694 (") + $defaultHint + ")")).Trim()

    if ($fbChoice -match "^[rR]$") { $rescanNow = $true; break }
    elseif ($fbChoice -match "^[eE]$") { Show-BootloaderManager $false; continue }
    elseif ($fbChoice -match "^[dD]$") { Show-BcdDebug $bcdOutput; continue }
    elseif ($fbChoice -match "^[lL]$") { Show-DiskDebug; continue }
    elseif (($fbChoice -eq "1") -or ($fbChoice -eq "" -and $directTargetUsb -and -not $diag.IsConfirmedBlocked)) {
     $candUsb = if ($directTargetUsb) { $directTargetUsb } else { $usbInfo.PhysicalUsbList[0] }
     $pipeRes = Invoke-SidUsbBootNextPipeline $sysInfo $snap $candUsb $null
     if ($pipeRes.Success) {
      Write-Host ("`n-> [" + $candUsb.Model + " | " + $pipeRes.Method + (U "] 1\uD68C\uC131 USB \uBD80\uD305 \uB4F1\uB85D \uC644\uB8CC! \uC989\uC2DC \uC7AC\uBD80\uD305\uD569\uB2C8\uB2E4...")) -ForegroundColor Cyan
      $null = Invoke-SafeReboot "/r /f /t 0" "USB Direct Boot"
      return
     } elseif ($pipeRes.UnsafeToReboot) {
      Write-Host ((U "`n[\uC911\uB2E8] \uD38C\uC6E8\uC5B4 \uBD80\uD305 \uBCC0\uC218 \uAC80\uC99D \uC2E4\uD328\uB85C \uC790\uB3D9 \uC7AC\uBD80\uD305\uC744 \uCC28\uB2E8\uD588\uC2B5\uB2C8\uB2E4: ") + $pipeRes.Error) -ForegroundColor Red
      Read-Host (U "\uBA54\uB274\uB85C \uB3CC\uC544\uAC00\uB824\uBA74 Enter\uB97C \uB204\uB974\uC138\uC694") | Out-Null
      return
     } else {
      Write-Host ((U "`n[\uC548\uB0B4] EFI \uC9C1\uC811 \uBD80\uD305 \uB4F1\uB85D \uC2E4\uD328: ") + $pipeRes.Error) -ForegroundColor Yellow
      $goAdv = (Read-Host (U "Windows \uACE0\uAE09 \uBD80\uD305(\uC7A5\uCE58 \uC0AC\uC6A9)\uC73C\uB85C \uC7AC\uBD80\uD305\uD560\uAE4C\uC694? (Y/N)")).Trim()
      if ($goAdv -match "^[yY]$") { $null = Invoke-SafeReboot "/r /o /f /t 0" "Advanced Boot"; return }
     }
    } elseif ($fbChoice -eq "" -and -not $isNonBootUsb) {
     $null = Invoke-SafeReboot "/r /fw /f /t 0" "BIOS Setup"
    } elseif ($fbChoice -match "^[oO]$") { $null = Invoke-SafeReboot "/r /o /f /t 0" "Advanced Boot" }
    elseif ($fbChoice -match "^[bB]$") { $null = Invoke-SafeReboot "/r /fw /f /t 0" "BIOS Setup" }
    elseif ($fbChoice -match "^[mMqQ]$") { return }
   }
   if ($rescanNow) { continue }
   return
  }

  $selectedTarget = $null
  $rescanNow = $false
  while ($true) {
   Write-Host "`n==================================================================" -ForegroundColor Cyan
   Write-Host (U "[STEP 2-2] \uBD80\uD305 \uAC00\uB2A5\uD55C UEFI USB \uD56D\uBAA9\uC774 \uD655\uC778\uB418\uC5C8\uC2B5\uB2C8\uB2E4:") -ForegroundColor Green
   for ($i = 0; $i -lt $matchedEntries.Count; $i++) {
    $devInfo = if ($matchedEntries[$i].Device) { $matchedEntries[$i].Device } else { "UEFI NVRAM" }
    $tagColor = if ($matchedEntries[$i].IsExact) { "Green" } else { "Yellow" }
    $tierLbl = Format-NvramMatchTierLabel $matchedEntries[$i]
    $ownerU = Find-OwnerUsbDiskForNvramEntry $matchedEntries[$i] $usbInfo.PhysicalUsbList
    $profPrefix = if ($ownerU) { "[" + (Format-UsbBootMediaProfileLabel $ownerU) + "] " } else { "" }
    Write-Host (" [" + ($i + 1) + "] " + $profPrefix + "[" + $tierLbl + "] " + $matchedEntries[$i].Description) -ForegroundColor $tagColor
    Write-Host ("     -> Device: " + $devInfo + " | GUID: " + $matchedEntries[$i].Identifier) -ForegroundColor DarkGray
   }

   Write-Host "`n------------------------------------------------------------------" -ForegroundColor DarkGray
   if ($matchedEntries.Count -eq 1) {
    Write-Host (U " [Enter \uB610\uB294 1] \uC704 [1]\uBC88 USB \uB514\uC2A4\uD06C\uAC00 \uB9DE\uC73C\uBA74 \uC989\uC2DC \uC7AC\uBD80\uD305") -ForegroundColor Green
   } else {
    Write-Host (" [1~" + $matchedEntries.Count + (U "] \uBD80\uD305\uD560 USB \uBC88\uD638 \uC785\uB825 \uD6C4 \uC989\uC2DC \uC7AC\uBD80\uD305")) -ForegroundColor Green
   }
   Write-Host (U " [O] Windows \uACE0\uAE09 \uBD80\uD305(\uC7A5\uCE58 \uC0AC\uC6A9) \uBA54\uB274\uB85C \uC7AC\uBD80\uD305")
   Write-Host (U " [B] BIOS \uD38C\uC6E8\uC5B4 \uC124\uC815\uC73C\uB85C \uC7AC\uBD80\uD305")
   Write-Host (U " [R] \uB2E4\uC2DC \uC2A4\uCE94 | [E] \uB0B4\uC7A5 \uBD80\uD2B8\uB85C\uB354 \uAD00\uB9AC | [D] NVRAM \uC6D0\uBCF8 | [L] \uB514\uC2A4\uD06C \uC9C4\uB2E8") -ForegroundColor DarkCyan
   Write-Host (U " [M] \uBA54\uC778 \uBA54\uB274\uB85C \uB3CC\uC544\uAC00\uAE30") -ForegroundColor Gray
   Write-Host "------------------------------------------------------------------" -ForegroundColor DarkGray

   $choice = (Read-Host (U "\uC2E4\uD589\uD560 \uC791\uC5C5\uC744 \uC120\uD0DD\uD558\uC138\uC694")).Trim()

   if ($choice -match "^[rR]$") { $rescanNow = $true; break }
   elseif ($choice -match "^[eE]$") { Show-BootloaderManager $false; continue }
   elseif ($choice -match "^[dD]$") { Show-BcdDebug $bcdOutput; continue }
   elseif ($choice -match "^[lL]$") { Show-DiskDebug; continue }
   elseif ($choice -eq "" -and $matchedEntries.Count -eq 1) { $selectedTarget = $matchedEntries[0]; break }
   elseif ($choice -match "^\d+$" -and [int]$choice -ge 1 -and [int]$choice -le $matchedEntries.Count) { $selectedTarget = $matchedEntries[[int]$choice - 1]; break }
   elseif ($choice -match "^[oO]$") { $null = Invoke-SafeReboot "/r /o /f /t 0" "Advanced Boot" }
   elseif ($choice -match "^[bB]$") { $null = Invoke-SafeReboot "/r /fw /f /t 0" "BIOS Setup" }
   elseif ($choice -match "^[mMqQ]$") { return }
  }

  if ($rescanNow) { continue }
  if (-not $selectedTarget) { return }

  $ownerDisk = Find-OwnerUsbDiskForNvramEntry $selectedTarget $usbInfo.PhysicalUsbList
  $pipeRes2 = Invoke-SidUsbBootNextPipeline $sysInfo $snap $ownerDisk $selectedTarget
  if ($pipeRes2.Success) {
   Write-Host ("`n-> [" + $selectedTarget.Description + " | " + $pipeRes2.Method + (U "] \uBD80\uD305 \uC21C\uC11C \uC9C0\uC815 \uC644\uB8CC! \uC989\uC2DC \uC7AC\uBD80\uD305\uD569\uB2C8\uB2E4...")) -ForegroundColor Cyan
   $null = Invoke-SafeReboot "/r /f /t 0" "USB One-Time Boot"
   return
  } elseif ($pipeRes2.UnsafeToReboot) {
   Write-Host ((U "`n[\uC911\uB2E8] \uD38C\uC6E8\uC5B4 \uBD80\uD305 \uBCC0\uC218 \uAC80\uC99D \uC2E4\uD328\uB85C \uC790\uB3D9 \uC7AC\uBD80\uD305\uC744 \uCC28\uB2E8\uD588\uC2B5\uB2C8\uB2E4: ") + $pipeRes2.Error) -ForegroundColor Red
   Read-Host (U "\uBA54\uB274\uB85C \uB3CC\uC544\uAC00\uB824\uBA74 Enter\uB97C \uB204\uB974\uC138\uC694") | Out-Null
   return
  } else {
   Write-Host (U "`n[\uC624\uB958] 1\uD68C\uC131 USB \uBD80\uD305 \uB4F1\uB85D \uC2E4\uD328!") -ForegroundColor Red
   Write-Host ((U "\uC0C1\uC138 \uCD9C\uB825: ") + $pipeRes2.Error) -ForegroundColor Yellow
   Write-Host (U "[O] Windows \uC7A5\uCE58 \uC0AC\uC6A9 \uD654\uBA74\uC73C\uB85C \uC7AC\uBD80\uD305 | [Enter/M] \uBA54\uC778 \uBA54\uB274\uB85C \uB3CC\uC544\uAC00\uAE30") -ForegroundColor Cyan
   $errChoice = (Read-Host (U "\uC120\uD0DD")).Trim()
   if ($errChoice -match "^[oO]$") {
    $null = Invoke-SafeReboot "/r /o /f /t 0" "Advanced Boot"
   }
   return
  }
 }
}
