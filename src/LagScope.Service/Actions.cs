using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LagScope;

public sealed record ActionRequest(string Action, string? Id, string? Group, string? Value);
public sealed record ActionResult(bool Ok, string Message, string? Path = null, bool Opened = false);

/// <summary>Kill / suspend / priority / locate. Every target is re-validated by pid + creation time.</summary>
public sealed class Actions(History history, AppConfig cfg, Hub hub)
{
    static readonly Dictionary<string, uint> PriorityClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Low"] = 0x40, ["Below normal"] = 0x4000, ["Normal"] = 0x20, ["Above normal"] = 0x8000, ["High"] = 0x80,
    };

    public ActionResult Execute(ActionRequest req)
    {
        Sample? s;
        lock (history.Sync) s = history.Latest;
        if (s is null) return new(false, "LagScope is still starting up.");

        List<ProcSample> targets;
        string label;
        GroupInfo? group = null;
        if (req.Group is not null)
        {
            if (!s.Groups.TryGetValue(req.Group, out group)) return new(false, "That app is no longer running.");
            targets = s.Procs.Where(p => p.GroupKey == req.Group).ToList();
            label = group.Name;
        }
        else if (req.Id is not null && s.ById.TryGetValue(req.Id, out var p))
        {
            targets = [p];
            label = p.P.Title.Length > 0 ? $"{p.P.Name} ({Views.Short(p.P.Title, 40)})" : p.P.Name;
            if (req.Action == "killChildren") targets.AddRange(Descendants(s, p));
        }
        else return new(false, req.Id == "interrupts" ? "System interrupts is not a process." : "That process has already exited.");

        if (targets.Count == 0) return new(false, "Nothing to do: no matching processes.");

        if (req.Action is "kill" or "killChildren" or "suspend" or "priority")
        {
            if (group?.LockReason is { } gl) return new(false, $"{label}: {gl}");
            var locked = targets.FirstOrDefault(t => t.P.LockReason is not null);
            if (locked is not null) return new(false, $"{locked.P.Name}: {locked.P.LockReason}");
        }

        return req.Action switch
        {
            "kill" or "killChildren" => Kill(targets, label),
            "suspend" => Each(targets, label, Native.PROCESS_SUSPEND_RESUME, h => Nt(Native.NtSuspendProcess(h)), "Suspended"),
            "resume" => Each(targets, label, Native.PROCESS_SUSPEND_RESUME, h => Nt(Native.NtResumeProcess(h)), "Resumed"),
            "priority" when req.Value is not null && PriorityClasses.TryGetValue(req.Value, out uint pc)
                => Each(targets, label, Native.PROCESS_SET_INFORMATION, h => Win(Native.SetPriorityClass(h, pc)), $"Set priority to {req.Value} for"),
            "locate" => Locate(group?.Path ?? targets[0].P.Path),
            _ => new(false, "Unknown action."),
        };
    }

    static IEnumerable<ProcSample> Descendants(Sample s, ProcSample root)
    {
        var children = s.Procs.Where(p => p.ParentId is not null).ToLookup(p => p.ParentId!);
        var stack = new Stack<string>([root.P.Id]);
        while (stack.Count > 0)
            foreach (var c in children[stack.Pop()]) { yield return c; stack.Push(c.P.Id); }
    }

    ActionResult Kill(List<ProcSample> targets, string label)
    {
        int ok = 0;
        float freed = 0;
        var errors = new List<string>();
        foreach (var t in targets.OrderByDescending(t => t.Depth)) // children first
        {
            string? err = WithProcess(t.P, Native.PROCESS_TERMINATE, h => Win(Native.TerminateProcess(h, 1)));
            if (err is null or "exited") { ok++; freed += t.MemMB; } else errors.Add(err);
        }
        string what = targets.Count > 1 ? $"{label} ({targets.Count} processes)" : label;
        if (errors.Count == 0) return new(true, $"Killed {what}, freed about {(freed >= 1024 ? $"{freed / 1024:0.0} GB" : $"{freed:0} MB")}.");
        return new(ok > 0, $"Killed {ok} of {targets.Count} processes in {label}. {errors.Count} failed: {Summarize(errors)}.{Hint(errors)}");
    }

    ActionResult Each(List<ProcSample> targets, string label, uint access, Func<IntPtr, string?> op, string verb)
    {
        var errors = targets.Select(t => WithProcess(t.P, access, op)).Where(e => e is not null and not "exited").Cast<string>().ToList();
        string what = targets.Count > 1 ? $"{label} ({targets.Count} processes)" : label;
        if (errors.Count == 0) return new(true, $"{verb} {what}.");
        int ok = targets.Count - errors.Count;
        return new(ok > 0, $"{verb} {ok} of {targets.Count} processes in {label}. {errors.Count} failed: {Summarize(errors)}.{Hint(errors)}");
    }

    ActionResult Locate(string? path)
    {
        if (path is null) return new(false, "The file location isn't available (access denied).");
        if (!cfg.Interactive)
        {
            // A service can't open windows on your desktop: ask the tray helper, or fall back to copying the path.
            return hub.SendToTray(new { type = "locate", path })
                ? new(true, "Opened in File Explorer.", path, true)
                : new(true, $"Path copied: {path}", path);
        }
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        return new(true, "Opened in File Explorer.", path, true);
    }

    static string Summarize(List<string> errors) =>
        string.Join(", ", errors.GroupBy(e => e).Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key));

    string Hint(List<string> errors) =>
        errors.Contains("access denied") && !cfg.Elevated ? " Run LagScope as the installed service (admin) to control every process." : "";

    static string? Nt(int status) => status == 0 ? null : unchecked((uint)status) == 0xC0000022 ? "access denied" : $"NTSTATUS 0x{status:X8}";
    static string? Win(bool ok)
    {
        if (ok) return null;
        int e = Marshal.GetLastWin32Error();
        return e == 5 ? "access denied" : $"error {e}";
    }

    /// <summary>Opens the process, confirms it's the same instance (not a reused PID) and runs op.</summary>
    static string? WithProcess(ProcInfo info, uint access, Func<IntPtr, string?> op)
    {
        IntPtr h = Native.OpenProcess(access | Native.PROCESS_QUERY_LIMITED_INFORMATION, false, info.Pid);
        if (h == IntPtr.Zero)
        {
            int e = Marshal.GetLastWin32Error();
            return e == 87 ? "exited" : e == 5 ? "access denied" : $"error {e}";
        }
        try
        {
            if (!Native.GetProcessTimes(h, out long created, out _, out _, out _) || created != info.CreateTime) return "exited";
            return op(h);
        }
        finally { Native.CloseHandle(h); }
    }
}
