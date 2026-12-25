using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;


static class Link
{
    static string Encode(byte[] data) => Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_');
    static byte[] Decode(string text) => Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/'));
    static (string host, int port) Address(string s)
    {
        var p = s.Split(':');
        if (p.Length > 2 || Uri.CheckHostName(p[0]) == UriHostNameType.Unknown ||
            !int.TryParse(p.Length == 2 ? p[1] : "47351", out int n) || n is < 1 or > 65535)
            throw new FormatException("Enter a host name or IPv4 address and optional port");
        return (p[0], n);
    }
    static async Task Relay(TcpClient client, string address, byte role, byte[] pin, CancellationToken ct)
    {
        var (host, port) = Address(address);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(12000);
        await client.ConnectAsync(host, port, timeout.Token);
        await client.GetStream().WriteAsync(new byte[] { role }.Concat(pin.Take(16)).ToArray(), timeout.Token);
    }
    public static async Task Host(string address, bool direct, Func<string, Task> ready,
        Func<Stream, Task> session, CancellationToken ct)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=DeskPair", key, HashAlgorithmName.SHA256);
        using var temp = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        using var cert = X509CertificateLoader.LoadPkcs12(temp.Export(X509ContentType.Pfx), null);
        var pin = cert.GetCertHash(HashAlgorithmName.SHA256);
        var secret = RandomNumberGenerator.GetBytes(16);
        using var tunnel = new Tunnel();
        var invite = (direct ? "D" : "R") + "@" + address + "@" + Encode(pin.Concat(secret).ToArray());
        using var client = await Open();
        async Task<TcpClient> Open()
        {
            if (address == "")
            {
                using var local = new TcpListener(IPAddress.Loopback, 0);
                local.Start(1);
                var name = await tunnel.Start(((IPEndPoint)local.LocalEndpoint).Port, null, ct);
                await Task.Delay(6000, ct);
                await ready("W@" + name + "@" + Encode(pin.Concat(secret).ToArray()));
                return await local.AcceptTcpClientAsync(ct);
            }
            if (direct)
            {
                using var listener = new TcpListener(IPAddress.Parse(address), 0);
                listener.Start(1);
                await ready("D@" + listener.LocalEndpoint + "@" + Encode(pin.Concat(secret).ToArray()));
                return await listener.AcceptTcpClientAsync(ct);
            }
            var c = new TcpClient();
            try
            {
                await Relay(c, address, 1, pin, ct);
                var b = new byte[1];
                await c.GetStream().ReadExactlyAsync(b, ct);
                if (b[0] != 1) throw new IOException("Relay rejected the invitation");
                await ready(invite);
                await c.GetStream().ReadExactlyAsync(b, ct);
                if (b[0] != 2) throw new IOException("Invitation expired");
                return c;
            }
            catch { c.Dispose(); throw; }
        }
        using var stop = ct.Register(client.Dispose);
        client.NoDelay = true;
        using var tls = new SslStream(client.GetStream());
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(15000);
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = cert }, limit.Token);
        var proof = new byte[16];
        await tls.ReadExactlyAsync(proof, limit.Token);
        if (!CryptographicOperations.FixedTimeEquals(secret, proof)) throw new IOException("Invalid invitation");
        await session(tls);
    }

    public static async Task Join(string invite, Func<Stream, Task> session, CancellationToken ct)
    {
        bool connected = false;
        for (int i = 0; ; i++)
        {
            try { await Connect(); return; }
            catch (IOException) when (!connected && i < 10 && invite.Trim().StartsWith("W@"))
            { await Task.Delay(3500, ct); }
        }
        async Task Connect()
        {
            var p = invite.Trim().Split('@');
            if (p.Length != 3 || p[0] is not ("R" or "D" or "W") || p[2].Length != 64) throw new FormatException("Paste the entire invitation");
            byte[] data = Decode(p[2]);
            if (data.Length != 48) throw new FormatException("Incomplete invitation");
            var (host, port) = Address(p[1]);
            using var client = new TcpClient { NoDelay = true };
            using var stop = ct.Register(client.Dispose);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(20000);
            using var tunnel = new Tunnel();
            if (p[0] == "W")
            {
                await tunnel.Start(0, p[1], ct);
                await Task.Delay(200, limit.Token);
                await client.ConnectAsync(IPAddress.Loopback, tunnel.LocalPort, limit.Token);
            }
            else if (p[0] == "R") await Relay(client, p[1], 2, data, limit.Token);
            else await client.ConnectAsync(host, port, limit.Token);
            using var tls = new SslStream(client.GetStream(), false, (_, cert, _, _) =>
                cert != null && CryptographicOperations.FixedTimeEquals(data.AsSpan(0, 32), cert.GetCertHash(HashAlgorithmName.SHA256)));
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "DeskPair" }, limit.Token);
            limit.CancelAfter(Timeout.Infinite);
            connected = true;
            await tls.WriteAsync(data.AsMemory(32), limit.Token);
            await session(tls);
        }
    }


}




