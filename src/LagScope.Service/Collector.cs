using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LagScope;

/// <summary>Static facts about a process instance (pid + creation time), loaded once.</summary>
public sealed class ProcInfo
{
    public required string Id { get; init; }
    public int Pid { get; init; }
    public long CreateTime { get; init; }
    public required string Name { get; init; }
    public string? Path { get; set; }
    public string? Description { get; set; }
    public string CmdTitle { get; set; } = "";
    public string? WindowTitle { get; set; }
    public string? Services { get; set; }
    public string? LockReason { get; set; }
    public string Title => WindowTitle ?? Services ?? CmdTitle;
}

public sealed class ProcSample
{
    public required ProcInfo P;
    public string GroupKey = "";
    public string? ParentId;
    public int Depth;
    public float Cpu, MemMB, CommitMB, IoMBs, Hf;
    public int Threads;
    public string Prio = "Normal";
    public bool Suspended;
}

public sealed class GroupInfo
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    public string? Path { get; init; }
    public string? LockReason { get; init; }
}

public sealed class Sample
{
    public long Tick;
    public DateTime Time;
    public float Cpu, Dpc, DpcMax, Hf, IoMBs;
    public float MemTotalMB, MemInUseMB, ModifiedMB, StandbyMB, FreeMB, CommitMB, CommitLimitMB, PagedPoolMB, NonPagedPoolMB;
    public required ProcSample[] Procs;
    public required Dictionary<string, ProcSample> ById;
    public required Dictionary<string, GroupInfo> Groups;
}

/// <summary>
/// Takes one snapshot of the whole machine per call. A single NtQuerySystemInformation call
/// returns every process with CPU times, memory, hard faults, I/O and thread states, which is far
/// cheaper than per-process queries or WMI, so this stays responsive when the PC is struggling.
/// </summary>
public sealed unsafe class Collector : IDisposable
{
    const string Critical = "Critical Windows process: ending it would crash or destabilize Windows";

    static readonly HashSet<string> CriticalNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Registry", "smss.exe", "csrss.exe", "wininit.exe", "services.exe", "lsass.exe", "winlogon.exe",
        "Memory Compression", "Secure System", "LsaIso.exe", "fontdrvhost.exe", "dwm.exe", "sihost.exe",
    };
    // Processes that belong in the "Windows system" group.
    static readonly HashSet<string> SystemNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Registry", "smss.exe", "csrss.exe", "wininit.exe", "services.exe", "lsass.exe", "winlogon.exe",
        "Memory Compression", "Secure System", "LsaIso.exe", "fontdrvhost.exe",
    };
    // Grouping walks up the parent chain until it reaches one of these launchers, so that e.g. a node
    // dev server started from a terminal is its own app rather than part of "Windows Terminal".
    static readonly HashSet<string> Boundary = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "smss.exe", "csrss.exe", "wininit.exe", "winlogon.exe", "services.exe", "svchost.exe", "lsass.exe",
        "explorer.exe", "userinit.exe", "sihost.exe", "taskhostw.exe", "RuntimeBroker.exe", "dllhost.exe",
        "ShellExperienceHost.exe", "StartMenuExperienceHost.exe",
        "cmd.exe", "powershell.exe", "pwsh.exe", "WindowsTerminal.exe", "OpenConsole.exe", "bash.exe", "wsl.exe", "wslhost.exe",
    };
    static readonly HashSet<string> Runtimes = new(StringComparer.OrdinalIgnoreCase)
    {
        "node.exe", "python.exe", "pythonw.exe", "java.exe", "javaw.exe", "dotnet.exe", "ruby.exe", "deno.exe", "bun.exe", "php.exe",
    };

    sealed class Prev
    {
        public required ProcInfo Info;
        public long CpuTime, Io, Seen;
        public uint HardFaults;
    }

    struct Raw
    {
        public int Pid, ParentPid, Threads, BasePrio;
        public long CreateTime, CpuTime, WsPrivate, Commit, Io;
        public uint HardFaults;
        public bool Suspended;
        public string Name;
        public Prev? Prev;
    }

    IntPtr buf;
    int bufLen = 4 << 20;
    readonly Dictionary<(int, long), Prev> prev = new();
    readonly Dictionary<string, string?> descCache = new(StringComparer.OrdinalIgnoreCase);
    readonly Pdh pdh = new();
    readonly bool interactive;
    readonly int selfPid = Environment.ProcessId;
    long lastStamp, lastIdle, lastKernel, lastUser;
    Dictionary<int, string> services = new(), windows = new();
    volatile Dictionary<int, string>? externalTitles;
    long externalAt;

    public int Cores { get; } = Environment.ProcessorCount;

    /// <summary>Window titles reported by the tray helper (a service can't see the user's desktop).</summary>
    public void SetExternalTitles(Dictionary<int, string> titles)
    {
        Interlocked.Exchange(ref externalAt, Environment.TickCount64);
        externalTitles = titles;
    }

    public Collector(bool interactive)
    {
        this.interactive = interactive;
        buf = Marshal.AllocHGlobal(bufLen);
    }

    public Sample Collect(long tick)
    {
        long stamp = Stopwatch.GetTimestamp();
        bool first = lastStamp == 0;
        double elapsed = first ? 1.0 : Math.Max(0.05, (stamp - lastStamp) / (double)Stopwatch.Frequency);
        lastStamp = stamp;

        QueryProcesses();
        pdh.Collect();
        if (tick % 15 == 1) services = Native.GetServicesByPid();
        if (interactive) { if (tick % 2 == 1) windows = Native.GetWindowTitles(); }
        else windows = externalTitles is { } ext && Environment.TickCount64 - Interlocked.Read(ref externalAt) < 10_000 ? ext : new();

        // Whole-machine CPU (includes interrupt/DPC time, which counts as kernel time).
        Native.GetSystemTimes(out long idle, out long kern, out long user);
        long dk = kern - lastKernel, du = user - lastUser, di = idle - lastIdle;
        float sysCpu = !first && dk + du > 0 ? (float)Math.Clamp((dk + du - di) * 100.0 / (dk + du), 0, 100) : 0;
        lastIdle = idle; lastKernel = kern; lastUser = user;

        // ---- parse SYSTEM_PROCESS_INFORMATION entries (x64 layout) ----
        var raws = new List<Raw>(512);
        for (IntPtr p = buf; ;)
        {
            int next = Marshal.ReadInt32(p);
            int pid = (int)Marshal.ReadIntPtr(p, 80);
            if (pid != 0) raws.Add(ReadEntry(p, pid));
            if (next == 0) break;
            p += next;
        }

        var byPid = new Dictionary<int, int>(raws.Count);
        for (int i = 0; i < raws.Count; i++) byPid[raws[i].Pid] = i;

        double cpuDenom = elapsed * 1e7 * Cores;
        var procs = new ProcSample[raws.Count];
        float hfTotal = 0, ioTotal = 0;
        for (int i = 0; i < raws.Count; i++)
        {
            var r = raws[i];
            var pv = r.Prev;
            bool isNew = pv is null;
            if (pv is null)
            {
                pv = new Prev { Info = LoadInfo(r), CpuTime = r.CpuTime, Io = r.Io, HardFaults = r.HardFaults };
                prev[(r.Pid, r.CreateTime)] = pv;
            }
            float cpu = isNew || first ? 0 : (float)Math.Clamp((r.CpuTime - pv.CpuTime) * 100.0 / cpuDenom, 0, 100);
            float hf = isNew ? 0 : (float)((uint)(r.HardFaults - pv.HardFaults) / elapsed);
            float io = isNew ? 0 : (float)(Math.Max(0, r.Io - pv.Io) / elapsed / 1048576.0);
            pv.CpuTime = r.CpuTime; pv.Io = r.Io; pv.HardFaults = r.HardFaults; pv.Seen = tick;

            pv.Info.Services = services.GetValueOrDefault(r.Pid);
            pv.Info.WindowTitle = windows.GetValueOrDefault(r.Pid);

            procs[i] = new ProcSample
            {
                P = pv.Info, Cpu = cpu, Hf = hf, IoMBs = io,
                MemMB = r.WsPrivate / 1048576f, CommitMB = r.Commit / 1048576f,
                Threads = r.Threads, Prio = PrioName(r.BasePrio), Suspended = r.Suspended,
            };
            hfTotal += hf; ioTotal += io;
        }
        foreach (var k in prev.Where(kv => kv.Value.Seen != tick).Select(kv => kv.Key).ToList()) prev.Remove(k);

        // ---- parent links, grouping ----
        int ParentIdx(int i)
        {
            var r = raws[i];
            if (r.ParentPid == r.Pid || !byPid.TryGetValue(r.ParentPid, out int j)) return -1;
            return raws[j].CreateTime <= r.CreateTime ? j : -1; // guards against PID reuse
        }
        int Root(int i)
        {
            int cur = i;
            string n = raws[i].Name;
            if (n.Equals("conhost.exe", StringComparison.OrdinalIgnoreCase) || n.Equals("OpenConsole.exe", StringComparison.OrdinalIgnoreCase))
            {
                int pj = ParentIdx(i);
                if (pj >= 0) cur = pj; // a console host belongs with its shell
            }
            for (int guard = 0; guard < 64; guard++)
            {
                int pj = ParentIdx(cur);
                if (pj < 0 || Boundary.Contains(raws[pj].Name)) return cur;
                cur = pj;
            }
            return cur;
        }

        var groups = new Dictionary<string, GroupInfo>();
        var byId = new Dictionary<string, ProcSample>(procs.Length);
        for (int i = 0; i < procs.Length; i++)
        {
            var s = procs[i];
            int pj = ParentIdx(i);
            s.ParentId = pj >= 0 ? procs[pj].P.Id : null;
            int depth = 0;
            for (int c = pj; c >= 0 && depth < 64; c = ParentIdx(c)) depth++;
            s.Depth = depth;

            GroupInfo g;
            if (s.P.Pid == 4 || SystemNames.Contains(s.P.Name))
                g = groups.TryGetValue("sys", out var sg) ? sg : new GroupInfo { Key = "sys", Name = "Windows system", LockReason = Critical };
            else
            {
                var root = procs[Root(i)].P;
                if (root.Name.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase))
                    g = groups.TryGetValue("svc", out var vg) ? vg : new GroupInfo { Key = "svc", Name = "Service Host (Windows services)", LockReason = "Windows services: stop them from the Services app instead" };
                else
                {
                    string key = "x:" + (root.Path ?? root.Name).ToLowerInvariant();
                    g = groups.TryGetValue(key, out var xg) ? xg : new GroupInfo { Key = key, Name = root.Description ?? StripExe(root.Name), Path = root.Path };
                }
            }
            groups[g.Key] = g;
            s.GroupKey = g.Key;
            byId[s.P.Id] = s;
        }

        // ---- memory ----
        Native.GetPerformanceInfo(out var pi, Marshal.SizeOf<Native.PERFORMANCE_INFORMATION>());
        double page = (double)pi.PageSize / 1048576.0;
        float total = (float)(pi.PhysicalTotal.ToUInt64() * page), avail = (float)(pi.PhysicalAvailable.ToUInt64() * page);
        float modified = Mb(pdh.Value(pdh.Modified));
        float freeZero = Mb(pdh.Value(pdh.FreeZero));
        float standby = Mb(pdh.Value(pdh.StandbyCore)) + Mb(pdh.Value(pdh.StandbyNormal)) + Mb(pdh.Value(pdh.StandbyReserve));
        if (standby <= 0 && freeZero <= 0) { freeZero = avail; standby = 0; }
        else if (freeZero <= 0) freeZero = Math.Max(0, avail - standby);

        // ---- interrupt / DPC time ----
        var dpc = pdh.Instances(pdh.Dpc);
        var isr = pdh.Instances(pdh.Isr);
        float dpcTotal = (float)(dpc.GetValueOrDefault("_Total") + isr.GetValueOrDefault("_Total"));
        float dpcMax = 0;
        foreach (var (name, v) in dpc)
            if (name != "_Total") dpcMax = Math.Max(dpcMax, (float)(v + isr.GetValueOrDefault(name)));

        return new Sample
        {
            Tick = tick, Time = DateTime.UtcNow,
            Cpu = sysCpu, Dpc = Clean(dpcTotal), DpcMax = Clean(dpcMax), Hf = hfTotal, IoMBs = ioTotal,
            MemTotalMB = total, MemInUseMB = Math.Max(0, total - avail - modified), ModifiedMB = modified,
            StandbyMB = standby, FreeMB = freeZero,
            CommitMB = (float)(pi.CommitTotal.ToUInt64() * page), CommitLimitMB = (float)(pi.CommitLimit.ToUInt64() * page),
            PagedPoolMB = (float)(pi.KernelPaged.ToUInt64() * page), NonPagedPoolMB = (float)(pi.KernelNonpaged.ToUInt64() * page),
            Procs = procs, ById = byId, Groups = groups,
        };
    }

    static float Mb(double bytes) => double.IsNaN(bytes) ? 0 : (float)(bytes / 1048576.0);
    static float Clean(float v) => float.IsFinite(v) ? Math.Max(0, v) : 0;

    void QueryProcesses()
    {
        while (true)
        {
            int st = Native.NtQuerySystemInformation(Native.SystemProcessInformation, buf, bufLen, out int ret);
            if (st == 0) return;
            if (st != Native.STATUS_INFO_LENGTH_MISMATCH) throw new InvalidOperationException($"NtQuerySystemInformation failed: 0x{st:X8}");
            Marshal.FreeHGlobal(buf);
            bufLen = Math.Max(ret + (1 << 20), bufLen * 2);
            buf = Marshal.AllocHGlobal(bufLen);
        }
    }

    Raw ReadEntry(IntPtr p, int pid)
    {
        var r = new Raw
        {
            Pid = pid,
            Threads = Marshal.ReadInt32(p, 4),
            WsPrivate = Marshal.ReadInt64(p, 8),
            HardFaults = (uint)Marshal.ReadInt32(p, 16),
            CreateTime = Marshal.ReadInt64(p, 32),
            CpuTime = Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48),
            BasePrio = Marshal.ReadInt32(p, 72),
            ParentPid = (int)Marshal.ReadIntPtr(p, 88),
            Commit = (long)Marshal.ReadIntPtr(p, 184),
            Io = Marshal.ReadInt64(p, 232) + Marshal.ReadInt64(p, 240),
        };
        // Suspended = every thread is waiting with reason "Suspended" (also how UWP suspension shows up).
        if (r.Threads > 0)
        {
            bool all = true;
            for (int t = 0; t < r.Threads && all; t++)
            {
                IntPtr th = p + 256 + t * 80;
                all = Marshal.ReadInt32(th, 68) == 5 && Marshal.ReadInt32(th, 72) == 5;
            }
            r.Suspended = all;
        }
        if (prev.TryGetValue((pid, r.CreateTime), out var pv)) { r.Prev = pv; r.Name = pv.Info.Name; }
        else
        {
            int len = (ushort)Marshal.ReadInt16(p, 56);
            IntPtr np = Marshal.ReadIntPtr(p, 64);
            r.Name = len > 0 && np != IntPtr.Zero ? Marshal.PtrToStringUni(np, len / 2) : pid == 4 ? "System" : "Unknown";
        }
        return r;
    }

    ProcInfo LoadInfo(in Raw r)
    {
        var info = new ProcInfo { Id = $"{r.Pid}:{r.CreateTime}", Pid = r.Pid, CreateTime = r.CreateTime, Name = r.Name };
        info.LockReason = r.Pid <= 4 || CriticalNames.Contains(r.Name) ? Critical
            : r.Pid == selfPid ? "This is LagScope itself"
            : r.Name.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase) ? "Hosts Windows services: stop the service from the Services app instead"
            : null;
        IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, r.Pid);
        if (h != IntPtr.Zero)
        {
            try
            {
                info.Path = Native.GetImagePath(h);
                if (info.LockReason is null && Native.IsProcessCritical(h, out bool crit) && crit) info.LockReason = Critical;
                info.CmdTitle = TitleFromCommandLine(r.Name, Native.GetCommandLine(h));
            }
            finally { Native.CloseHandle(h); }
        }
        if (info.Path is not null) info.Description = Describe(info.Path);
        return info;
    }

    string? Describe(string path)
    {
        if (descCache.TryGetValue(path, out var d)) return d;
        try
        {
            d = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
            if (string.IsNullOrEmpty(d)) d = null;
        }
        catch { d = null; }
        return descCache[path] = d;
    }

    static string PrioName(int basePrio) => basePrio switch
    {
        <= 4 => "Low", <= 6 => "Below normal", <= 8 => "Normal", <= 10 => "Above normal", <= 15 => "High", _ => "Realtime",
    };

    static string StripExe(string n) => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n;

    /// <summary>Turns a command line into a short label, e.g. "GPU process" or "vite.js --port 3000".</summary>
    internal static string TitleFromCommandLine(string name, string? cmd)
    {
        if (string.IsNullOrEmpty(cmd)) return "";
        string? type = Arg(cmd, "--type=");
        if (type is not null)
        {
            return type switch
            {
                "renderer" => cmd.Contains("--extension-process") ? "Extension" : "Renderer",
                "gpu-process" => "GPU process",
                "utility" => "Utility: " + PrettySubType(Arg(cmd, "--utility-sub-type=")),
                "crashpad-handler" => "Crash reporter",
                _ => type,
            };
        }
        if (!Runtimes.Contains(name)) return "";
        var parts = Tokenize(cmd).Skip(1).Select(t =>
            t.Length > 2 && (t.Contains('\\') || t.Contains('/')) && !t.StartsWith('-') ? System.IO.Path.GetFileName(t.TrimEnd('\\', '/')) : t);
        string s = string.Join(' ', parts);
        return s.Length > 90 ? s[..89] + "…" : s;
    }

    static string? Arg(string cmd, string prefix)
    {
        int i = cmd.IndexOf(prefix, StringComparison.Ordinal);
        if (i < 0) return null;
        int start = i + prefix.Length, end = cmd.IndexOf(' ', start);
        return cmd[start..(end < 0 ? cmd.Length : end)].Trim('"');
    }

    static string PrettySubType(string? sub)
    {
        if (string.IsNullOrEmpty(sub)) return "service";
        string last = sub[(sub.LastIndexOf('.') + 1)..];
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < last.Length; i++)
        {
            if (i > 0 && char.IsUpper(last[i]) && !char.IsUpper(last[i - 1])) sb.Append(' ');
            sb.Append(last[i]);
        }
        return sb.ToString();
    }

    static IEnumerable<string> Tokenize(string cmd)
    {
        var sb = new System.Text.StringBuilder();
        bool q = false;
        foreach (char c in cmd)
        {
            if (c == '"') { q = !q; continue; }
            if (c == ' ' && !q) { if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); } continue; }
            sb.Append(c);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    public void Dispose()
    {
        pdh.Dispose();
        if (buf != IntPtr.Zero) { Marshal.FreeHGlobal(buf); buf = IntPtr.Zero; }
    }
}
