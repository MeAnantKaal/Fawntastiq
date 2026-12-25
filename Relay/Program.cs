using System.Net;
using System.Net.Sockets;
using System.Collections.Concurrent;

var waiting = new ConcurrentDictionary<string, TaskCompletionSource<TcpClient>>();
var slots = new SemaphoreSlim(256);
var listener = new TcpListener(IPAddress.Any, args.Length == 0 ? 47351 : int.Parse(args[0]));
listener.Start();
Console.WriteLine($"Fawntastiq relay listening on {listener.LocalEndpoint}");
while (true)
{
    await slots.WaitAsync();
    var client = await listener.AcceptTcpClientAsync();
    _ = Serve(client);
}

async Task Serve(TcpClient client)
{
    bool transferred = false;
    try
    {
        client.NoDelay = true;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var hello = new byte[17];
        var stream = client.GetStream();
        await stream.ReadExactlyAsync(hello,timeout.Token);
        var id = Convert.ToHexString(hello,1,16);
        if (hello[0] == 2)
        {
            transferred = waiting.TryGetValue(id,out var match) && match.TrySetResult(client);
            return;
        }
        if (hello[0] != 1) return;
        var pair = new TaskCompletionSource<TcpClient>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!waiting.TryAdd(id,pair)) return;
        try
        {
            await stream.WriteAsync(new byte[]{1},timeout.Token);
            // Only pending invitations expire. Never impose a session deadline.
            using var expiry = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            using var cancel = expiry.Token.Register(() => pair.TrySetCanceled());
            while (!pair.Task.IsCompleted)
            {
                if (client.Client.Poll(0,SelectMode.SelectRead)) pair.TrySetCanceled();
                await Task.WhenAny(pair.Task, Task.Delay(250));
            }
            using var peer = await pair.Task;
            waiting.TryRemove(id,out _);
            var other = peer.GetStream();
            await stream.WriteAsync(new byte[]{2});
            await Task.WhenAny(stream.CopyToAsync(other),other.CopyToAsync(stream));
        }
        finally
        {
            if (waiting.TryGetValue(id,out var current) && current == pair)
            {
                waiting.TryRemove(id,out _);
                if (!pair.TrySetCanceled() && pair.Task.IsCompletedSuccessfully) pair.Task.Result.Dispose();
            }
        }
    }
    catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException) {}
    finally { if (!transferred) client.Dispose(); slots.Release(); }
}
