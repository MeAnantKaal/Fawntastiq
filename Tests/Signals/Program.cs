if(args.Contains("--identity")){
    string saved;
    using(var first=new Device()){saved=first.Id;}
    using var second=new Device();
    if(saved!=second.Id || !second.Make("view",saved,Guid.NewGuid().ToString("N")).Valid(saved))throw new Exception();
    Console.WriteLine("Windows device ID reopened and signed successfully");
    return;
}
using var a=new Device(false);
using var b=new Device(false);
var mail=new Mailbox();
using var limit=new CancellationTokenSource(30000);
var ct=limit.Token;
var ready=new TaskCompletionSource();
var got=new TaskCompletionSource<Signal>();
var listener=mail.Listen(b.Id,x=>{if(x)ready.TrySetResult();},s=>got.TrySetResult(s),ct);
await ready.Task.WaitAsync(ct);
Console.WriteLine("Online");
var message=a.Make("view",b.Id,Guid.NewGuid().ToString("N"),"test");
if(!message.Valid(b.Id)||(message with{Kind="control"}).Valid(b.Id))throw new Exception("Signature");
await mail.Send(message,ct);
if(await got.Task.WaitAsync(ct)!=message)throw new Exception();
Console.WriteLine("Signed loopback passed");
limit.Cancel();

