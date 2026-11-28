using System.Text.Json;

namespace LagScope;

/// <summary>Builds the JSON messages the UI consumes. Callers hold History.Sync.</summary>
public static class Views
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    static float R(float v, int d = 1) => MathF.Round(v, d);
    public static string Short(string s, int n) => s.Length > n ? s[..(n - 1)] + "…" : s;
    static string MB(float mb) => Math.Abs(mb) >= 1024 ? $"{mb / 1024:0.0} GB" : $"{mb:0} MB";
    static string Pct(float v) => v < 10 ? $"{v:0.0}%" : $"{v:0}%";

    public static byte[] Hello(History h, Collector c, AppConfig cfg)
    {
        long o = h.Oldest, t = h.Tick;
        int n = h.Latest is null ? 0 : (int)(t - o + 1);
        float[] cpu = new float[n], mem = new float[n], hf = new float[n], dpc = new float[n], dpcMax = new float[n];
        for (int i = 0; i < n; i++)
        {
            var s = h.Get(o + i);
            if (s is null) continue;
            cpu[i] = R(s.Cpu); mem[i] = R(s.MemInUseMB, 0); hf[i] = R(s.Hf, 0); dpc[i] = R(s.Dpc, 2); dpcMax[i] = R(s.DpcMax);
        }
        var l = h.Latest;
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "hello", tick = t, oldest = o,
            info = new
            {
                cores = c.Cores, memTotal = R(l?.MemTotalMB ?? 0, 0), commitLimit = R(l?.CommitLimitMB ?? 0, 0),
                elevated = cfg.Elevated, interactive = cfg.Interactive, port = cfg.Port,
            },
            series = new { start = o, cpu, mem, hf, dpc, dpcMax },
            events = h.Events,
        }, Json);
    }

    public static byte[] Point(History h, bool trayConnected)
    {
        var s = h.Latest!;
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "point", tick = s.Tick, oldest = h.Oldest, tray = trayConnected,
            cpu = R(s.Cpu), mem = R(s.MemInUseMB, 0), hf = R(s.Hf, 0), dpc = R(s.Dpc, 2), dpcMax = R(s.DpcMax),
            events = h.Events,
        }, Json);
    }

    sealed class Agg
    {
        public required GroupInfo Info;
        public readonly List<object> Procs = new();
        public float Cpu, Cpu5, Mem, Grow, Io, Hf, Hf5;
        public int N;
        public ProcSample? TopCpu, TopGrow;
        public float TopCpuV = -1, TopGrowV = float.MinValue;
    }

    public static byte[] View(History h, long t, bool live, long? requested = null)
        => JsonSerializer.SerializeToUtf8Bytes(Build(h, t, live, requested), Json);

    static object Build(History h, long t, bool live, long? requested)
    {
        var s = h.Get(t) ?? h.Latest;
        if (s is null) return new { type = "view", tick = t, live, requested, empty = true };
        t = s.Tick;

        var win = new Sample?[60];
        for (int k = 0; k < 60; k++) win[k] = h.Get(t - 59 + k);
        var p1 = win[58];
        var back = h.Get(Math.Max(t - 300, h.Oldest));
        if (back is not null && back.Tick >= t) back = null;

        var groups = new Dictionary<string, Agg>();
        foreach (var p in s.Procs)
        {
            string id = p.P.Id;
            float cpu = p1 is not null && p1.ById.TryGetValue(id, out var q1) ? (p.Cpu + q1.Cpu) / 2 : p.Cpu;
            float c5 = 0, h5 = 0; int n5 = 0;
            float[]? trend = new float[60];
            float tmax = 0;
            for (int k = 0; k < 60; k++)
            {
                if (win[k] is not { } w || !w.ById.TryGetValue(id, out var x)) continue;
                trend[k] = R(x.Cpu);
                tmax = Math.Max(tmax, trend[k]);
                if (k >= 55) { c5 += x.Cpu; h5 += x.Hf; n5++; }
            }
            if (tmax == 0) trend = null; // idle all minute: don't ship 60 zeros
            if (n5 > 0) { c5 /= n5; h5 /= n5; }
            float grow = back is not null && back.ById.TryGetValue(id, out var b) ? p.MemMB - b.MemMB : 0;

            if (!groups.TryGetValue(p.GroupKey, out var g)) groups[p.GroupKey] = g = new Agg { Info = s.Groups[p.GroupKey] };
            g.Procs.Add(new
            {
                id, pid = p.P.Pid, name = p.P.Name, title = p.P.Title, parentId = p.ParentId,
                cpu = R(cpu), mem = R(p.MemMB), grow = R(grow), io = R(p.IoMBs, 2), hf = R(p.Hf, 0),
                threads = p.Threads, prio = p.Prio, suspended = p.Suspended, lockReason = p.P.LockReason, trend,
            });
            g.Cpu += cpu; g.Cpu5 += c5; g.Mem += p.MemMB; g.Grow += grow; g.Io += p.IoMBs; g.Hf += p.Hf; g.Hf5 += h5; g.N++;
            if (cpu > g.TopCpuV) { g.TopCpuV = cpu; g.TopCpu = p; }
            if (grow > g.TopGrowV) { g.TopGrowV = grow; g.TopGrow = p; }
        }

        // Interrupt/DPC time isn't owned by any process; show it like Task Manager's "System interrupts".
        if (groups.TryGetValue("sys", out var sys))
        {
            var tr = new float[60];
            for (int k = 0; k < 60; k++) tr[k] = win[k] is { } w ? R(w.Dpc, 2) : 0;
            float d = p1 is not null ? (s.Dpc + p1.Dpc) / 2 : s.Dpc;
            sys.Procs.Add(new
            {
                id = "interrupts", pid = 0, name = "System interrupts", title = "Device drivers: DPCs and hardware interrupts",
                parentId = (string?)null, cpu = R(d), mem = 0f, grow = 0f, io = 0f, hf = 0f, threads = 0, prio = "",
                suspended = false, lockReason = (string?)"Not a process: time spent in device drivers", trend = tr,
            });
            sys.Cpu += d;
        }

        // ---- ranked suspects ----
        var sus = new List<(float score, object o)>();
        foreach (var g in groups.Values)
        {
            float score = g.Cpu5 + Math.Max(0, g.Grow) / 50f + g.Hf5 / 50f + g.Io / 5f;
            if (score < 6) continue;
            var why = new List<string>();
            if (g.Cpu5 >= 4) why.Add($"Using {Pct(g.Cpu)} of total CPU" + (g.N > 1 && g.TopCpu is not null ? $", mostly {Desc(g.TopCpu)}" : ""));
            if (g.Grow > 250) why.Add($"Memory grew +{MB(g.Grow)} in the last 5 min" + (g.N > 1 && g.TopGrow is not null ? $" ({Desc(g.TopGrow)})" : "") + ": possible leak");
            if (g.Hf5 > 300) why.Add($"{g.Hf5:0} hard page faults/s: waiting on disk, which stalls other apps");
            if (g.Io > 20) why.Add($"Disk/file I/O at {g.Io:0} MB/s");
            if (why.Count == 0) continue; // only list apps with a concrete reason
            sus.Add((score, new { kind = "app", key = (string?)g.Info.Key, title = g.Info.Name + (g.N > 1 ? $" ({g.N} processes)" : ""), why, score = R(score), lockReason = g.Info.LockReason }));
        }

        float d5 = 0, dm5 = 0; int dn = 0;
        for (int k = 55; k < 60; k++) if (win[k] is { } w) { d5 += w.Dpc; dm5 += w.DpcMax; dn++; }
        if (dn > 0) { d5 /= dn; dm5 /= dn; }
        if (d5 > 1 || dm5 > 12)
        {
            float score = Math.Max(d5 * 18, dm5 * 1.5f);
            sus.Add((score, new
            {
                kind = "driver", key = (string?)null, title = "Device drivers (interrupts and DPCs)",
                why = new List<string>
                {
                    $"{d5:0.0}% of all CPU time is spent in drivers, up to {dm5:0}% of one core",
                    "This causes stutter, mouse lag and audio crackle even when CPU looks low. Usual suspects: GPU, network, audio or storage drivers",
                },
                score = R(score), lockReason = (string?)null,
            }));
        }

        float avail = s.StandbyMB + s.FreeMB;
        float commitPct = s.CommitLimitMB > 0 ? s.CommitMB / s.CommitLimitMB * 100 : 0;
        if (avail < s.MemTotalMB * 0.10f || commitPct > 85)
        {
            var top = groups.Values.OrderByDescending(g => g.Mem).Take(3).Select(g => $"{g.Info.Name} ({MB(g.Mem)})");
            sus.Add((60, new
            {
                kind = "memory", key = (string?)null, title = "Windows is running low on memory",
                why = new List<string>
                {
                    $"Only {MB(avail)} of {MB(s.MemTotalMB)} RAM is available; {commitPct:0}% of the commit limit is used",
                    "Biggest users: " + string.Join(", ", top),
                },
                score = 60f, lockReason = (string?)null,
            }));
        }

        float sysCpu = p1 is not null ? (s.Cpu + p1.Cpu) / 2 : s.Cpu;
        return new
        {
            type = "view", tick = t, live, requested, time = s.Time,
            sys = new
            {
                cpu = R(sysCpu), dpc = R(s.Dpc, 2), dpcMax = R(s.DpcMax), hf = R(s.Hf, 0), io = R(s.IoMBs),
                memTotal = R(s.MemTotalMB, 0), inUse = R(s.MemInUseMB, 0), modified = R(s.ModifiedMB, 0),
                standby = R(s.StandbyMB, 0), free = R(s.FreeMB, 0), commit = R(s.CommitMB, 0), commitLimit = R(s.CommitLimitMB, 0),
                pagedPool = R(s.PagedPoolMB, 0), nonPagedPool = R(s.NonPagedPoolMB, 0), procCount = s.Procs.Length,
            },
            groups = groups.Values.Select(g => new
            {
                key = g.Info.Key, name = g.Info.Name, path = g.Info.Path, lockReason = g.Info.LockReason,
                cpu = R(g.Cpu), mem = R(g.Mem), grow = R(g.Grow), io = R(g.Io, 2), hf = R(g.Hf, 0), procs = g.Procs,
            }).ToList(),
            suspects = sus.OrderByDescending(x => x.score).Take(5).Select(x => x.o).ToList(),
        };
    }

    static string Desc(ProcSample p) => p.P.Title.Length > 0 ? $"“{Short(p.P.Title, 60)}”" : $"{p.P.Name} (PID {p.P.Pid})";
}
