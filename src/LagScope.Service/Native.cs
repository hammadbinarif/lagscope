using System.Runtime.InteropServices;
using System.Text;

namespace LagScope;

/// <summary>Win32 / NT API surface used by the collector and actions.</summary>
internal static unsafe class Native
{
    public const uint PROCESS_TERMINATE = 0x0001;
    public const uint PROCESS_SET_INFORMATION = 0x0200;
    public const uint PROCESS_SUSPEND_RESUME = 0x0800;
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    public const int SystemProcessInformation = 5;
    public const int ProcessCommandLineInformation = 60;
    public const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);
    const int STATUS_BUFFER_OVERFLOW = unchecked((int)0x80000005);
    const int STATUS_BUFFER_TOO_SMALL = unchecked((int)0xC0000023);

    [DllImport("ntdll.dll")] public static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int retLen);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr h, int cls, IntPtr buf, int len, out int retLen);
    [DllImport("ntdll.dll")] public static extern int NtSuspendProcess(IntPtr h);
    [DllImport("ntdll.dll")] public static extern int NtResumeProcess(IntPtr h);

    [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool TerminateProcess(IntPtr h, uint code);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool QueryFullProcessImageNameW(IntPtr h, int flags, char* buf, ref int size);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetPriorityClass(IntPtr h, uint cls);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool IsProcessCritical(IntPtr h, out bool critical);
    [DllImport("kernel32.dll")] public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [StructLayout(LayoutKind.Sequential)]
    public struct PERFORMANCE_INFORMATION
    {
        public uint cb;
        public UIntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable,
            SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
        public uint HandleCount, ProcessCount, ThreadCount;
    }
    [DllImport("psapi.dll", SetLastError = true)] public static extern bool GetPerformanceInfo(out PERFORMANCE_INFORMATION pi, int cb);

    public static string? GetImagePath(IntPtr h)
    {
        char* b = stackalloc char[1024];
        int size = 1024;
        return QueryFullProcessImageNameW(h, 0, b, ref size) ? new string(b, 0, size) : null;
    }

    public static string? GetCommandLine(IntPtr h)
    {
        int len = 4096;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            IntPtr b = Marshal.AllocHGlobal(len);
            try
            {
                int st = NtQueryInformationProcess(h, ProcessCommandLineInformation, b, len, out int ret);
                if (st == 0)
                {
                    int l = (ushort)Marshal.ReadInt16(b);
                    IntPtr s = Marshal.ReadIntPtr(b, 8);
                    return s == IntPtr.Zero || l == 0 ? null : Marshal.PtrToStringUni(s, l / 2);
                }
                if (st is STATUS_INFO_LENGTH_MISMATCH or STATUS_BUFFER_OVERFLOW or STATUS_BUFFER_TOO_SMALL)
                {
                    len = Math.Max(ret, len * 2);
                    continue;
                }
                return null;
            }
            finally { Marshal.FreeHGlobal(b); }
        }
        return null;
    }

    // ---- Services: which svchost runs which service ----
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr OpenSCManagerW(string? machine, string? db, uint access);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool EnumServicesStatusExW(IntPtr scm, int infoLevel, uint type, uint state, IntPtr buf, uint size,
        out uint needed, out uint count, ref uint resume, string? group);
    [DllImport("advapi32.dll")] static extern bool CloseServiceHandle(IntPtr h);

    public static Dictionary<int, string> GetServicesByPid()
    {
        var map = new Dictionary<int, List<string>>();
        IntPtr scm = OpenSCManagerW(null, null, 0x0004 /* SC_MANAGER_ENUMERATE_SERVICE */);
        if (scm == IntPtr.Zero) return new();
        try
        {
            uint resume = 0;
            EnumServicesStatusExW(scm, 0, 0x30 /* SERVICE_WIN32 */, 1 /* ACTIVE */, IntPtr.Zero, 0, out uint needed, out _, ref resume, null);
            if (needed == 0) return new();
            uint size = needed + 8192;
            IntPtr b = Marshal.AllocHGlobal((int)size);
            try
            {
                resume = 0;
                if (!EnumServicesStatusExW(scm, 0, 0x30, 1, b, size, out _, out uint count, ref resume, null)) return new();
                for (int i = 0; i < count; i++)
                {
                    IntPtr e = b + i * 56; // sizeof(ENUM_SERVICE_STATUS_PROCESSW) on x64
                    string disp = Marshal.PtrToStringUni(Marshal.ReadIntPtr(e, 8)) ?? "";
                    int pid = Marshal.ReadInt32(e, 16 + 7 * 4);
                    if (pid == 0) continue;
                    if (!map.TryGetValue(pid, out var l)) map[pid] = l = new List<string>();
                    l.Add(disp);
                }
            }
            finally { Marshal.FreeHGlobal(b); }
        }
        finally { CloseServiceHandle(scm); }
        return map.ToDictionary(k => k.Key, v => string.Join(", ", v.Value.Take(3)) + (v.Value.Count > 3 ? $" +{v.Value.Count - 3} more" : ""));
    }

    // ---- Top-level window titles (only meaningful when running in the user's session) ----
    delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern int GetWindowTextLengthW(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);

    public static Dictionary<int, string> GetWindowTitles()
    {
        var map = new Dictionary<int, string>();
        var sb = new StringBuilder(512);
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
            int len = GetWindowTextLengthW(h);
            if (len <= 0) return true;
            sb.Clear();
            GetWindowTextW(h, sb, 512);
            string title = sb.ToString();
            if (title.Length == 0 || title == "Program Manager") return true;
            GetWindowThreadProcessId(h, out int pid);
            map.TryAdd(pid, title); // first = topmost in z-order
            return true;
        }, IntPtr.Zero);
        return map;
    }
}

/// <summary>Minimal PDH wrapper for the few counters the NT APIs don't expose cheaply.</summary>
internal sealed class Pdh : IDisposable
{
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQueryW(string? src, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(IntPtr q, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr q);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr q);
    [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterValue(IntPtr c, uint fmt, out uint type, out FmtValue v);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhGetFormattedCounterArrayW(IntPtr c, uint fmt, ref uint bufSize, out uint count, IntPtr buf);

    [StructLayout(LayoutKind.Explicit)]
    struct FmtValue { [FieldOffset(0)] public uint CStatus; [FieldOffset(8)] public double Double; }

    const uint FMT = 0x200 /* DOUBLE */ | 0x8000 /* NOCAP100 */;
    const uint PDH_MORE_DATA = 0x800007D2;

    readonly IntPtr q;
    public readonly IntPtr Dpc, Isr, Modified, StandbyCore, StandbyNormal, StandbyReserve, FreeZero;

    public Pdh()
    {
        if (PdhOpenQueryW(null, IntPtr.Zero, out q) != 0) { q = IntPtr.Zero; return; }
        Dpc = Add(@"\Processor(*)\% DPC Time");
        Isr = Add(@"\Processor(*)\% Interrupt Time");
        Modified = Add(@"\Memory\Modified Page List Bytes");
        StandbyCore = Add(@"\Memory\Standby Cache Core Bytes");
        StandbyNormal = Add(@"\Memory\Standby Cache Normal Priority Bytes");
        StandbyReserve = Add(@"\Memory\Standby Cache Reserve Bytes");
        FreeZero = Add(@"\Memory\Free & Zero Page List Bytes");
        PdhCollectQueryData(q);
    }

    IntPtr Add(string path) => PdhAddEnglishCounterW(q, path, IntPtr.Zero, out var c) == 0 ? c : IntPtr.Zero;

    public void Collect() { if (q != IntPtr.Zero) PdhCollectQueryData(q); }

    public double Value(IntPtr c)
    {
        if (c == IntPtr.Zero) return double.NaN;
        if (PdhGetFormattedCounterValue(c, FMT, out _, out var v) != 0 || v.CStatus > 1) return double.NaN;
        return v.Double;
    }

    /// <summary>Per-instance values of a wildcard counter, keyed by instance name.</summary>
    public Dictionary<string, double> Instances(IntPtr c)
    {
        var res = new Dictionary<string, double>();
        if (c == IntPtr.Zero) return res;
        uint size = 0;
        if (PdhGetFormattedCounterArrayW(c, FMT, ref size, out _, IntPtr.Zero) != PDH_MORE_DATA || size == 0) return res;
        IntPtr b = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(c, FMT, ref size, out uint count, b) != 0) return res;
            for (int i = 0; i < count; i++)
            {
                IntPtr item = b + i * 24; // PDH_FMT_COUNTERVALUE_ITEM_W
                if ((uint)Marshal.ReadInt32(item, 8) > 1) continue;
                string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "";
                res[name] = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16));
            }
        }
        finally { Marshal.FreeHGlobal(b); }
        return res;
    }

    public void Dispose() { if (q != IntPtr.Zero) PdhCloseQuery(q); }
}
