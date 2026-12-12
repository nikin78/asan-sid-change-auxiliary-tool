using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AsanSidChangeTool.Models;
using AsanSidChangeTool.Services;
using OneClickUsbBoot.Core.Models;
using OneClickUsbBoot.Core.Native;
using OneClickUsbBoot.Core.Services;

namespace AsanSidChangeTool.Tests
{
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class FactAttribute : Attribute
    {
    }

    public sealed class AssertionFailedException : Exception
    {
        public AssertionFailedException(string message) : base(message) { }
    }

    public static class Assert
    {
        public static void True(bool condition, string message)
        {
            if (!condition)
                throw new AssertionFailedException("Assert.True failed: " + message);
        }

        public static void False(bool condition, string message)
        {
            if (condition)
                throw new AssertionFailedException("Assert.False failed: " + message);
        }

        public static void Equal<T>(T expected, T actual, string message)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new AssertionFailedException(string.Format(
                    "{0} (expected: '{1}', actual: '{2}')",
                    message,
                    expected != null ? expected.ToString() : "<null>",
                    actual != null ? actual.ToString() : "<null>"));
            }
        }

        public static void NotNull(object value, string message)
        {
            if (value == null)
                throw new AssertionFailedException("Assert.NotNull failed: " + message);
        }

        public static void Null(object value, string message)
        {
            if (value != null)
                throw new AssertionFailedException("Assert.Null failed: " + message);
        }

        public static void Contains(string expectedSubstring, string actualText, string message)
        {
            string hay = actualText ?? "";
            if (hay.IndexOf(expectedSubstring ?? "", StringComparison.OrdinalIgnoreCase) < 0)
            {
                throw new AssertionFailedException(string.Format(
                    "{0} (missing '{1}' in '{2}')", message, expectedSubstring, hay));
            }
        }

        public static void DoesNotContain(string forbiddenSubstring, string actualText, string message)
        {
            string hay = actualText ?? "";
            if (!string.IsNullOrEmpty(forbiddenSubstring) &&
                hay.IndexOf(forbiddenSubstring, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                throw new AssertionFailedException(string.Format(
                    "{0} (unexpectedly found '{1}' in '{2}')", message, forbiddenSubstring, hay));
            }
        }
    }

    /// <summary>
    /// Strict mock process runner: NEVER starts any real Windows process!
    /// Records every invocation for test verification.
    /// </summary>
    internal sealed class MockProcessRunner : IProcessRunner
    {
        public List<string> Calls = new List<string>();
        public Func<string, string, string, ProcessRunResult> Handler;

        public ProcessRunResult Run(string fileName, string arguments, string stdinText, int timeoutMs, Encoding stdoutEncoding)
        {
            string leaf = Path.GetFileName(fileName ?? "");
            string summary = leaf + " " + (arguments ?? "");
            if (!string.IsNullOrEmpty(stdinText))
            {
                summary += " [STDIN: " + stdinText.Replace("\r\n", " | ").Replace("\n", " | ").Trim() + "]";
            }
            Calls.Add(summary.Trim());

            if (Handler != null)
            {
                return Handler(leaf, arguments ?? "", stdinText ?? "");
            }

            return Ok();
        }

        public static ProcessRunResult Ok(params string[] lines)
        {
            ProcessRunResult r = new ProcessRunResult();
            r.ExitCode = 0;
            if (lines != null)
            {
                r.Lines.AddRange(lines);
                r.StdOut = string.Join("\r\n", lines);
            }
            return r;
        }

        public static ProcessRunResult Fail(int exitCode, params string[] lines)
        {
            ProcessRunResult r = new ProcessRunResult();
            r.ExitCode = exitCode;
            if (lines != null)
            {
                r.Lines.AddRange(lines);
                r.StdErr = string.Join("\r\n", lines);
            }
            return r;
        }
    }

    /// <summary>
    /// 100% in-memory virtual filesystem for BootloaderConflictService tests (zero real disk reads/writes/deletes).
    /// </summary>
    internal sealed class InMemoryBootloaderFileSystem : IBootloaderFileSystem
    {
        private readonly HashSet<string> _directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, byte[]> _files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, FileAttributes> _attributes = new Dictionary<string, FileAttributes>(StringComparer.OrdinalIgnoreCase);

        public string FailRenameDirectoryContaining { get; set; }
        public int ClearAttributesCallCount { get; private set; }

        public InMemoryBootloaderFileSystem()
        {
            FailRenameDirectoryContaining = "";
        }

        public InMemoryBootloaderFileSystem AddDirectory(string fullPath)
        {
            string norm = NormalizePath(fullPath);
            if (string.IsNullOrEmpty(norm)) return this;

            string root = GetRootPrefix(norm);
            _directories.Add(root);
            string rel = norm.Substring(root.Length).Trim('\\');
            if (rel.Length == 0) return this;

            string[] segs = rel.Split(new char[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            string cur = root;
            for (int i = 0; i < segs.Length; i++)
            {
                cur = cur + @"\" + segs[i];
                _directories.Add(cur);
            }
            return this;
        }

        public InMemoryBootloaderFileSystem AddFile(string fullPath, string content, FileAttributes attrs)
        {
            string norm = NormalizePath(fullPath);
            int lastSlash = norm.LastIndexOf('\\');
            if (lastSlash > 0)
            {
                AddDirectory(norm.Substring(0, lastSlash));
            }
            _files[norm] = Encoding.UTF8.GetBytes(content ?? "");
            _attributes[norm] = attrs;
            return this;
        }

        public FileAttributes GetAttributes(string fullPath)
        {
            FileAttributes attr;
            return _attributes.TryGetValue(NormalizePath(fullPath), out attr) ? attr : FileAttributes.Normal;
        }

        public void SetAttributes(string fullPath, FileAttributes attrs)
        {
            _attributes[NormalizePath(fullPath)] = attrs;
        }

        public bool DirectoryExists(string fullPath)
        {
            return _directories.Contains(NormalizePath(fullPath));
        }

        public bool FileExists(string fullPath)
        {
            return _files.ContainsKey(NormalizePath(fullPath));
        }

        public string[] GetRootPreviewEntries(string rootPath, int maxEntries)
        {
            IBootVolumeInspector insp = OpenRootInspector(rootPath);
            List<string> rows = new List<string>();
            string[] dirs = insp.GetDirectories("");
            for (int i = 0; i < dirs.Length && rows.Count < maxEntries; i++)
            {
                rows.Add("[DIR] " + dirs[i]);
            }
            string[] files = insp.GetFiles("", "*");
            for (int i = 0; i < files.Length && rows.Count < maxEntries; i++)
            {
                rows.Add("      " + files[i]);
            }
            return rows.ToArray();
        }

        public void ClearSpecialAttributes(string fullPath)
        {
            ClearAttributesCallCount++;
            string norm = NormalizePath(fullPath);
            FileAttributes cur;
            if (_attributes.TryGetValue(norm, out cur))
            {
                FileAttributes mask = FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.Hidden;
                FileAttributes cleaned = cur & (~mask);
                if (cleaned == (FileAttributes)0) cleaned = FileAttributes.Normal;
                _attributes[norm] = cleaned;
            }
        }

        public void RenameDirectory(string directoryPath, string newLeafName)
        {
            string src = NormalizePath(directoryPath);
            if (!_directories.Contains(src))
                throw new DirectoryNotFoundException("Mock directory not found: " + src);

            if (!string.IsNullOrEmpty(FailRenameDirectoryContaining) &&
                src.IndexOf(FailRenameDirectoryContaining, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                throw new IOException("Simulated directory rename failure on " + src);
            }

            int lastSlash = src.LastIndexOf('\\');
            string parent = src.Substring(0, lastSlash);
            string dst = parent + @"\" + newLeafName;

            if (_directories.Contains(dst))
                throw new IOException("Target directory already exists: " + dst);

            List<string> subDirs = _directories
                .Where(delegate(string d)
                {
                    return string.Equals(d, src, StringComparison.OrdinalIgnoreCase) ||
                           d.StartsWith(src + @"\", StringComparison.OrdinalIgnoreCase);
                })
                .ToList();

            for (int i = 0; i < subDirs.Count; i++)
            {
                string oldDir = subDirs[i];
                _directories.Remove(oldDir);
                string suffix = oldDir.Substring(src.Length);
                _directories.Add(dst + suffix);
            }

            List<string> subFiles = _files.Keys
                .Where(delegate(string f) { return f.StartsWith(src + @"\", StringComparison.OrdinalIgnoreCase); })
                .ToList();

            for (int i = 0; i < subFiles.Count; i++)
            {
                string oldFile = subFiles[i];
                byte[] data = _files[oldFile];
                _files.Remove(oldFile);
                string newFile = dst + oldFile.Substring(src.Length);
                _files[newFile] = data;

                FileAttributes fa;
                if (_attributes.TryGetValue(oldFile, out fa))
                {
                    _attributes.Remove(oldFile);
                    _attributes[newFile] = fa;
                }
            }
        }

        public void RenameFile(string filePath, string newLeafName)
        {
            string src = NormalizePath(filePath);
            byte[] data;
            if (!_files.TryGetValue(src, out data))
                throw new FileNotFoundException("Mock file not found: " + src);

            int lastSlash = src.LastIndexOf('\\');
            string parent = src.Substring(0, lastSlash);
            string dst = parent + @"\" + newLeafName;

            if (_files.ContainsKey(dst))
                throw new IOException("Target file already exists: " + dst);

            _files.Remove(src);
            _files[dst] = data;

            FileAttributes fa;
            if (_attributes.TryGetValue(src, out fa))
            {
                _attributes.Remove(src);
                _attributes[dst] = fa;
            }
        }

        public IBootVolumeInspector OpenRootInspector(string rootPath)
        {
            return new VirtualRootInspector(this, NormalizePath(rootPath));
        }

        internal static string NormalizePath(string path)
        {
            string p = (path ?? "").Replace('/', '\\').Trim();
            if (p.Length == 2 && char.IsLetter(p[0]) && p[1] == ':')
                return char.ToUpperInvariant(p[0]) + ":";
            return p.TrimEnd('\\');
        }

        private static string GetRootPrefix(string norm)
        {
            if (norm.Length >= 2 && char.IsLetter(norm[0]) && norm[1] == ':')
                return char.ToUpperInvariant(norm[0]) + ":";
            Match mVol = Regex.Match(norm, @"^\\\\\?\\Volume\{[^\}]+\}", RegexOptions.IgnoreCase);
            if (mVol.Success) return mVol.Value;
            int idx = norm.IndexOf('\\');
            return idx > 0 ? norm.Substring(0, idx) : norm;
        }

        private sealed class VirtualRootInspector : IBootVolumeInspector
        {
            private readonly InMemoryBootloaderFileSystem _fs;
            private readonly string _root;

            public VirtualRootInspector(InMemoryBootloaderFileSystem fs, string root)
            {
                _fs = fs;
                _root = root;
            }

            public string SourceTag { get { return "InMemoryBootloaderFs"; } }
            public string FileSystem { get { return ""; } }
            public string VolumeLabel { get { return ""; } }
            public string MountedRootPath { get { return _root + @"\"; } }

            private string CombineRel(string relativePath)
            {
                string rel = (relativePath ?? "").Replace('/', '\\').Trim('\\');
                return string.IsNullOrEmpty(rel) ? _root : (_root + @"\" + rel);
            }

            public bool FileExists(string relativePath)
            {
                if (string.IsNullOrWhiteSpace(relativePath)) return false;
                return _fs._files.ContainsKey(CombineRel(relativePath));
            }

            public bool DirectoryExists(string relativePath)
            {
                return _fs._directories.Contains(CombineRel(relativePath));
            }

            public string[] GetDirectories(string relativePath)
            {
                string baseDir = CombineRel(relativePath);
                string prefix = baseDir + @"\";
                List<string> list = new List<string>();
                foreach (string d in _fs._directories)
                {
                    if (d.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        string rem = d.Substring(prefix.Length);
                        if (rem.Length > 0 && rem.IndexOf('\\') < 0)
                            list.Add(rem);
                    }
                }
                list.Sort(StringComparer.OrdinalIgnoreCase);
                return list.ToArray();
            }

            public string[] GetFiles(string relativePath, string searchPattern)
            {
                string baseDir = CombineRel(relativePath);
                string prefix = baseDir + @"\";
                Regex re = RawFatReader.WildcardToRegex(searchPattern);
                List<string> list = new List<string>();
                foreach (string f in _fs._files.Keys)
                {
                    if (f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        string rem = f.Substring(prefix.Length);
                        if (rem.IndexOf('\\') < 0 && re.IsMatch(rem))
                            list.Add(rem);
                    }
                }
                list.Sort(StringComparer.OrdinalIgnoreCase);
                return list.ToArray();
            }

            public long GetFileLength(string relativePath)
            {
                byte[] b;
                return _fs._files.TryGetValue(CombineRel(relativePath), out b) ? b.Length : -1;
            }

            public byte[] ReadFileBytes(string relativePath, int maxBytes)
            {
                byte[] b;
                if (!_fs._files.TryGetValue(CombineRel(relativePath), out b)) return null;
                int len = maxBytes > 0 ? Math.Min(maxBytes, b.Length) : b.Length;
                byte[] copy = new byte[len];
                Buffer.BlockCopy(b, 0, copy, 0, len);
                return copy;
            }

            public string GetEfiSignatureStatus(string relativePath)
            {
                return FileExists(relativePath) ? EfiSignatureStatus.SignedWindowsPca : EfiSignatureStatus.Unknown;
            }
        }
    }

    internal sealed class MockStorageBackend : IStorageBackend
    {
        public NativeDiskRecord[] Disks = new NativeDiskRecord[0];
        public Dictionary<int, NativeDiskLayout> Layouts = new Dictionary<int, NativeDiskLayout>();
        public NativeVolumeRecord[] Volumes = new NativeVolumeRecord[0];
        public Dictionary<string, NativeVolumeRecord> PathVolumeMap = new Dictionary<string, NativeVolumeRecord>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> DosDeviceMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> UsbContainerMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> PnpContainerMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, byte[]> RawFatPartitionImages = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> ExistingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Tuple<string, string>> DriveFormatsAndLabels = new Dictionary<string, Tuple<string, string>>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> BusyLetters = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "C" };

        public string SystemPartitionNtDevice = @"\Device\HarddiskVolume1";
        public string SystemDrive = "C:";
        public string SelfPath = @"C:\Tools\SID_Change_Aux_Tool_v3.0.0.exe";
        public bool StagedExecution = false;

        public NativeDiskRecord[] ReadDisks() { return Disks; }
        public NativeDiskRecord ReadDiskByNumber(int diskNumber)
        {
            return Disks.FirstOrDefault(delegate(NativeDiskRecord d) { return d.Number == diskNumber; });
        }
        public NativeDiskLayout ReadLayout(int diskNumber)
        {
            NativeDiskLayout layout;
            return Layouts.TryGetValue(diskNumber, out layout) ? layout : null;
        }
        public NativeVolumeRecord[] ReadVolumes() { return Volumes; }
        public NativeVolumeRecord ReadVolumeForPath(string path)
        {
            NativeVolumeRecord v;
            return PathVolumeMap.TryGetValue(path ?? "", out v) ? v : null;
        }
        public string ResolveDosDeviceTarget(string dosDeviceName)
        {
            string key = (dosDeviceName ?? "").Trim().TrimEnd('\\');
            if (key.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                key = key.Substring(4);
            }
            string target;
            return DosDeviceMap.TryGetValue(key, out target) ? target : "";
        }
        public Dictionary<string, string> ReadUsbContainerMap() { return UsbContainerMap; }
        public string ReadDeviceContainerIdFromRegistry(string pnpDeviceId)
        {
            string cid;
            return PnpContainerMap.TryGetValue(pnpDeviceId ?? "", out cid) ? cid : "";
        }
        public string ReadSystemPartitionNtDevice() { return SystemPartitionNtDevice; }
        public string GetSystemDrive() { return SystemDrive; }
        public string GetSelfPath() { return SelfPath; }
        public bool IsStagedExecution() { return StagedExecution; }
        public bool PathExists(string fullPath)
        {
            string norm = InMemoryBootloaderFileSystem.NormalizePath(fullPath);
            return ExistingPaths.Contains(norm) || ExistingPaths.Contains(norm + @"\");
        }
        public bool TryGetDriveFormatAndLabel(string driveLetter, out string driveFormat, out string volumeLabel)
        {
            driveFormat = "";
            volumeLabel = "";
            string key = (driveLetter ?? "").Trim().TrimEnd(':', '\\');
            Tuple<string, string> val;
            if (DriveFormatsAndLabels.TryGetValue(key, out val))
            {
                driveFormat = val.Item1;
                volumeLabel = val.Item2;
                return true;
            }
            return false;
        }
        public HashSet<string> GetBusyDriveLetters() { return new HashSet<string>(BusyLetters, StringComparer.OrdinalIgnoreCase); }
        public bool TestMbrZeroSignature(int diskNumber) { return false; }
        public string GetRawPartitionFsHint(int diskNumber, long partitionOffset) { return ""; }

        public bool TryOpenRawFatPartition(int diskNumber, long partitionOffset, long partitionLength, IEfiSignatureVerifier verifier, out IBootVolumeInspector inspector)
        {
            inspector = null;
            string key = diskNumber + ":" + partitionOffset;
            byte[] img;
            if (!RawFatPartitionImages.TryGetValue(key, out img)) return false;

            RawFatReader reader;
            if (RawFatReader.TryOpenBytes(img, 0, img.Length, verifier ?? new MockEfiSignatureVerifier(), out reader))
            {
                inspector = reader;
                return true;
            }
            return false;
        }
    }

    internal sealed class MockEfiSignatureVerifier : IEfiSignatureVerifier
    {
        public string DefaultStatus = EfiSignatureStatus.SignedUefiCa;

        public string VerifyFile(string filePath) { return DefaultStatus; }
        public string VerifyBytes(byte[] peBytes) { return DefaultStatus; }
    }

    internal sealed class MockFirmwareProvider : IFirmwareProvider
    {
        public string FirmwareMode = "UEFI";
        public string SecureBootSignal = "Off";
        public Dictionary<string, string> DosTargets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, UefiVariableValue> Variables = new Dictionary<string, UefiVariableValue>(StringComparer.Ordinal);

        public int MaxStaleSlotScanIndex { get { return 16; } }
        public string GetNativeFirmwareMode() { return FirmwareMode; }
        public string GetSecureBootApiSignal() { return SecureBootSignal; }
        public string ResolveDosDeviceTarget(string dosDeviceName)
        {
            string val;
            return DosTargets.TryGetValue((dosDeviceName ?? "").TrimEnd('\\'), out val) ? val : "";
        }
        public int AdjustPrivilege(uint privilegeId, bool enable, out bool wasEnabled)
        {
            wasEnabled = false;
            return 0;
        }
        public void EnableFirmwarePrivileges() { }
        public BcdObjectCreateResult CreateFirmwareApplicationBcdObject(string entryLabel, IProcessRunner processRunner)
        {
            return new BcdObjectCreateResult { Success = false, Error = "Mock BcdStore disabled" };
        }
        public UefiVariableValue ReadUefiVariable(string name)
        {
            UefiVariableValue val;
            if (!Variables.TryGetValue(name, out val))
                return new UefiVariableValue { Error = 203, Bytes = new byte[0] };
            byte[] copy = new byte[val.Bytes.Length];
            Buffer.BlockCopy(val.Bytes, 0, copy, 0, copy.Length);
            return new UefiVariableValue { Error = 0, Attributes = val.Attributes, Bytes = copy };
        }
        public int WriteUefiBootVariable(string name, byte[] data)
        {
            if (data == null)
            {
                Variables.Remove(name);
                return 0;
            }
            byte[] copy = new byte[data.Length];
            Buffer.BlockCopy(data, 0, copy, 0, copy.Length);
            Variables[name] = new UefiVariableValue { Error = 0, Attributes = 7U, Bytes = copy };
            return 0;
        }
    }

    internal sealed class MockBiosEnvironmentSource : IBiosEnvironmentSource
    {
        public Dictionary<string, string> Smbios = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Manufacturer", "HP" },
            { "ProductName", "HP Elite Tower 800 G9 Desktop PC" },
            { "BiosVersion", "U01 Ver. 02.14.00" }
        };
        public Dictionary<string, string> RegBios = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string CpuName = "13th Gen Intel(R) Core(TM) i5-13500";
        public string ComputerName = "C240001H2";
        public string NativeFwMode = "UEFI";
        public int? PeFirmwareType = 2;
        public bool SecureBootKeyExists = true;
        public int? UefiSecureBootEnabled = 0;
        public string SecureBootApiSignal = "Off";
        public string ReAgentState = "1";
        public List<VendorBiosSettingItem> HpSettings = new List<VendorBiosSettingItem>();
        public List<VendorBiosSettingItem> HpOrdered = new List<VendorBiosSettingItem>();
        public List<VendorBiosSettingItem> DellSettings = new List<VendorBiosSettingItem>();
        public List<VendorBiosSettingItem> LenovoSettings = new List<VendorBiosSettingItem>();

        public Dictionary<string, string> ReadSmbiosInfo() { return Smbios; }
        public Dictionary<string, string> ReadRegistryBiosInfo() { return RegBios; }
        public string ReadCpuName() { return CpuName; }
        public string GetComputerName() { return ComputerName; }
        public string GetNativeFirmwareMode() { return NativeFwMode; }
        public int? ReadPeFirmwareTypeRegistry() { return PeFirmwareType; }
        public bool DoesSecureBootStateKeyExist() { return SecureBootKeyExists; }
        public int? ReadUefiSecureBootEnabledRegistry() { return UefiSecureBootEnabled; }
        public string GetSecureBootApiSignal() { return SecureBootApiSignal; }
        public string ReadReAgentInstallState() { return ReAgentState; }
        public List<VendorBiosSettingItem> QueryHpBiosSettings(out List<VendorBiosSettingItem> orderedList)
        {
            orderedList = new List<VendorBiosSettingItem>(HpOrdered);
            return new List<VendorBiosSettingItem>(HpSettings);
        }
        public List<VendorBiosSettingItem> QueryDellBiosSettings() { return new List<VendorBiosSettingItem>(DellSettings); }
        public List<VendorBiosSettingItem> QueryLenovoBiosSettings() { return new List<VendorBiosSettingItem>(LenovoSettings); }
    }

    internal sealed class MockRamdiskFileSystem : IRamdiskFileSystem
    {
        public string SystemDrive = "C:";
        public string SystemRoot = @"C:\Windows";
        public long AvailableFreeBytes = 20L * 1024L * 1024L * 1024L;
        public Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public int CopyCount;
        public int DeleteDirCount;

        public string GetSystemDrive() { return SystemDrive; }
        public string GetSystemRoot() { return SystemRoot; }
        public long GetAvailableFreeBytes(string driveRoot) { return AvailableFreeBytes; }
        public bool FileExists(string path) { return Files.ContainsKey(path ?? ""); }
        public long GetFileSize(string path)
        {
            byte[] b;
            return Files.TryGetValue(path ?? "", out b) ? b.Length : -1;
        }
        public bool DirectoryExists(string path) { return Directories.Contains((path ?? "").TrimEnd('\\')); }
        public void CreateDirectory(string path) { Directories.Add((path ?? "").TrimEnd('\\')); }

        public void CopyFileWithHash(string sourcePath, string destinationPath, out long srcSize, out string srcSha256, out long dstSize, out string dstSha256)
        {
            CopyCount++;
            byte[] data;
            if (!Files.TryGetValue(sourcePath ?? "", out data))
                throw new FileNotFoundException("Mock RAMDISK source missing: " + sourcePath);

            srcSize = data.Length;
            srcSha256 = ComputeSha256Hex(data);

            byte[] copy = new byte[data.Length];
            Buffer.BlockCopy(data, 0, copy, 0, copy.Length);
            Files[destinationPath] = copy;

            string dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(dir)) Directories.Add(dir.TrimEnd('\\'));

            dstSize = copy.Length;
            dstSha256 = ComputeSha256Hex(copy);
        }

        public bool DeleteDirectorySafe(string directoryPath)
        {
            DeleteDirCount++;
            string clean = (directoryPath ?? "").TrimEnd('\\');
            Directories.Remove(clean);
            List<string> toDel = Files.Keys
                .Where(delegate(string k) { return k.StartsWith(clean + @"\", StringComparison.OrdinalIgnoreCase); })
                .ToList();
            for (int i = 0; i < toDel.Count; i++) Files.Remove(toDel[i]);
            return true;
        }

        private static string ComputeSha256Hex(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(bytes);
                StringBuilder sb = new StringBuilder(h.Length * 2);
                for (int i = 0; i < h.Length; i++) sb.Append(h[i].ToString("X2"));
                return sb.ToString();
            }
        }
    }

    internal sealed class SyntheticFatBuilder
    {
        private readonly bool _isFat32;
        private string _label = "";
        private readonly Dictionary<string, byte[]> _files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        public SyntheticFatBuilder(bool isFat32)
        {
            _isFat32 = isFat32;
        }

        public SyntheticFatBuilder SetVolumeLabel(string label)
        {
            _label = label ?? "";
            return this;
        }

        public SyntheticFatBuilder AddFile(string relativePath, string content)
        {
            _files[(relativePath ?? "").Replace('/', '\\').Trim('\\')] = Encoding.ASCII.GetBytes(content ?? "EFI");
            return this;
        }

        public byte[] Build()
        {
            const int sectorSize = 512;
            int reserved = _isFat32 ? 32 : 1;
            int numFats = 2;
            int rootEntries = _isFat32 ? 0 : 512;
            int rootSectors = ((rootEntries * 32) + 511) / 512;
            int clusters = _isFat32 ? 66000 : 4500;
            int fatSectors = _isFat32 ? 520 : 20;
            int firstData = reserved + (numFats * fatSectors) + rootSectors;
            int totalSectors = firstData + clusters;

            byte[] img = new byte[totalSectors * sectorSize];
            uint[] fat = new uint[clusters + 2];
            uint eoc = _isFat32 ? 0x0FFFFFFFU : 0xFFFFU;
            fat[0] = _isFat32 ? 0x0FFFFFF8U : 0xFFF8U;
            fat[1] = eoc;

            uint nextCluster = 2;
            if (_isFat32)
            {
                fat[2] = eoc;
                nextCluster = 3;
            }

            img[0] = 0xEB; img[1] = 0x58; img[2] = 0x90;
            WriteAscii(img, 3, "MSWIN4.1", 8);
            BitConverter.GetBytes((ushort)sectorSize).CopyTo(img, 11);
            img[13] = 1;
            BitConverter.GetBytes((ushort)reserved).CopyTo(img, 14);
            img[16] = (byte)numFats;
            BitConverter.GetBytes((ushort)rootEntries).CopyTo(img, 17);

            if (_isFat32)
            {
                img[21] = 0xF8;
                BitConverter.GetBytes((uint)totalSectors).CopyTo(img, 32);
                BitConverter.GetBytes((uint)fatSectors).CopyTo(img, 36);
                BitConverter.GetBytes((uint)2).CopyTo(img, 44);
                BitConverter.GetBytes((ushort)1).CopyTo(img, 48);
                BitConverter.GetBytes((ushort)6).CopyTo(img, 50);
                img[66] = 0x29;
                WriteAscii(img, 71, string.IsNullOrEmpty(_label) ? "NO NAME" : _label, 11);
                WriteAscii(img, 82, "FAT32   ", 8);
            }
            else
            {
                BitConverter.GetBytes((ushort)totalSectors).CopyTo(img, 19);
                img[21] = 0xF8;
                BitConverter.GetBytes((ushort)fatSectors).CopyTo(img, 22);
                img[38] = 0x29;
                WriteAscii(img, 43, string.IsNullOrEmpty(_label) ? "NO NAME" : _label, 11);
                WriteAscii(img, 54, "FAT16   ", 8);
            }
            img[510] = 0x55; img[511] = 0xAA;

            DirNode root = new DirNode { IsDir = true, Cluster = _isFat32 ? 2U : 0U };
            foreach (KeyValuePair<string, byte[]> kv in _files)
            {
                string[] parts = kv.Key.Split(new char[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
                DirNode cur = root;
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    DirNode sub;
                    if (!cur.Children.TryGetValue(parts[i], out sub))
                    {
                        sub = new DirNode { Name = parts[i], IsDir = true, Cluster = nextCluster++ };
                        fat[sub.Cluster] = eoc;
                        cur.Children[parts[i]] = sub;
                    }
                    cur = sub;
                }
                DirNode fn = new DirNode { Name = parts[parts.Length - 1], IsDir = false, Data = kv.Value };
                if (fn.Data.Length > 0)
                {
                    fn.Cluster = nextCluster++;
                    fat[fn.Cluster] = eoc;
                    Buffer.BlockCopy(fn.Data, 0, img, (firstData + (int)(fn.Cluster - 2)) * 512, Math.Min(512, fn.Data.Length));
                }
                cur.Children[fn.Name] = fn;
            }

            WriteDirTree(root, true, _label, _isFat32, img, firstData, reserved + (numFats * fatSectors));

            for (int f = 0; f < numFats; f++)
            {
                int baseOff = (reserved + (f * fatSectors)) * 512;
                for (int c = 0; c < fat.Length; c++)
                {
                    if (_isFat32) BitConverter.GetBytes(fat[c]).CopyTo(img, baseOff + (c * 4));
                    else BitConverter.GetBytes((ushort)fat[c]).CopyTo(img, baseOff + (c * 2));
                }
            }

            return img;
        }

        private static void WriteDirTree(DirNode node, bool isRoot, string volLabel, bool isFat32, byte[] img, int firstData, int rootDirSector)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                if (isRoot && !string.IsNullOrEmpty(volLabel))
                {
                    byte[] ve = new byte[32];
                    WriteAscii(ve, 0, volLabel.ToUpperInvariant(), 11);
                    ve[11] = 0x08;
                    ms.Write(ve, 0, 32);
                }

                int aliasIdx = 1;
                foreach (DirNode ch in node.Children.Values)
                {
                    if (ch.IsDir)
                    {
                        WriteDirTree(ch, false, "", isFat32, img, firstData, rootDirSector);
                    }
                    WriteEntryWithOptionalLfn(ms, ch, isFat32, ref aliasIdx);
                }

                byte[] bytes = ms.ToArray();
                int targetOff = (isRoot && !isFat32)
                    ? (rootDirSector * 512)
                    : ((firstData + (int)(node.Cluster - 2)) * 512);
                Buffer.BlockCopy(bytes, 0, img, targetOff, bytes.Length);
            }
        }

        private static void WriteEntryWithOptionalLfn(MemoryStream ms, DirNode ch, bool isFat32, ref int aliasIdx)
        {
            byte[] short11 = new byte[11];
            string upper = ch.Name.ToUpperInvariant();
            int dot = upper.IndexOf('.');
            string bPart = dot >= 0 ? upper.Substring(0, dot) : upper;
            string ePart = dot >= 0 ? upper.Substring(dot + 1) : "";

            bool pure83 = string.Equals(ch.Name, upper, StringComparison.Ordinal) &&
                          (dot < 0 || dot == upper.LastIndexOf('.')) &&
                          bPart.Length >= 1 && bPart.Length <= 8 && ePart.Length <= 3;

            if (pure83)
            {
                WriteAscii(short11, 0, bPart, 8);
                WriteAscii(short11, 8, ePart, 3);
            }
            else
            {
                WriteAscii(short11, 0, "LFN" + (aliasIdx++).ToString("D3") + "~1", 8);
                WriteAscii(short11, 8, ePart.Length > 3 ? ePart.Substring(0, 3) : ePart, 3);

                byte chk = 0;
                for (int i = 0; i < 11; i++)
                    chk = (byte)(((chk & 1) != 0 ? 0x80 : 0) + (chk >> 1) + short11[i]);

                int chunks = (ch.Name.Length + 12) / 13;
                int[] slots = new int[] { 1, 3, 5, 7, 9, 14, 16, 18, 20, 22, 24, 28, 30 };
                for (int ord = chunks; ord >= 1; ord--)
                {
                    byte[] lfn = new byte[32];
                    for (int k = 0; k < 32; k++) lfn[k] = 0xFF;
                    lfn[0] = (byte)(ord | (ord == chunks ? 0x40 : 0));
                    lfn[11] = 0x0F; lfn[12] = 0; lfn[13] = chk; lfn[26] = 0; lfn[27] = 0;
                    int baseIdx = (ord - 1) * 13;
                    for (int s = 0; s < 13; s++)
                    {
                        int ci = baseIdx + s;
                        ushort v = ci < ch.Name.Length ? (ushort)ch.Name[ci] : (ci == ch.Name.Length ? (ushort)0 : (ushort)0xFFFF);
                        BitConverter.GetBytes(v).CopyTo(lfn, slots[s]);
                    }
                    ms.Write(lfn, 0, 32);
                }
            }

            byte[] ent = new byte[32];
            Buffer.BlockCopy(short11, 0, ent, 0, 11);
            ent[11] = ch.IsDir ? (byte)0x10 : (byte)0x20;
            if (isFat32) BitConverter.GetBytes((ushort)((ch.Cluster >> 16) & 0xFFFFU)).CopyTo(ent, 20);
            BitConverter.GetBytes((ushort)(ch.Cluster & 0xFFFFU)).CopyTo(ent, 26);
            if (!ch.IsDir && ch.Data != null)
                BitConverter.GetBytes((uint)ch.Data.Length).CopyTo(ent, 28);
            ms.Write(ent, 0, 32);
        }

        private static void WriteAscii(byte[] dst, int off, string s, int len)
        {
            for (int i = 0; i < len; i++)
                dst[off + i] = i < s.Length ? (byte)s[i] : (byte)' ';
        }

        private sealed class DirNode
        {
            public string Name = "";
            public bool IsDir;
            public uint Cluster;
            public byte[] Data;
            public Dictionary<string, DirNode> Children = new Dictionary<string, DirNode>(StringComparer.OrdinalIgnoreCase);
        }
    }

    internal static class TestRunnerProgram
    {
        [STAThread]
        private static int Main()
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }

            Console.WriteLine("=== AsanSidChangeTool Core Unit Test Suite (.NET Framework 4.8) ===");
            Assembly asm = Assembly.GetExecutingAssembly();
            Type[] types = asm.GetTypes()
                .OrderBy(delegate(Type t) { return t.FullName; })
                .ToArray();

            int passed = 0;
            int failed = 0;
            List<string> failures = new List<string>();

            for (int tIdx = 0; tIdx < types.Length; tIdx++)
            {
                Type t = types[tIdx];
                MethodInfo[] methods = t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                    .Where(delegate(MethodInfo m) { return m.GetCustomAttributes(typeof(FactAttribute), false).Length > 0; })
                    .OrderBy(delegate(MethodInfo m) { return m.Name; })
                    .ToArray();

                if (methods.Length == 0) continue;
                Console.WriteLine();
                Console.WriteLine("[" + t.Name + "]");

                for (int mIdx = 0; mIdx < methods.Length; mIdx++)
                {
                    MethodInfo m = methods[mIdx];
                    object instance = m.IsStatic ? null : Activator.CreateInstance(t);
                    try
                    {
                        m.Invoke(instance, null);
                        passed++;
                        Console.ForegroundColor = ConsoleColor.Green;
                        Console.WriteLine("  [PASS] " + m.Name);
                        Console.ResetColor();
                    }
                    catch (TargetInvocationException tie)
                    {
                        failed++;
                        Exception inner = tie.InnerException ?? tie;
                        failures.Add(t.Name + "." + m.Name + ": " + inner.Message);
                        Console.ForegroundColor = ConsoleColor.Red;
                        Console.WriteLine("  [FAIL] " + m.Name + " -> " + inner.Message);
                        Console.ResetColor();
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        failures.Add(t.Name + "." + m.Name + ": " + ex.Message);
                        Console.ForegroundColor = ConsoleColor.Red;
                        Console.WriteLine("  [FAIL] " + m.Name + " -> " + ex.Message);
                        Console.ResetColor();
                    }
                }
            }

            Console.WriteLine();
            Console.WriteLine("========================================================================");
            if (failed > 0)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine(string.Format("[TEST FAILED] Passed: {0} | Failed: {1}", passed, failed));
                for (int i = 0; i < failures.Count; i++)
                {
                    Console.WriteLine("  - " + failures[i]);
                }
                Console.ResetColor();
                return 1;
            }

            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine(string.Format("[ALL TESTS PASSED] {0} / {0} unit tests succeeded (0 external DLLs, 0 live system mutations).", passed));
            Console.ResetColor();
            return 0;
        }
    }
}
