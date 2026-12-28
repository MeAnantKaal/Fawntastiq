using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

// Wake-on-LAN. A PC sends its adapter addresses in an approved session; connecting to it later
// broadcasts the standard wake packet on this network first.
static class Wake
{
    const int Most = 4;
    static readonly string[] Virtual = ["virtual", "hyper-v", "vpn", "tap-", "bluetooth", "loopback"];
    static IEnumerable<NetworkInterface> Cards() => NetworkInterface.GetAllNetworkInterfaces().Where(n =>
        n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.Wireless80211
        && !Virtual.Any(word => n.Description.Contains(word, StringComparison.OrdinalIgnoreCase)));
    // Six bytes for each adapter, the connected ones first.
    public static byte[] Adapters()
    {
#if SMOKE || PLAYGROUND
        return [2, 0, 0, 0, 0, 1];
#else
        try
        {
            return Cards().OrderByDescending(n => n.OperationalStatus == OperationalStatus.Up)
                .Select(n => n.GetPhysicalAddress().GetAddressBytes())
                .Where(a => a.Length == 6 && a.Any(b => b != 0))
                .DistinctBy(System.Convert.ToHexString).Take(Most).SelectMany(a => a).ToArray();
        }
        catch (NetworkInformationException) { return []; }
#endif
    }
    public static List<string> Clean(List<string>? saved) =>
        (saved ?? []).Where(a => a is { Length: 12 } && a.All(char.IsAsciiHexDigit)).Distinct().Take(Most).ToList();
    public static byte[] Packet(string adapter)
    {
        var address = System.Convert.FromHexString(adapter);
        var packet = new byte[102];
        packet.AsSpan(0, 6).Fill(0xFF);
        for (int i = 6; i < packet.Length; i += 6) address.CopyTo(packet, i);
        return packet;
    }
    public static void Send(IReadOnlyList<string> adapters)
    {
        try
        {
            foreach (var card in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
                foreach (var item in card.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && a.PrefixLength > 0))
                {
                    byte[] ip = item.Address.GetAddressBytes(), mask = item.IPv4Mask.GetAddressBytes();
                    var everyone = new IPAddress(ip.Select((b, i) => (byte)(b | ~mask[i])).ToArray());
                    try
                    {
                        using var socket = new UdpClient(new IPEndPoint(item.Address, 0)) { EnableBroadcast = true };
                        foreach (var adapter in adapters)
                        {
                            var packet = Packet(adapter);
                            socket.Send(packet, packet.Length, new IPEndPoint(everyone, 9));
                        }
                    }
                    catch (SocketException) { }
                }
        }
        catch (NetworkInformationException) { }
    }
}
