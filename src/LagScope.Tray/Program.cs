namespace LagScope.Tray;

/// <summary>
/// Small helper that runs in your session next to the LagScope service. The service runs as SYSTEM in
/// session 0 and can't touch your desktop, so this provides what it can't: the tray icon, the global
/// hotkey, lag-spike notifications, window titles and "open file location" in Explorer.
/// </summary>
static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        var opts = Options.Parse(args);
        using var mutex = new Mutex(true, @"Local\LagScope.Tray", out bool firstInstance);
        if (!firstInstance)
        {
            // Already running (e.g. started at sign-in): the Start-menu shortcut just opens the UI.
            if (opts.Open) UiLauncher.FocusOrOpen(opts.Port, TokenStore.Candidates().FirstOrDefault(), null);
            return 0;
        }
        ApplicationConfiguration.Initialize();
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        Application.Run(new TrayApp(opts));
        return 0;
    }
}

sealed record Options(int Port, string Hotkey, bool Open)
{
    public static Options Parse(string[] args)
    {
        int port = 47800;
        string hotkey = "Ctrl+Alt+L";
        bool open = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--port" when i + 1 < args.Length: port = int.Parse(args[++i]); break;
                case "--hotkey" when i + 1 < args.Length: hotkey = args[++i]; break;
                case "--open": open = true; break;
            }
        }
        return new Options(port, hotkey, open);
    }
}

/// <summary>Where the service keeps its access token: installed service first, then dev (console) mode.</summary>
static class TokenStore
{
    public static List<string> Candidates()
    {
        var list = new List<string>();
        foreach (var folder in new[] { Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.LocalApplicationData })
        {
            try
            {
                string path = Path.Combine(Environment.GetFolderPath(folder), "LagScope", "token.txt");
                if (!File.Exists(path)) continue;
                string t = File.ReadAllText(path).Trim();
                if (t.Length >= 32 && !list.Contains(t)) list.Add(t);
            }
            catch (Exception) { /* not readable by this user */ }
        }
        return list;
    }
}
