using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AsanSidChangeTool.Models;
using OneClickUsbBoot.Core.Models;
using OneClickUsbBoot.Core.Native;
using OneClickUsbBoot.Core.Services;

namespace AsanSidChangeTool.Services
{
    public interface IBootloaderFileSystem
    {
        bool DirectoryExists(string fullPath);
        bool FileExists(string fullPath);
        string[] GetRootPreviewEntries(string rootPath, int maxEntries);
        void ClearSpecialAttributes(string fullPath);
        void RenameDirectory(string directoryPath, string newLeafName);
        void RenameFile(string filePath, string newLeafName);
        IBootVolumeInspector OpenRootInspector(string rootPath);
    }

    public sealed class Win32BootloaderFileSystem : IBootloaderFileSystem
    {
        public bool DirectoryExists(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return false;
            try { return Directory.Exists(fullPath); }
            catch { return false; }
        }

        public bool FileExists(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return false;
            try { return File.Exists(fullPath); }
            catch { return false; }
        }

        public string[] GetRootPreviewEntries(string rootPath, int maxEntries)
        {
            if (string.IsNullOrWhiteSpace(rootPath)) return new string[0];
            int limit = maxEntries > 0 ? maxEntries : 12;
            List<string> lines = new List<string>();
            try
            {
                DirectoryInfo di = new DirectoryInfo(EnsureTrailingSlash(rootPath));
                if (!di.Exists) return new string[0];

                FileSystemInfo[] items = di.GetFileSystemInfos();
                Array.Sort(items, delegate(FileSystemInfo a, FileSystemInfo b)
                {
                    bool aDir = (a.Attributes & FileAttributes.Directory) != 0;
                    bool bDir = (b.Attributes & FileAttributes.Directory) != 0;
                    if (aDir != bDir) return aDir ? -1 : 1;
                    return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                });

                int count = Math.Min(limit, items.Length);
                for (int i = 0; i < count; i++)
                {
                    bool isDir = (items[i].Attributes & FileAttributes.Directory) != 0;
                    lines.Add((isDir ? "[DIR] " : "      ") + items[i].Name);
                }
            }
            catch
            {
            }
            return lines.ToArray();
        }

        public void ClearSpecialAttributes(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return;
            try
            {
                FileAttributes attrs = File.GetAttributes(fullPath);
                FileAttributes mask = FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.Hidden;
                FileAttributes cleaned = attrs & (~mask);
                if (cleaned == (FileAttributes)0) cleaned = FileAttributes.Normal;
                File.SetAttributes(fullPath, cleaned);
            }
            catch
            {
            }
        }

        public void RenameDirectory(string directoryPath, string newLeafName)
        {
            string trimmed = (directoryPath ?? "").TrimEnd('\\');
            string parent = Path.GetDirectoryName(trimmed);
            if (string.IsNullOrEmpty(parent))
            {
                throw new InvalidOperationException("Cannot rename root directory: " + directoryPath);
            }
            string dest = Path.Combine(parent, newLeafName);
            Directory.Move(trimmed, dest);
        }

        public void RenameFile(string filePath, string newLeafName)
        {
            string parent = Path.GetDirectoryName(filePath);
            if (string.IsNullOrEmpty(parent))
            {
                throw new InvalidOperationException("Cannot determine parent folder for: " + filePath);
            }
            string dest = Path.Combine(parent, newLeafName);
            File.Move(filePath, dest);
        }

        public IBootVolumeInspector OpenRootInspector(string rootPath)
        {
            return new DirectoryVolumeInspector(EnsureTrailingSlash(rootPath), "", "", null);
        }

        private static string EnsureTrailingSlash(string path)
        {
            string trimmed = (path ?? "").Trim();
            if (string.IsNullOrEmpty(trimmed)) return "";
            return trimmed.EndsWith(@"\", StringComparison.Ordinal) ? trimmed : (trimmed + @"\");
        }
    }

    /// <summary>
    /// Pre-SID STEP 1 Bootloader Conflict Detector & WinPE (X:) Emergency Recovery Core.
    /// Reuses OneClickUsbBoot.Core DiskInventoryService & UsbClassifierService to detect
    /// residual GPT EFI (\EFI\Microsoft\Boot) and MBR Active (bootmgr + \Boot\BCD) bootloaders
    /// on non-OS internal disks, detects Split-Boot configurations, performs non-destructive
    /// renames (EFI &lt;-&gt; EFI_OLD, bootmgr/Boot &lt;-&gt; _OLD + diskpart inactive/active), supports
    /// WinPE bcdboot repair, and strictly blocks external USBs and sources\boot.wim WinPE media.
    /// </summary>
    public sealed class BootloaderConflictService
    {
        private static readonly Regex WinPeVolumeLabelRegex = new Regex(
            @"^(?i)(VTOYEFI|VENTOY|UEFI_NTFS|PHOENIXPE.*|WINPE.*|HBCD_PE|ESD-USB|ESD-ISO)$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Dictionary<string, int> StatePriorityMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            { BootloaderStates.Active, 70 },
            { BootloaderStates.Both, 60 },
            { BootloaderStates.ManualCheck, 58 },
            { BootloaderStates.MbrOsBlocked, 55 },
            { BootloaderStates.WinPeBlocked, 50 },
            { BootloaderStates.OsBlocked, 45 },
            { BootloaderStates.Disabled, 40 },
            { BootloaderStates.Empty, 20 },
            { BootloaderStates.MountFail, 10 },
            { BootloaderStates.NoBootloader, 0 }
        };

        private readonly DiskInventoryService _diskService;
        private readonly IProcessRunner _processRunner;
        private readonly IBootloaderFileSystem _fileSystem;
        private readonly AutoDiagnosticService _diagnostics;

        public BootloaderConflictService()
            : this(new DiskInventoryService(), new Win32ProcessRunner(), new Win32BootloaderFileSystem(), new AutoDiagnosticService())
        {
        }

        public BootloaderConflictService(
            DiskInventoryService diskService,
            IProcessRunner processRunner,
            IBootloaderFileSystem fileSystem,
            AutoDiagnosticService diagnostics)
        {
            _diskService = diskService ?? new DiskInventoryService();
            _processRunner = processRunner ?? new Win32ProcessRunner();
            _fileSystem = fileSystem ?? new Win32BootloaderFileSystem();
            _diagnostics = diagnostics;
        }

        public bool IsWinPeEnvironment()
        {
            string sysDrv = (_diskService.StorageBackend.GetSystemDrive() ?? "").Trim().TrimEnd('\\');
            return string.Equals(sysDrv, "X:", StringComparison.OrdinalIgnoreCase);
        }

        public static PartitionMediaGuardResult EvaluatePartitionMediaGuard(IBootVolumeInspector inspector)
        {
            PartitionMediaGuardResult res = new PartitionMediaGuardResult();
            if (inspector == null) return res;

            res.HasOs = inspector.FileExists(@"Windows\System32\ntoskrnl.exe");
            res.HasMicrosoftEfiBoot = inspector.DirectoryExists(@"EFI\Microsoft\Boot") ||
                                      inspector.FileExists(@"EFI\Microsoft\Boot\bootmgfw.efi") ||
                                      inspector.FileExists(@"EFI\Microsoft\Boot\BCD");

            if (!string.IsNullOrEmpty(inspector.VolumeLabel) && WinPeVolumeLabelRegex.IsMatch(inspector.VolumeLabel.Trim()))
            {
                res.HasWinPE = true;
                res.Reason = "WinPE/Ventoy/Rufus volume label (" + inspector.VolumeLabel.Trim() + ")";
                return res;
            }

            if (inspector.FileExists(@"sources\boot.wim") ||
                inspector.FileExists(@"sources\install.wim") ||
                inspector.FileExists(@"sources\install.esd") ||
                inspector.FileExists(@"sources\install.swm"))
            {
                res.HasWinPE = true;
                res.Reason = @"sources\boot.wim/install";
            }
            else if (inspector.FileExists(@"ventoy\ventoy.json") ||
                     inspector.FileExists(@"ventoy.json") ||
                     inspector.FileExists(@"ventoy.dat") ||
                     inspector.DirectoryExists(@"EFI\Rufus") ||
                     inspector.DirectoryExists(@"EFI\Ventoy") ||
                     inspector.FileExists(@"grub\grub.cfg") ||
                     inspector.FileExists(@"PhoenixPE.cfg") ||
                     inspector.FileExists(@"PhoenixPE.ini") ||
                     inspector.FileExists(@"HBCD_PE.ini"))
            {
                res.HasWinPE = true;
                res.Reason = "WinPE/Ventoy/Rufus marker";
            }
            else if ((inspector.FileExists(@"boot\boot.sdi") && inspector.DirectoryExists("sources")) ||
                     (inspector.FileExists("bootmgr.efi") && inspector.DirectoryExists("sources")))
            {
                res.HasWinPE = true;
                res.Reason = @"WinPE boot.sdi/sources";
            }
            else if ((inspector.FileExists(@"EFI\BOOT\BOOTX64.EFI") ||
                      inspector.FileExists(@"EFI\BOOT\BOOTAA64.EFI") ||
                      inspector.FileExists(@"EFI\BOOT\BOOTIA32.EFI")) &&
                     !inspector.DirectoryExists(@"EFI\Microsoft"))
            {
                res.HasWinPE = true;
                res.Reason = @"EFI\BOOT without EFI\Microsoft";
            }

            return res;
        }

        public static BootloaderPartitionProbeResult InspectBootloaderPartition(
            IBootVolumeInspector inspector,
            string bootType,
            bool isActiveFlag)
        {
            BootloaderPartitionProbeResult probe = new BootloaderPartitionProbeResult();
            if (inspector == null)
            {
                probe.State = BootloaderStates.MountFail;
                return probe;
            }

            PartitionMediaGuardResult guard = EvaluatePartitionMediaGuard(inspector);
            probe.HasMicrosoftEfiBoot = guard.HasMicrosoftEfiBoot;
            probe.GuardReason = guard.Reason;

            if (guard.HasWinPE)
            {
                probe.State = BootloaderStates.WinPeBlocked;
                return probe;
            }

            if (string.Equals(bootType, BootloaderTypes.GptEfi, StringComparison.OrdinalIgnoreCase))
            {
                if (guard.HasOs)
                {
                    probe.State = BootloaderStates.OsBlocked;
                    return probe;
                }

                bool hasEfiDir = inspector.DirectoryExists("EFI");
                bool hasOldDir = inspector.DirectoryExists("EFI_OLD");
                if (hasEfiDir && hasOldDir)
                {
                    probe.State = BootloaderStates.Both;
                    return probe;
                }

                if (hasEfiDir)
                {
                    probe.State = guard.HasMicrosoftEfiBoot ? BootloaderStates.Active : BootloaderStates.ManualCheck;
                }
                else if (hasOldDir)
                {
                    probe.State = BootloaderStates.Disabled;
                }
                else
                {
                    probe.State = BootloaderStates.Empty;
                }
                return probe;
            }

            if (string.Equals(bootType, BootloaderTypes.MbrActive, StringComparison.OrdinalIgnoreCase))
            {
                bool hasBootmgr = inspector.FileExists("bootmgr");
                bool hasBootBcd = inspector.FileExists(@"Boot\BCD");
                bool hasActiveFiles = hasBootmgr && hasBootBcd;
                probe.HasFullMbrBootloader = hasBootmgr && hasBootBcd;

                bool hasOldBootmgr = inspector.FileExists("bootmgr_OLD");
                bool hasOldBootDir = inspector.DirectoryExists("Boot_OLD") || inspector.FileExists(@"Boot_OLD\BCD");
                bool hasOldFiles = hasOldBootmgr || hasOldBootDir;

                if (guard.HasOs)
                {
                    probe.State = (isActiveFlag && hasActiveFiles)
                        ? BootloaderStates.MbrOsBlocked
                        : BootloaderStates.OsBlocked;
                    return probe;
                }

                if ((hasBootmgr || hasBootBcd) && hasOldFiles)
                {
                    probe.State = BootloaderStates.Both;
                }
                else if (hasActiveFiles && isActiveFlag)
                {
                    probe.State = BootloaderStates.Active;
                }
                else if (isActiveFlag && (hasBootmgr || hasBootBcd))
                {
                    probe.State = BootloaderStates.ManualCheck;
                }
                else if (hasOldFiles)
                {
                    probe.State = BootloaderStates.Disabled;
                }
                else
                {
                    probe.State = BootloaderStates.Empty;
                }
                return probe;
            }

            probe.State = BootloaderStates.NoBootloader;
            return probe;
        }

        private BootloaderRenameResult RenameBootloaderInRoot(string rootPath, string bootType, string mode)
        {
            BootloaderRenameResult res = new BootloaderRenameResult();
            string root = NormalizeRootWithoutTrailingSlash(rootPath);
            if (!Regex.IsMatch(root, @"^[A-Za-z]:$") || Regex.IsMatch(root, @"^[CX]:$", RegexOptions.IgnoreCase))
            {
                res.Success = false;
                res.Status = "FAILED";
                res.Error = "EMPTY_ROOT_PATH";
                return res;
            }

            IBootVolumeInspector inspector = _fileSystem.OpenRootInspector(root + @"\");
            PartitionMediaGuardResult guard = EvaluatePartitionMediaGuard(inspector);
            if (guard.HasOs)
            {
                res.Success = false;
                res.Status = "BLOCKED";
                res.Error = "OS_BLOCKED";
                return res;
            }
            if (guard.HasWinPE)
            {
                res.Success = false;
                res.Status = "BLOCKED";
                res.Error = "WINPE_BLOCKED";
                return res;
            }

            bool isDisable = string.Equals(mode, BootloaderActionModes.Disable, StringComparison.OrdinalIgnoreCase);
            bool isRestore = string.Equals(mode, BootloaderActionModes.Restore, StringComparison.OrdinalIgnoreCase);
            if (!isDisable && !isRestore)
            {
                res.Success = false;
                res.Status = "SKIPPED";
                res.Error = "INVALID_MODE";
                return res;
            }

            if (string.Equals(bootType, BootloaderTypes.GptEfi, StringComparison.OrdinalIgnoreCase))
            {
                string efiPath = root + @"\EFI";
                string oldPath = root + @"\EFI_OLD";
                bool hasEfi = _fileSystem.DirectoryExists(efiPath);
                bool hasOld = _fileSystem.DirectoryExists(oldPath);

                if (hasEfi && hasOld)
                {
                    res.Success = false;
                    res.Status = "BLOCKED";
                    res.Error = "TARGET_STATE_CONFLICT";
                    return res;
                }

                try
                {
                    if (isDisable)
                    {
                        if (!hasEfi || hasOld)
                        {
                            res.Success = false;
                            res.Status = "BLOCKED";
                            res.Error = "TARGET_STATE_CONFLICT";
                            return res;
                        }
                        _fileSystem.ClearSpecialAttributes(efiPath);
                        _fileSystem.RenameDirectory(efiPath, "EFI_OLD");
                    }
                    else
                    {
                        if (!hasOld || hasEfi)
                        {
                            res.Success = false;
                            res.Status = "BLOCKED";
                            res.Error = "TARGET_STATE_CONFLICT";
                            return res;
                        }
                        _fileSystem.ClearSpecialAttributes(oldPath);
                        _fileSystem.RenameDirectory(oldPath, "EFI");
                    }

                    res.Success = true;
                    res.Status = "CHANGED";
                    return res;
                }
                catch (Exception ex)
                {
                    res.Success = false;
                    res.Status = "FAILED";
                    res.Error = ex.Message;
                    return res;
                }
            }

            if (string.Equals(bootType, BootloaderTypes.MbrActive, StringComparison.OrdinalIgnoreCase))
            {
                string bmPath = root + @"\bootmgr";
                string bmOldPath = root + @"\bootmgr_OLD";
                string bootDirPath = root + @"\Boot";
                string bootBcdPath = root + @"\Boot\BCD";
                string bootOldDirPath = root + @"\Boot_OLD";

                bool renamedBootmgr = false;
                try
                {
                    if (isDisable)
                    {
                        if (_fileSystem.FileExists(bmOldPath) || _fileSystem.DirectoryExists(bootOldDirPath))
                        {
                            res.Success = false;
                            res.Status = "BLOCKED";
                            res.Error = "TARGET_STATE_CONFLICT";
                            return res;
                        }

                        bool hasBm = _fileSystem.FileExists(bmPath);
                        bool hasBcd = _fileSystem.FileExists(bootBcdPath) || _fileSystem.DirectoryExists(bootDirPath);
                        if (!hasBm || !hasBcd || !_fileSystem.FileExists(bootBcdPath))
                        {
                            res.Success = false;
                            res.Status = "BLOCKED";
                            res.Error = "TARGET_STATE_CONFLICT";
                            return res;
                        }

                        if (hasBm)
                        {
                            _fileSystem.ClearSpecialAttributes(bmPath);
                            _fileSystem.RenameFile(bmPath, "bootmgr_OLD");
                            renamedBootmgr = true;
                        }
                        if (_fileSystem.FileExists(bootBcdPath) || _fileSystem.DirectoryExists(bootDirPath))
                        {
                            _fileSystem.ClearSpecialAttributes(bootDirPath);
                            _fileSystem.RenameDirectory(bootDirPath, "Boot_OLD");
                        }
                    }
                    else
                    {
                        if (_fileSystem.FileExists(bmPath) || _fileSystem.FileExists(bootBcdPath) || _fileSystem.DirectoryExists(bootDirPath))
                        {
                            res.Success = false;
                            res.Status = "BLOCKED";
                            res.Error = "TARGET_STATE_CONFLICT";
                            return res;
                        }

                        bool hasOldBm = _fileSystem.FileExists(bmOldPath);
                        bool hasOldBoot = _fileSystem.DirectoryExists(bootOldDirPath);
                        if (!hasOldBm && !hasOldBoot)
                        {
                            res.Success = false;
                            res.Status = "BLOCKED";
                            res.Error = "TARGET_STATE_CONFLICT";
                            return res;
                        }

                        if (hasOldBm)
                        {
                            _fileSystem.ClearSpecialAttributes(bmOldPath);
                            _fileSystem.RenameFile(bmOldPath, "bootmgr");
                            renamedBootmgr = true;
                        }
                        if (hasOldBoot)
                        {
                            _fileSystem.ClearSpecialAttributes(bootOldDirPath);
                            _fileSystem.RenameDirectory(bootOldDirPath, "Boot");
                        }
                    }

                    res.Success = true;
                    res.Status = "CHANGED";
                    return res;
                }
                catch (Exception ex)
                {
                    if (renamedBootmgr)
                    {
                        try
                        {
                            if (isDisable && _fileSystem.FileExists(bmOldPath) && !_fileSystem.FileExists(bmPath))
                            {
                                _fileSystem.RenameFile(bmOldPath, "bootmgr");
                            }
                            else if (isRestore && _fileSystem.FileExists(bmPath) && !_fileSystem.FileExists(bmOldPath))
                            {
                                _fileSystem.RenameFile(bmPath, "bootmgr_OLD");
                            }
                        }
                        catch
                        {
                        }
                    }

                    res.Success = false;
                    res.Status = "FAILED";
                    res.Error = ex.Message;
                    return res;
                }
            }

            res.Success = false;
            res.Status = "SKIPPED";
            res.Error = "UNSUPPORTED_TYPE";
            return res;
        }

        public InternalBootloaderReport ScanInternalBootloaders()
        {
            try { return ScanInternalBootloaders(IsWinPeEnvironment()); }
            catch (Exception ex)
            {
                if (_diagnostics != null) _diagnostics.CaptureExceptionAndSave("STEP1_SCAN", ex, "내장 디스크 점검", "");
                throw;
            }
        }

        internal InternalBootloaderReport ScanInternalBootloaders(bool isWinPE)
        {
            DiskInventory inventory = _diskService.GetDiskInventory();
            ClassifiedDisksResult classified = _diskService.GetClassifiedDisks(isWinPE, inventory);

            // Core에서 고정 버스로 분류된 외장 브리지와 이동식 장치도 제외한다.
            var pnp = _diskService.GetUsbPnpDiskLookup(inventory.Disks);
            List<DiskRecord> internalDisks = classified.InternalDisks
                .Where(d => !d.IsRemovable && !d.UsbAncestor &&
                    !Regex.IsMatch(d.BusType ?? "", @"^(USB|SD|MMC|(?:IEEE )?1394)$", RegexOptions.IgnoreCase) &&
                    pnp.ContainsKey(d.Number) && !pnp[d.Number].IsExternalUsb && !pnp[d.Number].IsBridgeModel)
                .OrderBy(delegate(DiskRecord d) { return d.Number; })
                .ToList();

            int? bootDisk = null;
            int? sysDisk = null;
            HashSet<int> protectedDiskNumbers = new HashSet<int>();

            string sysDriveRaw = (_diskService.StorageBackend.GetSystemDrive() ?? "C:").Trim().TrimEnd('\\');
            string sysDrvLetter = (!string.IsNullOrEmpty(sysDriveRaw) && char.IsLetter(sysDriveRaw[0]))
                ? char.ToUpperInvariant(sysDriveRaw[0]).ToString()
                : "C";

            protectedDiskNumbers.UnionWith(_diskService.GetDiskNumbersForPath(@"C:\", inventory));
            if (!isWinPE)
            {
                List<int> osDisks = _diskService.GetDiskNumbersForPath(sysDrvLetter + @":\", inventory);
                for (int i = 0; i < osDisks.Count; i++)
                {
                    if (!bootDisk.HasValue) bootDisk = osDisks[i];
                    protectedDiskNumbers.Add(osDisks[i]);
                }

                string sysNtDev = _diskService.StorageBackend.ReadSystemPartitionNtDevice();
                if (!string.IsNullOrEmpty(sysNtDev) && Regex.IsMatch(sysNtDev, @"^\\Device\\HarddiskVolume\d+$", RegexOptions.IgnoreCase))
                {
                    List<int> sysDisks = _diskService.GetDiskNumbersForPath(sysNtDev, inventory);
                    for (int i = 0; i < sysDisks.Count; i++)
                    {
                        if (!sysDisk.HasValue) sysDisk = sysDisks[i];
                        protectedDiskNumbers.Add(sysDisks[i]);
                    }
                }
            }

            Dictionary<int, List<NormalizedPartition>> diskPartsMap = new Dictionary<int, List<NormalizedPartition>>();
            for (int i = 0; i < internalDisks.Count; i++)
            {
                DiskRecord d = internalDisks[i];
                List<NormalizedPartition> parts = GetPartitionsForDisk(d, inventory);
                diskPartsMap[d.Number] = parts;
                if (d.IsBoot || d.IsSystem || parts.Any(p => Regex.IsMatch(p.DriveLetter ?? "", @"^[CX]:?$", RegexOptions.IgnoreCase)))
                    protectedDiskNumbers.Add(d.Number);

                if (!isWinPE)
                {
                    if (d.IsBoot || d.IsSystem)
                    {
                        if (d.IsBoot && !bootDisk.HasValue) bootDisk = d.Number;
                        if (d.IsSystem && !sysDisk.HasValue) sysDisk = d.Number;
                        protectedDiskNumbers.Add(d.Number);
                    }

                    if (!bootDisk.HasValue || !protectedDiskNumbers.Contains(d.Number))
                    {
                        for (int p = 0; p < parts.Count; p++)
                        {
                            string dl = (parts[p].DriveLetter ?? "").Trim().TrimEnd(':');
                            if (string.Equals(dl, sysDrvLetter, StringComparison.OrdinalIgnoreCase))
                            {
                                if (!bootDisk.HasValue) bootDisk = d.Number;
                                protectedDiskNumbers.Add(d.Number);
                                break;
                            }
                        }
                    }
                }
            }

            bool splitBoot = (!isWinPE && bootDisk.HasValue && sysDisk.HasValue && bootDisk.Value != sysDisk.Value);
            List<BootloaderDiskItem> items = new List<BootloaderDiskItem>();

            for (int i = 0; i < internalDisks.Count; i++)
            {
                DiskRecord d = internalDisks[i];
                List<NormalizedPartition> parts = diskPartsMap[d.Number];
                bool isOsProtected = protectedDiskNumbers.Contains(d.Number);
                bool isDiskReadOnly = d.IsReadOnly;
                bool isVirtualDisk = d.IsVirtualDisk;
                bool isWinPeMediaDisk = !isOsProtected && !isVirtualDisk && HasWinPeMediaOnDisk(d.Number, parts);

                string style = ResolvePartitionStyle(d, parts);
                string bootType = BootloaderTypes.None;
                int targetPartNum = 0;
                string targetLetter = "";
                string state = BootloaderStates.NoBootloader;
                bool hasMsBoot = false;

                if (isVirtualDisk && !isOsProtected)
                {
                    state = BootloaderStates.VirtualProtected;
                }
                else if (isWinPeMediaDisk)
                {
                    state = BootloaderStates.WinPeMedia;
                }
                else if (isDiskReadOnly && !isOsProtected)
                {
                    state = BootloaderStates.ReadOnlyProtected;
                }
                else
                {
                    List<NormalizedPartition> espParts = parts
                        .Where(delegate(NormalizedPartition p)
                        {
                            return p.IsEsp || string.Equals(p.GptType, BootConstants.GptEfiGuid, StringComparison.OrdinalIgnoreCase);
                        })
                        .ToList();

                    if (espParts.Count > 0)
                    {
                        if (isOsProtected)
                        {
                            bootType = BootloaderTypes.GptEfi;
                            targetPartNum = espParts[0].PartitionNumber;
                            targetLetter = espParts[0].DriveLetter ?? "";
                            state = BootloaderStates.Protected;
                        }
                        else
                        {
                            int bestRank = -1;
                            for (int e = 0; e < espParts.Count; e++)
                            {
                                NormalizedPartition ep = espParts[e];
                                BootloaderPartitionProbeResult probe = ProbePartitionBootloaderState(d.Number, ep, BootloaderTypes.GptEfi, false);
                                int curRank = GetStateRank(probe.State);
                                if (targetPartNum == 0 || curRank > bestRank)
                                {
                                    bestRank = curRank;
                                    bootType = BootloaderTypes.GptEfi;
                                    targetPartNum = ep.PartitionNumber;
                                    targetLetter = ep.DriveLetter ?? "";
                                    state = probe.State;
                                    hasMsBoot = probe.HasMicrosoftEfiBoot;
                                }
                                if (state == BootloaderStates.Active ||
                                    state == BootloaderStates.Both ||
                                    state == BootloaderStates.WinPeBlocked)
                                {
                                    break;
                                }
                            }
                        }
                    }
                    else if (string.Equals(style, "MBR", StringComparison.OrdinalIgnoreCase) && !isOsProtected)
                    {
                        List<NormalizedPartition> mbrCandidates = new List<NormalizedPartition>();
                        mbrCandidates.AddRange(parts.Where(p => p.IsActive && p.PartitionNumber >= 1 && p.PartitionNumber <= 4 &&
                            p.MbrType != 0 && p.MbrType != 5 && p.MbrType != 15 && p.MbrType != 133));
                        mbrCandidates.AddRange(parts.Where(delegate(NormalizedPartition p)
                        {
                            if (p.IsActive) return false;
                            if (p.PartitionNumber < 1 || p.PartitionNumber > 4) return false;
                            if (p.MbrType.HasValue)
                            {
                                int mt = p.MbrType.Value;
                                if (mt == 0 || mt == 5 || mt == 15 || mt == 133) return false;
                            }
                            return !string.IsNullOrEmpty(p.DriveLetter) ||
                                   !string.IsNullOrEmpty(p.MockProbeRoot) ||
                                   p.MockInspector != null ||
                                   (p.Size > 0 && p.Size <= 2L * 1024L * 1024L * 1024L);
                        }));

                        int bestMbrRank = 0;
                        for (int m = 0; m < mbrCandidates.Count; m++)
                        {
                            NormalizedPartition mp = mbrCandidates[m];
                            BootloaderPartitionProbeResult probe = ProbePartitionBootloaderState(d.Number, mp, BootloaderTypes.MbrActive, mp.IsActive);
                            int curRank = GetStateRank(probe.State);
                            if ((probe.State == BootloaderStates.Active ||
                                 probe.State == BootloaderStates.Both ||
                                 probe.State == BootloaderStates.Disabled ||
                                 probe.State == BootloaderStates.ManualCheck ||
                                 probe.State == BootloaderStates.MbrOsBlocked ||
                                 (mp.IsActive && probe.State == BootloaderStates.MountFail) ||
                                 probe.State == BootloaderStates.WinPeBlocked) &&
                                curRank > bestMbrRank)
                            {
                                bestMbrRank = curRank;
                                bootType = BootloaderTypes.MbrActive;
                                targetPartNum = mp.PartitionNumber;
                                targetLetter = mp.DriveLetter ?? "";
                                state = probe.State;
                                if (state == BootloaderStates.Active ||
                                    state == BootloaderStates.Both ||
                                    state == BootloaderStates.MbrOsBlocked ||
                                    state == BootloaderStates.WinPeBlocked)
                                {
                                    break;
                                }
                            }
                            else if (mp.IsActive && probe.State == BootloaderStates.Empty && bestMbrRank == 0)
                            {
                                bestMbrRank = 20;
                                bootType = BootloaderTypes.MbrActive;
                                targetPartNum = mp.PartitionNumber;
                                targetLetter = mp.DriveLetter ?? "";
                                state = BootloaderStates.Empty;
                            }
                        }
                    }
                    else if (isOsProtected)
                    {
                        state = BootloaderStates.ProtectedOs;
                    }
                }

                double sizeGb = d.Size > 0 ? Math.Round(d.Size / (1024.0 * 1024.0 * 1024.0), 1) : 0.0;
                string modelLabel = !string.IsNullOrWhiteSpace(d.FriendlyName)
                    ? d.FriendlyName.Trim()
                    : "내장 디스크";

                BootloaderDiskItem item = new BootloaderDiskItem();
                item.DiskNumber = d.Number;
                item.Model = modelLabel;
                item.SizeGB = sizeGb;
                item.PartitionStyle = style;
                item.IsProtected = isOsProtected || isWinPeMediaDisk || isDiskReadOnly || isVirtualDisk;
                item.IsWinPEMedia = isWinPeMediaDisk;
                item.IsReadOnly = isDiskReadOnly;
                item.IsVirtualDisk = isVirtualDisk;
                item.BootType = bootType;
                item.TargetPart = targetPartNum;
                item.TargetLetter = targetLetter;
                item.State = state;
                item.HasMicrosoftEfiBoot = hasMsBoot;

                BootloaderGuiStatusInfo guiSt = FormatGuiStatus(item);
                item.GuiStatusText = guiSt.Text;
                item.GuiSemanticKind = guiSt.Kind;
                item.GuiTooltip = guiSt.Tooltip;
                items.Add(item);
            }

            List<BootloaderDiskItem> actionable = items
                .Where(delegate(BootloaderDiskItem x) { return x.State == BootloaderStates.Active && !x.IsProtected; })
                .ToList();
            List<BootloaderDiskItem> manualWarn = items.Where(x => x.State == BootloaderStates.Both ||
                x.State == BootloaderStates.MbrOsBlocked || x.State == BootloaderStates.ManualCheck ||
                x.State == BootloaderStates.MountFail).ToList();
            List<BootloaderDiskItem> allConflicts = items.Where(x =>
                x.State == BootloaderStates.Active || manualWarn.Contains(x)).ToList();

            InternalBootloaderReport report = new InternalBootloaderReport();
            report.IsWinPE = isWinPE;
            report.UsedFallback = inventory.UsedFallback;
            report.Inventory = inventory;
            report.ClassifiedDisks = classified;
            report.BootDisk = bootDisk;
            report.SysDisk = sysDisk;
            report.SplitBoot = splitBoot;
            report.Items = items;
            report.ActionableConflictItems = actionable;
            report.ManualWarningItems = manualWarn;
            report.ConflictItems = allConflicts;
            report.HasBlockingRisk = splitBoot || allConflicts.Count > 0 ||
                (!isWinPE && (!bootDisk.HasValue || !sysDisk.HasValue));
            report.CanAutoRemediate = !splitBoot && actionable.Count > 0 &&
                (isWinPE || (bootDisk.HasValue && sysDisk.HasValue));
            return report;
        }

        public BootloaderActionResult ToggleBootloaderState(BootloaderDiskItem item, bool allowRestore)
        {
            if (item == null)
            {
                return new BootloaderActionResult
                {
                    Success = false,
                    Status = "SKIPPED",
                    Message = "대상 디스크가 선택되지 않았습니다."
                };
            }

            if (item.State == BootloaderStates.Active)
            {
                return ExecuteBootloaderAction(item, BootloaderActionModes.Disable);
            }

            if (item.State == BootloaderStates.Disabled && allowRestore)
            {
                return ExecuteBootloaderAction(item, BootloaderActionModes.Restore);
            }

            if (item.State == BootloaderStates.Both)
            {
                return new BootloaderActionResult
                {
                    Success = false,
                    Status = "BLOCKED",
                    DiskNumber = item.DiskNumber,
                    Message = "Disk " + item.DiskNumber + " : 활성 부트로더와 비활성 백업 폴더가 공존하여 수동 확인이 필요합니다."
                };
            }

            return new BootloaderActionResult
            {
                Success = false,
                Status = "SKIPPED",
                DiskNumber = item.DiskNumber,
                Message = "Disk " + item.DiskNumber + " : 전환 가능한 부트로더 상태가 아닙니다."
            };
        }

        public BootloaderActionResult ExecuteBootloaderAction(BootloaderDiskItem item, string mode)
        {
            if (item == null)
            {
                return new BootloaderActionResult
                {
                    Success = false,
                    Status = "SKIPPED",
                    Mode = mode ?? "",
                    Message = "대상 디스크 없음"
                };
            }

            if (item.IsWinPEMedia)
            {
                return BlockedResult(item.DiskNumber, mode, "Disk " + item.DiskNumber + " : WinPE 또는 설치 매체 디스크로 감지되어 보호됩니다.");
            }
            if (item.IsVirtualDisk)
            {
                return BlockedResult(item.DiskNumber, mode, "Disk " + item.DiskNumber + " : 가상 디스크로 보호되어 있습니다.");
            }
            if (item.IsReadOnly)
            {
                return BlockedResult(item.DiskNumber, mode, "Disk " + item.DiskNumber + " : 읽기 전용 디스크로 보호되어 있습니다.");
            }
            if (item.IsProtected)
            {
                return BlockedResult(item.DiskNumber, mode, "Disk " + item.DiskNumber + " : 현재 Windows 부팅 디스크로 보호되어 있습니다.");
            }

            // Defense-in-depth: re-verify live/mocked inventory so an external USB or WinPE disk can never be mutated
            if (mode != BootloaderActionModes.Disable && mode != BootloaderActionModes.Restore)
                return BlockedResult(item.DiskNumber, mode, "지원하지 않는 조치입니다.");
            BootloaderDiskItem current = ValidateTarget(item, false);
            if (current == null || current.State != (mode == BootloaderActionModes.Disable
                ? BootloaderStates.Active : BootloaderStates.Disabled))
                return BlockedResult(item.DiskNumber, mode, "디스크 보호 상태 또는 파티션 구성이 변경되었습니다. 다시 점검해 주세요.");
            item = current;

            if (item.TargetPart <= 0 || string.Equals(item.BootType, BootloaderTypes.None, StringComparison.OrdinalIgnoreCase))
            {
                return new BootloaderActionResult
                {
                    Success = false,
                    Status = "SKIPPED",
                    DiskNumber = item.DiskNumber,
                    Mode = mode ?? "",
                    Message = "Disk " + item.DiskNumber + " : 조치 대상 부트로더 파티션이 없습니다."
                };
            }

            bool isDisable = string.Equals(mode, BootloaderActionModes.Disable, StringComparison.OrdinalIgnoreCase);
            BootloaderActionResult mountedOutcome;
            try
            {
                mountedOutcome = InvokeWithWritablePartitionRoot(
                    item.DiskNumber,
                    item.TargetPart,
                    item.TargetLetter,
                    delegate(string rootPath)
                    {
                        if (!RootMatchesTarget(item, rootPath))
                            return BlockedResult(item.DiskNumber, mode, "대상 파티션을 확인할 수 없습니다.");
                        BootloaderRenameResult ren = RenameBootloaderInRoot(rootPath, item.BootType, mode);
                        if (!ren.Success)
                        {
                            string failMsg;
                            if (ren.Error == "OS_BLOCKED")
                                failMsg = "Windows 시스템 파일이 감지되어 자동 변경을 중단했습니다.";
                            else if (ren.Error == "WINPE_BLOCKED")
                                failMsg = "WinPE 또는 설치 매체가 감지되어 자동 변경을 중단했습니다.";
                            else if (ren.Error == "TARGET_STATE_CONFLICT")
                                failMsg = "Disk " + item.DiskNumber + " : 부트로더 폴더 상태가 충돌하여 수동 확인이 필요합니다.";
                            else
                                failMsg = "부트로더 이름 변경 실패: " + ren.Error;

                            return new BootloaderActionResult
                            {
                                Success = false,
                                Status = ren.Status,
                                DiskNumber = item.DiskNumber,
                                Mode = mode,
                                Message = failMsg
                            };
                        }

                        string warn = "";
                        if (string.Equals(item.BootType, BootloaderTypes.MbrActive, StringComparison.OrdinalIgnoreCase))
                        {
                            string dpCmd = isDisable ? "inactive" : "active";
                            string dpScript = "select disk " + item.DiskNumber + "\r\nselect partition " + item.TargetPart + "\r\n" + dpCmd + "\r\nexit\r\n";
                            ProcessRunResult dpRes = _processRunner.Run("diskpart.exe", "", dpScript, 30000, null);
                            if (dpRes.ExitCode != 0 || !_diskService.GetDiskPartitionsNormalized(item.DiskNumber, _diskService.GetDiskInventory())
                                .Any(p => p.PartitionNumber == item.TargetPart && p.IsActive == !isDisable))
                            {
                                warn = isDisable
                                    ? "파일 이름 변경은 완료했으나 diskpart inactive 설정에 실패했습니다."
                                    : "파일 복구는 완료했으나 diskpart active 설정에 실패했습니다.";
                            }
                        }

                        string okMsg;
                        if (string.Equals(item.BootType, BootloaderTypes.MbrActive, StringComparison.OrdinalIgnoreCase))
                        {
                            okMsg = isDisable
                                ? ("Disk " + item.DiskNumber + "의 잔존 MBR 부트로더를 비활성화했습니다.")
                                : ("Disk " + item.DiskNumber + "의 MBR 부트로더를 원래대로 복구했습니다.");
                        }
                        else
                        {
                            okMsg = isDisable
                                ? ("Disk " + item.DiskNumber + "의 잔존 EFI 부트로더를 비활성화했습니다.")
                                : ("Disk " + item.DiskNumber + "의 EFI 부트로더를 원래대로 복구했습니다.");
                        }

                        if (_diagnostics != null)
                        {
                            _diagnostics.LogInfo("STEP1_BOOTLOADER", okMsg + (!string.IsNullOrEmpty(warn) ? (" | " + warn) : ""));
                        }

                        return new BootloaderActionResult
                        {
                            Success = string.IsNullOrEmpty(warn),
                            Status = string.IsNullOrEmpty(warn) ? "CHANGED" : "PARTIAL",
                            DiskNumber = item.DiskNumber,
                            Mode = mode,
                            Message = string.IsNullOrEmpty(warn) ? okMsg : "MBR 활성 상태를 확인해 주세요.",
                            Warning = warn
                        };
                    });
            }
            catch (Exception ex)
            {
                if (_diagnostics != null) _diagnostics.CaptureExceptionAndSave("STEP1_BOOTLOADER", ex, mode, "");
                return new BootloaderActionResult { DiskNumber = item.DiskNumber, Mode = mode, Status = "FAILED",
                    Message = "처리 중 오류가 발생했습니다. 파티션 상태를 다시 확인해 주세요." };
            }

            if (mountedOutcome == null)
            {
                mountedOutcome = new BootloaderActionResult
                {
                    Success = false,
                    Status = "FAILED",
                    DiskNumber = item.DiskNumber,
                    Mode = mode ?? "",
                    Message = "Disk " + item.DiskNumber + "의 부트 파티션에 접근하지 못했습니다."
                };
            }

            if (!mountedOutcome.Success && _diagnostics != null)
                _diagnostics.LogError("STEP1_BOOTLOADER", mountedOutcome.Message + " " + mountedOutcome.Warning);
            return mountedOutcome;
        }

        public BootloaderBatchActionResult DisableAllActionableConflicts(InternalBootloaderReport report)
        {
            BootloaderBatchActionResult batch = new BootloaderBatchActionResult();
            if (report == null)
            {
                batch.SummaryMessage = "부트로더 점검 결과가 없습니다.";
                return batch;
            }

            if (report.SplitBoot)
            {
                batch.Success = false;
                batch.BlockedBySplitBoot = true;
                batch.SummaryMessage = string.Format(
                    "Disk {0}과 Disk {1}에 Windows와 부팅 파티션이 분리(Split-Boot)되어 있어 자동 정리를 차단했습니다.",
                    report.BootDisk.HasValue ? report.BootDisk.Value.ToString() : "?",
                    report.SysDisk.HasValue ? report.SysDisk.Value.ToString() : "?");
                return batch;
            }

            for (int i = 0; i < report.ActionableConflictItems.Count; i++)
            {
                BootloaderActionResult r = ExecuteBootloaderAction(report.ActionableConflictItems[i], BootloaderActionModes.Disable);
                batch.ItemResults.Add(r);
                if (r.Success) batch.ChangedCount++;
                else batch.FailedCount++;
            }

            batch.Success = batch.FailedCount == 0;
            batch.SummaryMessage = string.Format(
                "잔존 부트로더 정리 완료 · 변경 {0}건, 실패 {1}건",
                batch.ChangedCount,
                batch.FailedCount);
            return batch;
        }

        public string GetPartitionRootPreview(BootloaderDiskItem item)
        {
            if (item == null || item.TargetPart <= 0 || string.Equals(item.BootType, BootloaderTypes.None, StringComparison.OrdinalIgnoreCase))
                return "";

            string preview = InvokeWithWritablePartitionRoot(
                item.DiskNumber,
                item.TargetPart,
                item.TargetLetter,
                delegate(string rootPath)
                {
                    string[] entries = _fileSystem.GetRootPreviewEntries(rootPath, 12);
                    if (entries == null || entries.Length == 0) return "(empty)";
                    return string.Join("\r\n", entries);
                });

            return preview ?? "[마운트 실패]";
        }

        public List<string> FindRecoverableWindowsDirectories(InternalBootloaderReport report)
        {
            List<string> found = new List<string>();
            if (report == null || report.Inventory == null || report.ClassifiedDisks == null)
                return found;

            List<DiskRecord> internalDisks = report.ClassifiedDisks.InternalDisks;
            for (int i = 0; i < internalDisks.Count; i++)
            {
                DiskRecord disk = internalDisks[i];
                if (disk.IsVirtualDisk || !report.Items.Any(x => x.DiskNumber == disk.Number)) continue;
                List<NormalizedPartition> parts = GetPartitionsForDisk(disk, report.Inventory);
                if (HasWinPeMediaOnDisk(disk.Number, parts)) continue;

                for (int p = 0; p < parts.Count; p++)
                {
                    NormalizedPartition part = parts[p];
                    string dl = (part.DriveLetter ?? "").Trim().TrimEnd(':', '\\');
                    if (string.IsNullOrEmpty(dl) || string.Equals(dl, "X", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string root = dl.ToUpperInvariant() + @":\";
                    IBootVolumeInspector insp = part.MockInspector ?? _fileSystem.OpenRootInspector(root);
                    PartitionMediaGuardResult guard = EvaluatePartitionMediaGuard(insp);
                    if (guard.HasOs && !guard.HasWinPE)
                    {
                        string winDir = dl.ToUpperInvariant() + @":\Windows";
                        if (!found.Contains(winDir, StringComparer.OrdinalIgnoreCase))
                            found.Add(winDir);
                    }
                }
            }
            return found;
        }

        public BcdbootRecoveryResult RepairWindowsBootWithBcdboot(
            string windowsDirectory, string targetEspDriveLetter, string firmwareType)
        {
            string letter = (targetEspDriveLetter ?? "").TrimEnd(':');
            if (!IsWinPeEnvironment() || !Regex.IsMatch(letter, @"^[A-Za-z]$"))
                return new BcdbootRecoveryResult { Blocked = true, Message = "WinPE에서 복구할 EFI 파티션을 지정해 주세요." };
            var item = ScanInternalBootloaders().Items.FirstOrDefault(x =>
                string.Equals(x.TargetLetter, letter, StringComparison.OrdinalIgnoreCase));
            return RepairWindowsBootOnEspPartition(windowsDirectory, item, firmwareType);
        }

        private BcdbootRecoveryResult RunBcdboot(
            string windowsDirectory,
            string targetEspDriveLetter,
            string firmwareType)
        {
            BcdbootRecoveryResult res = new BcdbootRecoveryResult();
            string winDir = (windowsDirectory ?? "").Trim().TrimEnd('\\');
            string fw = string.IsNullOrWhiteSpace(firmwareType) ? "UEFI" : firmwareType.Trim().ToUpperInvariant();
            res.WindowsDirectory = winDir;
            res.FirmwareType = fw;

            if (!Regex.IsMatch(winDir, @"^[A-Za-z]:\\Windows$", RegexOptions.IgnoreCase) ||
                fw != "UEFI" || !FindRecoverableWindowsDirectories(ScanInternalBootloaders()).Contains(winDir, StringComparer.OrdinalIgnoreCase))
            {
                res.Blocked = true;
                res.Message = "내장 디스크의 Windows 폴더와 UEFI 복구 방식을 확인해 주세요.";
                return res;
            }

            string winRootDrive = Path.GetPathRoot(winDir) ?? "";
            if (!string.IsNullOrEmpty(winRootDrive))
            {
                PartitionMediaGuardResult srcGuard = EvaluatePartitionMediaGuard(_fileSystem.OpenRootInspector(winRootDrive));
                if (srcGuard.HasWinPE)
                {
                    res.Blocked = true;
                    res.Message = "WinPE 매체 파티션은 bcdboot 복구 대상으로 사용할 수 없습니다.";
                    return res;
                }
            }

            if (!_fileSystem.FileExists(winDir + @"\System32\ntoskrnl.exe"))
            {
                res.Blocked = true;
                res.Message = "지정한 Windows 폴더에서 System32\\ntoskrnl.exe를 확인할 수 없습니다: " + winDir;
                return res;
            }

            string espLetter = (targetEspDriveLetter ?? "").Trim().TrimEnd(':', '\\').ToUpperInvariant();
            res.TargetEspLetter = espLetter;

            if (!string.IsNullOrEmpty(espLetter))
            {
                if (string.Equals(espLetter, "X", StringComparison.OrdinalIgnoreCase))
                {
                    res.Blocked = true;
                    res.Message = "WinPE X: 드라이브에는 bcdboot 부트 파일을 기록할 수 없습니다.";
                    return res;
                }
                PartitionMediaGuardResult dstGuard = EvaluatePartitionMediaGuard(_fileSystem.OpenRootInspector(espLetter + @":\"));
                if (dstGuard.HasWinPE || dstGuard.HasOs)
                {
                    res.Blocked = true;
                    res.Message = "WinPE 또는 외장 부팅 매체에는 bcdboot를 실행할 수 없습니다.";
                    return res;
                }
            }

            string args = string.Format("\"{0}\" /s {1}: /f {2}", winDir, espLetter, fw);

            ProcessRunResult procRes;
            try { procRes = _processRunner.Run("bcdboot.exe", args, null, 30000, null); }
            catch (Exception ex)
            {
                if (_diagnostics != null) _diagnostics.CaptureExceptionAndSave("BCDBOOT_RECOVERY", ex, "WinPE", "");
                res.Message = "Windows 부팅 구성 복구를 실행하지 못했습니다.";
                return res;
            }
            res.ExitCode = procRes.ExitCode;
            res.OutputLines = new List<string>(procRes.Lines);
            res.Success = (procRes.ExitCode == 0);
            res.Message = res.Success
                ? "Windows 부팅 구성(bcdboot) 복구가 완료되었습니다."
                : ("bcdboot 실행 실패 (ExitCode=" + procRes.ExitCode + ")");

            if (_diagnostics != null)
            {
                if (res.Success) _diagnostics.LogInfo("BCDBOOT_RECOVERY", res.Message + " | args=" + args);
                else _diagnostics.LogError("BCDBOOT_RECOVERY", res.Message + " | args=" + args);
            }

            return res;
        }

        public BcdbootRecoveryResult RepairWindowsBootOnEspPartition(
            string windowsDirectory,
            BootloaderDiskItem targetEspDiskItem,
            string firmwareType)
        {
            if (targetEspDiskItem == null)
            {
                return new BcdbootRecoveryResult
                {
                    Blocked = true,
                    Message = "복구 대상 EFI 디스크가 선택되지 않았습니다."
                };
            }

            targetEspDiskItem = ValidateTarget(targetEspDiskItem, true);
            if (targetEspDiskItem == null)
            {
                return new BcdbootRecoveryResult
                {
                    Blocked = true,
                    Message = "WinPE 또는 외장 USB 디스크에는 bcdboot 복구를 실행할 수 없습니다."
                };
            }

            BcdbootRecoveryResult outcome = InvokeWithWritablePartitionRoot(
                targetEspDiskItem.DiskNumber,
                targetEspDiskItem.TargetPart,
                targetEspDiskItem.TargetLetter,
                delegate(string rootPath)
                {
                    string drvLetter = (!string.IsNullOrEmpty(rootPath) && rootPath.Length >= 2 && rootPath[1] == ':')
                        ? rootPath[0].ToString()
                        : "";
                    if (string.IsNullOrEmpty(drvLetter))
                    {
                        return new BcdbootRecoveryResult
                        {
                            Success = false,
                            Message = "EFI 파티션 드라이브 문자를 할당하지 못했습니다."
                        };
                    }
                    if (!RootMatchesTarget(targetEspDiskItem, rootPath))
                        return new BcdbootRecoveryResult { Blocked = true, Message = "EFI 파티션을 확인할 수 없습니다." };
                    return RunBcdboot(windowsDirectory, drvLetter, firmwareType);
                });

            return outcome ?? new BcdbootRecoveryResult
            {
                Success = false,
                Message = "EFI 파티션 임시 마운트에 실패했습니다."
            };
        }

        public static BootloaderGuiStatusInfo FormatGuiStatus(BootloaderDiskItem item)
        {
            BootloaderGuiStatusInfo info = new BootloaderGuiStatusInfo();
            if (item == null) return info;

            switch (item.State)
            {
                case BootloaderStates.Protected:
                case BootloaderStates.ProtectedOs:
                    info.Text = "현재 Windows 보호됨";
                    info.Kind = "OK";
                    info.Tooltip = "현재 Windows가 실행 중인 디스크이므로 변경 대상에서 자동 제외됩니다.";
                    break;
                case BootloaderStates.WinPeMedia:
                case BootloaderStates.WinPeBlocked:
                    info.Text = "WinPE 매체 보호됨";
                    info.Kind = "Info";
                    info.Tooltip = "WinPE 또는 설치 매체로 감지되어 자동으로 보호됩니다.";
                    break;
                case BootloaderStates.VirtualProtected:
                    info.Text = "가상 디스크 보호됨";
                    info.Kind = "Info";
                    info.Tooltip = "마운트된 가상 디스크 이미지이므로 변경 대상에서 자동 제외됩니다.";
                    break;
                case BootloaderStates.ReadOnlyProtected:
                    info.Text = "읽기 전용 보호됨";
                    info.Kind = "Info";
                    info.Tooltip = "쓰기 금지 디스크이므로 변경 대상에서 자동으로 보호됩니다.";
                    break;
                case BootloaderStates.Active:
                    if (string.Equals(item.BootType, BootloaderTypes.MbrActive, StringComparison.OrdinalIgnoreCase))
                    {
                        info.Text = "충돌 위험 · 잔존 MBR";
                        info.Kind = "Error";
                        info.Tooltip = "보조 디스크에 활성 MBR 부트로더가 남아 있습니다. SID 변경 후 부팅 충돌을 막기 위해 정리가 필요합니다.";
                    }
                    else
                    {
                        info.Text = "충돌 위험 · 잔존 EFI";
                        info.Kind = "Error";
                        info.Tooltip = "보조 디스크에 잔존 EFI 부트로더가 남아 있습니다. SID 변경 후 부팅 충돌을 막기 위해 정리가 필요합니다.";
                    }
                    break;
                case BootloaderStates.ManualCheck:
                    info.Text = "부팅 파일 확인 필요";
                    info.Kind = "Warn";
                    info.Tooltip = "Windows 부트로더 구성을 확인할 수 없어 자동 변경을 차단했습니다.";
                    break;
                case BootloaderStates.Both:
                    info.Text = "수동 확인 필요";
                    info.Kind = "Warn";
                    info.Tooltip = "활성 부트로더와 비활성 백업 폴더가 함께 있어 자동 변경을 중단했습니다.";
                    break;
                case BootloaderStates.MbrOsBlocked:
                    info.Text = "구형 OS 공존 주의";
                    info.Kind = "Warn";
                    info.Tooltip = "구형 Windows와 부트로더가 같은 파티션에 함께 있어 자동 변경을 차단했습니다.";
                    break;
                case BootloaderStates.Disabled:
                    info.Text = "정리 완료 · 복구 가능";
                    info.Kind = "Info";
                    info.Tooltip = "잔존 부트로더가 비파괴 방식으로 비활성화되었습니다. 필요 시 언제든 원래대로 복구할 수 있습니다.";
                    break;
                case BootloaderStates.OsBlocked:
                    info.Text = "OS 파티션 보호됨";
                    info.Kind = "Info";
                    info.Tooltip = "Windows 시스템 파일이 확인되어 변경을 차단했습니다.";
                    break;
                case BootloaderStates.Empty:
                case BootloaderStates.NoBootloader:
                    info.Text = "이상 없음";
                    info.Kind = "Neutral";
                    info.Tooltip = "충돌을 일으킬 잔존 부트로더가 발견되지 않았습니다.";
                    break;
                case BootloaderStates.MountFail:
                    info.Text = "접근 불가";
                    info.Kind = "Warn";
                    info.Tooltip = "부트 파티션에 임시로 접근하지 못했습니다.";
                    break;
                default:
                    info.Text = item.State;
                    info.Kind = "Neutral";
                    break;
            }

            return info;
        }

        private List<NormalizedPartition> GetPartitionsForDisk(DiskRecord disk, DiskInventory inventory)
        {
            if (disk == null) return new List<NormalizedPartition>();
            if (disk.MockPartitions != null)
            {
                return disk.MockPartitions
                    .OrderBy(delegate(NormalizedPartition p) { return p.PartitionNumber; })
                    .ToList();
            }
            return _diskService.GetDiskPartitionsNormalized(disk.Number, inventory);
        }

        private static string ResolvePartitionStyle(DiskRecord disk, IList<NormalizedPartition> parts)
        {
            string style = disk != null && !string.IsNullOrEmpty(disk.PartitionStyle) ? disk.PartitionStyle : "Unknown";
            if (style != "GPT" && style != "MBR" && parts != null)
            {
                if (parts.Any(delegate(NormalizedPartition p) { return p.IsEsp || !string.IsNullOrEmpty(p.GptType); }))
                    return "GPT";
                if (parts.Any(delegate(NormalizedPartition p) { return p.MbrType.HasValue; }))
                    return "MBR";
            }
            return style;
        }

        private static int GetStateRank(string state)
        {
            int rank;
            return StatePriorityMap.TryGetValue(state ?? "", out rank) ? rank : 5;
        }

        private bool HasWinPeMediaOnDisk(int diskNumber, IList<NormalizedPartition> parts)
        {
            if (parts == null || parts.Count == 0) return false;

            for (int i = 0; i < parts.Count; i++)
            {
                NormalizedPartition p = parts[i];
                if (!string.IsNullOrEmpty(p.FileSystemLabel) && WinPeVolumeLabelRegex.IsMatch(p.FileSystemLabel.Trim()))
                {
                    return true;
                }

                bool ownsRaw;
                IBootVolumeInspector insp = TryOpenReadOnlyInspector(diskNumber, p, out ownsRaw);
                if (insp != null)
                {
                    try
                    {
                        PartitionMediaGuardResult g = EvaluatePartitionMediaGuard(insp);
                        if (g.HasWinPE) return true;
                    }
                    finally
                    {
                        if (ownsRaw)
                        {
                            IDisposable disp = insp as IDisposable;
                            if (disp != null) disp.Dispose();
                        }
                    }
                }
            }

            return _diskService.TestSiblingPartitionsForWinPE(diskNumber, parts);
        }

        private IBootVolumeInspector TryOpenReadOnlyInspector(int diskNumber, NormalizedPartition p, out bool ownsDisposable)
        {
            ownsDisposable = false;
            if (p == null) return null;

            if (p.MockInspector != null)
                return p.MockInspector;

            if (!string.IsNullOrEmpty(p.MockProbeRoot) && _fileSystem.DirectoryExists(p.MockProbeRoot))
                return _fileSystem.OpenRootInspector(p.MockProbeRoot);

            if (!string.IsNullOrEmpty(p.DriveLetter))
            {
                string dlRoot = p.DriveLetter.Trim().TrimEnd(':', '\\') + @":\";
                if (_fileSystem.DirectoryExists(dlRoot))
                    return _fileSystem.OpenRootInspector(dlRoot);
            }

            if (!string.IsNullOrEmpty(p.VolumePath) && _fileSystem.DirectoryExists(p.VolumePath))
                return _fileSystem.OpenRootInspector(p.VolumePath);

            if (p.Offset.HasValue && p.Offset.Value > 0 && p.Size > 0)
            {
                IBootVolumeInspector rawInsp;
                if (_diskService.StorageBackend.TryOpenRawFatPartition(diskNumber, p.Offset.Value, p.Size, null, out rawInsp))
                {
                    ownsDisposable = true;
                    return rawInsp;
                }
            }

            return null;
        }

        private BootloaderPartitionProbeResult ProbePartitionBootloaderState(
            int diskNumber,
            NormalizedPartition part,
            string bootType,
            bool isActiveFlag)
        {
            bool ownsRaw;
            IBootVolumeInspector fastInsp = TryOpenReadOnlyInspector(diskNumber, part, out ownsRaw);
            if (fastInsp != null)
            {
                try
                {
                    return InspectBootloaderPartition(fastInsp, bootType, isActiveFlag);
                }
                finally
                {
                    if (ownsRaw)
                    {
                        IDisposable disp = fastInsp as IDisposable;
                        if (disp != null) disp.Dispose();
                    }
                }
            }

            BootloaderPartitionProbeResult mountFail = new BootloaderPartitionProbeResult { State = BootloaderStates.MountFail };
            return _diskService.InvokeWithEspMount<BootloaderPartitionProbeResult>(
                diskNumber,
                part.PartitionNumber,
                part.DriveLetter,
                delegate(string drv)
                {
                    IBootVolumeInspector mountedInsp = _fileSystem.OpenRootInspector(drv + @":\");
                    return InspectBootloaderPartition(mountedInsp, bootType, isActiveFlag);
                },
                mountFail);
        }

        private T InvokeWithWritablePartitionRoot<T>(
            int diskNumber,
            int partitionNumber,
            string existingLetter,
            Func<string, T> action) where T : class
        {
            if (!string.IsNullOrEmpty(existingLetter))
            {
                string cleanLtr = existingLetter.Trim().TrimEnd(':', '\\');
                if (cleanLtr.Length == 1 && char.IsLetter(cleanLtr[0]))
                {
                    string directRoot = char.ToUpperInvariant(cleanLtr[0]) + @":\";
                    if (_fileSystem.DirectoryExists(directRoot))
                    {
                        return action(directRoot);
                    }
                }
                else if (_fileSystem.DirectoryExists(existingLetter))
                {
                    return action(existingLetter);
                }
            }

            return _diskService.InvokeWithEspMount<T>(
                diskNumber,
                partitionNumber,
                existingLetter,
                delegate(string mountedDrv)
                {
                    return action(mountedDrv + @":\");
                },
                null);
        }

        // 화면에서 전달받은 문자나 보호 플래그는 조치 권한의 근거로 쓰지 않는다.
        private BootloaderDiskItem ValidateTarget(BootloaderDiskItem requested, bool recovery)
        {
            try
            {
                var report = ScanInternalBootloaders();
                if (report.SplitBoot || (recovery && !report.IsWinPE) ||
                    (!report.IsWinPE && (!report.BootDisk.HasValue || !report.SysDisk.HasValue)))
                    return null;
                var current = report.Items.SingleOrDefault(x => x.DiskNumber == requested.DiskNumber);
                if (current == null || current.IsProtected || current.TargetPart < 1 ||
                    current.TargetPart != requested.TargetPart || current.BootType != requested.BootType ||
                    current.Model != requested.Model || current.SizeGB != requested.SizeGB ||
                    current.PartitionStyle != requested.PartitionStyle ||
                    !string.Equals(current.TargetLetter, requested.TargetLetter, StringComparison.OrdinalIgnoreCase) ||
                    current.State == BootloaderStates.MountFail || current.State == BootloaderStates.Both ||
                    current.State == BootloaderStates.ManualCheck ||
                    current.State == BootloaderStates.OsBlocked || current.State == BootloaderStates.WinPeBlocked)
                    return null;
                if (recovery && current.BootType != BootloaderTypes.GptEfi) return null;

                var disk = report.ClassifiedDisks.InternalDisks.Single(d => d.Number == current.DiskNumber);
                foreach (var part in GetPartitionsForDisk(disk, report.Inventory))
                {
                    if (part.PartitionNumber == current.TargetPart ||
                        string.Equals(part.GptType, BootConstants.GptMsrGuid, StringComparison.OrdinalIgnoreCase) ||
                        part.MbrType == 5 || part.MbrType == 15 || part.MbrType == 133) continue;
                    bool owns;
                    var inspector = TryOpenReadOnlyInspector(disk.Number, part, out owns);
                    if (inspector == null) return null;
                    try
                    {
                        if (EvaluatePartitionMediaGuard(inspector).HasWinPE) return null;
                    }
                    finally
                    {
                        if (owns && inspector is IDisposable) ((IDisposable)inspector).Dispose();
                    }
                }
                return current;
            }
            catch (Exception ex)
            {
                if (_diagnostics != null) _diagnostics.CaptureExceptionAndSave("STEP1", ex, "대상 재검증", "");
                return null;
            }
        }

        private bool RootMatchesTarget(BootloaderDiskItem item, string root)
        {
            if (!Regex.IsMatch(root ?? "", @"^[A-Za-z]:\\$") ||
                Regex.IsMatch(root, @"^[CX]:", RegexOptions.IgnoreCase)) return false;
            var inventory = _diskService.GetDiskInventory();
            var disks = _diskService.GetDiskNumbersForPath(root, inventory);
            return disks.Count == 1 && disks[0] == item.DiskNumber &&
                _diskService.GetDiskPartitionsNormalized(item.DiskNumber, inventory).Any(p =>
                    p.PartitionNumber == item.TargetPart &&
                    string.Equals(p.DriveLetter, root.Substring(0, 1), StringComparison.OrdinalIgnoreCase));
        }

        private static BootloaderActionResult BlockedResult(int diskNumber, string mode, string message)
        {
            return new BootloaderActionResult
            {
                Success = false,
                Status = "BLOCKED",
                DiskNumber = diskNumber,
                Mode = mode ?? "",
                Message = message
            };
        }

        private static string NormalizeRootWithoutTrailingSlash(string rootPath)
        {
            return (rootPath ?? "").Trim().TrimEnd('\\');
        }
    }
}
