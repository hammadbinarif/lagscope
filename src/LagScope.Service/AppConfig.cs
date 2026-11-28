using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Extensions.Hosting.WindowsServices;

namespace LagScope;

public sealed class AppConfig
{
    public int Port { get; init; } = 47800;
    public required string Token { get; init; }
    public required string TokenFile { get; init; }
    public bool IsService { get; init; }
    public bool Elevated { get; init; }
    public bool OpenBrowser { get; init; }
    /// <summary>Can this process see the user's desktop? False as a service (or with --no-desktop, to test the tray).</summary>
    public bool Interactive { get; init; }
    public string Url => $"http://127.0.0.1:{Port}/";

    public static AppConfig Load(string[] args)
    {
        int port = 47800;
        string? tokenFile = null;
        bool open = false, noDesktop = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--no-desktop": noDesktop = true; break;
                case "--port" when i + 1 < args.Length: port = int.Parse(args[++i]); break;
                case "--token-file" when i + 1 < args.Length: tokenFile = args[++i]; break;
                case "--open": open = true; break;
            }
        }

        bool svc = WindowsServiceHelpers.IsWindowsService();
        // Service: %ProgramData%\LagScope (install.ps1 locks it down to SYSTEM, Administrators and the installing user).
        // Dev/console: %LOCALAPPDATA%\LagScope, which is already private to the user.
        tokenFile ??= Path.Combine(
            Environment.GetFolderPath(svc ? Environment.SpecialFolder.CommonApplicationData : Environment.SpecialFolder.LocalApplicationData),
            "LagScope", "token.txt");

        string? token = File.Exists(tokenFile) ? File.ReadAllText(tokenFile).Trim() : null;
        if (token is null || token.Length < 32)
        {
            token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            Directory.CreateDirectory(Path.GetDirectoryName(tokenFile)!);
            File.WriteAllText(tokenFile, token);
        }

        using var id = WindowsIdentity.GetCurrent();
        bool elevated = id.IsSystem || new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);

        return new AppConfig { Port = port, Token = token, TokenFile = tokenFile, IsService = svc, Elevated = elevated, OpenBrowser = open, Interactive = !svc && !noDesktop };
    }

    /// <summary>Opens the UI in its own Edge app window with a separate profile, so a hung main browser can't take it down.</summary>
    public static void OpenUi(string url)
    {
        string profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LagScope", "edge-profile");
        try
        {
            Process.Start(new ProcessStartInfo("msedge.exe", $"--app=\"{url}\" --user-data-dir=\"{profile}\" --window-size=1400,900") { UseShellExecute = true });
        }
        catch
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }
}
