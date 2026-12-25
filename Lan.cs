using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Security.Cryptography;

sealed class Lan : Mailbox
{
    const int Port = 47353;
    static readonly IPAddress Group = IPAddress.Parse("239.255.73.53");
    readonly List<(IPAddress ip, uint mask)> interfaces = [];
    readonly Dictionary<string, (IPAddress local, IPAddress peer)> paths = new();

    public string Local(Signal s) => paths[s.Token].local.ToString();
    public bool Allowed(Signal s, string invite)
    {
        string[] p = invite.Split('@');
        return p.Length == 3 && p[0] == "D" && IPEndPoint.TryParse(p[1], out var endpoint)
            && endpoint.Port >= 1024 && endpoint.Address.Equals(paths[s.Token].peer)
            && p[1] == endpoint.ToString();
    }

    public override async Task Send(Signal s, CancellationToken ct)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(s);
        bool sent = false;
        foreach (var link in interfaces.ToArray())
        {
            try
            {
                using var sender = new UdpClient(new IPEndPoint(link.ip, 0));
                sender.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, link.ip.GetAddressBytes());
                sender.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
                await sender.SendAsync(data, new IPEndPoint(Group, Port), ct);
                sent = true;
            }
            catch (SocketException) { }
        }
        if (!sent) throw new IOException("No local network");
    }
    public override async Task Listen(string id, Action<bool> status, Action<Signal> receive, CancellationToken ct)
    {
        static uint Bits(IPAddress ip) => BitConverter.ToUInt32(ip.GetAddressBytes());
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var socket = new UdpClient(AddressFamily.InterNetwork);
                socket.ExclusiveAddressUse = false;
                socket.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                socket.Client.Bind(new IPEndPoint(IPAddress.Any, Port));
                interfaces.Clear();
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.SupportsMulticast && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
                    foreach (var item in nic.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && a.PrefixLength > 0))
                    {
                        try
                        {
                            socket.JoinMulticastGroup(Group, item.Address);
                            interfaces.Add((item.Address, Bits(item.IPv4Mask)));
                        }
                        catch (SocketException) { }
                    }
                status(interfaces.Count != 0);
                while (interfaces.Count != 0)
                {
                    var packet = await socket.ReceiveAsync(ct);
                    if (packet.Buffer.Length > 2048) continue;
                    var peer = packet.RemoteEndPoint.Address;
                    var link = interfaces.FirstOrDefault(i => (Bits(peer) & i.mask) == (Bits(i.ip) & i.mask));
                    if (link.ip == null) continue;
                    try
                    {
                        var s = JsonSerializer.Deserialize<Signal>(packet.Buffer);
                        if (s == null || !s.Valid(id)) continue;
                        if (paths.Count >= 256) paths.Remove(paths.Keys.First());
                        paths[s.Token] = (link.ip, peer);
                        receive(s);
                    }
                    catch (Exception e) when (e is ArgumentException or JsonException or FormatException or CryptographicException or InvalidOperationException) { }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e) when (e is SocketException or NetworkInformationException) { status(false); }
            await Task.Delay(3000, ct);
        }
    }
}
