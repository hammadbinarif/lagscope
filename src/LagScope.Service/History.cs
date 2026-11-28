namespace LagScope;

public sealed class LagEvent
{
    public long Start { get; set; }
    public long End { get; set; }
    public required string Cause { get; init; } // cpu | dpc | disk | memory
    public double Peak { get; set; }
    public long PeakTick { get; set; }
    public string Culprit { get; set; } = "";
}

/// <summary>Tuning knobs for what counts as a "lag spike".</summary>
public static class Thresholds
{
    public const float Cpu = 90;           // % total CPU
    public const float DpcTotal = 3;       // % of all CPU time in interrupts + DPCs
    public const float DpcCore = 25;       // % of the busiest core in interrupts + DPCs
    public const float HardFaults = 2000;  // hard page faults per second...
    public const int DiskSeconds = 3;      // ...sustained for this many seconds
    public const float CommitRatio = 0.92f;
    public const float AvailRatio = 0.05f;
}

/// <summary>Ring buffer of the last 10 minutes (one sample per second) plus detected lag events.</summary>
public sealed class History
{
    public const int Size = 600;
    readonly Sample?[] ring = new Sample?[Size];
    long first = -1;

    public object Sync { get; } = new();
    public long Tick { get; private set; }
    public Sample? Latest { get; private set; }
    public List<LagEvent> Events { get; } = new();

    public long Oldest => first < 0 ? 0 : Math.Max(first, Tick - Size + 1);

    public Sample? Get(long t)
    {
        if (first < 0 || t < Oldest || t > Tick) return null;
        var s = ring[t % Size];
        return s is not null && s.Tick == t ? s : null;
    }

    public void Add(Sample s)
    {
        ring[s.Tick % Size] = s;
        Tick = s.Tick;
        Latest = s;
        if (first < 0) first = s.Tick;
        Detect(s);
        long oldest = Oldest;
        Events.RemoveAll(e => e.End < oldest);
    }

    int diskRun;

    void Detect(Sample s)
    {
        string? cause = null;
        double v = 0;
        // Launching an app causes a short burst of hard faults while it loads; only sustained paging is a lag.
        diskRun = s.Hf > Thresholds.HardFaults ? diskRun + 1 : 0;
        if (s.Cpu > Thresholds.Cpu) { cause = "cpu"; v = s.Cpu; }
        else if (s.Dpc > Thresholds.DpcTotal || s.DpcMax > Thresholds.DpcCore) { cause = "dpc"; v = s.DpcMax; }
        else if (diskRun >= Thresholds.DiskSeconds) { cause = "disk"; v = s.Hf; }
        else if (s.CommitLimitMB > 0 && (s.CommitMB > s.CommitLimitMB * Thresholds.CommitRatio || s.StandbyMB + s.FreeMB < s.MemTotalMB * Thresholds.AvailRatio))
        { cause = "memory"; v = s.CommitMB / s.CommitLimitMB * 100; }
        if (cause is null) return;

        LagEvent? e = null;
        for (int k = Events.Count - 1; k >= 0 && Events[k].End >= s.Tick - 6; k--)
            if (Events[k].Cause == cause) { e = Events[k]; break; }
        if (e is null) { e = new LagEvent { Start = s.Tick, End = s.Tick, Cause = cause, PeakTick = s.Tick }; Events.Add(e); }
        e.End = s.Tick;
        if (v > e.Peak) { e.Peak = Math.Round(v, 1); e.PeakTick = s.Tick; e.Culprit = Culprit(s, cause); }
    }

    static string Culprit(Sample s, string cause)
    {
        if (cause == "dpc") return "a device driver";
        Func<ProcSample, float> metric = cause switch { "disk" => p => p.Hf, "memory" => p => p.MemMB, _ => p => p.Cpu };
        var best = s.Procs.GroupBy(p => p.GroupKey)
            .Select(g => (key: g.Key, sum: g.Sum(metric), top: g.MaxBy(metric)!, n: g.Count()))
            .MaxBy(x => x.sum);
        if (best.key is null) return "";
        string name = s.Groups[best.key].Name;
        return best.n > 1 && best.top.P.Title.Length > 0 ? $"{name} · {Views.Short(best.top.P.Title, 50)}" : name;
    }
}
