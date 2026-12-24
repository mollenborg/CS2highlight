using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CS2highlight;

/// <summary>An OBS request that failed, with obs-websocket's status code (e.g. 503 = OutputNotPaused).</summary>
public sealed class ObsRequestException(string requestType, int code, string? comment)
    : Exception($"OBS {requestType} failed: {CodeName(code)}{(comment != null ? " – " + comment : "")}")
{
    public int Code { get; } = code;

    private static string CodeName(int code) => code switch
    {
        500 => "500 OutputRunning",
        501 => "501 OutputNotRunning",
        502 => "502 OutputPaused",
        503 => "503 OutputNotPaused",
        _ => code.ToString()
    };
}

/// <summary>
/// Minimal client for OBS' built-in WebSocket server (obs-websocket v5, OBS 28+).
/// Enable it in OBS: Tools → WebSocket Server Settings.
/// </summary>
public sealed class ObsClient : IAsyncDisposable
{
    private readonly ClientWebSocket _ws = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public async Task ConnectAsync(string host, int port, string? password, CancellationToken ct)
    {
        await _ws.ConnectAsync(new Uri($"ws://{host}:{port}"), ct);

        // Hello (op 0) – may contain an authentication challenge
        var hello = await ReceiveAsync(ct);
        var d = hello.GetProperty("d");
        string? auth = null;
        if (d.TryGetProperty("authentication", out var a))
        {
            if (string.IsNullOrEmpty(password))
                throw new InvalidOperationException("OBS requires a password (set it in the auto-play window).");

            var salt = a.GetProperty("salt").GetString();
            var challenge = a.GetProperty("challenge").GetString();
            var secret = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(password + salt)));
            auth = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret + challenge)));
        }

        // Identify (op 1) without event subscriptions, expect Identified (op 2)
        await SendAsync(new { op = 1, d = new { rpcVersion = 1, authentication = auth, eventSubscriptions = 0 } }, ct);
        var identified = await ReceiveAsync(ct);
        if (identified.GetProperty("op").GetInt32() != 2)
            throw new InvalidOperationException("OBS did not accept the connection (wrong password?).");
    }

    public Task<JsonElement> RequestAsync(string requestType, CancellationToken ct) =>
        RequestAsync(requestType, null, ct);

    /// <summary>Sends a request (op 6) and returns its responseData (or default if none).</summary>
    public async Task<JsonElement> RequestAsync(string requestType, object? requestData, CancellationToken ct)
    {
        var id = Guid.NewGuid().ToString();
        await SendAsync(new { op = 6, d = new { requestType, requestId = id, requestData } }, ct);

        while (true)
        {
            var msg = await ReceiveAsync(ct);
            if (msg.GetProperty("op").GetInt32() != 7) continue;
            var d = msg.GetProperty("d");
            if (d.GetProperty("requestId").GetString() != id) continue;

            var status = d.GetProperty("requestStatus");
            if (!status.GetProperty("result").GetBoolean())
            {
                var comment = status.TryGetProperty("comment", out var c) ? c.GetString() : null;
                throw new ObsRequestException(requestType, status.GetProperty("code").GetInt32(), comment);
            }
            return d.TryGetProperty("responseData", out var data) ? data : default;
        }
    }

    /// <summary>(recording active, recording paused)</summary>
    public async Task<(bool active, bool paused)> GetRecordStatusAsync(CancellationToken ct)
    {
        var data = await RequestAsync("GetRecordStatus", ct);
        return (data.GetProperty("outputActive").GetBoolean(), data.GetProperty("outputPaused").GetBoolean());
    }

    /// <summary>
    /// The names of the sources that record the computer's or a program's sound (not microphones and not Browser sources).
    /// </summary>
    public async Task<List<string>> GetSoundCapturesAsync(CancellationToken ct)
    {
        var data = await RequestAsync("GetInputList", ct);
        if (!data.TryGetProperty("inputs", out var inputs)) return [];
        return inputs.EnumerateArray()
            .Where(i => i.GetProperty("inputKind").GetString() is { } kind &&
                        (kind.Contains("output_capture") || kind.Contains("audio_application_capture") || kind.Contains("game_capture")))
            .Select(i => i.GetProperty("inputName").GetString()).OfType<string>().ToList();
    }

    public async Task<bool> IsMutedAsync(string input, CancellationToken ct) =>
        (await RequestAsync("GetInputMute", new { inputName = input }, ct)).GetProperty("inputMuted").GetBoolean();

    public Task SetMutedAsync(string input, bool muted, CancellationToken ct) =>
        RequestAsync("SetInputMute", new { inputName = input, inputMuted = muted }, ct);

    /// <summary>Is "Control audio via OBS" on for this Browser source? Then its sound is recorded by itself.</summary>
    public async Task<bool> HasOwnSoundAsync(string browserSource, CancellationToken ct)
    {
        var data = await RequestAsync("GetInputSettings", new { inputName = browserSource }, ct);
        return data.TryGetProperty("inputSettings", out var s) && s.TryGetProperty("reroute_audio", out var r) && r.ValueKind == JsonValueKind.True;
    }

    public bool IsOpen => _ws.State == WebSocketState.Open;

    /// <summary>All Browser sources: (name, url).</summary>
    public async Task<List<(string Name, string Url)>> GetBrowserSourcesAsync(CancellationToken ct)
    {
        var list = new List<(string, string)>();
        var data = await RequestAsync("GetInputList", new { inputKind = "browser_source" }, ct);
        if (!data.TryGetProperty("inputs", out var inputs)) return list;
        foreach (var input in inputs.EnumerateArray())
        {
            var name = input.GetProperty("inputName").GetString();
            if (name == null) continue;
            var settings = await RequestAsync("GetInputSettings", new { inputName = name }, ct);
            var url = settings.TryGetProperty("inputSettings", out var s) && s.TryGetProperty("url", out var u)
                ? u.GetString() ?? ""
                : "";
            list.Add((name, url));
        }
        return list;
    }

    /// <summary>Reloads a Browser source without cache (its "Refresh cache of current page" button).</summary>
    public Task RefreshBrowserSourceAsync(string name, CancellationToken ct) =>
        RequestAsync("PressInputPropertiesButton", new { inputName = name, propertyName = "refreshnocache" }, ct);

    /// <summary>obs-websocket's close codes, e.g. 4009 = wrong password.</summary>
    private string CloseReason()
    {
        var code = (int?)_ws.CloseStatus;
        var text = code switch
        {
            4009 => "wrong password (Tools → WebSocket Server Settings → Show Connect Info)",
            4010 => "unsupported protocol version",
            4011 => "the session was invalidated by OBS",
            _ => _ws.CloseStatusDescription
        };
        return $"OBS closed the connection{(code != null ? $" ({code})" : "")}: {text}";
    }

    private async Task SendAsync(object message, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
    }

    private async Task<JsonElement> ReceiveAsync(CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var ms = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await _ws.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close)
                throw new InvalidOperationException(CloseReason());
            ms.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);

        using var doc = JsonDocument.Parse(ms.ToArray());
        return doc.RootElement.Clone();
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_ws.State == WebSocketState.Open)
                await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        }
        catch { /* ignore */ }
        _ws.Dispose();
    }
}
