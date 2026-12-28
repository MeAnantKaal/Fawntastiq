using System.Security.Cryptography;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text;

record Signal(string Kind, string To, string Token, long Time, string Key, string Payload, string Signature = "")
{
    public string From => Device.Number(Key);
    public const int Current = 12;
    public int Protocol { get; init; } = Current;
    [System.Text.Json.Serialization.JsonIgnore] public bool Mismatch { get; private set; }
    public bool Valid(string id)
    {
        if (To != id || Token is not { Length: 32 } || Key is not { Length: 124 } || Payload is not { Length: <= 1900 }
            || Signature is not { Length: 88 } || Kind is not ("view" or "control" or "decline" or "accept" or "cancel" or "ready" or "offer" or "answer" or "fallback" or "resume" or "available?" or "available" or "trust-check" or "trust-proof")
            || Math.Abs((double)Time - DateTimeOffset.UtcNow.ToUnixTimeSeconds()) > 90) return false;
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(Key), out int used);
        if (used != 91 || key.KeySize != 256 || Protocol < 1 || Protocol > 9999) return false;
        var signature = Convert.FromBase64String(Signature);
        if (key.VerifyData(Data(), signature, HashAlgorithmName.SHA256)) { Mismatch = Protocol != Current; return true; }
        // Older clients omitted the protocol field but signed their version.
        return Mismatch = Protocol == Current && Kind is ("view" or "control") && key.VerifyData(Data(10), signature, HashAlgorithmName.SHA256);
    }
    public byte[] Data(int? protocol = null) => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new object[] { "deskpair-v" + (protocol ?? Protocol).ToString(System.Globalization.CultureInfo.InvariantCulture), Kind, To, Token, Time, Key, Payload }));
}

sealed class Device : IDisposable
{
    readonly ECDsa key;
    readonly bool persistent;
    public bool Persistent => persistent;
    public string Public { get; }
    public string Id { get; }
    public Device(bool persistent = true)
    {
        this.persistent = persistent;
        if (persistent)
        {
            const string name = "DeskPair.Identity.v2";
            using var k = CngKey.Exists(name) ? CngKey.Open(name) : CngKey.Create(CngAlgorithm.ECDsaP256, name);
            key = new ECDsaCng(k);
        }
        else key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Public = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()); Id = Number(Public);
    }
    public static string Number(string key) =>
        (10000 + BitConverter.ToUInt64(SHA256.HashData(Convert.FromBase64String(key))) % 90000).ToString("D5");
    public Signal Make(string kind, string to, string token, string data = "")
    {
        var m = new Signal(kind, to, token, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Public, data);
        return m with { Signature = Convert.ToBase64String(key.SignData(m.Data(), HashAlgorithmName.SHA256)) };
    }
    static string PathFor(string id) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskPair", "peers", id);
    // Temporary identities remember peers for as long as they live.
    readonly Dictionary<string, string> met = new();
    public bool Known(string id) => persistent ? File.Exists(PathFor(id)) : met.ContainsKey(id);
    public bool Matches(Signal s) => persistent
        ? !File.Exists(PathFor(s.From)) || File.ReadAllText(PathFor(s.From)) == s.Key
        : !met.TryGetValue(s.From, out var key) || key == s.Key;
    public void Remember(Signal s)
    {
        if (!Matches(s)) throw new InvalidDataException("ID conflict");
        if (!persistent) { met[s.From] = s.Key; return; }
        string path = PathFor(s.From);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, s.Key);
    }
    public void Dispose() => key.Dispose();
}

class Mailbox
{
    static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(14) };
    readonly string prefix;
    public Mailbox(string prefix = "dp7-") { this.prefix = prefix; }
    string Topic(string id) => prefix + Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes("DeskPair/7/" + id)))[..32];
    public virtual async Task Send(Signal s, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://ntfy.sh/" + Topic(s.To));
        req.Headers.Add("Cache", "no");
        req.Headers.Add("Firebase", "no");
        string body = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(s));
        if (body.Length > 4096) throw new InvalidDataException("Signal too large");
        req.Content = new StringContent(body);
        using var r = await http.SendAsync(req, ct);
        r.EnsureSuccessStatusCode();
    }

    public virtual async Task Listen(string id, Action<bool> status, Action<Signal> receive, CancellationToken ct)
    {
        int delay = 2;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var ws = new ClientWebSocket();
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(24); ws.Options.KeepAliveTimeout = TimeSpan.FromSeconds(6);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(15000);
                await ws.ConnectAsync(new Uri("wss://ntfy.sh/" + Topic(id) + "/ws"), limit.Token);
                byte[] buf = new byte[16384];
                while (true)
                {
                    limit.CancelAfter(95000);
                    int used = 0;
                    while (true)
                    {
                        var part = await ws.ReceiveAsync(buf.AsMemory(used), limit.Token);
                        if (part.MessageType == WebSocketMessageType.Close) throw new IOException();
                        used += part.Count;
                        if (part.EndOfMessage) break;
                        if (used == buf.Length) throw new IOException();
                    }
                    try
                    {
                        using var json = JsonDocument.Parse(buf.AsMemory(0, used));
                        var root = json.RootElement;
                        if (root.GetProperty("event").GetString() == "open") { status(true); delay = 2; continue; }
                        if (!root.TryGetProperty("message", out var body) || body.GetString() is not string text) continue;
                        var s = JsonSerializer.Deserialize<Signal>(Convert.FromBase64String(text));
                        if (s != null && s.Valid(id)) receive(s);
                    }
                    catch (Exception e) when (e is JsonException or FormatException or CryptographicException or ArgumentException or InvalidOperationException or KeyNotFoundException) { }
                }
            }
            catch (Exception e) when (e is WebSocketException or HttpRequestException or IOException or OperationCanceledException)
            { if (!ct.IsCancellationRequested) Console.Error.WriteLine(e.Message); }
            if (ct.IsCancellationRequested) break;
            status(false);
            await Task.Delay(delay * 1000, ct);
            delay = Math.Min(60, delay * 2);
        }
    }
}







