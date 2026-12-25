using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using static Style;

sealed record Feed(string Repository, string PublicKey)
{
    public static Feed Load()
    {
        using var config = typeof(Feed).Assembly.GetManifestResourceStream("DeskPair.Release") ?? throw new InvalidDataException();
        return JsonSerializer.Deserialize<Feed>(config) ?? throw new InvalidDataException();
    }
    public string Root => "https://github.com/" + Repository + "/releases/";
    public static Version Current
    {
        get
        {
            var v = typeof(Feed).Assembly.GetName().Version!;
            return new(v.Major, v.Minor, v.Build);
        }
    }
    // Tells rebuilds of one version apart. It is the fourth part of the file version and isn't shown.
    public static int CurrentBuild =>
        System.Version.TryParse(typeof(Feed).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version, out var v) ? Math.Max(0, v.Revision) : 0;
    public static string DisplayVersion => Current.ToString(Current.Build == 0 ? 2 : 3);
    sealed record Envelope(string Payload, string Signature);
    public Release Verify(byte[] bytes)
    {
        if (bytes.Length > 32768) throw new InvalidDataException();
        var envelope = JsonSerializer.Deserialize<Envelope>(bytes) ?? throw new InvalidDataException();
        var payload = Convert.FromBase64String(envelope.Payload);
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PublicKey), out _);
        if (!key.VerifyData(payload, Convert.FromBase64String(envelope.Signature), HashAlgorithmName.SHA256)) throw new CryptographicException();
        var item = JsonSerializer.Deserialize<Release>(payload) ?? throw new InvalidDataException();
        if (item.Repository != Repository || !Version.TryParse(item.Version, out var v) || v.Revision != -1 || v.ToString() != item.Version ||
            item.Size is <= 0 or > 536870912 || item.Build < 0 || item.Notes is not { Length: > 0 and <= 3000 } || item.Sha256 is not { Length: 64 } || !item.Sha256.All(char.IsAsciiHexDigit)) throw new InvalidDataException();
        return item with { SignedManifest = bytes };
    }
    static readonly HttpClient client = new(new SocketsHttpHandler { UseCookies = false, MaxAutomaticRedirections = 5, ConnectCallback = Connect }) { Timeout = Timeout.InfiniteTimeSpan };
    // A download host has several addresses and some networks cannot reach all of them.
    // .NET would wait about 20 seconds on a dead one, so each gets a few seconds before the next.
    static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        for (int i = 0; ; i++)
        {
            bool last = i >= addresses.Length - 1;
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (!last) limit.CancelAfter(3000);
            try
            {
                await socket.ConnectAsync(addresses[i], context.DnsEndPoint.Port, limit.Token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception e) when (!last && !ct.IsCancellationRequested && e is SocketException or OperationCanceledException) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
    }
    static async Task<HttpResponseMessage> Get(string address, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, address);
        req.Headers.UserAgent.ParseAdd("Fawntastiq-Updater/1");
        req.Headers.CacheControl = new() { NoCache = true };
        var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode || response.RequestMessage?.RequestUri?.Scheme != "https")
        {
            var status = response.StatusCode; response.Dispose(); throw new HttpRequestException("Release unavailable", null, status);
        }
        return response;
    }
    public async Task<Release> Latest(CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(20000);
        using var response = await Get(Root + "latest/download/update.json", deadline.Token);
        await response.Content.LoadIntoBufferAsync(32768, deadline.Token);
        return Verify(await response.Content.ReadAsByteArrayAsync(deadline.Token));
    }
    public async Task Download(Release item, string path, IProgress<int> progress, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromMinutes(15));
        string address = Root + "download/v" + item.Version + "/Fawntastiq-Portable.exe";
        if (await Shared(item, address, path, progress, deadline.Token)) return;
        using var response = await Get(address, deadline.Token);
        using var input = await response.Content.ReadAsStreamAsync(deadline.Token);
        await item.Copy(input, path, progress, deadline.Token);
    }
    // The download host has several servers, and their speeds differ many times over on some
    // networks. Taking small pieces from all of them lets the fast ones do more of the work.
    static async Task<bool> Shared(Release item, string address, string path, IProgress<int> progress, CancellationToken ct)
    {
        var servers = new List<HttpClient>();
        try
        {
            Uri file;
            using (var first = await Get(address, ct)) file = first.RequestMessage!.RequestUri!;
            // Through a proxy there is only the proxy to connect to.
            if (HttpClient.DefaultProxy.GetProxy(file) is { } proxy && proxy != file) return false;
            var addresses = await Dns.GetHostAddressesAsync(file.Host, ct);
            if (addresses.Length < 2) return false;
            foreach (var ip in addresses.Take(8)) servers.Add(Pinned(ip));
            return await item.Gather(servers.Select(s => Source(s, file)).ToArray(), path, progress, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or IOException or SocketException or OperationCanceledException) { return false; }
        finally { foreach (var server in servers) server.Dispose(); }
    }
    static HttpClient Pinned(IPAddress ip) => new(new SocketsHttpHandler
    {
        UseCookies = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(3),
        ConnectCallback = async (context, ct) =>
        {
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await socket.ConnectAsync(ip, context.DnsEndPoint.Port, ct); return new NetworkStream(socket, ownsSocket: true); }
            catch { socket.Dispose(); throw; }
        }
    }) { Timeout = Timeout.InfiniteTimeSpan };
    static Func<long, byte[], CancellationToken, Task> Source(HttpClient server, Uri file) => async (at, piece, ct) =>
    {
        // Give up on silence, not on slowness.
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct); quiet.CancelAfter(15000);
        using var req = new HttpRequestMessage(HttpMethod.Get, file);
        req.Headers.UserAgent.ParseAdd("Fawntastiq-Updater/1");
        req.Headers.Range = new(at, at + piece.Length - 1);
        using var response = await server.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, quiet.Token);
        if (response.StatusCode != HttpStatusCode.PartialContent) throw new HttpRequestException("Partial download unavailable");
        using var body = await response.Content.ReadAsStreamAsync(quiet.Token);
        for (int got = 0; got < piece.Length;)
        {
            int count = await body.ReadAsync(piece.AsMemory(got), quiet.Token);
            if (count == 0) throw new IOException();
            got += count; quiet.CancelAfter(15000);
        }
    };
}

sealed record Release(string Repository, string Version, string Notes, long Size, string Sha256)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public byte[]? SignedManifest { get; init; }
    public int Build { get; init; }
    // What "Skip version" remembers, so a later build of a skipped version is offered again.
    [System.Text.Json.Serialization.JsonIgnore]
    public string Id => Build > 0 ? Version + "+" + Build : Version;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool SameVersion => Numbers == Feed.Current;
    System.Version Numbers
    {
        get
        {
            var v = System.Version.Parse(Version);
            return new(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }
    public bool Newer => Numbers > Feed.Current || SameVersion && Build > Feed.CurrentBuild;
    public async Task Copy(Stream input, string path, IProgress<int> progress, CancellationToken ct)
    {
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[131072]; long bytes = 0; int last = -1;
        while (true)
        {
            int count = await input.ReadAsync(buffer, ct);
            if (count == 0) break;
            bytes += count; if (bytes > Size) throw new InvalidDataException();
            hash.AppendData(buffer, 0, count);
            await file.WriteAsync(buffer.AsMemory(0, count), ct);
            int percent = (int)(100 * bytes / Size);
            if (percent != last) { last = percent; progress.Report(percent); }
        }
        if (bytes != Size || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), Convert.FromHexString(Sha256))) throw new CryptographicException();
        await file.FlushAsync(ct);
    }
    internal const int Piece = 1048576;
    // Fills the file from several sources at once. A source that fails twice in a row is dropped
    // and its piece goes back for another. False means the sources could not finish the job.
    internal async Task<bool> Gather(Func<long, byte[], CancellationToken, Task>[] sources, string path, IProgress<int> progress, CancellationToken ct)
    {
        var pieces = new System.Collections.Concurrent.ConcurrentQueue<long>();
        for (long at = 0; at < Size; at += Piece) pieces.Enqueue(at);
        long done = 0; int last = -1; bool complete = false; var gate = new object();
        try
        {
            using (var file = File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, FileOptions.Asynchronous))
            {
                async Task Work(Func<long, byte[], CancellationToken, Task> source)
                {
                    for (int failures = 0; failures < 2 && Interlocked.Read(ref done) < Size;)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!pieces.TryDequeue(out long at)) { await Task.Delay(100, ct); continue; }
                        try
                        {
                            var piece = new byte[Math.Min(Piece, Size - at)];
                            await source(at, piece, ct);
                            await RandomAccess.WriteAsync(file, piece, at, ct);
                            failures = 0;
                            lock (gate)
                            {
                                int percent = (int)(100 * Interlocked.Add(ref done, piece.Length) / Size);
                                if (percent != last) { last = percent; progress.Report(percent); }
                            }
                        }
                        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or IOException or SocketException or OperationCanceledException)
                        { pieces.Enqueue(at); failures++; }
                    }
                }
                // Several connections to each: one alone is often held far below what the line can take.
                await Task.WhenAll(Enumerable.Repeat(sources, 4).SelectMany(all => all).Select(Work).ToArray());
            }
            if (done != Size) return false;
            ValidateFile(path);
            return complete = true;
        }
        finally
        {
            if (!complete) try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
    public void ValidateFile(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length != Size || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(input), Convert.FromHexString(Sha256))) throw new CryptographicException();
    }
}

static class Upgrade
{
    public const string Instance = @"Local\DeskPair.Main";
    static string Event(string id) => @"Local\DeskPair.Upgrade." + id;
    public static string? Ticket(string[] args) => args.Length == 2 && args[0] == "--update-handoff" && Guid.TryParseExact(args[1], "N", out _) ? args[1] : null;
    public static bool Acknowledge(string id, Mutex instance)
    {
        try
        {
            using var ready = EventWaitHandle.OpenExisting(Event(id));
            using var commit = EventWaitHandle.OpenExisting(Event(id) + ".commit");
            ready.Set();
            if (!commit.WaitOne(35000)) return false;
            try { if (!instance.WaitOne(15000)) return false; } catch (AbandonedMutexException) { }
            return true;
        }
        catch (WaitHandleCannotBeOpenedException) { return false; }
    }
    public static async Task CleanBackup(string id)
    {
        string backup = Environment.ProcessPath + "." + id + ".previous";
        for (int i = 0; i < 10; i++)
        {
            await Task.Delay(1000);
            try { File.Delete(backup); File.Delete(Environment.ProcessPath + "." + id + ".updater.exe"); return; } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
    // Run a temporary copy of this version. Keep the original open until the
    // helper has independently authenticated the signed download.
    public static async Task PrepareRestart(Release item, string staged, string id)
    {
        string current = Environment.ProcessPath!;
        string helper = current + "." + id + ".updater.exe";
        string manifest = staged + ".json";
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, Event(id) + ".prepared");
        using var commit = new EventWaitHandle(false, EventResetMode.ManualReset, Event(id) + ".exit");
        bool transferred = false;
        try
        {
            if (!item.Newer || item.SignedManifest == null) throw new InvalidDataException();
            await File.WriteAllBytesAsync(manifest, item.SignedManifest);
            await Task.Run(() => File.Copy(current, helper, false));
            using var guard = File.OpenRead(helper);
            using var original = File.OpenRead(current);
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(guard), SHA256.HashData(original)))
                throw new CryptographicException();
            var info = new ProcessStartInfo(helper) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(current)! };
            info.ArgumentList.Add("--prepare-update");
            info.ArgumentList.Add(id);
            info.ArgumentList.Add(Environment.ProcessId.ToString());
            using var worker = Process.Start(info) ?? throw new IOException();
            var timer = Stopwatch.StartNew();
            while (!ready.WaitOne(0))
            {
                if (worker.HasExited) throw new IOException("Update helper could not start or verify the download.");
                if (timer.Elapsed.TotalSeconds > 60) throw new TimeoutException();
                await Task.Delay(100);
            }
            if (worker.HasExited || !commit.Set()) throw new IOException("Update helper exited early.");
            transferred = true;
        }
        finally
        {
            if (!transferred) { RemoveTemporary(helper); RemoveTemporary(manifest); }
        }
    }
    static void RemoveTemporary(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
    public static void FinishRestart(string[] args)
    {
        if (args.Length != 3 || !Guid.TryParseExact(args[1], "N", out _) || !int.TryParse(args[2], out int pid)) return;
        string id = args[1];
        string helper = Environment.ProcessPath!;
        string suffix = "." + id + ".updater.exe";
        if (!helper.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return;
        string current = helper[..^suffix.Length];
        string staged = current + "." + id + ".partial";
        bool committed = false;
        try
        {
            using var parent = Process.GetProcessById(pid);
            if (!string.Equals(parent.MainModule?.FileName, current, StringComparison.OrdinalIgnoreCase)) return;
            using var ready = EventWaitHandle.OpenExisting(Event(id) + ".prepared");
            using var exit = EventWaitHandle.OpenExisting(Event(id) + ".exit");
            using var instance = Mutex.OpenExisting(Instance);
            var item = Feed.Load().Verify(File.ReadAllBytes(staged + ".json"));
            if (!item.Newer) return;
            item.ValidateFile(staged);
            ready.Set();
            if (!exit.WaitOne(65000)) return;
            committed = true;
            if (!parent.WaitForExit(30000)) throw new TimeoutException();
            try { if (!instance.WaitOne(5000)) throw new TimeoutException(); } catch (AbandonedMutexException) { }
            try
            {
                item.ValidateFile(staged);
                Install(item, staged, id, current).GetAwaiter().GetResult();
            }
            finally { instance.ReleaseMutex(); }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (committed)
                FawnPrompt.Show(null, UpdateFailure(ex, current), "Fawntastiq update");
        }
        finally
        {
            if (committed) { RemoveTemporary(staged); RemoveTemporary(staged + ".json"); }
        }
    }
    public static string UpdateFailure(Exception ex, string current)
    {
        if (!File.Exists(current)) return "Restore the .previous file beside the app before reopening.";
        return ex switch
        {
            InvalidDataException or CryptographicException => "Verification failed. Download the release again.",
            TimeoutException => "Restart timed out. Close Fawntastiq and reopen it from its folder.",
            UnauthorizedAccessException => "Windows denied access. Use a writable folder or the installer.",
            IOException when (ex.HResult & 65535) is 32 or 33 => "Windows has locked a file. Close other copies and retry.",
            IOException when (ex.HResult & 65535) is 39 or 112 => "Free some disk space and try again.",
            System.ComponentModel.Win32Exception w => $"Windows could not start the update (error {w.NativeErrorCode}). Try the installer.",
            _ => $"Update could not finish ({ex.HResult:X8}). Use the installer from GitHub."
        };
    }
    internal static async Task Replace(string current, string staged, string id, Func<Task> launch)
    {
        string backup = current + "." + id + ".previous";
        for (int attempt = 0; ; attempt++)
        {
            try { File.Replace(staged, current, backup); break; }
            catch (IOException e) when (attempt < 12 && (e.HResult & 65535) is 32 or 33 && !File.Exists(backup))
            { await Task.Delay(250).ConfigureAwait(false); }
        }
        try
        {
            await launch().ConfigureAwait(false);
        }
        catch
        {
            File.Replace(backup, current, staged);
            throw;
        }
    }
    public static async Task Install(Release item, string path, string id, string? target = null)
    {
        if (!item.Newer) throw new InvalidDataException();
        string current = target ?? Environment.ProcessPath!;
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, Event(id));
        using var commit = new EventWaitHandle(false, EventResetMode.ManualReset, Event(id) + ".commit");
        await Replace(current, path, id, async () =>
        {
            // Deny writes and renames between validation and process creation.
            using var verified = File.OpenRead(current);
            item.ValidateFile(current);
            var info = new ProcessStartInfo(current) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(current)! };
            info.ArgumentList.Add("--update-handoff"); info.ArgumentList.Add(id);
            using var child = Process.Start(info) ?? throw new IOException();
            var watch = Stopwatch.StartNew();
            while (!ready.WaitOne(0))
            {
                if (child.HasExited) throw new IOException();
                if (watch.Elapsed.TotalSeconds > 45) throw new TimeoutException();
                await Task.Delay(100).ConfigureAwait(false);
            }
            if (child.HasExited || !commit.Set()) throw new IOException();
        }).ConfigureAwait(false);
    }
}

