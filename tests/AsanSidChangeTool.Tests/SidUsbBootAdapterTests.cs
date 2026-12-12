using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AsanSidChangeTool.Models;
using AsanSidChangeTool.Services;
using OneClickUsbBoot.Core.Models;
using OneClickUsbBoot.Core.Services;

namespace AsanSidChangeTool.Tests
{
    internal sealed class MockSidEnvironmentInfoProvider : ISidEnvironmentInfoProvider
    {
        public string OsSummary = "Windows 11 24H2";
        public bool? DeviceGuardAvailable = true;
        public bool? FastStartupEnabled = false;

        public string GetOsSummary() { return OsSummary; }
        public bool? IsDeviceGuardSecureBootAvailable() { return DeviceGuardAvailable; }
        public bool? IsWindowsFastStartupEnabled() { return FastStartupEnabled; }
    }

    public sealed class SidUsbBootAdapterTests
    {
        [Fact]
        public void StartupCleanup_RemovesStaleRamdiskBcdAndTempFolderInNormalWindows_AndSkipsInWinPe()
        {
            const string staleRamGuid = "{88881111-2222-3333-4444-555566667777}";
            MockRamdiskFileSystem ramFs = new MockRamdiskFileSystem();
            ramFs.SystemDrive = "C:";
            ramFs.Directories.Add(@"C:\_OneClickPE_Tmp");
            ramFs.Files[@"C:\_OneClickPE_Tmp\boot.wim"] = Encoding.ASCII.GetBytes("stale_wim");

            MockProcessRunner proc = new MockProcessRunner();
            proc.Handler = delegate(string exe, string args, string stdin)
            {
                if (args == "/enum osloader")
                {
                    return MockProcessRunner.Ok(
                        "-------------------",
                        "identifier              " + staleRamGuid,
                        "description             OneClick WinPE RAMDISK",
                        "device                  ramdisk=[C:]\\_OneClickPE_Tmp\\boot.wim,{ramdiskoptions}");
                }
                return MockProcessRunner.Ok();
            };

            OneClickBootFacade facade = CreateFacade(new MockStorageBackend(), new MockBiosEnvironmentSource(), new MockFirmwareProvider(), ramFs, proc);
            SidUsbBootAdapterService adapter = new SidUsbBootAdapterService(facade, proc, new MockSidEnvironmentInfoProvider(), null);

            RamdiskCleanupResult cleanRes = adapter.CleanupStartupRamdiskArtifacts();
            Assert.True(cleanRes.Executed, "Cleanup executed in normal Windows");
            Assert.False(cleanRes.SkippedInWinPe, "Not skipped in normal Windows");
            Assert.Equal(1, cleanRes.RemovedBcdGuids.Count, "Removed stale OneClick WinPE RAMDISK BCD entry");
            Assert.Equal(staleRamGuid, cleanRes.RemovedBcdGuids[0], "Removed exact stale GUID");
            Assert.True(cleanRes.RemovedTempFolder, "Removed C:\\_OneClickPE_Tmp folder");
            Assert.False(ramFs.DirectoryExists(@"C:\_OneClickPE_Tmp"), "Staging directory deleted from mock FS");

            // Inside WinPE (X:), cleanup must skip without running bcdedit!
            proc.Calls.Clear();
            Assert.False(adapter.EnsureStartupRamdiskCleanupOnce().Executed, "시작 정리 중복 방지");
            ramFs.SystemDrive = "X:";
            RamdiskCleanupResult peRes = adapter.CleanupStartupRamdiskArtifacts();
            Assert.False(peRes.Executed, "Cleanup skipped in WinPE");
            Assert.True(peRes.SkippedInWinPe, "SkippedInWinPe is true");
            Assert.Equal(0, proc.Calls.Count, "Zero bcdedit calls in WinPE");
        }

        [Fact]
        public void Step2ViewModel_MapsVentoyAndSelfHostWinPe_PrioritizingSelfHostUsbAndSamsungS8Model()
        {
            MockStorageBackend storage = CreateStorageWithVentoyDisk2AndSelfHostWinPeDisk3();
            MockBiosEnvironmentSource biosEnv = new MockBiosEnvironmentSource();
            biosEnv.ComputerName = "C190123S8";
            biosEnv.CpuName = "Intel(R) Core(TM) i5-8500 CPU @ 3.00GHz";
            biosEnv.Smbios["Manufacturer"] = "SAMSUNG ELECTRONICS CO., LTD.";
            biosEnv.Smbios["ProductName"] = "DB400T8A";

            MockProcessRunner proc = new MockProcessRunner();
            proc.Handler = delegate(string exe, string args, string stdin)
            {
                if (args == "/enum firmware")
                {
                    return MockProcessRunner.Ok(
                        "---------------------",
                        "identifier              {fwbootmgr}",
                        "displayorder            {bootmgr}",
                        "---------------------",
                        "identifier              {22220000-0000-0000-0000-000000000002}",
                        "description             UEFI: SanDisk Ventoy Partition 2");
                }
                if (args == "/enum {current}")
                {
                    return MockProcessRunner.Ok(
                        "---------------------",
                        "identifier              {current}",
                        "path                    \\WINDOWS\\system32\\winload.efi");
                }
                return MockProcessRunner.Ok();
            };

            OneClickBootFacade facade = CreateFacade(storage, biosEnv, new MockFirmwareProvider(), new MockRamdiskFileSystem(), proc);
            SidUsbBootAdapterService adapter = new SidUsbBootAdapterService(facade, proc, new MockSidEnvironmentInfoProvider(), null);

            SidPreSidStep2ViewModel vm = adapter.BuildStep2ViewModel(null, null, false);
            Assert.True(vm.Step1Locked, "STEP 1 미점검 상태에서 잠금");
            Assert.Equal("2.0.0", vm.EngineVersion, "OneClick Engine v2.0.0 reported");
            Assert.Equal("Samsung DB400T8A (S8)", vm.Bios.ModelName, "Samsung S8 model name enriched");
            Assert.Equal(2, vm.UsbCandidates.Count, "Both Ventoy USB and Self-Host WinPE USB listed");

            // Disk 3 is Self-Host WinPE USB -> sorted first and recommended!
            SidUsbCandidateViewModel first = vm.UsbCandidates[0];
            Assert.Equal(3, first.DiskNumber, "Self-Host WinPE USB Disk 3 placed at index 0");
            Assert.True(first.IsSelfHostUsb, "Disk 3 marked IsSelfHostUsb");
            Assert.Equal("실행 중인 USB", first.SelfHostBadgeText, "Self-host Korean badge populated");
            Assert.Equal("WinPE", first.MediaProfileLabel, "Disk 3 profile label is WinPE");
            Assert.True(first.CanUefiDirectBoot, "Disk 3 supports UEFI Direct Boot");
            Assert.True(first.CanWinPeRamdiskBoot, "Disk 3 (sources\\boot.wim) supports WinPE C: RAMDISK");
            Assert.Equal(0, vm.RecommendedCandidateIndex, "RecommendedCandidateIndex selects Self-Host WinPE USB");

            // Disk 2 is Ventoy USB -> Direct Boot = true, RAMDISK = false!
            SidUsbCandidateViewModel second = vm.UsbCandidates[1];
            Assert.Equal(2, second.DiskNumber, "Ventoy USB Disk 2 placed at index 1");
            Assert.True(second.IsVentoy, "Disk 2 marked IsVentoy");
            Assert.Equal("Ventoy", second.MediaProfileLabel, "Disk 2 profile label is Ventoy");
            Assert.True(second.CanUefiDirectBoot, "Ventoy VTOYEFI supports UEFI Direct Boot");
            Assert.False(second.CanWinPeRamdiskBoot, "Ventoy is never eligible for standalone C: RAMDISK");
        }

        [Fact]
        public void ExecuteSelectedUsbBoot_BlocksWhenStep1ConflictUnresolved_AndExecutesVentoyOrRamdiskWhenUnlocked()
        {
            MockStorageBackend storage = CreateStorageWithVentoyDisk2AndSelfHostWinPeDisk3();
            MockBiosEnvironmentSource biosEnv = new MockBiosEnvironmentSource();
            MockFirmwareProvider fw = new MockFirmwareProvider();
            MockRamdiskFileSystem ramFs = new MockRamdiskFileSystem();
            ramFs.Files["rawfat://disk3/part2/sources/boot.wim"] = Encoding.ASCII.GetBytes("MOCK_WINPE_BOOT_WIM_IMAGE_DATA");
            ramFs.Files["rawfat://disk3/part2/boot/boot.sdi"] = Encoding.ASCII.GetBytes("MOCK_BOOT_SDI_DATA");

            const string ventoyNvramGuid = "{22220000-0000-0000-0000-000000000002}";
            const string createdRamdiskGuid = "{77770000-0000-0000-0000-000000000077}";
            string fwBootSequence = "";
            string osBootSequence = "";
            string ramSdiPath = "";
            string ramLoaderDevice = "";
            string ramLoaderPath = "";

            MockProcessRunner proc = new MockProcessRunner();
            proc.Handler = delegate(string exe, string args, string stdin)
            {
                if (args == "/enum firmware")
                {
                    List<string> lines = new List<string>
                    {
                        "---------------------",
                        "identifier              {fwbootmgr}",
                        "displayorder            {bootmgr}"
                    };
                    if (!string.IsNullOrEmpty(fwBootSequence))
                        lines.Add("bootsequence            " + fwBootSequence);
                    lines.AddRange(new string[]
                    {
                        "---------------------",
                        "identifier              " + ventoyNvramGuid,
                        "description             UEFI: SanDisk Ventoy Partition 2"
                    });
                    return MockProcessRunner.Ok(lines.ToArray());
                }
                if (args == "/enum {fwbootmgr}")
                {
                    List<string> lines = new List<string>
                    {
                        "---------------------",
                        "identifier              {fwbootmgr}",
                        "displayorder            {bootmgr}"
                    };
                    if (!string.IsNullOrEmpty(fwBootSequence))
                        lines.Add("bootsequence            " + fwBootSequence);
                    return MockProcessRunner.Ok(lines.ToArray());
                }
                if (args == "/set {fwbootmgr} bootsequence " + ventoyNvramGuid)
                {
                    fwBootSequence = ventoyNvramGuid;
                    return MockProcessRunner.Ok();
                }
                if (args == "/enum {current}")
                {
                    return MockProcessRunner.Ok("--------", "identifier {current}", "path \\WINDOWS\\system32\\winload.efi");
                }
                if (args == "/enum osloader")
                {
                    return MockProcessRunner.Ok("--------", "identifier {current}", "description Windows 11");
                }
                if (args == "/enum {bootmgr}")
                {
                    List<string> lines = new List<string> { "--------", "identifier {bootmgr}" };
                    if (!string.IsNullOrEmpty(osBootSequence))
                        lines.Add("bootsequence            " + osBootSequence);
                    return MockProcessRunner.Ok(lines.ToArray());
                }
                if (args == "/enum {ramdiskoptions}")
                {
                    if (string.IsNullOrEmpty(ramSdiPath)) return MockProcessRunner.Fail(1, "Not found");
                    return MockProcessRunner.Ok(
                        "--------",
                        "identifier              {ramdiskoptions}",
                        "ramdisksdidevice        partition=C:",
                        "ramdisksdipath          " + ramSdiPath);
                }
                if (args.StartsWith("/create {ramdiskoptions}", StringComparison.OrdinalIgnoreCase))
                {
                    return MockProcessRunner.Ok("The entry was successfully created.");
                }
                if (args.StartsWith("/set {ramdiskoptions} ramdisksdipath ", StringComparison.OrdinalIgnoreCase))
                {
                    ramSdiPath = args.Substring("/set {ramdiskoptions} ramdisksdipath ".Length).Trim();
                    return MockProcessRunner.Ok();
                }
                if (args.StartsWith("/create /d \"OneClick WinPE RAMDISK\" /application osloader", StringComparison.OrdinalIgnoreCase))
                {
                    return MockProcessRunner.Ok("The entry " + createdRamdiskGuid + " was successfully created.");
                }
                if (args.StartsWith("/set " + createdRamdiskGuid + " device ", StringComparison.OrdinalIgnoreCase))
                {
                    ramLoaderDevice = args.Substring(("/set " + createdRamdiskGuid + " device ").Length).Trim();
                    return MockProcessRunner.Ok();
                }
                if (args.StartsWith("/set " + createdRamdiskGuid + " path ", StringComparison.OrdinalIgnoreCase))
                {
                    ramLoaderPath = args.Substring(("/set " + createdRamdiskGuid + " path ").Length).Trim();
                    return MockProcessRunner.Ok();
                }
                if (args == "/bootsequence " + createdRamdiskGuid)
                {
                    osBootSequence = createdRamdiskGuid;
                    return MockProcessRunner.Ok();
                }
                if (args == "/enum " + createdRamdiskGuid)
                {
                    return MockProcessRunner.Ok(
                        "--------",
                        "identifier              " + createdRamdiskGuid,
                        "description             OneClick WinPE RAMDISK",
                        "device                  " + ramLoaderDevice,
                        "osdevice                " + ramLoaderDevice,
                        "path                    " + ramLoaderPath,
                        "winpe                   Yes");
                }
                return MockProcessRunner.Ok();
            };

            OneClickBootFacade facade = CreateFacade(storage, biosEnv, fw, ramFs, proc);
            SidUsbBootAdapterService adapter = new SidUsbBootAdapterService(facade, proc, new MockSidEnvironmentInfoProvider(), null);

            // 1) STEP 1 unresolved conflict blocks STEP 2 execution immediately!
            var step1 = new InternalBootloaderReport { Inventory = new DiskInventory(), BootDisk = 0, SysDisk = 0, HasBlockingRisk = true };
            SidUsbBootExecutionResult blocked = adapter.ExecuteSelectedUsbBoot(2, UsbBootExecutionMode.Auto, step1, "ignore", true, false);
            Assert.False(blocked.Success, "Blocked when STEP 1 has unresolved conflict");
            Assert.True(blocked.BlockedByStep1, "BlockedByStep1 is true");
            Assert.Equal("STEP1_CONFLICT_UNRESOLVED", blocked.Error, "Error code is STEP1_CONFLICT_UNRESOLVED");
            Assert.Equal(0, proc.Calls.Count, "Zero process calls when blocked by STEP 1");

            Assert.True(adapter.ExecuteSelectedUsbBoot(2, UsbBootExecutionMode.Auto, null, "IGNORE", true, false).BlockedByStep1,
                "STEP 1 누락 차단");
            Assert.False(adapter.ExecuteSelectedUsbBoot(2, UsbBootExecutionMode.Auto, step1, "IGNORE", false, true).Success,
                "확인 없는 재부팅 금지");
            step1.SplitBoot = true;
            Assert.True(adapter.ExecuteSelectedUsbBoot(2, UsbBootExecutionMode.Auto, step1, "IGNORE", true, false).BlockedByStep1,
                "Split-Boot 우회 금지");
            Assert.False(adapter.RebootToAdvancedBootMenu(step1, "IGNORE", true).ExitCode == 0, "고급 부팅 잠금");
            step1.SplitBoot = false;
            Assert.False(adapter.RebootToBiosFirmwareSetup(step1, "IGNORE", false).ExitCode == 0, "펌웨어 재부팅 확인 필요");
            Assert.Equal(0, proc.Calls.Count, "차단 시 명령 실행 없음");

            // 2) Ventoy USB (Disk 2) UEFI Direct Boot registration (no reboot on dev PC!)
            SidUsbBootExecutionResult ventoyRes = adapter.ExecuteSelectedUsbBoot(2, UsbBootExecutionMode.Auto, step1, "IGNORE", true, false);
            Assert.True(ventoyRes.Success, "Ventoy UEFI Direct Boot succeeds");
            Assert.True(ventoyRes.Registered, "Ventoy BootNext registered");
            Assert.False(ventoyRes.UsedRamdisk, "Ventoy uses UEFI Direct Boot, not RAMDISK");
            Assert.Equal("Native NVRAM", ventoyRes.Method, "Ventoy matched Tier 2 Native NVRAM entry");
            Assert.False(ventoyRes.RebootTriggered, "RebootTriggered is false when triggerReboot=false");

            step1.HasBlockingRisk = false;
            var incompatible = adapter.ExecuteSelectedUsbBoot(2, UsbBootExecutionMode.WinPeRamdiskExplicit, step1, null, true, false);
            Assert.False(incompatible.Success, "Ventoy RAMDISK 명시 선택 거부");
            Assert.Equal("RAMDISK_INCOMPATIBLE_MEDIA", incompatible.Error, "Core 매체 적합성 검사");

            // 3) WinPE Self-Host USB (Disk 3) explicit WinPE C: RAMDISK selection
            SidUsbBootExecutionResult ramRes = adapter.ExecuteSelectedUsbBoot(3, UsbBootExecutionMode.WinPeRamdiskExplicit, step1, null, true, false);
            Assert.True(ramRes.Success, "Explicit WinPE C: RAMDISK setup succeeds");
            Assert.True(ramRes.Registered, "RAMDISK OSLoader registered");
            Assert.True(ramRes.UsedRamdisk, "UsedRamdisk is true");
            Assert.Equal("WinPE RAMDISK (C:)", ramRes.Method, "Method is WinPE RAMDISK (C:)");
            Assert.True(ramFs.FileExists(@"C:\_OneClickPE_Tmp\boot.wim"), "Staged boot.wim in mock RAMDISK FS");
            Assert.True(ramFs.FileExists(@"C:\_OneClickPE_Tmp\boot.sdi"), "Staged boot.sdi in mock RAMDISK FS");

            // 4) Auto-Fallback to WinPE C: RAMDISK on Legacy MBR OS PC!
            osBootSequence = "";
            ramFs.Files.Remove(@"C:\_OneClickPE_Tmp\boot.wim");
            ramFs.Files.Remove(@"C:\_OneClickPE_Tmp\boot.sdi");
            biosEnv.NativeFwMode = "Legacy";
            biosEnv.PeFirmwareType = 1;
            biosEnv.SecureBootKeyExists = false;

            var directOnly = adapter.ExecuteSelectedUsbBoot(3, UsbBootExecutionMode.UefiDirectOnly, step1, null, true, false);
            Assert.False(directOnly.Success || directOnly.UsedRamdisk, "직접 부팅 전용 선택 시 RAMDISK 차단");
            SidUsbBootExecutionResult autoFallbackRes = adapter.ExecuteSelectedUsbBoot(3, UsbBootExecutionMode.Auto, step1, null, true, false);
            Assert.True(autoFallbackRes.Success, "Auto mode falls back to WinPE C: RAMDISK on Legacy OS");
            Assert.True(autoFallbackRes.UsedRamdisk, "Auto fallback set UsedRamdisk=true");
            Assert.Contains("winload.exe", ramLoaderPath, "Legacy OS RAMDISK uses winload.exe");
        }

        private static OneClickBootFacade CreateFacade(
            MockStorageBackend storage,
            MockBiosEnvironmentSource biosEnv,
            MockFirmwareProvider fw,
            MockRamdiskFileSystem ramFs,
            MockProcessRunner proc)
        {
            MockEfiSignatureVerifier sig = new MockEfiSignatureVerifier();
            DiskInventoryService diskSvc = new DiskInventoryService(storage, proc, sig);
            UsbClassifierService usbCls = new UsbClassifierService(diskSvc, sig);
            VendorBiosService biosSvc = new VendorBiosService(biosEnv, diskSvc, proc);
            UefiBootService uefiSvc = new UefiBootService(diskSvc, fw, proc);
            RamdiskBootService ramSvc = new RamdiskBootService(ramFs, proc);
            return new OneClickBootFacade(diskSvc, usbCls, biosSvc, uefiSvc, ramSvc, proc);
        }

        private static MockStorageBackend CreateStorageWithVentoyDisk2AndSelfHostWinPeDisk3()
        {
            MockStorageBackend storage = new MockStorageBackend();
            storage.SystemDrive = "C:";
            storage.SelfPath = @"H:\Utils\SID_Change_Aux_Tool_v3.0.0.exe";
            storage.SystemPartitionNtDevice = @"\Device\HarddiskVolume1";
            storage.DosDeviceMap["C:"] = @"\Device\HarddiskVolume2";
            storage.DosDeviceMap["G:"] = @"\Device\HarddiskVolume31";
            storage.DosDeviceMap["H:"] = @"\Device\HarddiskVolume32";

            byte[] ventoyFat16 = new SyntheticFatBuilder(false)
                .SetVolumeLabel("VTOYEFI")
                .AddFile(@"EFI\BOOT\BOOTX64.EFI", "MZ_VENTOY_EFI")
                .AddFile(@"EFI\BOOT\MokManager.efi", "MZ_MOK")
                .AddFile(@"ENROLL_THIS_KEY_IN_MOKMANAGER.cer", "CERT")
                .AddFile(@"grub\grub.cfg", "set default=0")
                .Build();

            byte[] winPeEspFat32 = new SyntheticFatBuilder(true)
                .SetVolumeLabel("EFI")
                .AddFile(@"EFI\BOOT\BOOTX64.EFI", "MZ_WINPE_BOOTX64")
                .AddFile(@"EFI\Microsoft\Boot\BCD", "WINPE_BCD")
                .Build();

            storage.Disks = new NativeDiskRecord[]
            {
                new NativeDiskRecord
                {
                    Number = 0,
                    FriendlyName = "Samsung SSD 980 500GB",
                    BusType = "NVMe",
                    ContainerId = BootConstants.BaseInternalContainerGuid,
                    IsOnline = true,
                    Size = 500L * 1024 * 1024 * 1024
                },
                new NativeDiskRecord
                {
                    Number = 2,
                    FriendlyName = "SanDisk Ventoy USB",
                    BusType = "USB",
                    UsbAncestor = true,
                    IsRemovable = true,
                    IsOnline = true,
                    Size = 64L * 1024 * 1024 * 1024
                },
                new NativeDiskRecord
                {
                    Number = 3,
                    FriendlyName = "Seagate FireCuda WinPE",
                    BusType = "USB",
                    UsbAncestor = true,
                    IsOnline = true,
                    Size = 128L * 1024 * 1024 * 1024
                }
            };

            storage.Layouts[0] = new NativeDiskLayout
            {
                PartitionStyle = "GPT",
                Partitions = new NativePartitionRecord[]
                {
                    new NativePartitionRecord { PartitionNumber = 1, Offset = 1048576, Size = 104857600, GptType = BootConstants.GptEfiGuid },
                    new NativePartitionRecord { PartitionNumber = 2, Offset = 105906176, Size = 499000000000L, GptType = "{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}" }
                }
            };

            const long vtoyEspOffset = 60000000000L;
            Guid vtoyEspGuid = new Guid("22222222-1111-2222-3333-444444444444");
            storage.Layouts[2] = new NativeDiskLayout
            {
                PartitionStyle = "GPT",
                Partitions = new NativePartitionRecord[]
                {
                    new NativePartitionRecord { PartitionNumber = 1, Offset = 1048576, Size = 59000000000L, GptType = "{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}" },
                    new NativePartitionRecord { PartitionNumber = 2, Offset = vtoyEspOffset, Size = 33554432, GptType = BootConstants.GptEfiGuid, Guid = vtoyEspGuid.ToString("B") }
                }
            };
            storage.RawFatPartitionImages["2:" + vtoyEspOffset] = ventoyFat16;

            const long peEspOffset = 1048576L;
            Guid peEspGuid = new Guid("33333333-1111-2222-3333-444444444444");
            storage.Layouts[3] = new NativeDiskLayout
            {
                PartitionStyle = "GPT",
                Partitions = new NativePartitionRecord[]
                {
                    new NativePartitionRecord { PartitionNumber = 1, Offset = peEspOffset, Size = winPeEspFat32.Length, GptType = BootConstants.GptEfiGuid, Guid = peEspGuid.ToString("B") },
                    new NativePartitionRecord { PartitionNumber = 2, Offset = 105906176L, Size = 16L * 1024 * 1024 * 1024, GptType = BootConstants.GptRecoveryGuid },
                    new NativePartitionRecord { PartitionNumber = 3, Offset = 18000000000L, Size = 100L * 1024 * 1024 * 1024, GptType = "{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}" }
                }
            };
            storage.RawFatPartitionImages["3:" + peEspOffset] = winPeEspFat32;

            // Attach an in-memory inspector for Disk 3 Partition 2 (G:\sources\boot.wim) via RawFatReader image so zero real G:\ disk access occurs!
            byte[] winPeWimFat32 = new SyntheticFatBuilder(true)
                .SetVolumeLabel("PHOENIXPE")
                .AddFile(@"sources\boot.wim", "WINPE_BOOT_WIM_PAYLOAD")
                .AddFile(@"boot\boot.sdi", "WINPE_BOOT_SDI")
                .Build();
            storage.RawFatPartitionImages["3:105906176"] = winPeWimFat32;

            NativeVolumeRecord cVol = new NativeVolumeRecord
            {
                VolumePath = @"\\?\Volume{00000000-0000-0000-0000-000000000002}",
                AccessPaths = new string[] { @"C:\" },
                Extents = new NativeVolumeExtent[] { new NativeVolumeExtent { DiskNumber = 0, Offset = 105906176 } },
                PartitionNumber = 2,
                FileSystem = "NTFS"
            };
            NativeVolumeRecord gVol = new NativeVolumeRecord
            {
                VolumePath = @"\\?\Volume{33333333-0000-0000-0000-000000000031}",
                AccessPaths = new string[] { @"G:\" },
                Extents = new NativeVolumeExtent[] { new NativeVolumeExtent { DiskNumber = 3, Offset = 105906176 } },
                PartitionNumber = 2,
                FileSystem = "FAT32",
                FileSystemLabel = "PHOENIXPE"
            };
            NativeVolumeRecord hVol = new NativeVolumeRecord
            {
                VolumePath = @"\\?\Volume{33333333-0000-0000-0000-000000000032}",
                AccessPaths = new string[] { @"H:\" },
                Extents = new NativeVolumeExtent[] { new NativeVolumeExtent { DiskNumber = 3, Offset = 18000000000L } },
                PartitionNumber = 3,
                FileSystem = "NTFS",
                FileSystemLabel = "ASAN_TOOL"
            };

            storage.Volumes = new NativeVolumeRecord[] { cVol, gVol, hVol };
            storage.PathVolumeMap[@"C:\"] = cVol;
            storage.PathVolumeMap[storage.SelfPath] = hVol;
            return storage;
        }
    }
}
