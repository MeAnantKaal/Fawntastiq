// This runs inside the authenticated TLS tunnel. Each side sends heartbeats
// until the direct route stops, then writes one final takeover byte. Both
// markers must be consumed before the stream carries media or input.
static class Standby
{
    const byte Idle = 1, TakeOver = 2;
    public static async Task Wait(Stream stream, Task direct, Action switchNow, Action ready, CancellationToken ct)
    {
        using var life = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = life.Token;
        life.CancelAfter(8000);
        async Task Send()
        {
            while (!direct.IsCompleted)
            {
                await stream.WriteAsync(new byte[] { Idle }, token);
                await Task.WhenAny(direct, Task.Delay(2000, token));
                token.ThrowIfCancellationRequested();
            }
            await direct;
            await stream.WriteAsync(new byte[] { TakeOver }, token);
        }
        async Task Receive()
        {
            byte[] marker = new byte[1];
            bool first = true;
            while (true)
            {
                await stream.ReadExactlyAsync(marker, token);
                if (marker[0] == TakeOver) { switchNow(); return; }
                if (marker[0] != Idle) throw new InvalidDataException("Invalid standby message");
                life.CancelAfter(8000);
                if (first) { ready(); first = false; }
            }
        }
        var send = Send();
        var receive = Receive();
        try
        {
            await Task.WhenAny(send, receive).Unwrap();
            await Task.WhenAll(send, receive);
        }
        finally
        {
            life.Cancel();
            try { await Task.WhenAll(send, receive); } catch { }
        }
    }
}
