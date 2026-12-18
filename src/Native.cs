using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RigTune
{
    static class Native
    {
        // ---------------------------------------------------------------- files

        public const uint AttrDirectory = 0x10, AttrSparse = 0x200, AttrReparse = 0x400,
                          AttrCompressed = 0x800, AttrOffline = 0x1000, AttrRecallOnOpen = 0x40000, AttrRecallOnData = 0x400000;
        public const uint TagMountPoint = 0xA0000003, TagSymlink = 0xA000000C;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct FindData
        {
            public uint Attributes;
            public uint CreatedLow, CreatedHigh, AccessedLow, AccessedHigh, WrittenLow, WrittenHigh;
            public uint SizeHigh, SizeLow, Tag, Reserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string ShortName;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr FindFirstFileExW(string name, int infoLevel, out FindData data, int searchOp, IntPtr filter, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool FindNextFileW(IntPtr handle, out FindData data);
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool FindClose(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint GetCompressedFileSizeW(string name, out uint high);

        public const uint AccessDelete = 0x10000, AccessReadAttributes = 0x80;
        public const uint OpenExisting = 3, FlagOpenReparsePoint = 0x00200000, FlagBackupSemantics = 0x02000000;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint size, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, ref uint flags, uint size);

        public static string LongPath(string path)
        {
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + path.Substring(2);
            return @"\\?\" + path;
        }

        /// <summary>The real location behind a handle, with links and short names resolved.</summary>
        public static string FinalPath(SafeFileHandle handle)
        {
            var sb = new StringBuilder(600);
            uint n = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
            if (n > sb.Capacity)
            {
                sb = new StringBuilder((int)n + 1);
                n = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
            }
            if (n == 0) return null;
            string s = sb.ToString();
            if (s.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + s.Substring(8);
            if (s.StartsWith(@"\\?\", StringComparison.Ordinal)) return s.Substring(4);
            return s;
        }

        public static string FinalPath(string path)
        {
            using (SafeFileHandle h = CreateFileW(LongPath(path), AccessReadAttributes, 7, IntPtr.Zero, OpenExisting, FlagBackupSemantics, IntPtr.Zero))
                return h.IsInvalid ? null : FinalPath(h);
        }

        // ---------------------------------------------------------------- shell

        [StructLayout(LayoutKind.Sequential)]
        struct RecycleInfo { public int Size; public long Bytes; public long Items; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHQueryRecycleBinW(string root, ref RecycleInfo info);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHEmptyRecycleBinW(IntPtr window, string root, uint flags);

        public static bool RecycleBin(out long bytes, out long items)
        {
            var info = new RecycleInfo();
            info.Size = Marshal.SizeOf(typeof(RecycleInfo));
            int hr = SHQueryRecycleBinW(null, ref info);
            bytes = info.Bytes; items = info.Items;
            return hr == 0;
        }

        public static bool EmptyRecycleBin()
        {
            const uint noConfirm = 1, noProgress = 2, noSound = 4;
            return SHEmptyRecycleBinW(IntPtr.Zero, null, noConfirm | noProgress | noSound) == 0;
        }

        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(int eventId, uint flags, IntPtr a, IntPtr b);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, IntPtr w, string l, uint flags, uint timeout, out IntPtr result);

        /// <summary>Tells Explorer and open apps to reread their settings, so changes show without signing out.</summary>
        public static void BroadcastSettings(string area)
        {
            IntPtr ignored;
            SendMessageTimeoutW((IntPtr)0xFFFF, 0x1A, IntPtr.Zero, area, 2, 1000, out ignored);
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

        public static string DownloadsFolder()
        {
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            IntPtr p;
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out p) != 0) return null;
            try { return Marshal.PtrToStringUni(p); }
            finally { Marshal.FreeCoTaskMem(p); }
        }

        // ---------------------------------------------------------------- system state

        [StructLayout(LayoutKind.Sequential)]
        public struct MemoryStatus
        {
            public uint Length, Load;
            public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
        }
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

        public static MemoryStatus Memory()
        {
            var m = new MemoryStatus();
            m.Length = (uint)Marshal.SizeOf(typeof(MemoryStatus));
            GlobalMemoryStatusEx(ref m);
            return m;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PowerStatus { public byte AcLine, BatteryFlag, BatteryPercent, Saver; public int Life, FullLife; }
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetSystemPowerStatus(out PowerStatus status);

        [DllImport("kernel32.dll")] public static extern ulong GetTickCount64();
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetDefaultDllDirectories(uint flags);

        [DllImport("ntdll.dll")]
        static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int size, out int needed);

        public struct ProcessMemory { public string Name; public long PrivateBytes; public int Id; }

        /// <summary>Private working set per process, the same figure Task Manager shows.</summary>
        public static List<ProcessMemory> ProcessMemoryList()
        {
            var list = new List<ProcessMemory>();
            int size = 1 << 20, needed;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    int status = NtQuerySystemInformation(5, buffer, size, out needed);
                    if (status == unchecked((int)0xC0000004)) { size = needed + (1 << 18); continue; }
                    if (status != 0) return list;
                    IntPtr p = buffer;
                    while (true)
                    {
                        int next = Marshal.ReadInt32(p, 0);
                        short nameBytes = Marshal.ReadInt16(p, 0x38);
                        IntPtr namePtr = Marshal.ReadIntPtr(p, 0x40);
                        var item = new ProcessMemory();
                        item.PrivateBytes = Marshal.ReadInt64(p, 0x08);
                        item.Id = (int)Marshal.ReadIntPtr(p, 0x50).ToInt64();
                        item.Name = namePtr == IntPtr.Zero ? "" : Marshal.PtrToStringUni(namePtr, nameBytes / 2);
                        list.Add(item);
                        if (next == 0) break;
                        p = IntPtr.Add(p, next);
                    }
                    return list;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            return list;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int id);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder path, ref int size);
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool CloseHandle(IntPtr handle);

        public static string ProcessPath(int id)
        {
            IntPtr h = OpenProcess(0x1000, false, id);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int n = sb.Capacity;
                return QueryFullProcessImageNameW(h, 0, sb, ref n) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        // ---------------------------------------------------------------- power

        public static readonly Guid OverlayBestPerformance = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");
        public static readonly Guid PlanBalanced = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
        public static readonly Guid PlanHighPerformance = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

        [DllImport("powrprof.dll")] public static extern uint PowerSetActiveOverlayScheme(Guid overlay);
        [DllImport("powrprof.dll")] public static extern uint PowerGetEffectiveOverlayScheme(out Guid overlay);
        [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
        [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);

        /// <summary>The plugged-in value a power plan or power mode holds for a setting. Null when Windows won't say.</summary>
        public static int? PlanValueAc(Guid scheme, Guid subgroup, Guid setting)
        {
            uint value;
            return PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out value) == 0 ? (int?)(int)value : null;
        }
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);

        public static Guid ActivePlan()
        {
            IntPtr p;
            if (PowerGetActiveScheme(IntPtr.Zero, out p) != 0) return Guid.Empty;
            try { return (Guid)Marshal.PtrToStructure(p, typeof(Guid)); }
            finally { LocalFree(p); }
        }

        [DllImport("powrprof.dll")]
        [return: MarshalAs(UnmanagedType.U1)]
        static extern bool GetPwrCapabilities([Out] byte[] capabilities);

        public static bool HibernationFilePresent()
        {
            var caps = new byte[256];
            return GetPwrCapabilities(caps) && caps[8] != 0;
        }

        // ---------------------------------------------------------------- desktop animation

        [StructLayout(LayoutKind.Sequential)] struct AnimationInfo { public uint Size; public int MinAnimate; }
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool SystemParametersInfoW(uint action, uint param, ref AnimationInfo info, uint flags);
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool SystemParametersInfoW(uint action, uint param, ref int value, uint flags);
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool SystemParametersInfoW(uint action, uint param, IntPtr value, uint flags);
        const uint SaveAndTell = 3;

        public static bool WindowAnimation
        {
            get
            {
                var a = new AnimationInfo(); a.Size = 8;
                SystemParametersInfoW(0x48, 8, ref a, 0);
                return a.MinAnimate != 0;
            }
            set
            {
                var a = new AnimationInfo(); a.Size = 8; a.MinAnimate = value ? 1 : 0;
                SystemParametersInfoW(0x49, 8, ref a, SaveAndTell);
            }
        }

        public static bool ControlAnimation
        {
            get { int v = 0; SystemParametersInfoW(0x1042, 0, ref v, 0); return v != 0; }
            set { SystemParametersInfoW(0x1043, 0, (IntPtr)(value ? 1 : 0), SaveAndTell); }
        }

        public static int MenuDelay
        {
            get { int v = 400; SystemParametersInfoW(0x6A, 0, ref v, 0); return v; }
            set { SystemParametersInfoW(0x6B, (uint)value, IntPtr.Zero, SaveAndTell); }
        }

        // ---------------------------------------------------------------- display

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DevMode
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            public ushort SpecVersion, DriverVersion, Size, DriverExtra;
            public uint Fields; public int X, Y; public uint Orientation, FixedOutput;
            public short Color, Duplex, YResolution, TTOption, Collate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
            public ushort LogPixels; public uint Bits, Width, Height, Flags, Frequency;
            public uint R1, R2, R3, R4, R5, R6, R7, R8;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DisplayDevice
        {
            public int Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text;
            public int State;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool EnumDisplaySettingsW(string device, int mode, ref DevMode data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool EnumDisplayDevicesW(string device, uint index, ref DisplayDevice data, uint flags);

        public struct Display { public string Adapter; public uint Width, Height, Hz, MaxHz; }

        public static List<Display> Displays()
        {
            var list = new List<Display>();
            for (uint i = 0; ; i++)
            {
                var dev = new DisplayDevice(); dev.Size = Marshal.SizeOf(typeof(DisplayDevice));
                if (!EnumDisplayDevicesW(null, i, ref dev, 0)) break;
                if ((dev.State & 1) == 0) continue;
                var now = new DevMode(); now.Size = (ushort)Marshal.SizeOf(typeof(DevMode));
                if (!EnumDisplaySettingsW(dev.Name, -1, ref now)) continue;
                var d = new Display();
                d.Adapter = dev.Text; d.Width = now.Width; d.Height = now.Height; d.Hz = now.Frequency; d.MaxHz = now.Frequency;
                for (int m = 0; ; m++)
                {
                    var mode = new DevMode(); mode.Size = now.Size;
                    if (!EnumDisplaySettingsW(dev.Name, m, ref mode)) break;
                    if (mode.Width == now.Width && mode.Height == now.Height && mode.Frequency > d.MaxHz) d.MaxHz = mode.Frequency;
                }
                list.Add(d);
            }
            return list;
        }

        // ---------------------------------------------------------------- GPU scheduling

        [StructLayout(LayoutKind.Sequential)] struct EnumAdapters { public uint Count; public IntPtr Adapters; }
        [StructLayout(LayoutKind.Sequential)] struct AdapterInfo { public uint Handle; public uint LuidLow; public int LuidHigh; public uint Sources; public int Precise; }
        [StructLayout(LayoutKind.Sequential)] struct QueryAdapter { public uint Handle; public int Type; public IntPtr Data; public uint Size; }
        [StructLayout(LayoutKind.Sequential)] struct CloseAdapter { public uint Handle; }
        [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters2(ref EnumAdapters data);
        [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref QueryAdapter data);
        [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref CloseAdapter data);

        /// <summary>Asks the graphics driver whether hardware GPU scheduling is supported and running now.</summary>
        public static void GpuScheduling(out bool supported, out bool enabled)
        {
            supported = false; enabled = false;
            var all = new EnumAdapters();
            if (D3DKMTEnumAdapters2(ref all) != 0 || all.Count == 0) return;
            int size = Marshal.SizeOf(typeof(AdapterInfo));
            all.Adapters = Marshal.AllocHGlobal(size * (int)all.Count);
            IntPtr caps = Marshal.AllocHGlobal(4);
            try
            {
                if (D3DKMTEnumAdapters2(ref all) != 0) return;
                for (int i = 0; i < all.Count; i++)
                {
                    var a = (AdapterInfo)Marshal.PtrToStructure(IntPtr.Add(all.Adapters, i * size), typeof(AdapterInfo));
                    Marshal.WriteInt32(caps, 0);
                    var q = new QueryAdapter(); q.Handle = a.Handle; q.Type = 70; q.Data = caps; q.Size = 4;
                    if (D3DKMTQueryAdapterInfo(ref q) == 0)
                    {
                        int v = Marshal.ReadInt32(caps);
                        if ((v & 1) != 0) supported = true;
                        if ((v & 2) != 0) enabled = true;
                    }
                    var c = new CloseAdapter(); c.Handle = a.Handle;
                    D3DKMTCloseAdapter(ref c);
                }
            }
            finally { Marshal.FreeHGlobal(all.Adapters); Marshal.FreeHGlobal(caps); }
        }

        // ---------------------------------------------------------------- signatures

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct TrustFile { public uint Size; public IntPtr Path; public IntPtr Handle; public IntPtr Subject; }
        [StructLayout(LayoutKind.Sequential)]
        struct TrustData
        {
            public uint Size; public IntPtr Policy, Sip; public uint Ui, Revocation, Union; public IntPtr File;
            public uint StateAction; public IntPtr State, Url; public uint Flags, UiContext; public IntPtr Settings;
        }
        [DllImport("wintrust.dll")]
        static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);

        /// <summary>True when the file carries a valid digital signature. Works offline.</summary>
        public static bool IsSigned(string path)
        {
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            IntPtr name = Marshal.StringToHGlobalUni(path);
            var file = new TrustFile(); file.Size = (uint)Marshal.SizeOf(typeof(TrustFile)); file.Path = name;
            IntPtr filePtr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(TrustFile)));
            try
            {
                Marshal.StructureToPtr(file, filePtr, false);
                var data = new TrustData();
                data.Size = (uint)Marshal.SizeOf(typeof(TrustData));
                data.Ui = 2; data.Union = 1; data.File = filePtr;
                data.Flags = 0x10 | 0x1000; // no revocation lookups, cached certificates only
                return WinVerifyTrust((IntPtr)(-1), ref action, ref data) == 0;
            }
            finally { Marshal.FreeHGlobal(filePtr); Marshal.FreeHGlobal(name); }
        }

        // ---------------------------------------------------------------- privileges and windows

        [StructLayout(LayoutKind.Sequential, Pack = 4)] struct TokenPrivilege { public uint Count; public long Luid; public uint Attributes; }
        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool LookupPrivilegeValueW(string system, string name, out long luid);
        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivilege state, int length, IntPtr previous, IntPtr needed);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();

        /// <summary>Turns on an administrator privilege this process already holds (used to remove Windows.old).</summary>
        public static bool EnablePrivilege(string name)
        {
            IntPtr token;
            if (!OpenProcessToken(GetCurrentProcess(), 0x28, out token)) return false;
            try
            {
                var p = new TokenPrivilege(); p.Count = 1; p.Attributes = 2;
                if (!LookupPrivilegeValueW(null, name, out p.Luid)) return false;
                return AdjustTokenPrivileges(token, false, ref p, 0, IntPtr.Zero, IntPtr.Zero) && Marshal.GetLastWin32Error() == 0;
            }
            finally { CloseHandle(token); }
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        public static void DarkTitleBar(IntPtr window, bool dark, int captionColor)
        {
            int on = dark ? 1 : 0;
            DwmSetWindowAttribute(window, 20, ref on, 4);
            DwmSetWindowAttribute(window, 35, ref captionColor, 4);
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(IntPtr window, int command);

        /// <summary>Lets a windowed program write to the terminal it was started from (-1: the parent's).</summary>
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AttachConsole(int processId);

        // ---------------------------------------------------------------- timer, memory list and process freeze

        [DllImport("ntdll.dll")] static extern int NtQueryTimerResolution(out uint minimum, out uint maximum, out uint current);
        [DllImport("ntdll.dll")] static extern int NtSetTimerResolution(uint desired, [MarshalAs(UnmanagedType.U1)] bool set, out uint current);
        [DllImport("ntdll.dll")] static extern int NtSetSystemInformation(int infoClass, ref int info, int length);
        [DllImport("ntdll.dll")] static extern int NtSuspendProcess(IntPtr process);
        [DllImport("ntdll.dll")] static extern int NtResumeProcess(IntPtr process);
        [DllImport("psapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool EmptyWorkingSet(IntPtr process);

        [StructLayout(LayoutKind.Sequential)]
        struct MemoryListInfo
        {
            public IntPtr ZeroPageCount, FreePageCount, ModifiedPageCount, ModifiedNoWritePageCount, BadPageCount;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public IntPtr[] PageCountByPriority;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public IntPtr[] RepurposedPagesByPriority;
            public IntPtr ModifiedPageCountPageFile;
        }
        [DllImport("ntdll.dll")]
        static extern int NtQuerySystemInformation(int infoClass, ref MemoryListInfo info, int length, out int needed);

        public static double QueryTimerResolutionMs()
        {
            try
            {
                uint minR, maxR, curR;
                if (NtQueryTimerResolution(out minR, out maxR, out curR) == 0) return Math.Round(curR / 10000.0, 3);
            }
            catch { }
            return 15.625;
        }

        public static bool SetTimerResolutionHalfMs(bool enable, out double actualMs)
        {
            actualMs = QueryTimerResolutionMs();
            try
            {
                uint minR, maxR, nowR, curR;
                NtQueryTimerResolution(out minR, out maxR, out nowR);
                uint target = maxR > 0 ? maxR : 5000u;
                if (NtSetTimerResolution(target, enable, out curR) == 0)
                {
                    actualMs = Math.Round(curR / 10000.0, 3);
                    return true;
                }
            }
            catch { }
            return false;
        }

        public static long StandbyMemoryBytes()
        {
            try
            {
                var info = new MemoryListInfo
                {
                    PageCountByPriority = new IntPtr[8],
                    RepurposedPagesByPriority = new IntPtr[8]
                };
                int needed;
                if (NtQuerySystemInformation(80, ref info, Marshal.SizeOf(typeof(MemoryListInfo)), out needed) == 0)
                {
                    long pages = 0;
                    for (int i = 0; i < 8; i++) pages += info.PageCountByPriority[i].ToInt64();
                    return pages * 4096L;
                }
            }
            catch { }
            return 0;
        }

        public static bool PurgeStandbyList(out long beforeBytes, out long afterBytes, out string error)
        {
            beforeBytes = StandbyMemoryBytes();
            afterBytes = beforeBytes;
            error = null;
            if (!Env.IsAdmin) { error = "Administrator rights are needed to purge the standby memory cache."; return false; }
            if (!EnablePrivilege("SeProfileSingleProcessPrivilege")) { error = "Windows didn't grant the memory-list privilege."; return false; }
            int flushModified = 3, purgeStandby = 4;
            NtSetSystemInformation(80, ref flushModified, 4);
            int status = NtSetSystemInformation(80, ref purgeStandby, 4);
            afterBytes = StandbyMemoryBytes();
            if (status == 0) return true;
            error = "Windows refused the standby memory purge (code 0x" + status.ToString("X") + ").";
            return false;
        }

        public static bool FreezeProcess(int id, bool freeze)
        {
            IntPtr h = OpenProcess(0x0800 | 0x0500, false, id); // SUSPEND_RESUME | QUERY_INFORMATION | SET_QUOTA
            if (h == IntPtr.Zero) h = OpenProcess(0x0800, false, id);
            if (h == IntPtr.Zero) return false;
            try
            {
                int status = freeze ? NtSuspendProcess(h) : NtResumeProcess(h);
                if (status == 0 && freeze) EmptyWorkingSet(h);
                return status == 0;
            }
            finally { CloseHandle(h); }
        }

        /// <summary>
        /// Moves an app's memory out to the page file without pausing it. It keeps running and pulls back in what
        /// it uses, so the gain is the memory it was holding and not touching.
        /// </summary>
        public static bool TrimProcess(int id)
        {
            IntPtr h = OpenProcess(0x0400 | 0x0100, false, id); // QUERY_INFORMATION | SET_QUOTA
            if (h == IntPtr.Zero) return false;
            try { return EmptyWorkingSet(h); }
            finally { CloseHandle(h); }
        }
    }
}
