using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AsanSidChangeTool.Models;
using AsanSidChangeTool.Services;
using OneClickUsbBoot.Core.Models;
using OneClickUsbBoot.Core.Services;

namespace AsanSidChangeTool.Tests
{
    public sealed class BootloaderConflictTests
    {
        [Fact]
        public void SecondaryGptEsp_DetectsResidualMicrosoftEfi_AndTogglesEfiToEfiOldAndBack()
        {
            MockStorageBackend storage = CreateBaseOsDisk0Storage();
            storage.Disks = new NativeDiskRecord[]
            {
                storage.Disks[0],
                new NativeDiskRecord
                {
                    Number = 1,
                    FriendlyName = "Samsung SSD 860 EVO 500GB",
                    BusType = "SATA",
                    ContainerId = BootConstants.BaseInternalContainerGuid,
                    IsOnline = true,
                    Size = 500L * 1024 * 1024 * 1024
                }
            };
            storage.Layouts[1] = new NativeDiskLayout
            {
                PartitionStyle = "GPT",
                Partitions = new NativePartitionRecord[]
                {
                    new NativePartitionRecord { PartitionNumber = 1, Offset = 1048576, Size = 104857600, GptType = BootConstants.GptEfiGuid },
                    new NativePartitionRecord { PartitionNumber = 2, Offset = 105906176, Size = 499000000000L, GptType = "{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}" }
                }
            };
            storage.Volumes = new NativeVolumeRecord[]
            {
                new NativeVolumeRecord
                {
                    VolumePath = @"\\?\Volume{11111111-0000-0000-0000-000000000012}",
                    AccessPaths = new string[] { @"T:\" },
                    Extents = new NativeVolumeExtent[] { new NativeVolumeExtent { DiskNumber = 1, Offset = 105906176 } },
                    PartitionNumber = 2, FileSystem = "NTFS"
                },
                storage.Volumes[0],
                storage.Volumes[1],
                new NativeVolumeRecord
                {
                    VolumePath = @"\\?\Volume{11111111-0000-0000-0000-000000000011}\",
                    AccessPaths = new string[] { @"S:\" },
                    Extents = new NativeVolumeExtent[] { new NativeVolumeExtent { DiskNumber = 1, Offset = 1048576 } },
                    PartitionNumber = 1,
                    FileSystem = "FAT32"
                }
            };

            InMemoryBootloaderFileSystem fs = new InMemoryBootloaderFileSystem();
            fs.AddDirectory(@"T:\");
            fs.AddFile(@"C:\Windows\System32\ntoskrnl.exe", "kernel", FileAttributes.Normal);
            fs.AddFile(@"S:\EFI\Microsoft\Boot\bootmgfw.efi", "efi", FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.Hidden);
            fs.AddFile(@"S:\EFI\Microsoft\Boot\BCD", "bcd", FileAttributes.System);
            fs.SetAttributes(@"S:\EFI", FileAttributes.Directory | FileAttributes.Hidden | FileAttributes.System);

            MockProcessRunner proc = new MockProcessRunner();
            DiskInventoryService diskSvc = new DiskInventoryService(storage, proc, new MockEfiSignatureVerifier());
            BootloaderConflictService svc = new BootloaderConflictService(diskSvc, proc, fs, null);

            InternalBootloaderReport report = svc.ScanInternalBootloaders(false);
            Assert.False(report.SplitBoot, "Single OS/EFI disk 0 should not be Split-Boot");
            Assert.True(report.HasBlockingRisk, "Residual GPT EFI on Disk 1 creates blocking risk");
            Assert.True(report.CanAutoRemediate, "Actionable GPT EFI conflict can be auto-remediated");
            Assert.Equal(2, report.Items.Count, "Two internal disks reported");

            BootloaderDiskItem disk0 = report.Items.First(delegate(BootloaderDiskItem x) { return x.DiskNumber == 0; });
            BootloaderDiskItem disk1 = report.Items.First(delegate(BootloaderDiskItem x) { return x.DiskNumber == 1; });
            Assert.True(disk0.IsProtected, "OS Disk 0 is protected");
            Assert.Equal(BootloaderStates.Protected, disk0.State, "OS Disk 0 state is PROTECTED");

            Assert.False(disk1.IsProtected, "Secondary internal Disk 1 is actionable");
            Assert.Equal(BootloaderTypes.GptEfi, disk1.BootType, "Disk 1 BootType is GPT_EFI");
            Assert.Equal(BootloaderStates.Active, disk1.State, "Disk 1 residual EFI detected as ACTIVE");
            Assert.True(disk1.HasMicrosoftEfiBoot, "Disk 1 recognized \\EFI\\Microsoft\\Boot");

            // Attempt to touch protected Disk 0 must be blocked!
            disk1.TargetLetter = "C";
            Assert.False(svc.ExecuteBootloaderAction(disk1, BootloaderActionModes.Disable).Success, "변조된 문자 차단");
            disk1.TargetLetter = "S";
            storage.Disks[1].IsRemovable = true;
            Assert.False(svc.ExecuteBootloaderAction(disk1, BootloaderActionModes.Disable).Success, "고정 버스 이동식 디스크 차단");
            storage.Disks[1].IsRemovable = false;
            storage.Disks[1].IsReadOnly = true;
            Assert.False(svc.ExecuteBootloaderAction(disk1, BootloaderActionModes.Disable).Success, "점검 후 읽기 전용 변경 차단");
            storage.Disks[1].IsReadOnly = false;
            BootloaderActionResult protTry = svc.ExecuteBootloaderAction(disk0, BootloaderActionModes.Disable);
            Assert.False(protTry.Success, "Modifying OS Disk 0 is blocked");
            Assert.Equal("BLOCKED", protTry.Status, "OS Disk 0 status is BLOCKED");

            // Disable Disk 1 (EFI -> EFI_OLD)
            BootloaderBatchActionResult batch = svc.DisableAllActionableConflicts(report);
            Assert.True(batch.Success, "Batch disable succeeds");
            Assert.Equal(1, batch.ChangedCount, "1 disk disabled");
            Assert.False(fs.DirectoryExists(@"S:\EFI"), "S:\\EFI renamed away");
            Assert.True(fs.DirectoryExists(@"S:\EFI_OLD\Microsoft\Boot"), "S:\\EFI_OLD\\Microsoft\\Boot preserved non-destructively");

            InternalBootloaderReport afterDisable = svc.ScanInternalBootloaders(false);
            Assert.False(afterDisable.HasBlockingRisk, "No blocking risk after EFI -> EFI_OLD");
            BootloaderDiskItem disk1Disabled = afterDisable.Items.First(delegate(BootloaderDiskItem x) { return x.DiskNumber == 1; });
            Assert.Equal(BootloaderStates.Disabled, disk1Disabled.State, "Disk 1 state is DISABLED");

            // Bidirectional toggle in WinPE / Manager (EFI_OLD -> EFI)
            BootloaderActionResult restored = svc.ToggleBootloaderState(disk1Disabled, true);
            Assert.True(restored.Success, "Restore EFI_OLD -> EFI succeeds");
            Assert.True(fs.DirectoryExists(@"S:\EFI\Microsoft\Boot"), "S:\\EFI\\Microsoft\\Boot restored");
            Assert.False(fs.DirectoryExists(@"S:\EFI_OLD"), "S:\\EFI_OLD removed on restore");
        }

        [Fact]
        public void SecondaryMbrActive_DetectsBootmgrAndBcd_DisablesWithDiskpartInactive_AndRestoresActive()
        {
            MockStorageBackend storage = CreateBaseOsDisk0Storage();
            storage.Disks = new NativeDiskRecord[]
            {
                storage.Disks[0],
                new NativeDiskRecord
                {
                    Number = 1,
                    FriendlyName = "WD Blue 1TB HDD",
                    BusType = "SATA",
                    ContainerId = BootConstants.BaseInternalContainerGuid,
                    IsOnline = true,
                    Size = 1000L * 1024 * 1024 * 1024
                }
            };
            NativePartitionRecord mbrPart1 = new NativePartitionRecord
            {
                PartitionNumber = 1,
                Offset = 1048576,
                Size = 104857600,
                MbrType = 7,
                IsActive = true
            };
            storage.Layouts[1] = new NativeDiskLayout
            {
                PartitionStyle = "MBR",
                DiskSignature = 0x11223344U,
                Partitions = new NativePartitionRecord[] { mbrPart1 }
            };
            storage.Volumes = new NativeVolumeRecord[]
            {
                storage.Volumes[0],
                storage.Volumes[1],
                new NativeVolumeRecord
                {
                    VolumePath = @"\\?\Volume{22222222-0000-0000-0000-000000000022}\",
                    AccessPaths = new string[] { @"M:\" },
                    Extents = new NativeVolumeExtent[] { new NativeVolumeExtent { DiskNumber = 1, Offset = 1048576 } },
                    PartitionNumber = 1,
                    FileSystem = "NTFS"
                }
            };

            InMemoryBootloaderFileSystem fs = new InMemoryBootloaderFileSystem();
            fs.AddFile(@"C:\Windows\System32\ntoskrnl.exe", "kernel", FileAttributes.Normal);
            fs.AddFile(@"M:\bootmgr", "bootmgr", FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.Hidden);
            fs.AddFile(@"M:\Boot\BCD", "bcd", FileAttributes.System | FileAttributes.Hidden);

            MockProcessRunner proc = new MockProcessRunner();
            proc.Handler = delegate(string exe, string args, string stdin)
            {
                if (string.Equals(exe, "diskpart.exe", StringComparison.OrdinalIgnoreCase))
                {
                    if (stdin.IndexOf("\r\ninactive\r\n", StringComparison.OrdinalIgnoreCase) >= 0)
                        mbrPart1.IsActive = false;
                    else if (stdin.IndexOf("\r\nactive\r\n", StringComparison.OrdinalIgnoreCase) >= 0)
                        mbrPart1.IsActive = true;
                    return MockProcessRunner.Ok("DiskPart succeeded.");
                }
                return MockProcessRunner.Ok();
            };

            DiskInventoryService diskSvc = new DiskInventoryService(storage, proc, new MockEfiSignatureVerifier());
            BootloaderConflictService svc = new BootloaderConflictService(diskSvc, proc, fs, null);

            InternalBootloaderReport rep1 = svc.ScanInternalBootloaders(false);
            BootloaderDiskItem mbrItem = rep1.Items.First(delegate(BootloaderDiskItem x) { return x.DiskNumber == 1; });
            Assert.Equal(BootloaderTypes.MbrActive, mbrItem.BootType, "Detected MBR_ACTIVE");
            Assert.Equal(BootloaderStates.Active, mbrItem.State, "Active MBR bootloader flagged ACTIVE");

            BootloaderActionResult disRes = svc.ExecuteBootloaderAction(mbrItem, BootloaderActionModes.Disable);
            Assert.True(disRes.Success, "MBR disable succeeded");
            Assert.True(fs.FileExists(@"M:\bootmgr_OLD"), "bootmgr renamed to bootmgr_OLD");
            Assert.True(fs.FileExists(@"M:\Boot_OLD\BCD"), "Boot renamed to Boot_OLD");
            Assert.False(mbrPart1.IsActive, "diskpart inactive cleared MBR active flag");

            // Even with IsActive == false, re-scan must recognize DISABLED so WinPE can restore it!
            InternalBootloaderReport rep2 = svc.ScanInternalBootloaders(false);
            BootloaderDiskItem mbrDisabled = rep2.Items.First(delegate(BootloaderDiskItem x) { return x.DiskNumber == 1; });
            Assert.Equal(BootloaderStates.Disabled, mbrDisabled.State, "Inactive _OLD MBR partition recognized as DISABLED");

            BootloaderActionResult resRes = svc.ExecuteBootloaderAction(mbrDisabled, BootloaderActionModes.Restore);
            Assert.True(resRes.Success, "MBR restore succeeded");
            Assert.True(fs.FileExists(@"M:\bootmgr"), "bootmgr restored");
            Assert.True(fs.FileExists(@"M:\Boot\BCD"), "Boot\\BCD restored");
            Assert.True(mbrPart1.IsActive, "diskpart active restored MBR active flag");
        }

        [Fact]
        public void MbrRenamePartialFailure_RollsBackBootmgrRenameAtomically()
        {
            InMemoryBootloaderFileSystem fs = new InMemoryBootloaderFileSystem();
            fs.AddFile(@"M:\bootmgr", "bm", FileAttributes.ReadOnly);
            fs.AddFile(@"M:\Boot\BCD", "bcd", FileAttributes.Normal);
            fs.FailRenameDirectoryContaining = @"M:\Boot";

            MockStorageBackend storage = CreateBaseOsDisk0Storage();
            MockProcessRunner proc = new MockProcessRunner();
            BootloaderConflictService svc = new BootloaderConflictService(
                new DiskInventoryService(storage, proc, new MockEfiSignatureVerifier()),
                proc,
                fs,
                null);

            AddAuxiliaryPartition(storage, "M", false);
            var res = svc.ExecuteBootloaderAction(svc.ScanInternalBootloaders().Items.Last(), BootloaderActionModes.Disable);
            Assert.False(res.Success, "Rename fails when Boot folder cannot be renamed");
            Assert.Equal("FAILED", res.Status, "Status is FAILED");
            Assert.True(fs.FileExists(@"M:\bootmgr"), "bootmgr rolled back to original name");
            Assert.False(fs.FileExists(@"M:\bootmgr_OLD"), "bootmgr_OLD cleaned up on rollback");
        }

        [Fact]
        public void SplitBootConfiguration_ProtectsBothDisks_SetsSplitBootTrue_AndBlocksAutoRemediation()
        {
            MockStorageBackend storage = CreateBaseOsDisk0Storage();
            // Disk 0 holds C:\ (BootDisk = 0), Disk 1 holds System EFI \Device\HarddiskVolume20 (SysDisk = 1)
            storage.SystemPartitionNtDevice = @"\Device\HarddiskVolume20";
            storage.DosDeviceMap[@"Volume{20202020-0000-0000-0000-000000000020}"] = @"\Device\HarddiskVolume20";
            storage.Disks = new NativeDiskRecord[]
            {
                storage.Disks[0],
                new NativeDiskRecord
                {
                    Number = 1,
                    FriendlyName = "Legacy System ESP Disk",
                    BusType = "SATA",
                    ContainerId = BootConstants.BaseInternalContainerGuid,
                    IsOnline = true,
                    Size = 256L * 1024 * 1024 * 1024
                }
            };
            storage.Layouts[1] = new NativeDiskLayout
            {
                PartitionStyle = "GPT",
                Partitions = new NativePartitionRecord[]
                {
                    new NativePartitionRecord { PartitionNumber = 1, Offset = 1048576, Size = 104857600, GptType = BootConstants.GptEfiGuid }
                }
            };
            storage.Volumes = new NativeVolumeRecord[]
            {
                storage.Volumes[1], // C:\ on Disk 0
                new NativeVolumeRecord
                {
                    VolumePath = @"\\?\Volume{20202020-0000-0000-0000-000000000020}",
                    AccessPaths = new string[] { @"S:\" },
                    Extents = new NativeVolumeExtent[] { new NativeVolumeExtent { DiskNumber = 1, Offset = 1048576 } },
                    PartitionNumber = 1,
                    FileSystem = "FAT32"
                }
            };

            InMemoryBootloaderFileSystem fs = new InMemoryBootloaderFileSystem();
            fs.AddFile(@"C:\Windows\System32\ntoskrnl.exe", "kernel", FileAttributes.Normal);
            fs.AddFile(@"S:\EFI\Microsoft\Boot\bootmgfw.efi", "efi", FileAttributes.Normal);

            MockProcessRunner proc = new MockProcessRunner();
            BootloaderConflictService svc = new BootloaderConflictService(
                new DiskInventoryService(storage, proc, new MockEfiSignatureVerifier()),
                proc,
                fs,
                null);

            InternalBootloaderReport report = svc.ScanInternalBootloaders(false);
            Assert.True(report.SplitBoot, "SplitBoot detected when BootDisk(0) != SysDisk(1)");
            Assert.Equal(0, report.BootDisk.Value, "BootDisk is 0");
            Assert.Equal(1, report.SysDisk.Value, "SysDisk is 1");
            Assert.True(report.HasBlockingRisk, "SplitBoot sets HasBlockingRisk");
            Assert.False(report.CanAutoRemediate, "SplitBoot blocks CanAutoRemediate");
            Assert.True(report.Items.All(delegate(BootloaderDiskItem x) { return x.IsProtected; }), "Both SplitBoot disks are protected");

            BootloaderBatchActionResult batch = svc.DisableAllActionableConflicts(report);
            Assert.False(batch.Success, "Auto-remediation fails safely on SplitBoot");
            Assert.True(batch.BlockedBySplitBoot, "BlockedBySplitBoot flag is true");
            Assert.True(fs.DirectoryExists(@"S:\EFI\Microsoft\Boot"), "SplitBoot EFI was never touched");
        }

        [Fact]
        public void ExternalUsb_UaspBridge_AndSourcesBootWimNvmeEnclosure_AreStrictlyProtectedInWindowsAndWinPe()
        {
            const string usbCid = "{99999999-1111-2222-3333-444444444444}";
            MockStorageBackend storage = CreateBaseOsDisk0Storage();
            storage.UsbContainerMap[usbCid] = "UASPStor";
            storage.Disks = new NativeDiskRecord[]
            {
                storage.Disks[0],
                // Disk 1: Standard USB WinPE thumb drive
                new NativeDiskRecord
                {
                    Number = 1,
                    FriendlyName = "SanDisk Extreme USB",
                    BusType = "USB",
                    UsbAncestor = true,
                    IsRemovable = true,
                    IsOnline = true,
                    Size = 64L * 1024 * 1024 * 1024
                },
                // Disk 2: UASP external enclosure reporting BusType=SCSI with Realtek RTL9210B bridge
                new NativeDiskRecord
                {
                    Number = 2,
                    FriendlyName = "Realtek RTL9210B-CG SCSI Disk Device",
                    BusType = "SCSI",
                    ContainerId = usbCid,
                    IsOnline = true,
                    Size = 512L * 1024 * 1024 * 1024
                },
                // Disk 3: External NVMe enclosure reporting fixed BusType=NVMe + base container, holding ESP + sources\boot.wim!
                new NativeDiskRecord
                {
                    Number = 3,
                    FriendlyName = "External WinPE NVMe Media",
                    BusType = "NVMe",
                    ContainerId = BootConstants.BaseInternalContainerGuid,
                    IsOnline = true,
                    Size = 256L * 1024 * 1024 * 1024
                }
            };
            storage.Layouts[3] = new NativeDiskLayout
            {
                PartitionStyle = "GPT",
                Partitions = new NativePartitionRecord[]
                {
                    new NativePartitionRecord { PartitionNumber = 1, Offset = 1048576, Size = 104857600, GptType = BootConstants.GptEfiGuid },
                    new NativePartitionRecord { PartitionNumber = 2, Offset = 105906176, Size = 32L * 1024 * 1024 * 1024, GptType = "{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}" }
                }
            };
            storage.Volumes = new NativeVolumeRecord[]
            {
                storage.Volumes[0],
                storage.Volumes[1],
                new NativeVolumeRecord
                {
                    VolumePath = @"\\?\Volume{33333333-0000-0000-0000-000000000031}",
                    AccessPaths = new string[] { @"E:\" },
                    Extents = new NativeVolumeExtent[] { new NativeVolumeExtent { DiskNumber = 3, Offset = 1048576 } },
                    PartitionNumber = 1,
                    FileSystem = "FAT32"
                },
                new NativeVolumeRecord
                {
                    VolumePath = @"\\?\Volume{33333333-0000-0000-0000-000000000032}",
                    AccessPaths = new string[] { @"F:\" },
                    Extents = new NativeVolumeExtent[] { new NativeVolumeExtent { DiskNumber = 3, Offset = 105906176 } },
                    PartitionNumber = 2,
                    FileSystem = "NTFS"
                }
            };

            InMemoryBootloaderFileSystem fs = new InMemoryBootloaderFileSystem();
            fs.AddFile(@"C:\Windows\System32\ntoskrnl.exe", "kernel", FileAttributes.Normal);
            fs.AddFile(@"E:\EFI\Microsoft\Boot\bootmgfw.efi", "pe_efi", FileAttributes.Normal);
            fs.AddFile(@"E:\EFI\Microsoft\Boot\BCD", "pe_bcd", FileAttributes.Normal);
            fs.AddFile(@"F:\sources\boot.wim", "winpe_wim", FileAttributes.Normal);

            MockProcessRunner proc = new MockProcessRunner();
            BootloaderConflictService svc = new BootloaderConflictService(
                new DiskInventoryService(storage, proc, new MockEfiSignatureVerifier()),
                proc,
                fs,
                null);

            // 1) Normal Windows scan
            InternalBootloaderReport winRep = svc.ScanInternalBootloaders(false);
            Assert.False(winRep.Items.Any(delegate(BootloaderDiskItem x) { return x.DiskNumber == 1 || x.DiskNumber == 2; }),
                "USB Disk 1 and UASP Bridge Disk 2 are completely excluded from internal bootloader scan");

            BootloaderDiskItem disk3 = winRep.Items.First(delegate(BootloaderDiskItem x) { return x.DiskNumber == 3; });
            Assert.True(disk3.IsWinPEMedia, "NVMe disk with sibling sources\\boot.wim is flagged IsWinPEMedia");
            Assert.True(disk3.IsProtected, "NVMe WinPE disk is protected");
            Assert.Equal(BootloaderStates.WinPeMedia, disk3.State, "State is WINPE_MEDIA");
            Assert.False(winRep.HasBlockingRisk, "Protected WinPE media does not trigger conflict risk");

            // 2) Even a forged unlocked BootloaderDiskItem for Disk 1 (USB) or Disk 3 (sources\boot.wim) is blocked!
            BootloaderDiskItem forgedUsb = new BootloaderDiskItem
            {
                DiskNumber = 1,
                BootType = BootloaderTypes.GptEfi,
                TargetPart = 1,
                TargetLetter = "E",
                State = BootloaderStates.Active
            };
            BootloaderActionResult forgedUsbTry = svc.ExecuteBootloaderAction(forgedUsb, BootloaderActionModes.Disable);
            Assert.False(forgedUsbTry.Success, "Forged action against external USB Disk 1 is blocked");
            Assert.Equal("BLOCKED", forgedUsbTry.Status, "Forged USB action returns BLOCKED");

            BootloaderDiskItem forgedNvmePe = new BootloaderDiskItem
            {
                DiskNumber = 3,
                BootType = BootloaderTypes.GptEfi,
                TargetPart = 1,
                TargetLetter = "E",
                State = BootloaderStates.Active
            };
            BootloaderActionResult forgedPeTry = svc.ExecuteBootloaderAction(forgedNvmePe, BootloaderActionModes.Disable);
            Assert.False(forgedPeTry.Success, "Forged action against sources\\boot.wim Disk 3 is blocked");
            Assert.True(fs.DirectoryExists(@"E:\EFI\Microsoft\Boot"), "WinPE EFI directory remained untouched");

            // 3) WinPE (X:) Emergency Mode scan: Disk 3 with sources\boot.wim STILL locked as WINPE_MEDIA!
            storage.SystemDrive = "X:";
            InternalBootloaderReport peRep = svc.ScanInternalBootloaders(true);
            BootloaderDiskItem peDisk3 = peRep.Items.First(delegate(BootloaderDiskItem x) { return x.DiskNumber == 3; });
            Assert.Equal(BootloaderStates.WinPeMedia, peDisk3.State, "In WinPE X:, booted sources\\boot.wim NVMe media stays protected");
            Assert.True(peDisk3.IsProtected, "Booted WinPE media IsProtected in WinPE X:");
        }

        [Fact]
        public void UnmountedHiddenFat32Esp_ProbedZeroMountViaOneClickRawFatReader()
        {
            MockStorageBackend storage = CreateBaseOsDisk0Storage();
            storage.Disks = new NativeDiskRecord[]
            {
                storage.Disks[0],
                new NativeDiskRecord
                {
                    Number = 1,
                    FriendlyName = "Crucial MX500 Secondary SSD",
                    BusType = "SATA",
                    ContainerId = BootConstants.BaseInternalContainerGuid,
                    IsOnline = true,
                    Size = 500L * 1024 * 1024 * 1024
                }
            };

            byte[] fat32EspBytes = new SyntheticFatBuilder(true)
                .SetVolumeLabel("SYSTEM")
                .AddFile(@"EFI\Microsoft\Boot\bootmgfw.efi", "MZ_WIN_BOOTMGFW")
                .AddFile(@"EFI\Microsoft\Boot\BCD", "BCD_DATA")
                .Build();

            const long espOffset = 1048576L;
            storage.Layouts[1] = new NativeDiskLayout
            {
                PartitionStyle = "GPT",
                Partitions = new NativePartitionRecord[]
                {
                    new NativePartitionRecord
                    {
                        PartitionNumber = 1,
                        Offset = espOffset,
                        Size = fat32EspBytes.Length,
                        GptType = BootConstants.GptEfiGuid
                    }
                }
            };
            storage.RawFatPartitionImages["1:" + espOffset] = fat32EspBytes;

            InMemoryBootloaderFileSystem fs = new InMemoryBootloaderFileSystem();
            fs.AddFile(@"C:\Windows\System32\ntoskrnl.exe", "kernel", FileAttributes.Normal);
            MockProcessRunner proc = new MockProcessRunner();

            BootloaderConflictService svc = new BootloaderConflictService(
                new DiskInventoryService(storage, proc, new MockEfiSignatureVerifier()),
                proc,
                fs,
                null);

            InternalBootloaderReport rep = svc.ScanInternalBootloaders(false);
            BootloaderDiskItem disk1 = rep.Items.First(delegate(BootloaderDiskItem x) { return x.DiskNumber == 1; });
            Assert.Equal(BootloaderStates.Active, disk1.State, "Hidden unmounted FAT32 ESP detected as ACTIVE via RawFatReader");
            Assert.True(disk1.HasMicrosoftEfiBoot, "RawFatReader detected \\EFI\\Microsoft\\Boot");
            Assert.Equal(0, proc.Calls.Count, "Zero diskpart temporary mount calls needed during scan");
        }

        [Fact]
        public void WinPeEmergencyRecovery_FindsInternalWindowsAndRunsBcdboot_WhileBlockingXDriveAndWinPeMedia()
        {
            MockStorageBackend storage = CreateBaseOsDisk0Storage();
            storage.SystemDrive = "X:";
            storage.Volumes[0].AccessPaths = new string[] { @"Z:\" };

            InMemoryBootloaderFileSystem fs = new InMemoryBootloaderFileSystem();
            fs.AddFile(@"C:\Windows\System32\ntoskrnl.exe", "kernel", FileAttributes.Normal);
            fs.AddDirectory(@"Z:\EFI\Microsoft\Boot");
            fs.AddFile(@"W:\sources\boot.wim", "winpe", FileAttributes.Normal);
            fs.AddDirectory(@"W:\EFI\BOOT");

            MockProcessRunner proc = new MockProcessRunner();
            BootloaderConflictService svc = new BootloaderConflictService(
                new DiskInventoryService(storage, proc, new MockEfiSignatureVerifier()),
                proc,
                fs,
                null);

            InternalBootloaderReport peReport = svc.ScanInternalBootloaders(true);
            List<string> winDirs = svc.FindRecoverableWindowsDirectories(peReport);
            Assert.Equal(1, winDirs.Count, "Found C:\\Windows as recoverable internal OS");
            Assert.Equal(@"C:\Windows", winDirs[0], "Recoverable OS path is C:\\Windows");

            proc.Calls.Clear();

            // Block X:\Windows
            BcdbootRecoveryResult blkX = svc.RepairWindowsBootWithBcdboot(@"X:\Windows", "Z", "UEFI");
            Assert.False(blkX.Success, "X:\\Windows blocked from bcdboot");
            Assert.True(blkX.Blocked, "Blocked flag set for X:\\Windows");

            // Block WinPE target partition W: (has sources\boot.wim)
            BcdbootRecoveryResult blkPe = svc.RepairWindowsBootWithBcdboot(@"C:\Windows", "W", "UEFI");
            Assert.False(blkPe.Success, "WinPE media W: blocked as bcdboot destination");
            Assert.True(blkPe.Blocked, "Blocked flag set for WinPE destination");
            Assert.Equal(0, proc.Calls.Count, "Zero bcdboot calls executed for blocked targets");

            // Valid internal Windows C:\Windows -> internal ESP Z:
            Assert.True(svc.RepairWindowsBootWithBcdboot(@"C:\Windows", "Z", "UEFI").Blocked, "C:와 같은 디스크의 ESP 보호");
            AddAuxiliaryPartition(storage, "R", true);
            fs.AddDirectory(@"R:\EFI\Microsoft\Boot");
            BcdbootRecoveryResult ok = svc.RepairWindowsBootWithBcdboot(@"C:\Windows", "R", "UEFI");
            Assert.True(ok.Success, "bcdboot recovery succeeds for valid internal OS & ESP");
            Assert.Equal(1, proc.Calls.Count, "Exactly 1 bcdboot invocation");
            Assert.Contains(@"bcdboot.exe ""C:\Windows"" /s R: /f UEFI", proc.Calls[0], "Correct bcdboot arguments");
        }

        [Fact]
        public void CoexistingEfiAndEfiOld_AndSinglePartitionMbrOs_AreFlaggedForManualCheckAndBlockedFromAutoRename()
        {
            InMemoryBootloaderFileSystem fs = new InMemoryBootloaderFileSystem();
            // 1) Coexisting EFI + EFI_OLD -> BOTH
            fs.AddDirectory(@"S:\EFI\Microsoft\Boot");
            fs.AddDirectory(@"S:\EFI_OLD\Microsoft\Boot");
            BootloaderPartitionProbeResult bothProbe = BootloaderConflictService.InspectBootloaderPartition(
                fs.OpenRootInspector(@"S:\"),
                BootloaderTypes.GptEfi,
                false);
            Assert.Equal(BootloaderStates.Both, bothProbe.State, "Coexisting EFI and EFI_OLD flagged as BOTH");

            // 2) Single-partition MBR OS (bootmgr + Windows\System32\ntoskrnl.exe) -> MBR_OS_BLOCKED
            fs.AddFile(@"Q:\Windows\System32\ntoskrnl.exe", "kernel", FileAttributes.Normal);
            fs.AddFile(@"Q:\bootmgr", "bm", FileAttributes.System);
            fs.AddFile(@"Q:\Boot\BCD", "bcd", FileAttributes.System);
            BootloaderPartitionProbeResult mbrOsProbe = BootloaderConflictService.InspectBootloaderPartition(
                fs.OpenRootInspector(@"Q:\"),
                BootloaderTypes.MbrActive,
                true);
            Assert.Equal(BootloaderStates.MbrOsBlocked, mbrOsProbe.State, "Single-partition MBR OS flagged as MBR_OS_BLOCKED");

            MockStorageBackend storage = CreateBaseOsDisk0Storage();
            MockProcessRunner proc = new MockProcessRunner();
            BootloaderConflictService svc = new BootloaderConflictService(
                new DiskInventoryService(storage, proc, new MockEfiSignatureVerifier()),
                proc,
                fs,
                null);

            AddAuxiliaryPartition(storage, "S", true);
            var blkBoth = svc.ExecuteBootloaderAction(svc.ScanInternalBootloaders().Items.Last(), BootloaderActionModes.Disable);
            Assert.False(blkBoth.Success, "BOTH state blocks auto-rename");
            Assert.Equal("BLOCKED", blkBoth.Status, "BOTH returns BLOCKED");

            AddAuxiliaryPartition(storage, "Q", false);
            var blkMbrOs = svc.ExecuteBootloaderAction(svc.ScanInternalBootloaders().Items.Last(), BootloaderActionModes.Disable);
            Assert.False(blkMbrOs.Success, "MBR_OS_BLOCKED blocks auto-rename");
            Assert.Equal("BLOCKED", blkMbrOs.Status, "OS 파티션 변경 금지");
            Assert.True(fs.FileExists(@"Q:\bootmgr"), "bootmgr on OS partition untouched");
        }

        [Fact]
        public void WinPeRestore_RejectsStaleAndProtectedSelections()
        {
            var storage = CreateBaseOsDisk0Storage();
            storage.SystemDrive = "X:";
            AddAuxiliaryPartition(storage, "R", true);
            var fs = new InMemoryBootloaderFileSystem().AddDirectory(@"R:\EFI_OLD\Microsoft\Boot");
            var proc = new MockProcessRunner();
            var svc = new BootloaderConflictService(new DiskInventoryService(storage, proc, new MockEfiSignatureVerifier()), proc, fs, null);
            var item = svc.ScanInternalBootloaders().Items.Last();
            storage.Disks[1].BusType = "USB";
            Assert.False(svc.ToggleBootloaderState(item, true).Success, "USB 교체 후 차단");
            storage.Disks[1].BusType = "SATA";
            Assert.True(svc.ToggleBootloaderState(item, true).Success, "WinPE에서 내부 보조 ESP 원복");
            Assert.True(fs.DirectoryExists(@"R:\EFI\Microsoft\Boot"), "부트 파일 유지");
            Assert.False(svc.ToggleBootloaderState(item, true).Success, "오래된 상태로 재실행 금지");
        }

        [Fact]
        public void IncompleteMbrAndNonWindowsEfi_RequireManualReview()
        {
            var fs = new InMemoryBootloaderFileSystem().AddDirectory(@"R:\EFI\Other");
            fs.AddFile(@"M:\bootmgr", "mock", FileAttributes.Normal);
            var proc = new MockProcessRunner();
            var storage = CreateBaseOsDisk0Storage();
            var svc = new BootloaderConflictService(new DiskInventoryService(storage, proc, new MockEfiSignatureVerifier()), proc, fs, null);
            foreach (bool gpt in new[] { true, false })
            {
                AddAuxiliaryPartition(storage, gpt ? "R" : "M", gpt);
                var report = svc.ScanInternalBootloaders();
                Assert.True(report.HasBlockingRisk, "미확인 부팅 파일은 경고");
                Assert.False(report.CanAutoRemediate, "자동 정리 금지");
                Assert.False(svc.ExecuteBootloaderAction(report.Items.Last(), BootloaderActionModes.Disable).Success, "개별 변경 금지");
            }
            Assert.Equal(0, proc.Calls.Count, "활성 플래그 변경 없음");
        }

        [Fact]
        public void MediaMarkers_BlockAllBootloaderChanges()
        {
            foreach (string marker in new[] { @"sources\boot.wim", @"sources\install.wim", @"sources\install.esd",
                @"sources\install.swm", @"ventoy\ventoy.json", "ventoy.dat", @"EFI\Ventoy\test", @"EFI\Rufus\test",
                "PhoenixPE.cfg", "PhoenixPE.ini", "HBCD_PE.ini", @"EFI\BOOT\BOOTX64.EFI", @"boot\boot.sdi" })
            {
                var fs = new InMemoryBootloaderFileSystem().AddDirectory(@"R:\sources");
                fs.AddFile(@"R:\" + marker, "mock", FileAttributes.Normal);
                Assert.True(BootloaderConflictService.EvaluatePartitionMediaGuard(fs.OpenRootInspector(@"R:\")).HasWinPE, marker);
            }
        }

        private static void AddAuxiliaryPartition(MockStorageBackend storage, string letter, bool gpt)
        {
            storage.Disks = new[] { storage.Disks[0], new NativeDiskRecord {
                Number = 1, BusType = "SATA", Size = 1048576000, IsOnline = true } };
            storage.Layouts[1] = new NativeDiskLayout {
                PartitionStyle = gpt ? "GPT" : "MBR",
                Partitions = new[] { new NativePartitionRecord { PartitionNumber = 1, Offset = 1048576,
                    Size = 104857600, GptType = gpt ? BootConstants.GptEfiGuid : "", MbrType = 7, IsActive = !gpt } }
            };
            storage.Volumes = new[] { storage.Volumes[0], storage.Volumes[1], new NativeVolumeRecord {
                VolumePath = @"\\?\Volume{88888888-0000-0000-0000-000000000001}",
                AccessPaths = new[] { letter + @":\" }, PartitionNumber = 1, FileSystem = gpt ? "FAT32" : "NTFS",
                Extents = new[] { new NativeVolumeExtent { DiskNumber = 1, Offset = 1048576 } }
            }};
        }

        private static MockStorageBackend CreateBaseOsDisk0Storage()
        {
            MockStorageBackend storage = new MockStorageBackend();
            storage.SystemDrive = "C:";
            storage.SystemPartitionNtDevice = @"\Device\HarddiskVolume1";
            storage.DosDeviceMap[@"Volume{00000000-0000-0000-0000-000000000001}"] = @"\Device\HarddiskVolume1";
            storage.DosDeviceMap["C:"] = @"\Device\HarddiskVolume2";

            storage.Disks = new NativeDiskRecord[]
            {
                new NativeDiskRecord
                {
                    Number = 0,
                    FriendlyName = "SK hynix PC801 NVMe 512GB",
                    BusType = "NVMe",
                    ContainerId = BootConstants.BaseInternalContainerGuid,
                    IsOnline = true,
                    Size = 512L * 1024 * 1024 * 1024
                }
            };
            storage.Layouts[0] = new NativeDiskLayout
            {
                PartitionStyle = "GPT",
                Partitions = new NativePartitionRecord[]
                {
                    new NativePartitionRecord { PartitionNumber = 1, Offset = 1048576, Size = 104857600, GptType = BootConstants.GptEfiGuid },
                    new NativePartitionRecord { PartitionNumber = 2, Offset = 105906176, Size = 500L * 1024 * 1024 * 1024, GptType = "{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}" }
                }
            };

            NativeVolumeRecord espVol = new NativeVolumeRecord
            {
                VolumePath = @"\\?\Volume{00000000-0000-0000-0000-000000000001}",
                AccessPaths = new string[] { @"\\?\Volume{00000000-0000-0000-0000-000000000001}\" },
                Extents = new NativeVolumeExtent[] { new NativeVolumeExtent { DiskNumber = 0, Offset = 1048576 } },
                PartitionNumber = 1,
                FileSystem = "FAT32"
            };
            NativeVolumeRecord osVol = new NativeVolumeRecord
            {
                VolumePath = @"\\?\Volume{00000000-0000-0000-0000-000000000002}",
                AccessPaths = new string[] { @"C:\" },
                Extents = new NativeVolumeExtent[] { new NativeVolumeExtent { DiskNumber = 0, Offset = 105906176 } },
                PartitionNumber = 2,
                FileSystem = "NTFS"
            };
            storage.Volumes = new NativeVolumeRecord[] { espVol, osVol };
            storage.PathVolumeMap[@"C:\"] = osVol;
            return storage;
        }
    }
}
