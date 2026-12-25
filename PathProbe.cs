// Older hosts periodically propose WebRTC upgrades over the live tunnel.
// Read the complete proposal and reply with its sequence number and no SDP.
// This keeps the existing Cloudflare stream intact without initiating ICE.
static class PathProbe
{
    public static async Task<byte[]> Decline(Stream stream, CancellationToken ct)
    {
        var size = new byte[4];
        await stream.ReadExactlyAsync(size, ct);
        int count = BitConverter.ToInt32(size);
        if (count is < 4 or > 32772) throw new InvalidDataException();
        var proposal = new byte[count];
        await stream.ReadExactlyAsync(proposal, ct);
        var reply = new byte[17];
        reply[0] = 8;
        BitConverter.TryWriteBytes(reply.AsSpan(9), 4);
        proposal.AsSpan(0,4).CopyTo(reply.AsSpan(13));
        return reply;
    }
}
