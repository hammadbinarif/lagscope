using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace LagScope.Tray;

/// <summary>Registers a system-wide hotkey on a message-only window.</summary>
sealed class HotkeyWindow : NativeWindow, IDisposable
{
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
    const int WM_HOTKEY = 0x0312;

    readonly Action onHotkey;
    bool registered;

    public HotkeyWindow(Action onHotkey)
    {
        this.onHotkey = onHotkey;
        CreateHandle(new CreateParams { Parent = new IntPtr(-3) /* HWND_MESSAGE */ });
    }

    public bool Register(string spec)
    {
        if (!TryParse(spec, out uint mods, out uint vk)) return false;
        registered = RegisterHotKey(Handle, 1, mods | 0x4000 /* MOD_NOREPEAT */, vk);
        return registered;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY) onHotkey();
        base.WndProc(ref m);
    }

    static bool TryParse(string spec, out uint mods, out uint vk)
    {
        mods = 0; vk = 0;
        foreach (var raw in spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= 0x2; break;
                case "alt": mods |= 0x1; break;
                case "shift": mods |= 0x4; break;
                case "win": mods |= 0x8; break;
                default:
                    if (Enum.TryParse<Keys>(raw, true, out var k)) vk = (uint)k;
                    else return false;
                    break;
            }
        }
        return vk != 0 && mods != 0;
    }

    public void Dispose()
    {
        if (registered) UnregisterHotKey(Handle, 1);
        DestroyHandle();
    }
}

static class Win
{
    public delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern int GetWindowTextLengthW(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);

    /// <summary>Visible top-level windows as (pid, title), topmost first.</summary>
    public static List<(IntPtr Hwnd, int Pid, string Title)> TopLevelWindows()
    {
        var list = new List<(IntPtr, int, string)>();
        var sb = new StringBuilder(512);
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero || GetWindowTextLengthW(h) <= 0) return true;
            sb.Clear();
            GetWindowTextW(h, sb, 512);
            string title = sb.ToString();
            if (title.Length == 0 || title == "Program Manager") return true;
            GetWindowThreadProcessId(h, out int pid);
            list.Add((h, pid, title));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static Dictionary<string, string> TitlesByPid()
    {
        var map = new Dictionary<string, string>();
        foreach (var (_, pid, title) in TopLevelWindows()) map.TryAdd(pid.ToString(), title);
        return map;
    }
}

static class UiLauncher
{
    /// <summary>Brings an open LagScope window to the front, or opens one in its own Edge app window.</summary>
    public static void FocusOrOpen(int port, string? token, long? tick)
    {
        foreach (var (h, pid, title) in Win.TopLevelWindows())
        {
            if (!title.StartsWith("LagScope", StringComparison.Ordinal)) continue;
            string proc;
            try { proc = Process.GetProcessById(pid).ProcessName; } catch (Exception) { continue; }
            if (!proc.Equals("msedge", StringComparison.OrdinalIgnoreCase)) continue;
            if (Win.IsIconic(h)) Win.ShowWindow(h, 9 /* SW_RESTORE */);
            Win.SetForegroundWindow(h);
            return;
        }
        if (token is null)
        {
            MessageBox.Show("LagScope's access token wasn't found. Is the LagScope service installed and running?", "LagScope",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        string url = $"http://127.0.0.1:{port}/#token={token}" + (tick is long t ? $"&t={t}" : "");
        string profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LagScope", "edge-profile");
        try
        {
            Process.Start(new ProcessStartInfo("msedge.exe", $"--app=\"{url}\" --user-data-dir=\"{profile}\" --window-size=1400,900") { UseShellExecute = true });
        }
        catch (Exception)
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }
}
