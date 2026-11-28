using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;

namespace LagScope;

/// <summary>Fans out live updates to connected UIs and answers "show me tick T" rewind requests.</summary>
public sealed class Hub(History history, Collector collector, AppConfig cfg)
{
    sealed class Conn
    {
        public readonly Channel<byte[]> Out = Channel.CreateBounded<byte[]>(
            new BoundedChannelOptions(16) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        public long? ViewTick; // null = following live
        public bool IsTray;    // the tray helper: gets status points only, never the heavy views
    }

    readonly ConcurrentDictionary<int, Conn> conns = new();
    int nextId;
    volatile byte[]? lastLiveView;

    public bool TrayConnected => conns.Values.Any(c => c.IsTray);

    public void Publish(byte[] point, byte[] liveView)
    {
        lastLiveView = liveView;
        foreach (var c in conns.Values)
        {
            c.Out.Writer.TryWrite(point);
            if (c.ViewTick is null && !c.IsTray) c.Out.Writer.TryWrite(liveView);
        }
    }

    /// <summary>Asks the tray helper (which runs on the user's desktop) to do something. False if none is connected.</summary>
    public bool SendToTray(object msg)
    {
        var tray = conns.Values.FirstOrDefault(c => c.IsTray);
        return tray is not null && tray.Out.Writer.TryWrite(JsonSerializer.SerializeToUtf8Bytes(msg, Views.Json));
    }

    public async Task Run(WebSocket ws, bool isTray, CancellationToken ct)
    {
        var conn = new Conn { IsTray = isTray };
        int id = Interlocked.Increment(ref nextId);
        conns[id] = conn;
        try
        {
            byte[] hello;
            lock (history.Sync) hello = Views.Hello(history, collector, cfg);
            conn.Out.Writer.TryWrite(hello);
            if (lastLiveView is { } lv && !isTray) conn.Out.Writer.TryWrite(lv);

            var sender = Task.Run(async () =>
            {
                try
                {
                    await foreach (var msg in conn.Out.Reader.ReadAllAsync(ct))
                        await ws.SendAsync(msg, WebSocketMessageType.Text, true, ct);
                }
                catch (Exception) { /* socket closed */ }
            }, ct);

            // Client messages are small, except the tray's window-title list; cap at 1 MB.
            var buf = new byte[16 * 1024];
            using var ms = new MemoryStream();
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var r = await ws.ReceiveAsync(buf, ct);
                if (r.MessageType == WebSocketMessageType.Close) break;
                ms.Write(buf, 0, r.Count);
                if (ms.Length > 1 << 20) break;
                if (!r.EndOfMessage) continue;
                if (r.MessageType == WebSocketMessageType.Text) HandleClient(conn, ms.GetBuffer().AsSpan(0, (int)ms.Length));
                ms.SetLength(0);
            }
            conn.Out.Writer.TryComplete();
            if (ws.State == WebSocketState.CloseReceived)
                await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
            await sender;
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        finally
        {
            conns.TryRemove(id, out _);
            conn.Out.Writer.TryComplete();
        }
    }

    void HandleClient(Conn conn, ReadOnlySpan<byte> json)
    {
        try
        {
            var reader = new Utf8JsonReader(json);
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            switch (root.GetProperty("type").GetString())
            {
                case "view" when root.TryGetProperty("t", out var te) && te.TryGetInt64(out long t):
                    conn.ViewTick = t;
                    byte[] v;
                    lock (history.Sync) v = Views.View(history, t, false, t);
                    conn.Out.Writer.TryWrite(v);
                    break;
                case "live":
                    conn.ViewTick = null;
                    if (lastLiveView is { } lv) conn.Out.Writer.TryWrite(lv);
                    break;
                case "titles" when conn.IsTray && root.TryGetProperty("titles", out var te2) && te2.ValueKind == JsonValueKind.Object:
                    var titles = new Dictionary<int, string>();
                    foreach (var p in te2.EnumerateObject())
                        if (int.TryParse(p.Name, out int pid) && p.Value.GetString() is { } title)
                            titles[pid] = title.Length > 200 ? title[..200] : title;
                    collector.SetExternalTitles(titles);
                    break;
                case "goto" when conn.IsTray && root.TryGetProperty("t", out var ge) && ge.TryGetInt64(out long gt):
                    // A lag-spike notification was clicked: open UIs jump to that moment.
                    var msg = JsonSerializer.SerializeToUtf8Bytes(new { type = "goto", t = gt }, Views.Json);
                    foreach (var c in conns.Values) if (!c.IsTray) c.Out.Writer.TryWrite(msg);
                    break;
            }
        }
        catch (Exception) { /* ignore malformed client messages */ }
    }
}

/// <summary>Samples once per second on a dedicated high-priority thread.</summary>
public sealed class Sampler(Collector collector, History history, Hub hub, ILogger<Sampler> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken ct)
    {
        var th = new Thread(() => Loop(ct)) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "LagScope sampler" };
        th.Start();
        return Task.CompletedTask;
    }

    void Loop(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        long tick = 0, next = 0;
        while (!ct.IsCancellationRequested)
        {
            tick++;
            try
            {
                var s = collector.Collect(tick);
                byte[] point, view;
                lock (history.Sync)
                {
                    history.Add(s);
                    point = Views.Point(history, hub.TrayConnected);
                    view = Views.View(history, tick, true);
                }
                hub.Publish(point, view);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Sampling tick {Tick} failed", tick);
            }
            next += 1000;
            long wait = next - sw.ElapsedMilliseconds;
            if (wait < 0) { next = sw.ElapsedMilliseconds; wait = 0; } // fell behind: don't try to catch up
            if (wait > 0 && !Wait(ct, (int)wait)) return;
        }
    }

    // During shutdown the token's source can be disposed while this thread is between ticks.
    static bool Wait(CancellationToken ct, int ms)
    {
        try { ct.WaitHandle.WaitOne(ms); return !ct.IsCancellationRequested; }
        catch (ObjectDisposedException) { return false; }
    }
}
