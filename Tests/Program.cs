using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(440));
var ct = timeout.Token;
var code = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
var count=args.Contains("--long") ? 32 : args.Contains("--short") ? 4 : 1;
var host = Link.Host(args.FirstOrDefault(a=>!a.StartsWith("--")) ?? "",false,s=>{code.SetResult(s);return Task.CompletedTask;},async stream=>{
    for(int i=0;i<count;i++){
    await stream.WriteAsync("test"u8.ToArray(),ct);
    var buf = new byte[4];
    await stream.ReadExactlyAsync(buf,ct);
    if (!buf.SequenceEqual("test"u8.ToArray())) throw new IOException();
    await stream.WriteAsync(buf,ct);
    Console.WriteLine($"Echo {i+1} at {DateTime.UtcNow:T}");
    await Task.Delay(i+1<count ? 10000 : 1000);
    }
},ct);
await Task.WhenAny(host,code.Task);
if(host.IsCompleted) await host;
Console.WriteLine("Invite created " + (await code.Task).Split('@')[1]);
await Task.Delay(5000);

var join = Link.Join(await code.Task,async stream=>{
    for(int i=0;i<count;i++){
    var buf = new byte[4];
    await stream.ReadExactlyAsync(buf,ct);
    await stream.WriteAsync(buf,ct);
    await stream.ReadExactlyAsync(buf,ct);
    }
},ct);
await Task.WhenAny(host,join).Unwrap();
await Task.WhenAll(host,join);
Console.WriteLine("Round trip OK");







