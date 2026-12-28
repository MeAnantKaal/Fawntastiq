using System.Security.Cryptography;
using System.Text;

sealed partial class Home
{
    bool remoteEnded, adaptive;
    internal RtcStream? CurrentDirect { get; private set; }
    internal bool StandbyReady { get; private set; }
    Func<Signal, bool>? interruptTunnel;
#if SMOKE
    internal bool FailFirstTunnel;
#endif

    // Keep consent, the viewer and the host access decision above the individual
    // streams. Each new stream starts with a complete frame and fresh input state.
    async Task Internet(Signal peer, RSA rsa, bool host, bool mode, RtcStream? direct, string? invite,
        Action<Signal> connected, CancellationTokenSource session)
    {
        adaptive = true;
        peerKey = peer.Key;
        var ct = session.Token;
        var access = SessionAccess(mode);
        Viewer? viewer = null;
        RtcStream? next = direct;
        int serial = 0, retryDelay = 15000;
        Task primary = Task.CompletedTask;
        CancellationTokenSource? activeRtc = null;
        var quality = new AdaptiveQuality();
        void Backup(bool ready)
        {
            StandbyReady = ready;
            if (ready) retryDelay = 15000;
            if (activeRtc == null || activeRtc.IsCancellationRequested || ct.IsCancellationRequested) return;
            activeRtc.CancelAfter(ready ? 2000 : 12000);
            Text = ready ? "Fawntastiq · Direct WebRTC · Backup ready" : "Fawntastiq · Direct WebRTC · Preparing backup";
            if (viewer is { IsDisposed: false }) viewer.Text = Text;
        }
        void Status(string route)
        {
            Route = route;
            if (!IsDisposed) Text = "Fawntastiq · " + route;
            if (viewer is { IsDisposed: false }) { viewer.Text = Text; viewer.SetRoute(route); }
        }
        void Recovering()
        {
            if (ct.IsCancellationRequested) return;
            if (access.Pending) access.Decide(false);
            if (viewer is { IsDisposed: false }) viewer.PauseInput();
            Diagnostics.Add(EventCode.Recovery); Status("Reconnecting…");
            session.CancelAfter(TimeSpan.FromMinutes(2));
        }
        async Task Use(Stream transport)
        {
            ct.ThrowIfCancellationRequested();
            bool rtc = transport is RtcStream;
            if (!established)
            {
                connected(peer);
                if (host)
                {
                    access.Changed += () => SharingPage(access);
                    SharingPage(access);
                }
                else
                {
                    viewer = NewViewer(false); viewer.OnName(RecordName); viewer.OnAdapters(RecordAdapters);
                    viewer.FormClosed += (_, _) => StopSession();
                    Hide(); viewer.Show();
                }
            }
            session.CancelAfter(Timeout.Infinite);
            Status(rtc ? "Direct WebRTC" : "Cloudflare"); usage.Route(Route); Diagnostics.Add(rtc ? EventCode.Direct : EventCode.Relay);
            long since = Environment.TickCount64; bool recorded = false;
            CurrentDirect = transport as RtcStream;
            using var path = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (rtc) { activeRtc = path; Backup(false); }
            void Progress()
            {
                path.CancelAfter(rtc && StandbyReady ? 2000 : 12000);
                if (!recorded && Environment.TickCount64 - since >= 5000) { recorded = true; RememberRoute(Route); }
            }
            Progress();
            pathChanged = () => path.CancelAfter(rtc && StandbyReady ? 1800 : 2400);
            var media = host ? Sharing.Run(transport, access.Control, path.Token, access, Progress, quality)
                             : viewer!.Run(transport, path.Token, progress: Progress, tunnel: !rtc);
            try { await media; }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
                if (!ct.IsCancellationRequested) Console.WriteLine("Route lost: " + Route);
            }
            finally
            {
                pathChanged = null; path.Cancel();
                if (rtc) { activeRtc = null; StandbyReady = false; }
                CurrentDirect = null;
                Recovering();
            }
        }

        async Task DirectMedia(RtcStream channel)
        {
            using (channel)
            {
                try { await Use(channel); }
                catch { session.Cancel(); throw; }
            }
        }

        async Task Publish(string address)
        {
            var blob = rsa.Encrypt(Encoding.UTF8.GetBytes(address), RSAEncryptionPadding.OaepSHA256);
            string payload = Convert.ToBase64String(blob);
            string kind = established ? "resume" : "ready";
            if (established) payload = (++serial) + "." + payload;
            await mail.Send(identity.Make(kind, peer.From, token, payload), ct);
        }
        async Task<string?> WaitForTunnel()
        {
            while (true)
            {
                var signal = await inbox!.Reader.ReadAsync(ct);
                if (signal.Key != peer.Key || signal.Token != token) continue;
                if (signal.Kind == "offer" && primary.IsCompleted)
                {
                    next = await ConnectPeer(signal, rsa, false, ct);
                    if (next != null) return null;
                    continue;
                }
                if (signal.Kind == "ready" && !established)
                {
                    var first = Encoding.UTF8.GetString(rsa.Decrypt(Convert.FromBase64String(signal.Payload), RSAEncryptionPadding.OaepSHA256));
                    if (!first.StartsWith("W@", StringComparison.Ordinal)) throw new InvalidDataException();
                    return first;
                }
                if (signal.Kind != "resume") continue;
                var parts = signal.Payload.Split('.');
                if (parts.Length != 2 || !int.TryParse(parts[0], out int n) || n <= serial) continue;
                string address = Encoding.UTF8.GetString(rsa.Decrypt(Convert.FromBase64String(parts[1]), RSAEncryptionPadding.OaepSHA256));
                if (!address.StartsWith("W@", StringComparison.Ordinal)) throw new InvalidDataException();
                serial = n;
                return address;
            }
        }
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (next != null)
                {
                    var current = next;
                    next = null;
                    primary = DirectMedia(current);
                    ct.ThrowIfCancellationRequested();
                }
                bool serving = false;
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
                attempt.CancelAfter(55000);
                // Only interrupt a pending connection. A late signal must never stop live media.
                bool dialing = false;
                interruptTunnel = signal =>
                {
                    if (!dialing || !primary.IsCompleted) return false;
                    if (host && signal.Kind == "fallback") { attempt.Cancel(); return true; }
                    if (!host && signal.Kind == "offer" && inbox!.Writer.TryWrite(signal))
                    {
                        attempt.Cancel(); return true;
                    }
                    return false;
                };
                async Task Tunnel(Stream stream)
                {
                    dialing = false;
                    attempt.CancelAfter(Timeout.Infinite);
                    try
                    {
                        await Standby.Wait(stream, primary, () => activeRtc?.Cancel(), () => Backup(true), attempt.Token);
                    }
                    finally { Backup(false); }
                    ct.ThrowIfCancellationRequested();
                    serving = true;
                    await Use(stream);
                }
                try
                {
                    if (host)
                    {
                        if (established && primary.IsCompleted) await Task.Delay(500, ct);
                        dialing = true;
#if SMOKE
                        if (FailFirstTunnel) { FailFirstTunnel = false; throw new IOException("Simulated Cloudflare outage"); }
#endif
                        await Link.Host("", false, Publish, Tunnel, attempt.Token);
                    }
                    else
                    {
                        string? address = invite ?? await WaitForTunnel();
                        if (address == null) continue;
                        dialing = true;
                        invite = null;
                        attempt.CancelAfter(55000);
                        await Link.Join(address, Tunnel, attempt.Token);
                    }
                }
                catch (Exception ex) when (!serving && !primary.IsCompleted && !ct.IsCancellationRequested && ex is not OutOfMemoryException)
                {
                    // A failed standby must never tear down a healthy direct session.
                    Console.Error.WriteLine("Standby unavailable: " + ex.GetType().Name);
                    await Task.WhenAny(primary, Task.Delay(retryDelay, ct));
                    retryDelay = Math.Min(300000, retryDelay * 2);
                }
                catch (Exception ex) when (!serving && primary.IsCompleted && !ct.IsCancellationRequested &&
                    ex is IOException or HttpRequestException or TimeoutException or OperationCanceledException or ObjectDisposedException
                        or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException or System.ComponentModel.Win32Exception)
                {
                    dialing = false;
                    if (host)
                    {
                        next = await ConnectPeer(peer, rsa, true, ct);
                        if (next == null) await Task.Delay(1500, ct);
                    }
                    else if (!attempt.IsCancellationRequested)
                    {
                        // Ask the host to stop waiting for a tunnel connection we cannot make.
                        try { await mail.Send(identity.Make("fallback", peer.From, token), ct); }
                        catch (HttpRequestException) { }
                    }
                }
                finally { interruptTunnel = null; }
            }
        }
        finally
        {
            activeRtc?.Cancel();
            try { await primary; } catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name); }
            StandbyReady = false;
            next?.Dispose();
            if (viewer != null)
            {
                viewer.Close(); viewer.Dispose();
                if (!closing && !IsDisposed && !shutdown.IsCancellationRequested) Show();
            }
        }
    }
}




