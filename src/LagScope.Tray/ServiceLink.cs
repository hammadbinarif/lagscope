using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace LagScope.Tray;

sealed record LinkStatus(TrayState State, string Summary, string? Detail);
sealed record Spike(string Label, string Culprit, long PeakTick);

/// <summary>
/// WebSocket connection to the service as a "tray" client: receives once-a-second status (no heavy views),
/// sends window titles every 2 seconds, and relays "open file location" and "jump to this moment".
/// All callbacks run on the UI thread (awaits resume on the WinForms synchronization context).
/// </summary>
sealed class ServiceLink(int port)
{
    public event Action<LinkStatus>? StatusChanged;
    public event Action<Spike>? LagSpike;
    public event Action<string>? Locate;
    public string? Token { get; private set; }

    readonly SemaphoreSlim sendLock = new(1, 1);
    readonly HashSet<string> seenEvents = new();
    ClientWebSocket? ws;
    float memTotal = 1;

    public async Task RunAsync(CancellationToken ct)
    {
        int tokenIndex = 0;
        while (!ct.IsCancellationRequested)
        {
            var tokens = TokenStore.Candidates();
            if (tokens.Count == 0)
            {
                StatusChanged?.Invoke(new(TrayState.Off, "Service not installed (no access token)", null));
                if (!await Delay(5000, ct)) return;
                continue;
            }
            string tok = tokens[tokenIndex % tokens.Count];
            using var sock = new ClientWebSocket();
            sock.Options.CollectHttpResponseDetails = true;
            sock.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            try
            {
                await sock.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws?client=tray&token={Uri.EscapeDataString(tok)}"), ct);
                ws = sock;
                Token = tok;
                seenEvents.Clear();
                var titles = SendTitlesLoop(sock, ct);
                await ReceiveLoop(sock, ct);
                await titles;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception)
            {
                if (sock.HttpStatusCode == HttpStatusCode.Unauthorized)
                {
                    tokenIndex++; // try the other token location
                    ws = null;
                    StatusChanged?.Invoke(new(TrayState.Off, "Access token rejected", $"Another copy of LagScope may be using port {port}"));
                    if (!await Delay(3000, ct)) return;
                    continue;
                }
            }
            ws = null;
            StatusChanged?.Invoke(new(TrayState.Off, "Can't reach the LagScope service", "Retrying…"));
            if (!await Delay(3000, ct)) return;
        }
    }

    public async void SendGoto(long tick)
    {
        if (ws is { State: WebSocketState.Open } s) await Send(s, new { type = "goto", t = tick }, CancellationToken.None);
    }

    async Task SendTitlesLoop(ClientWebSocket s, CancellationToken ct)
    {
        try
        {
            while (s.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                await Send(s, new { type = "titles", titles = Win.TitlesByPid() }, ct);
                await Task.Delay(2000, ct);
            }
        }
        catch (Exception) { /* connection closed */ }
    }

    async Task Send(ClientWebSocket s, object msg, CancellationToken ct)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(msg);
        await sendLock.WaitAsync(ct);
        try { if (s.State == WebSocketState.Open) await s.SendAsync(bytes, WebSocketMessageType.Text, true, ct); }
        catch (Exception) { }
        finally { sendLock.Release(); }
    }

    async Task ReceiveLoop(ClientWebSocket s, CancellationToken ct)
    {
        var buf = new byte[64 * 1024];
        using var ms = new MemoryStream();
        while (s.State == WebSocketState.Open)
        {
            var r = await s.ReceiveAsync(buf, ct);
            if (r.MessageType == WebSocketMessageType.Close) return;
            ms.Write(buf, 0, r.Count);
            if (!r.EndOfMessage) continue;
            try { Handle(ms.GetBuffer().AsSpan(0, (int)ms.Length)); }
            catch (Exception) { /* ignore a malformed message */ }
            ms.SetLength(0);
        }
    }

    void Handle(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json);
        using var doc = JsonDocument.ParseValue(ref reader);
        var m = doc.RootElement;
        switch (m.GetProperty("type").GetString())
        {
            case "hello":
                memTotal = Math.Max(1, m.GetProperty("info").GetProperty("memTotal").GetSingle());
                // Don't notify about spikes that happened before we connected.
                foreach (var e in m.GetProperty("events").EnumerateArray()) seenEvents.Add(EventKey(e));
                break;
            case "point":
                OnPoint(m);
                break;
            case "locate":
                if (m.GetProperty("path").GetString() is { } path) Locate?.Invoke(path);
                break;
        }
    }

    void OnPoint(JsonElement m)
    {
        long tick = m.GetProperty("tick").GetInt64();
        float cpu = m.GetProperty("cpu").GetSingle(), mem = m.GetProperty("mem").GetSingle();
        JsonElement? current = null, last = null;
        foreach (var e in m.GetProperty("events").EnumerateArray())
        {
            long start = e.GetProperty("start").GetInt64(), end = e.GetProperty("end").GetInt64();
            if (tick >= start && tick <= end + 1) current = e;
            last = e;
            // Notify once per spike, after it has lasted 3+ seconds (ignores one-off blips).
            if (end - start >= 2 && seenEvents.Add(EventKey(e)))
                LagSpike?.Invoke(new Spike(Label(e), e.GetProperty("culprit").GetString() ?? "", e.GetProperty("peakTick").GetInt64()));
        }

        string summary = $"CPU {cpu:0}% · Memory {mem / 1024:0.0} of {memTotal / 1024:0} GB";
        if (current is { } c)
            StatusChanged?.Invoke(new(TrayState.Bad, summary, $"Lagging now: {Label(c)} · {c.GetProperty("culprit").GetString()}"));
        else if (last is { } l && tick - l.GetProperty("end").GetInt64() < 120)
            StatusChanged?.Invoke(new(TrayState.Warn, summary, $"Lag spike {Ago(tick - l.GetProperty("end").GetInt64())} ago · {l.GetProperty("culprit").GetString()}"));
        else
            StatusChanged?.Invoke(new(TrayState.Ok, summary, null));
    }

    static string EventKey(JsonElement e) => $"{e.GetProperty("cause").GetString()}:{e.GetProperty("start").GetInt64()}";

    static string Label(JsonElement e)
    {
        double peak = e.GetProperty("peak").GetDouble();
        return e.GetProperty("cause").GetString() switch
        {
            "cpu" => $"CPU {peak:0}%",
            "dpc" => $"Driver interrupts {peak:0}% of a core",
            "disk" => $"Disk paging {peak:0}/s",
            "memory" => "Low memory",
            var other => other ?? "",
        };
    }

    static string Ago(long s) => s < 60 ? $"{s}s" : $"{s / 60}:{s % 60:00}";

    static async Task<bool> Delay(int ms, CancellationToken ct)
    {
        try { await Task.Delay(ms, ct); return true; }
        catch (OperationCanceledException) { return false; }
    }
}
