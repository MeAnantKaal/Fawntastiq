using System.Security.Cryptography;
using System.Text.Json;

static class UpdateTests
{
    public static bool Run(string[] args)
    {
        if(Upgrade.Ticket(args) is string id){
            using var mutex=Mutex.OpenExisting(@"Local\DeskPair.Smoke."+id);
            if(!Upgrade.Acknowledge(id,mutex))throw new Exception("Handoff failed");
            using var signal=EventWaitHandle.OpenExisting(@"Local\Fawntastiq.TestReady."+id);
            signal.Set();
            mutex.ReleaseMutex();
            return true;
        }
        if(args.Contains("--verify-release")){
            var settings=JsonSerializer.Deserialize<Feed>(File.ReadAllBytes("ReleaseSettings.json"))!;
            var release=settings.Verify(File.ReadAllBytes("release/update.json"));
            release.ValidateFile("release/Fawntastiq.exe");
            Console.WriteLine("Verified signed version "+release.Version+" for "+release.Repository+" size "+release.Size);
            return true;
        }
        // Times a real download of the published release.
        if(args.Contains("--download")){
            var live=JsonSerializer.Deserialize<Feed>(File.ReadAllBytes("ReleaseSettings.json"))!;
            var latest=live.Latest(default).GetAwaiter().GetResult();
            string target="obj/download-"+Guid.NewGuid().ToString("N");
            var clock=System.Diagnostics.Stopwatch.StartNew();
            live.Download(latest,target,new Progress<int>(),default).GetAwaiter().GetResult();
            latest.ValidateFile(target); File.Delete(target);
            Console.WriteLine($"Downloaded {latest.Size/1048576d:0.0} MB in {clock.Elapsed.TotalSeconds:0.0}s = {latest.Size/1048576d/clock.Elapsed.TotalSeconds:0.00} MB/s");
            return true;
        }
        if(!args.Contains("--updater"))return false;
        var path=Environment.ProcessPath!;
        if(!path.EndsWith("Smoke.exe",StringComparison.OrdinalIgnoreCase))throw new Exception("Use the test apphost");
        string ticket=Guid.NewGuid().ToString("N");
        using var gate=new Mutex(true,@"Local\DeskPair.Smoke."+ticket);
        byte[] data=File.ReadAllBytes(path);
        var releaseInfo=new Release("test/repo","99.0.0","Example",data.Length,Convert.ToHexString(SHA256.HashData(data)));
        using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var feed=new Feed(releaseInfo.Repository,Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
        byte[] payload=JsonSerializer.SerializeToUtf8Bytes(releaseInfo);
        byte[] signature=key.SignData(payload,HashAlgorithmName.SHA256);
        byte[] Envelope()=>JsonSerializer.SerializeToUtf8Bytes(new{Payload=Convert.ToBase64String(payload),Signature=Convert.ToBase64String(signature)});
        var item=feed.Verify(Envelope());
        if((item with{Version="1.0"}).Newer || (item with{Version="1.0.0"}).Newer)throw new Exception("Equivalent base versions");
        // A rebuild of the running version is offered only when its build number is higher.
        var same=item with{Version=Feed.Current.ToString(3)};
        if((same with{Build=Feed.CurrentBuild}).Newer||!(same with{Build=Feed.CurrentBuild+1}).Newer)throw new Exception("Build ordering");
        if((same with{Version="0.1.0",Build=999}).Newer)throw new Exception("Old version with a high build");
        if(!item.Newer||(item with{Version="0.1.0"}).Newer)throw new Exception("Version ordering");
        signature[0]^=1;
        try{feed.Verify(Envelope());throw new Exception("Changed signature accepted");}catch(CryptographicException){}
        string temp=path+"."+ticket+".stage";
        void Copy(byte[] bytes,string file)=>item.Copy(new MemoryStream(bytes),file,new Progress<int>(),default).GetAwaiter().GetResult();
        try{Copy(data[..^1],temp+".short");throw new Exception("Truncated update accepted");}catch(CryptographicException){}finally{File.Delete(temp+".short");}
        Copy(data,temp);
        // Pieces from several sources: one dead, one that fails now and then, one sound.
        var big=new byte[Release.Piece*5+321];new Random(7).NextBytes(big);
        var whole=releaseInfo with{Size=big.Length,Sha256=Convert.ToHexString(SHA256.HashData(big))};
        Func<long,byte[],CancellationToken,Task> sound=async(at,piece,ct)=>{await Task.Delay(5,ct);Array.Copy(big,at,piece,0,piece.Length);};
        Func<long,byte[],CancellationToken,Task> dead=(_,_,_)=>Task.FromException(new IOException("unreachable"));
        int calls=0;
        Func<long,byte[],CancellationToken,Task> patchy=(at,piece,ct)=>++calls%2==0?dead(at,piece,ct):sound(at,piece,ct);
        string shared=path+"."+ticket+".shared";
        if(!whole.Gather([dead,patchy,sound],shared,new Progress<int>(),default).GetAwaiter().GetResult())throw new Exception("Shared download unfinished");
        if(!File.ReadAllBytes(shared).AsSpan().SequenceEqual(big))throw new Exception("Shared download contents");
        File.Delete(shared);
        if(whole.Gather([dead,dead],shared,new Progress<int>(),default).GetAwaiter().GetResult()||File.Exists(shared))throw new Exception("All sources dead");
        try{whole.Gather([(_,_,_)=>Task.CompletedTask],shared,new Progress<int>(),default).GetAwaiter().GetResult();throw new Exception("Wrong pieces accepted");}catch(CryptographicException){}
        if(File.Exists(shared))throw new Exception("Rejected download left behind");
        string test=path+"."+ticket+".dummy";
        File.WriteAllText(test,"original");
        try{Upgrade.Replace(test,temp,ticket,()=>Task.FromException(new IOException("startup failed"))).GetAwaiter().GetResult();throw new Exception("No rollback");}catch(IOException){}
        if(File.ReadAllText(test)!="original")throw new Exception("Rollback failed");
        File.Delete(test);
        using var restarted=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\Fawntastiq.TestReady."+ticket);
        Upgrade.Install(item,temp,ticket).GetAwaiter().GetResult();
        gate.ReleaseMutex();
        if(!restarted.WaitOne(10000))throw new Exception("No start signal");
        item.ValidateFile(path);
        Console.WriteLine("Signature, truncation, version, rollback, running EXE replacement and restart passed");
        return true;
    }
}
