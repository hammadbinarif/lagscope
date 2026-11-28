using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Text.Json;
using Microsoft.Win32;

namespace LagScope.Tray;

enum TrayState { Off, Ok, Warn, Bad }

sealed class TrayApp : ApplicationContext
{
    readonly Options opts;
    readonly NotifyIcon icon;
    readonly ToolStripMenuItem statusItem, detailItem, notifyItem, startupItem;
    readonly HotkeyWindow hotkey;
    readonly ServiceLink link;
    readonly CancellationTokenSource cts = new();
    readonly Settings settings = Settings.Load();
    TrayState state = TrayState.Off;
    long? balloonTick;
    DateTime lastBalloon = DateTime.MinValue;

    public TrayApp(Options opts)
    {
        this.opts = opts;
        var menu = new ContextMenuStrip();
        var open = new ToolStripMenuItem("Open LagScope", null, (_, _) => OpenUi(null)) { ShortcutKeyDisplayString = opts.Hotkey };
        open.Font = new Font(open.Font, FontStyle.Bold);
        statusItem = new ToolStripMenuItem("Connecting…") { Enabled = false };
        detailItem = new ToolStripMenuItem("") { Enabled = false, Visible = false };
        notifyItem = new ToolStripMenuItem("Notify me about lag spikes", null, (_, _) => ToggleNotify()) { Checked = settings.Notify };
        startupItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleStartup()) { Checked = Startup.IsEnabled };
        menu.Items.AddRange(new ToolStripItem[]
        {
            open, new ToolStripSeparator(), statusItem, detailItem, new ToolStripSeparator(), notifyItem, startupItem,
            new ToolStripSeparator(), new ToolStripMenuItem("Exit tray helper", null, (_, _) => ExitThread()),
        });

        icon = new NotifyIcon { Icon = Icons.Get(TrayState.Off), Text = "LagScope: connecting…", ContextMenuStrip = menu, Visible = true };
        icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenUi(null); };
        icon.BalloonTipClicked += (_, _) => OpenUi(balloonTick);

        hotkey = new HotkeyWindow(() => OpenUi(null));
        if (!hotkey.Register(opts.Hotkey))
            icon.ShowBalloonTip(6000, "LagScope hotkey unavailable", $"{opts.Hotkey} is already used by another app. Start the tray helper with --hotkey to pick another.", ToolTipIcon.Info);

        link = new ServiceLink(opts.Port);
        link.StatusChanged += OnStatus;
        link.LagSpike += OnLagSpike;
        link.Locate += OnLocate;
        _ = link.RunAsync(cts.Token);

        if (opts.Open) OpenUi(null);
    }

    void OpenUi(long? tick)
    {
        if (tick is long t) link.SendGoto(t); // an open UI window jumps to that moment
        UiLauncher.FocusOrOpen(opts.Port, link.Token ?? TokenStore.Candidates().FirstOrDefault(), tick);
    }

    void OnStatus(LinkStatus s)
    {
        if (s.State != state) { state = s.State; icon.Icon = Icons.Get(s.State); }
        string tip = "LagScope: " + s.Summary;
        icon.Text = tip.Length > 63 ? tip[..62] + "…" : tip;
        statusItem.Text = s.Summary;
        detailItem.Text = s.Detail ?? "";
        detailItem.Visible = s.Detail is not null;
    }

    void OnLagSpike(Spike e)
    {
        if (!settings.Notify || DateTime.UtcNow - lastBalloon < TimeSpan.FromMinutes(2)) return;
        lastBalloon = DateTime.UtcNow;
        balloonTick = e.PeakTick;
        icon.ShowBalloonTip(8000, "Lag spike: " + e.Label, $"{e.Culprit}\nClick to see what happened.", ToolTipIcon.Warning);
    }

    static void OnLocate(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    void ToggleNotify()
    {
        settings.Notify = !settings.Notify;
        notifyItem.Checked = settings.Notify;
        settings.Save();
    }

    void ToggleStartup()
    {
        Startup.IsEnabled = !Startup.IsEnabled;
        startupItem.Checked = Startup.IsEnabled;
    }

    protected override void ExitThreadCore()
    {
        cts.Cancel();
        hotkey.Dispose();
        icon.Visible = false;
        icon.Dispose();
        base.ExitThreadCore();
    }
}

sealed class Settings
{
    public bool Notify { get; set; } = true;

    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LagScope", "tray.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception) { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception) { }
    }
}

/// <summary>"Start with Windows" via the per-user Run key.</summary>
static class Startup
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "LagScope Tray";

    public static bool IsEnabled
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue(Name) is string; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(Key);
            if (value) k.SetValue(Name, $"\"{Environment.ProcessPath}\"");
            else k.DeleteValue(Name, false);
        }
    }
}

/// <summary>Tray icons drawn in code: the LagScope pulse on a status-colored tile.</summary>
static class Icons
{
    static readonly Dictionary<TrayState, Icon> cache = new();

    public static Icon Get(TrayState s)
    {
        if (cache.TryGetValue(s, out var i)) return i;
        var c = s switch
        {
            TrayState.Ok => Color.FromArgb(22, 136, 74),
            TrayState.Warn => Color.FromArgb(214, 140, 0),
            TrayState.Bad => Color.FromArgb(211, 58, 60),
            _ => Color.FromArgb(110, 118, 130),
        };
        return cache[s] = Make(c);
    }

    static Icon Make(Color color)
    {
        const int sz = 32;
        using var bmp = new Bitmap(sz, sz);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = new GraphicsPath();
            int r = 8;
            path.AddArc(0, 0, r * 2, r * 2, 180, 90);
            path.AddArc(sz - r * 2 - 1, 0, r * 2, r * 2, 270, 90);
            path.AddArc(sz - r * 2 - 1, sz - r * 2 - 1, r * 2, r * 2, 0, 90);
            path.AddArc(0, sz - r * 2 - 1, r * 2, r * 2, 90, 90);
            path.CloseFigure();
            using var fill = new SolidBrush(color);
            g.FillPath(fill, path);
            using var pen = new Pen(Color.White, 3.2f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
            float k = sz / 16f;
            PointF P(float x, float y) => new(x * k, y * k);
            g.DrawLines(pen, new[] { P(1.5f, 9), P(4, 9), P(6, 4), P(9, 12.5f), P(11, 7), P(12, 9), P(14.5f, 9) });
        }
        return Icon.FromHandle(bmp.GetHicon()); // a handful of icons, kept for the app's lifetime
    }
}
