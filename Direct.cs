using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

// Exchange encrypted SDP inside the signed request envelope. Only the viewer
// holds the one-time RSA private key that can unwrap the session key.
static class Direct
{
    public static string Seal(string sdp, byte[] key, string context)
    {
        using var output = new MemoryStream();
        using (var stream = new BrotliStream(output, CompressionLevel.Fastest, true))
            stream.Write(Encoding.UTF8.GetBytes(sdp));
        byte[] data = output.ToArray();
        var packet = new byte[28 + data.Length];
        RandomNumberGenerator.Fill(packet.AsSpan(0, 12));
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(packet.AsSpan(0, 12), data, packet.AsSpan(28), packet.AsSpan(12, 16), Encoding.UTF8.GetBytes(context));
        return Convert.ToBase64String(packet);
    }
    public static string Unseal(string text, byte[] key, string context)
    {
        var packet = Convert.FromBase64String(text);
        if (packet.Length < 29) throw new InvalidDataException();
        var data = new byte[packet.Length - 28];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(packet.AsSpan(0, 12), packet.AsSpan(28), packet.AsSpan(12, 16), data, Encoding.UTF8.GetBytes(context));
        using var reader = new BrotliStream(new MemoryStream(data), CompressionMode.Decompress);
        byte[] output = new byte[32769];
        int n = reader.ReadAtLeast(output, output.Length, false);
        if (n == output.Length) throw new InvalidDataException();
        return Encoding.UTF8.GetString(output, 0, n);
    }
}

sealed partial class Home
{
    internal bool BlockDirectForTest = false;
    internal string Route { get; private set; } = "";
    async Task<RtcStream?> ConnectPeer(Signal peer, RSA rsa, bool host, CancellationToken ct)
    {
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Bound the fallback attempt without changing the order of transports.
        int hint = RouteHint(peer.From);
        setup.CancelAfter(hint <= -2 ? (host ? 11000 : 8500) : hint < 0 ? (host ? 15500 : 12000) : (host ? 21000 : 15500));
        var limit = setup.Token;
        RtcStream? rtc = null;
        try
        {
            if (BlockDirectForTest) throw new IOException("Simulated WebRTC failure");
            if (!established) State("Connecting", "Trying direct WebRTC", peer.From);
            rtc = await Task.Run(() => new RtcStream(), limit);
            if (host)
            {
                byte[] secret = RandomNumberGenerator.GetBytes(32);
                var offer = await rtc.Describe("offer", limit);
                var payload = Convert.ToBase64String(rsa.Encrypt(secret, RSAEncryptionPadding.OaepSHA256)) + "." + Direct.Seal(offer, secret, "offer" + token);
                if (payload.Length > 1900) throw new InvalidDataException();
                await mail.Send(identity.Make("offer", peer.From, token, payload), limit);
                var response = await inbox!.Reader.ReadAsync(limit);
                if (response.Kind != "answer" || response.Key != peer.Key) throw new IOException("Peer declined direct route");
                rtc.Remote(Direct.Unseal(response.Payload, secret, "answer" + token), "answer");
            }
            else
            {
                var parts = peer.Payload.Split('.');
                if (parts.Length != 2) throw new InvalidDataException();
                byte[] secret = rsa.Decrypt(Convert.FromBase64String(parts[0]), RSAEncryptionPadding.OaepSHA256);
                rtc.Remote(Direct.Unseal(parts[1], secret, "offer" + token), "offer");
                var answer = Direct.Seal(await rtc.Describe("answer", limit), secret, "answer" + token);
                if (answer.Length > 1900) throw new InvalidDataException();
                await mail.Send(identity.Make("answer", peer.From, token, answer), limit);
            }
            await rtc.Open(host, limit);
            return rtc;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            rtc?.Dispose();
            ct.ThrowIfCancellationRequested();
            Console.Error.WriteLine($"WebRTC setup: {ex.GetBaseException().Message}");
            if (!host)
            {
                try { await mail.Send(identity.Make("fallback", peer.From, token), ct); }
                catch (HttpRequestException) { }
            }
            if (!established) State("Connecting", "Retrying Cloudflare", peer.From);
            return null;
        }
    }
}


