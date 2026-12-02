# ==============================================================================
# Module 03: SID-Specific Display Helpers, Cross-Check Report Formatter
#            & Contextual Pre-SID Guidance (Thin Adapter over OneClick 03)
# ==============================================================================

# Attach OsSummary & DisplayVendor onto OneClick Get-SystemInfo result for GUI/meta header
function Add-SidSystemDisplayProperties($sysInfo) {
 if (-not $sysInfo) { return $null }
 if ($sysInfo.AssetCode -eq "S8" -and $sysInfo.ModelName -eq "Samsung Desktop (S8)") {
  $sysInfo.ModelName = "Samsung DB400T8A (S8)"
 }
 if (-not $sysInfo.PSObject.Properties["OsSummary"] -or [string]::IsNullOrWhiteSpace([string]$sysInfo.OsSummary)) {
  $osSummary = "Windows"
  try {
   $ntKey = Get-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion" -ErrorAction Stop
   $prodName = ([string]$ntKey.ProductName -replace "^Microsoft\s+", "").Trim()
   $buildNum = 0
   if ($ntKey.CurrentBuildNumber -and ([string]$ntKey.CurrentBuildNumber) -match '^\d+$') {
    $buildNum = [int]$ntKey.CurrentBuildNumber
   }
   if ($buildNum -ge 22000 -and $prodName -match "^Windows 10\b") {
    $prodName = ($prodName -replace "^Windows 10\b", "Windows 11")
   }
   $dv = if ($ntKey.PSObject.Properties["DisplayVersion"] -and $ntKey.DisplayVersion) { ([string]$ntKey.DisplayVersion).Trim() } else { "" }
   if ($prodName) {
    $osSummary = if ($dv) { $prodName + " " + $dv } else { $prodName }
   }
  } catch {}
  Add-Member -InputObject $sysInfo -NotePropertyName OsSummary -NotePropertyValue $osSummary -Force
 }

 if (-not $sysInfo.PSObject.Properties["DisplayVendor"]) {
  $ven = [string]$sysInfo.Vendor
  $hintVen = if ($sysInfo.PSObject.Properties["HintVendor"]) { [string]$sysInfo.HintVendor } else { $ven }
  $modName = [string]$sysInfo.ModelName
  $displayVendor = if ($ven -and $ven -ne "Standard") {
   if ($modName -match ("^(?i)" + [regex]::Escape($ven) + "\b")) { "" } else { $ven }
  } elseif ($hintVen -and $hintVen -ne "Standard") {
   if ($modName -match ("^(?i)" + [regex]::Escape($hintVen) + "\b")) { "" } else { $hintVen }
  } else { "" }
  Add-Member -InputObject $sysInfo -NotePropertyName DisplayVendor -NotePropertyValue $displayVendor -Force
 }
 return $sysInfo
}

# Keep SID's vendor Secure Boot cross-check while using the engine's API and registry verdict.
function Resolve-SidSecureBootCrossCheck([string]$apiSignal, [string]$regSignal, [string]$wmiSignal, [bool]$isLegacyMode = $false) {
 $result = Resolve-SecureBootCrossCheck $apiSignal $regSignal $isLegacyMode
 if ($wmiSignal -notin @("On", "Off")) { return $result }

 $result.Signals += "Vendor WMI SecureBoot = $wmiSignal"
 if ($result.State -eq "Conflict" -or ($result.State -in @("On", "Off") -and $result.State -ne $wmiSignal)) {
  $result.State = "Conflict"
  $result.Confidence = "Conflict"
 } else {
  $result.Confidence = if ($result.State -eq $wmiSignal -and $result.Confidence -ne "LegacyNotSupported") { "CrossConfirmed" } else { "SingleSource" }
  $result.State = $wmiSignal
 }
 $result.IsOnOrRisk = $result.State -in @("On", "Conflict")
 return $result
}

function Add-SidBiosDiagnosticSignals($diag, $sysInfo) {
 $apiSignal = "Unavailable"
 $regSignal = "Unavailable"
 $vendorRows = @(foreach ($line in $diag.Evidence) {
  if ($line -match '^SecureBoot: Confirm-SecureBootUEFI = (.+)$') { $apiSignal = $matches[1] }
  elseif ($line -match '^SecureBoot: Registry UEFISecureBootEnabled = (.+)$') { $regSignal = $matches[1] }
  elseif ($line -match '^(?:HP Secure Boot(?: \(Compound\))?|HP Legacy Support|Dell SecureBoot|Lenovo SecureBoot): (.+?) = (.+)$') {
   $name = $matches[1]
   $value = $matches[2]
   [PSCustomObject]@{ Name = $name; CurrentValue = $value; CurrentSetting = "$name,$value" }
  }
 })
 # Reuse the engine's OEM parsers on the settings already captured in the report.
 $oem = if ($vendorRows.Count) {
  if ($sysInfo.Vendor -eq "HP") { Resolve-HpBiosDiagnostics $vendorRows }
  elseif ($sysInfo.Vendor -eq "Dell") { Resolve-DellBiosDiagnostics $vendorRows }
  elseif ($sysInfo.HintVendor -eq "Lenovo") { Resolve-LenovoBiosDiagnostics $vendorRows }
 }
 $secure = Resolve-SidSecureBootCrossCheck $apiSignal $regSignal $oem.SecureBootWmi ($diag.BootMode.Mode -eq "Legacy")
 $diag.SecureBootState = $secure.State
 $diag.SecureBootConfidence = $secure.Confidence
 $diag.SecureBoot = $secure.IsOnOrRisk
 $diag.HasSignalConflict = $diag.HasSignalConflict -or $secure.State -eq "Conflict"
 $signals = @($secure.Signals)
 if ($diag.BootMode.IsUefi) {
  try {
   $dg = Get-CimInstance -Namespace "root\Microsoft\Windows\DeviceGuard" -ClassName "Win32_DeviceGuard" -ErrorAction Stop | Select-Object -First 1
   if ($dg.AvailableSecurityProperties) {
    $signals += "Win32_DeviceGuard Secure Boot available = " + ($dg.AvailableSecurityProperties -contains 2)
   }
  } catch {}
 }
 Add-Member -InputObject $diag -NotePropertyName SecureBootSignals -NotePropertyValue $signals -Force
 $diag.Evidence = @($diag.Evidence | Where-Object { $_ -notlike "SecureBoot:*" }) + @($signals | ForEach-Object { "SecureBoot: " + $_ })
 try {
  $fastStartup = (Get-ItemProperty -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power" -Name HiberbootEnabled -ErrorAction Stop).HiberbootEnabled -eq 1
  $diag.Evidence += "Windows Fast Startup (HiberbootEnabled) = $fastStartup"
 } catch {}
}

# Concise Korean/English boot media type label from OneClick BootMediaProfile
function Format-UsbBootMediaProfileLabel($usbItem) {
 if (-not $usbItem) { return (U "\uBD80\uD305 \uB300\uC0C1") }
 $prof = if ($usbItem.PSObject.Properties["BootMediaProfile"] -and $usbItem.BootMediaProfile) { [string]$usbItem.BootMediaProfile } else { "" }
 switch ($prof) {
  "Ventoy"             { return "Ventoy" }
  "StandardWinPE"      { return "WinPE" }
  "RufusUefiNtfs"      { return "Rufus" }
  "LinuxLiveOrGrub"    { return "Linux" }
  "WindowsToGo"        { return "Windows To Go" }
  "MultiOsBootManager" { return (U "\uBA40\uD2F0 \uBD80\uD305") }
  "LegacyMbrOnly"      { return (U "\uB808\uAC70\uC2DC MBR") }
  default {
   if ($usbItem.PSObject.Properties["IsVentoy"] -and [bool]$usbItem.IsVentoy) { return "Ventoy" }
   if ($usbItem.PSObject.Properties["IsUefiNtfs"] -and [bool]$usbItem.IsUefiNtfs) { return "Rufus" }
   if ($usbItem.PSObject.Properties["IsEfiReady"] -and [bool]$usbItem.IsEfiReady) { return "WinPE" }
   return (U "\uC678\uC7A5 USB")
  }
 }
}

# Format human-readable full BIOS Cross-Check report (for GUI Diagnostic Popup & Clipboard)
function Format-BiosCrossCheckReport($sysInfo, $diag, $usbInfo, [array]$matchedEntries) {
 $null = Add-SidSystemDisplayProperties $sysInfo
 $sb = New-Object System.Text.StringBuilder
 [void]$sb.AppendLine("==================================================================")
 [void]$sb.AppendLine((U " [BIOS \uAD50\uCC28 \uAC80\uC99D \uC0C1\uC138 \uBCF4\uACE0\uC11C]"))
 [void]$sb.AppendLine("==================================================================")
 [void]$sb.AppendLine(("Tool Version : v" + $script:ToolVersion + " (build " + $script:BuildDate + " / " + $script:BuildCommit + ")"))
 [void]$sb.AppendLine(("Engine       : OneClick Engine v" + $script:OneClickEngineVersion))
 $codeSuffix = if ($sysInfo.PSObject.Properties["AssetCode"] -and $sysInfo.AssetCode) { " (Code: " + $sysInfo.AssetCode + ")" } else { "" }
 $venTag = if ($sysInfo.Vendor -ne "Standard") { $sysInfo.Vendor } elseif ($sysInfo.PSObject.Properties["HintVendor"] -and $sysInfo.HintVendor) { $sysInfo.HintVendor } else { "Standard" }
 [void]$sb.AppendLine(("System       : [" + $venTag + "] " + $sysInfo.ModelName + $codeSuffix))
 if ($sysInfo.PSObject.Properties["CpuName"] -and $sysInfo.CpuName) { [void]$sb.AppendLine(("CPU          : " + $sysInfo.CpuName)) }
 [void]$sb.AppendLine(("Raw Vendor   : " + $sysInfo.RawVendor))
 if ($sysInfo.BiosVersion) { [void]$sb.AppendLine(("BIOS Version : " + $sysInfo.BiosVersion)) }
 [void]$sb.AppendLine(("Boot Mode    : " + $diag.BootMode.Mode + " (" + $diag.BootMode.Confidence + ")"))
 [void]$sb.AppendLine(("Secure Boot  : " + $diag.SecureBootState + " (" + $diag.SecureBootConfidence + ")"))
 [void]$sb.AppendLine(("USB Boot     : " + $diag.UsbBootState + " (" + $diag.UsbBootConfidence + ") - " + $diag.UsbBootDetail))
 if ($diag.FastBootWarn) { [void]$sb.AppendLine(("Fast Boot    : WARNING - " + $diag.FastBootDetail)) }
 if ($diag.PortWarn) { [void]$sb.AppendLine(("USB Ports    : WARNING - " + $diag.PortDetail)) }
 [void]$sb.AppendLine(("BIOS Hint    : " + $diag.BiosHint))
 [void]$sb.AppendLine("")
 [void]$sb.AppendLine((U "--- [\uC218\uC9D1\uB41C \uAD50\uCC28 \uAC80\uC99D \uC2E0\uD638 (Raw Evidence)] ---"))
 foreach ($ev in $diag.Evidence) {
  [void]$sb.AppendLine((" * " + $ev))
 }
 [void]$sb.AppendLine("")
 [void]$sb.AppendLine((U "--- [\uBB3C\uB9AC USB \uBC0F NVRAM \uB9E4\uCE6D \uC694\uC57D] ---"))
 if ($usbInfo -and $usbInfo.PhysicalUsbList.Count -gt 0) {
  foreach ($u in $usbInfo.PhysicalUsbList) {
   $ro = if ($u.IsReadOnly) { " [ReadOnly]" } else { "" }
   $sh = if ($u.PSObject.Properties["IsSelfHostUsb"] -and $u.IsSelfHostUsb) { " [SelfHost]" } else { "" }
   $profTag = if ($u.PSObject.Properties["BootMediaProfile"] -and $u.BootMediaProfile) { " | Profile=" + $u.BootMediaProfile } else { "" }
   $dEfi = if ($u.PSObject.Properties["BestEfiRelPath"] -and $u.BestEfiRelPath) { " | DirectEFI=" + $u.BestBootPartDisplay + $u.BestEfiRelPath } else { "" }
   $lbl = if ($u.PSObject.Properties["DisplayLabel"] -and $u.DisplayLabel) { $u.DisplayLabel } else { $u.Model }
   [void]$sb.AppendLine((" * Disk " + $u.DiskNumber + ": " + $lbl + " [" + $u.SizeGB + "]" + $sh + $ro + $profTag + " | " + $u.Partitions + " | Ready=" + $u.IsEfiReady + $dEfi))
  }
 } else {
  [void]$sb.AppendLine(" * (No physical USB disk connected)")
 }
 if ($matchedEntries -and $matchedEntries.Count -gt 0) {
  foreach ($m in $matchedEntries) {
   [void]$sb.AppendLine((" -> MATCH [" + $m.MatchTag + "] " + $m.Description + " | Device=" + $m.Device + " | GUID=" + $m.Identifier))
  }
 } else {
  [void]$sb.AppendLine(" -> (0 NVRAM USB matches)")
 }
 return $sb.ToString()
}

# Contextual UX Guidance Engine for Pre-SID (plain commercial Korean, zero brackets/parentheses/jargon)
function Get-PreSidGuidance($sysInfo, $efiRep, $diag, $usbInfo, [array]$matchedEntries, [bool]$step1Bypassed, $decision = $null) {
 if ($diag -and -not $diag.BootMode.IsUefi) {
  return [PSCustomObject]@{
   Level = "Error"
   Title = U "\uB808\uAC70\uC2DC \uBD80\uD305 \uBC29\uC2DD\uC774\uB77C \uC790\uB3D9 USB \uC7AC\uBD80\uD305\uC744 \uC9C0\uC6D0\uD558\uC9C0 \uC54A\uC2B5\uB2C8\uB2E4"
   Message = U "\uC7AC\uBD80\uD305\uD560 \uB54C \uC81C\uC870\uC0AC \uBD80\uD305 \uBA54\uB274 \uB2E8\uCD95\uD0A4\uB85C WinPE USB\uB97C \uC9C1\uC811 \uC120\uD0DD\uD574 \uC8FC\uC138\uC694. \uC0AC\uD6C4 \uD504\uB9B0\uD130 \uBCF5\uAD6C \uD0ED\uC740 \uC774 PC\uC5D0\uC11C\uB3C4 \uC815\uC0C1 \uC0AC\uC6A9\uD560 \uC218 \uC788\uC2B5\uB2C8\uB2E4."
   RecommendedAction = "LEGACY_INFO"
  }
 }
 if ($efiRep -and $efiRep.HasBlockingRisk -and -not $step1Bypassed) {
  if ($efiRep.SplitBoot) {
   return [PSCustomObject]@{
    Level = "Error"
    Title = U "Windows\uC640 \uBD80\uD305 \uD30C\uD2F0\uC158\uC774 \uC11C\uB85C \uB2E4\uB978 \uB514\uC2A4\uD06C\uC5D0 \uB098\uB258\uC5B4 \uC788\uC2B5\uB2C8\uB2E4"
    Message = ((U "Disk ") + $efiRep.BootDisk + (U "\uACFC Disk ") + $efiRep.SysDisk + (U "\uC5D0 \uBD80\uD305 \uAD6C\uC131\uC774 \uBD84\uB9AC\uB418\uC5B4 \uC790\uB3D9 \uC815\uB9AC\uB97C \uC911\uB2E8\uD588\uC2B5\uB2C8\uB2E4. \uB514\uC2A4\uD06C \uAD6C\uC131\uC744 \uBA3C\uC800 \uD655\uC778\uD574 \uC8FC\uC138\uC694."))
    RecommendedAction = "STEP1_SPLIT"
   }
  }
  $cList = ($efiRep.ConflictItems | ForEach-Object { "Disk " + $_.DiskNumber }) -join ", "
  if ($efiRep.ActionableConflictItems.Count -gt 0) {
   return [PSCustomObject]@{
    Level = "Error"
    Title = U "\uBA3C\uC800 \uBCF4\uC870 \uB514\uC2A4\uD06C\uC758 \uC794\uC874 \uBD80\uD2B8\uB85C\uB354\uB97C \uC815\uB9AC\uD574 \uC8FC\uC138\uC694"
    Message = ($cList + (U "\uC5D0 \uC774\uC804 \uBD80\uD2B8\uB85C\uB354\uAC00 \uB0A8\uC544 \uC788\uC2B5\uB2C8\uB2E4. SID \uBCC0\uACBD \uD6C4 \uBD80\uD305 \uC624\uB958\uB97C \uB9C9\uAE30 \uC704\uD574 1\uB2E8\uACC4\uC758 \uC794\uC874 \uBD80\uD2B8\uB85C\uB354 \uC815\uB9AC\uB97C \uBA3C\uC800 \uC2E4\uD589\uD574 \uC8FC\uC138\uC694."))
    RecommendedAction = "STEP1_FIX"
   }
  }
  return [PSCustomObject]@{
   Level = "Warn"
   Title = U "\uBCF4\uC870 \uB514\uC2A4\uD06C\uC5D0 \uC9C1\uC811 \uD655\uC778\uC774 \uD544\uC694\uD55C \uD56D\uBAA9\uC774 \uC788\uC2B5\uB2C8\uB2E4"
   Message = ($cList + (U "\uC758 \uACBD\uACE0 \uC0C1\uD0DC\uB97C \uBA3C\uC800 \uD655\uC778\uD574 \uC8FC\uC138\uC694. \uC774\uC0C1\uC774 \uC5C6\uB2E4\uBA74 \uC704\uD5D8 \uD655\uC778 \uD6C4 \uAC74\uB108\uB6F0\uAE30\uB97C \uB20C\uB7EC 2\uB2E8\uACC4\uB85C \uC774\uB3D9\uD560 \uC218 \uC788\uC2B5\uB2C8\uB2E4."))
   RecommendedAction = "STEP1_MANUAL"
  }
 }

 if ($diag.IsConfirmedBlocked) {
  return [PSCustomObject]@{
   Level = "Error"
   Title = U "BIOS\uC5D0\uC11C USB \uBD80\uD305\uC774 \uCC28\uB2E8\uB418\uC5B4 \uC788\uC2B5\uB2C8\uB2E4"
   Message = U "\uC544\uB798 BIOS \uC124\uC815 \uC5F4\uAE30\uB97C \uB20C\uB7EC USB \uBD80\uD305 \uC635\uC158\uC744 \uD5C8\uC6A9\uC73C\uB85C \uBCC0\uACBD\uD55C \uB4A4 \uB2E4\uC2DC \uC2DC\uB3C4\uD574 \uC8FC\uC138\uC694."
   RecommendedAction = "BIOS_SETUP"
  }
 }
 if (-not $usbInfo -or $usbInfo.PhysicalUsbList.Count -eq 0) {
  $sbExtra = if ($diag.SecureBootState -eq "On") { U " \uBE44\uC11C\uBA85 WinPE\uB97C \uC0AC\uC6A9\uD55C\uB2E4\uBA74 BIOS\uC5D0\uC11C \uBCF4\uC548 \uBD80\uD305\uB3C4 \uD568\uAED8 \uD655\uC778\uD574 \uC8FC\uC138\uC694." } else { "" }
  return [PSCustomObject]@{
   Level = "Info"
   Title = U "WinPE \uBD80\uD305 USB\uB97C \uC5F0\uACB0\uD574 \uC8FC\uC138\uC694"
   Message = (U "\uB0B4\uC7A5 \uB514\uC2A4\uD06C \uC810\uAC80\uC744 \uD1B5\uACFC\uD588\uC2B5\uB2C8\uB2E4. WinPE USB\uB97C PC\uC5D0 \uAF42\uC740 \uB4A4 USB \uB2E4\uC2DC \uCC3E\uAE30\uB97C \uB20C\uB7EC \uC8FC\uC138\uC694.") + $sbExtra
   RecommendedAction = "PLUG_USB"
  }
 }

 $primaryUsb = if ($decision.TargetUsb) { $decision.TargetUsb } else { $usbInfo.PhysicalUsbList | Select-Object -First 1 }
 $mediaName = Format-UsbBootMediaProfileLabel $primaryUsb
 $isVentoyUsb = [bool]$primaryUsb.IsVentoy
 $ventoySignedOk = ($primaryUsb -and $primaryUsb.PSObject.Properties["IsVentoy"] -and [bool]$primaryUsb.IsVentoy -and
                    $primaryUsb.PSObject.Properties["SecureBootSignStatus"] -and $primaryUsb.SecureBootSignStatus -eq "SignedUefiCa" -and
                    $primaryUsb.PSObject.Properties["VentoySecureBootMarkers"] -and [bool]$primaryUsb.VentoySecureBootMarkers -and
                    (-not ($diag.PSObject.Properties["ThirdPartyUefiCaDisabled"] -and [bool]$diag.ThirdPartyUefiCaDisabled)))

 if ($decision -and $decision.ReasonCode -eq "SINGLE_USB_MULTIBOOT") {
  return [PSCustomObject]@{
   Level = "Info"
   Title = U "\uBA40\uD2F0 \uBD80\uD305 USB\uAC00 \uAC10\uC9C0\uB418\uC5C8\uC2B5\uB2C8\uB2E4 \u00B7 \uACE0\uAE09 \uBD80\uD305 \uB610\uB294 \uBAA9\uB85D \uC120\uD0DD\uC744 \uAD8C\uC7A5\uD569\uB2C8\uB2E4"
   Message = U "\uD558\uB098\uC758 USB\uC5D0 \uBCF5\uC218\uC758 \uBD80\uD305 \uC601\uC5ED\uC774 \uC788\uC2B5\uB2C8\uB2E4. \uACE0\uAE09 \uBD80\uD305\uC73C\uB85C \uC774\uB3D9\uD558\uAC70\uB098 2\uB2E8\uACC4 \uBAA9\uB85D\uC5D0\uC11C \uBD80\uD305 \uB300\uC0C1\uC744 \uD655\uC778\uD574 \uC8FC\uC138\uC694."
   RecommendedAction = "ADV_BOOT"
  }
 }

 $hasDirectBootProp = ($null -ne $usbInfo.PSObject.Properties["AnyDirectBootUsb"] -and [bool]$usbInfo.AnyDirectBootUsb)
 if (($matchedEntries -and $matchedEntries.Count -gt 0) -or $hasDirectBootProp -or ($decision -and $decision.Rule -eq 2)) {
  if ($diag.SecureBootState -in @("On","Conflict")) {
   if ($isVentoyUsb -and (-not $ventoySignedOk)) {
    return [PSCustomObject]@{
     Level = "Warn"
     Title = U "Ventoy USB \uBD80\uD305 \uC900\uBE44 \uC644\uB8CC \u00B7 \uBCF4\uC548 \uBD80\uD305 \uD655\uC778 \uAD8C\uC7A5"
     Message = U "Ventoy EFI \uBD80\uD305 \uC601\uC5ED\uC774 \uD655\uC778\uB418\uC5B4 \uC120\uD0DD\uD55C USB\uB85C \uC7AC\uBD80\uD305\uD560 \uC218 \uC788\uC2B5\uB2C8\uB2E4. \uBCF4\uC548 \uBD80\uD305\uC5D0 \uCC28\uB2E8\uB420 \uB54C\uB9CC BIOS\uC5D0\uC11C \uBCF4\uC548 \uBD80\uD305\uC744 \uAEBC \uC8FC\uC138\uC694."
     RecommendedAction = "USB_REBOOT"
    }
   }
   if (-not $ventoySignedOk) {
    return [PSCustomObject]@{
     Level = "Warn"
     Title = ($mediaName + (U " USB \uBD80\uD305 \uC900\uBE44 \uC644\uB8CC \u00B7 \uBCF4\uC548 \uBD80\uD305 \uCF1C\uC9D0"))
     Message = U "\uBD80\uD305 \uC601\uC5ED\uC744 \uD655\uC778\uD588\uC2B5\uB2C8\uB2E4. \uC120\uD0DD\uD55C USB\uB85C \uC7AC\uBD80\uD305\uC744 \uBC14\uB85C \uC2DC\uB3C4\uD558\uACE0, \uBE44\uC11C\uBA85 \uB9E4\uCCB4\uB77C \uCC28\uB2E8\uB420 \uB54C\uB9CC BIOS\uC5D0\uC11C \uBCF4\uC548 \uBD80\uD305\uC744 \uAEBC \uC8FC\uC138\uC694."
     RecommendedAction = "USB_REBOOT"
    }
   }
  }
  if ($diag.FastBootWarn -and (-not $matchedEntries -or $matchedEntries.Count -eq 0)) {
   return [PSCustomObject]@{
    Level = "Warn"
    Title = ($mediaName + (U " USB \uBD80\uD305 \uC900\uBE44 \uC644\uB8CC \u00B7 \uBE60\uB978 \uBD80\uD305 \uCF1C\uC9D0"))
    Message = U "USB\uC758 EFI \uBD80\uD305 \uC601\uC5ED\uC744 \uD655\uC778\uD588\uC2B5\uB2C8\uB2E4. \uC120\uD0DD\uD55C USB\uB85C \uC7AC\uBD80\uD305\uC744 \uB20C\uB7EC \uBC14\uB85C \uBD80\uD305\uD558\uACE0, \uB9CC\uC57D \uAC74\uB108\uB6F0\uBA74 BIOS\uC5D0\uC11C \uBE60\uB978 \uBD80\uD305\uC744 \uAEBC \uC8FC\uC138\uC694."
    RecommendedAction = "USB_REBOOT"
   }
  }
  if ($diag.HasSignalConflict) {
   return [PSCustomObject]@{
    Level = "Warn"
    Title = U "BIOS \uC124\uC815\uACFC \uD38C\uC6E8\uC5B4 \uBAA9\uB85D \uAC04 \uCC28\uC774\uAC00 \uAC10\uC9C0\uB418\uC5C8\uC2B5\uB2C8\uB2E4"
    Message = U "USB \uBD80\uD305 \uD56D\uBAA9\uC774 \uD655\uC778\uB418\uC5C8\uC2B5\uB2C8\uB2E4. BIOS \uC9C4\uB2E8 \uC0C1\uC138\uB97C \uD655\uC778\uD558\uAC70\uB098 \uC544\uB798 \uC120\uD0DD\uD55C USB\uB85C \uC7AC\uBD80\uD305\uC744 \uC2DC\uB3C4\uD574 \uC8FC\uC138\uC694."
    RecommendedAction = "USB_REBOOT"
   }
  }
  $samNote = if ($sysInfo -and $sysInfo.Vendor -eq "Samsung" -and (-not $matchedEntries -or $matchedEntries.Count -eq 0)) {
   U " \uC7AC\uBD80\uD305 \uD6C4 \uBC14\uB85C Windows\uB85C \uCF1C\uC9C0\uBA74 F2 BIOS\uC5D0\uC11C Fast BIOS Mode\uB97C \uAEBC \uC8FC\uC138\uC694."
  } else { "" }
  return [PSCustomObject]@{
   Level = "OK"
   Title = ($mediaName + (U " USB\uB85C \uC7AC\uBD80\uD305\uD560 \uC900\uBE44\uAC00 \uC644\uB8CC\uB418\uC5C8\uC2B5\uB2C8\uB2E4"))
   Message = (U "2\uB2E8\uACC4 \uBAA9\uB85D\uC5D0\uC11C \uBD80\uD305\uD560 USB\uB97C \uD655\uC778\uD55C \uB4A4 \uC120\uD0DD\uD55C USB\uB85C \uC7AC\uBD80\uD305\uC744 \uB20C\uB7EC \uC8FC\uC138\uC694.") + $samNote
   RecommendedAction = "USB_REBOOT"
  }
 }

 $hasAnyEfiProp = ($null -ne $usbInfo.PSObject.Properties["AnyEfiReadyUsb"])
 $efiReadyUsb = if ($hasAnyEfiProp) { [bool]$usbInfo.AnyEfiReadyUsb } else { $true }
 if (-not $efiReadyUsb) {
  return [PSCustomObject]@{
   Level = "Warn"
   Title = U "\uC5F0\uACB0\uB41C USB\uC5D0\uC11C UEFI \uBD80\uD305 \uD30C\uC77C\uC774 \uD655\uC778\uB418\uC9C0 \uC54A\uC558\uC2B5\uB2C8\uB2E4"
   Message = U "\uC77C\uBC18 \uB370\uC774\uD130 USB\uC774\uAC70\uB098 \uB808\uAC70\uC2DC \uC804\uC6A9 \uB514\uC2A4\uD06C\uC77C \uC218 \uC788\uC2B5\uB2C8\uB2E4. \uBD80\uD305 USB\uAC00 \uB9DE\uB2E4\uBA74 \uC544\uB798 \uACE0\uAE09 \uBD80\uD305\uC73C\uB85C \uC774\uB3D9\uC744 \uB20C\uB7EC \uC8FC\uC138\uC694."
   RecommendedAction = "ADV_BOOT"
  }
 }

 return [PSCustomObject]@{
  Level = "Info"
  Title = U "\uBD80\uD305 \uB514\uC2A4\uD06C\uAC00 \uC778\uC2DD\uB418\uC5C8\uC2B5\uB2C8\uB2E4 \u00B7 \uACE0\uAE09 \uBD80\uD305\uC5D0\uC11C \uC120\uD0DD\uD574 \uC8FC\uC138\uC694"
  Message = U "Windows \uC2E4\uD589 \uC911 \uC5F0\uACB0\uB41C USB\uB294 \uC544\uB798 \uACE0\uAE09 \uBD80\uD305\uC73C\uB85C \uC774\uB3D9\uC744 \uB20C\uB7EC \uC7A5\uCE58 \uC0AC\uC6A9 \uBA54\uB274\uC5D0\uC11C USB\uB97C \uACE8\uB77C \uC8FC\uC138\uC694."
  RecommendedAction = "ADV_BOOT"
 }
}

function Show-BiosStatusDashboard($diag, [bool]$step1Bypassed) {
 if ($step1Bypassed) {
  Write-Host (U " * STEP 1 \uBD80\uD2B8\uB85C\uB354 \uC810\uAC80 : [\uC8FC\uC758 - \uC0AC\uC6A9\uC790 \uD655\uC778(IGNORE)\uC73C\uB85C \uAC74\uB108\uB700]") -ForegroundColor Yellow
 } else {
  Write-Host (U " * STEP 1 \uBD80\uD2B8\uB85C\uB354 \uC810\uAC80 : [\uD1B5\uACFC - \uCDA9\uB3CC \uC5C6\uC74C]") -ForegroundColor Green
 }

 if ($diag.SecureBootState -eq "On") {
  Write-Host ((U " * Secure Boot (\uBCF4\uC548 \uBD80\uD305) : [\uD65C\uC131\uD654\uB428 - ON (\uACBD\uACE0)] [") + $diag.SecureBootConfidence + "]") -ForegroundColor Red
 } elseif ($diag.SecureBootState -eq "Conflict") {
  Write-Host (U " * Secure Boot (\uBCF4\uC548 \uBD80\uD305) : [\uC2E0\uD638 \uCDA9\uB3CC - \uD655\uC778 \uD544\uC694 (\uACBD\uACE0)]") -ForegroundColor Red
 } elseif ($diag.SecureBootState -eq "Off") {
  Write-Host ((U " * Secure Boot (\uBCF4\uC548 \uBD80\uD305) : [\uBE44\uD65C\uC131\uD654 - OFF (\uC815\uC0C1)] [") + $diag.SecureBootConfidence + "]") -ForegroundColor Green
 } else {
  Write-Host (U " * Secure Boot (\uBCF4\uC548 \uBD80\uD305) : [\uD655\uC778 \uBD88\uAC00 - BIOS \uD655\uC778 \uAD8C\uC7A5]") -ForegroundColor Yellow
 }

 if ($diag.UsbBootState -eq "Disabled" -or $diag.UsbBootState -eq "PortBlocked") {
  Write-Host ((U " * BIOS USB Boot \uC635\uC158 : [\uBE44\uD65C\uC131\uD654 - OFF (\uACBD\uACE0)] (") + $diag.UsbBootDetail + ")") -ForegroundColor Red
 } elseif ($diag.UsbBootState -eq "Conflict") {
  Write-Host ((U " * BIOS USB Boot \uC635\uC158 : [\uAD50\uCC28 \uAC80\uC99D \uCDA9\uB3CC - \uC8FC\uC758] (") + $diag.UsbBootDetail + ")") -ForegroundColor Yellow
 } elseif ($diag.UsbBootState -eq "SuspectedDisabled") {
  Write-Host ((U " * BIOS USB Boot \uC635\uC158 : [\uBE44\uD65C\uC131\uD654 \uC758\uC2EC - \uACBD\uACE0] (") + $diag.UsbBootDetail + ")") -ForegroundColor Red
 } elseif ($diag.UsbBootState -eq "Enabled") {
  Write-Host ((U " * BIOS USB Boot \uC635\uC158 : [\uD65C\uC131\uD654\uB428 - ON (\uC815\uC0C1)] [") + $diag.UsbBootConfidence + "] (" + $diag.UsbBootDetail + ")") -ForegroundColor Green
 } else {
  Write-Host ((U " * BIOS USB Boot \uC635\uC158 : [\uD655\uC778 \uBD88\uAC00] (") + $diag.UsbBootDetail + ")") -ForegroundColor Yellow
 }

 if ($diag.FastBootWarn) {
  Write-Host ((U " * BIOS Fast Boot \uC635\uC158 : [\uD65C\uC131\uD654\uB428 - \uC8FC\uC758] (") + $diag.FastBootDetail + ")") -ForegroundColor Yellow
 }
 Write-Host (" * BIOS Hint          : " + $diag.BiosHint) -ForegroundColor DarkGray
}

# Gate 1: Secure Boot / Confirmed Disabled USB Boot (Console TUI)
function Invoke-Gate1Check($diag, [array]$bcdOutput, [int]$matchedCount = 0, [bool]$isVentoy = $false, [bool]$anyDirectBoot = $false, $decision = $null) {
 if (-not ($diag.SecureBoot -or $diag.IsConfirmedBlocked)) {
  return "CONTINUE"
 }
 if (-not $diag.IsConfirmedBlocked -and $decision -and $decision.Rule -eq 2) {
  Write-Host (U "`n [\uC548\uB0B4] OneClick \uC5D4\uC9C4\uC774 Secure Boot \uD638\uD658 \uBD80\uD305 \uACBD\uB85C\uB97C \uD655\uC778\uD588\uC2B5\uB2C8\uB2E4.") -ForegroundColor Green
  return "CONTINUE"
 }
 if (-not $diag.IsConfirmedBlocked -and $diag.SecureBootState -eq "On" -and ($matchedCount -gt 0 -or $anyDirectBoot) -and -not $isVentoy) {
  Write-Host (U "`n [\uC548\uB0B4] Secure Boot\uAC00 \uCF1C\uC838 \uC788\uC73C\uB098 \uD45C\uC900 \uC11C\uBA85 WinPE\uB294 \uBC14\uB85C \uBD80\uD305\uD560 \uC218 \uC788\uC2B5\uB2C8\uB2E4 (\uBE44\uC11C\uBA85 USB \uCC28\uB2E8 \uC2DC [B] BIOS \uC124\uC815 \uC0AC\uC6A9).") -ForegroundColor Yellow
  return "CONTINUE"
 }

 while ($true) {
  Write-Host "`n==================================================================" -ForegroundColor Red
  Write-Host (U " [\uACBD\uACE0] BIOS \uBD80\uD305 \uCC28\uB2E8 \uC694\uC18C\uAC00 \uAC10\uC9C0\uB418\uC5C8\uC2B5\uB2C8\uB2E4!") -ForegroundColor Red
  if ($diag.SecureBoot) {
   Write-Host (U " - Secure Boot\uAC00 \uCF1C\uC838 \uC788\uAC70\uB098 \uC2E0\uD638 \uCDA9\uB3CC \uC0C1\uD0DC\uC785\uB2C8\uB2E4 (WinPE \uCC28\uB2E8 \uAC00\uB2A5).") -ForegroundColor Yellow
  }
  if ($diag.IsConfirmedBlocked) {
   Write-Host ((U " - BIOS\uC5D0\uC11C USB \uBD80\uD305/\uD3EC\uD2B8 \uC635\uC158\uC774 \uBE44\uD65C\uC131\uD654\uB418\uC5B4 \uC788\uC2B5\uB2C8\uB2E4: ") + $diag.UsbBootDetail) -ForegroundColor Yellow
  }
  Write-Host (" - " + $diag.BiosHint) -ForegroundColor DarkGray
  Write-Host "==================================================================" -ForegroundColor Red
  Write-Host (U " [Enter \uB610\uB294 B] \uC989\uC2DC BIOS \uD38C\uC6E8\uC5B4 \uC124\uC815\uC73C\uB85C \uC7AC\uBD80\uD305 (\uAD8C\uC7A5)") -ForegroundColor Cyan
  Write-Host (U " [I] \uACBD\uACE0\uB97C \uBB34\uC2DC\uD558\uACE0 USB \uBD80\uD305 \uBAA9\uB85D \uAC80\uC0C9 \uACC4\uC18D \uC9C4\uD589") -ForegroundColor White
  Write-Host (U " [E] \uB0B4\uC7A5 \uBD80\uD2B8\uB85C\uB354 \uAD00\uB9AC | [D] NVRAM \uC6D0\uBCF8 | [L] \uB514\uC2A4\uD06C \uC9C4\uB2E8") -ForegroundColor DarkCyan
  Write-Host (U " [M] \uBA54\uC778 \uBA54\uB274\uB85C \uB3CC\uC544\uAC00\uAE30") -ForegroundColor Gray
  Write-Host "------------------------------------------------------------------" -ForegroundColor DarkGray
  $gateChoice = (Read-Host (U "\uC791\uC5C5\uC744 \uC120\uD0DD\uD558\uC138\uC694 (Enter=BIOS \uC9C4\uC785)")).Trim()
  if ($gateChoice -eq "" -or $gateChoice -match "^[bB]$") {
   $null = Invoke-SafeReboot "/r /fw /f /t 0" "BIOS Setup"
  } elseif ($gateChoice -match "^[eE]$") {
   Show-BootloaderManager $false
  } elseif ($gateChoice -match "^[dD]$") {
   Show-BcdDebug $bcdOutput
  } elseif ($gateChoice -match "^[lL]$") {
   Show-DiskDebug
  } elseif ($gateChoice -match "^[iI]$") {
   return "CONTINUE"
  } elseif ($gateChoice -match "^[mMqQ]$") {
   return "RETURN_MAIN"
  }
 }
}
