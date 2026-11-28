using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using LagScope;

if (!Environment.Is64BitProcess)
{
    Console.Error.WriteLine("LagScope requires 64-bit Windows.");
    return 1;
}

var cfg = AppConfig.Load(args);

// Stay responsive when the machine is struggling: that's the whole point.
try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.High; } catch { }

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    ContentRootPath = AppContext.BaseDirectory,
    WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot"),
});
builder.Host.UseWindowsService(o => o.ServiceName = "LagScope");
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.Listen(IPAddress.Loopback, cfg.Port); // loopback only: never reachable from the network
});

builder.Services.AddSingleton(cfg);
builder.Services.AddSingleton<History>();
builder.Services.AddSingleton(_ => new Collector(interactive: cfg.Interactive));
builder.Services.AddSingleton<Hub>();
builder.Services.AddSingleton<Actions>();
builder.Services.AddHostedService<Sampler>();

var app = builder.Build();

// ---- security: Host check (DNS rebinding), Origin check (other websites), token, JSON-only POSTs ----
string[] hosts = [$"127.0.0.1:{cfg.Port}", $"localhost:{cfg.Port}"];
string[] origins = hosts.Select(h => "http://" + h).ToArray();
byte[] tokenBytes = Encoding.UTF8.GetBytes(cfg.Token);
string csp = "default-src 'none'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; " +
             $"connect-src 'self' ws://127.0.0.1:{cfg.Port} ws://localhost:{cfg.Port}; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

app.Use(async (ctx, next) =>
{
    if (!hosts.Contains(ctx.Request.Host.Value, StringComparer.OrdinalIgnoreCase))
    {
        ctx.Response.StatusCode = StatusCodes.Status421MisdirectedRequest;
        return;
    }
    var h = ctx.Response.Headers;
    h.ContentSecurityPolicy = csp;
    h.XContentTypeOptions = "nosniff";
    h.XFrameOptions = "DENY";
    h.CacheControl = "no-store";
    h["Referrer-Policy"] = "no-referrer";
    h["Cross-Origin-Resource-Policy"] = "same-origin";

    var path = ctx.Request.Path;
    bool isWs = path.StartsWithSegments("/ws");
    if (isWs || path.StartsWithSegments("/api"))
    {
        string origin = ctx.Request.Headers.Origin.ToString();
        if (origin.Length > 0 && !origins.Contains(origin, StringComparer.OrdinalIgnoreCase))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        string tok = isWs ? ctx.Request.Query["token"].ToString() : ctx.Request.Headers["X-LagScope-Token"].ToString();
        if (tok.Length == 0 || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(tok), tokenBytes))
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        if (HttpMethods.IsPost(ctx.Request.Method) &&
            !(ctx.Request.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            ctx.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
            return;
        }
    }
    await next();
});

app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });
app.UseDefaultFiles();
app.UseStaticFiles();

app.Map("/ws", async (HttpContext ctx, Hub hub) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
    using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
    await hub.Run(ws, ctx.Request.Query["client"] == "tray", ctx.RequestAborted);
});
app.MapGet("/api/health", () => Results.Json(new { ok = true }));
app.MapPost("/api/action", (ActionRequest req, Actions actions) => Results.Json(actions.Execute(req), Views.Json));

app.Lifetime.ApplicationStarted.Register(() =>
{
    if (cfg.IsService) return;
    string url = $"{cfg.Url}#token={cfg.Token}";
    Console.WriteLine();
    Console.WriteLine(cfg.Elevated
        ? "LagScope is running."
        : "LagScope is running WITHOUT admin rights: some system processes can't be inspected or controlled.");
    Console.WriteLine($"Open: {url}");
    Console.WriteLine("Press Ctrl+C to stop.");
    Console.WriteLine();
    if (cfg.OpenBrowser) AppConfig.OpenUi(url);
});

try
{
    app.Run();
}
catch (IOException ex) when (ex.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase))
{
    // Usually a second copy of LagScope (e.g. a dev build next to the installed service).
    string msg = $"Port {cfg.Port} is already in use by another program, probably another copy of LagScope. " +
                 $"Stop it, or start this one with --port <number>.";
    // The host (and its loggers) is already disposed here, so write directly.
    if (cfg.IsService)
    {
        try { System.Diagnostics.EventLog.WriteEntry("LagScope", msg, System.Diagnostics.EventLogEntryType.Error); } catch { }
    }
    else Console.Error.WriteLine(msg);
    return 2;
}
return 0;
