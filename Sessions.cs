using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

sealed partial class Home
{
    readonly Dictionary<string, long> seen = new();
    string token = "", peerId = "", peerKey = "";
    bool established, closing;
    Task? endNotice;
    void StopSession()
    {
        if (life == null) return;
        if (!life.IsCancellationRequested) stopped = true;
        if (adaptive && !remoteEnded && !shutdown.IsCancellationRequested)
            endNotice ??= NotifyCancel(identity.Make("cancel", peerId, token));
        life.Cancel();
    }
    Channel<Signal>? inbox;
    long lastRequest;
    void Receive(Signal s)
    {
        if (installing || shutdown.IsCancellationRequested || s.From == Id || book.IsBlocked(s.From)) return;
        if (s.Mismatch || s.Protocol != Signal.Current)
        {
            Diagnostics.Add(EventCode.VersionMismatch);
            const string notice = "Incompatible Fawntastiq versions. Update both PCs to the same release.";
            if (life != null && !established && s.From == peerId && s.Token == token) { identityAlert = notice; life.Cancel(); }
            else if (onHome && !paused && s.Kind is ("control" or "view") && Recognized(s) && identityAlert != notice) { identityAlert = notice; StartPage(notice); }
            return;
        }
        if (s.Kind is "control" or "view" && book.Unreadable) return;
        if (s.Kind is "control" or "view" or "available?" || s.From == peerId && life != null && s.Token == token && !established)
        {
            if (!Recognized(s))
            {
                IdentityWarning(s.From);
                return;
            }
        }
        if (s.Kind is "available?" or "available") { Presence(s); return; }
        if (s.Kind is "view" or "control")
        {
            long now = Environment.TickCount64;
            if (paused || life != null || seen.ContainsKey(s.Token) || (lastRequest != 0 && now - lastRequest < 2500)) return;
            using var rsa = RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(s.Payload), out _);
            if (rsa.KeySize != 2048 || !identity.Matches(s)) return;
            foreach (var item in seen.Where(x => x.Value < now - 200000).ToList()) seen.Remove(item.Key);
            seen.Add(s.Token, now); lastRequest = now;
            Begin(s.From, s.Kind == "control", s); return;
        }
        if (life == null || s.Token != token || s.From != peerId ||
            (peerKey != "" && s.Key != peerKey) || !identity.Matches(s)) return;
        if (s.Kind == "cancel") { remoteEnded = true; life.Cancel(); return; }
        if (adaptive && s.Key == peerKey && s.Kind is ("offer" or "fallback"))
        {
            if (interruptTunnel?.Invoke(s) == true) return;
        }
        if (established)
        {
            if (s.Kind is ("resume" or "offer" or "answer" or "fallback") && s.Key == peerKey) inbox?.Writer.TryWrite(s);
            return;
        }
        inbox?.Writer.TryWrite(s);
    }

    async void Begin(string id, bool mode, Signal? request)
    {
        if (life != null || installing) return;
        updateWindow?.Close();
        if (book.IsBlocked(id)) { StartPage("ID " + id + " is blocked. Unblock it in Privacy."); return; }
        settingsDialog?.Close();
        if (request != null)
        {
            if (options.Chime) System.Media.SystemSounds.Asterisk.Play();
            BringBack();
        }
        RememberHome();
        // Nobody watching this screen remotely may answer a trust question left open here.
        if (request != null) trustPrompt?.Close();
        trustedPeer = false;
        string trustedBy = "";
        identityAlert = null; allowMouse = allowKeys = allowFiles = true;
        using var cancel = life = new CancellationTokenSource();
        var ct = cancel.Token;
        cancel.CancelAfter(65000);
        established = false;
        endNotice = null; remoteEnded = false; Route = "";
        peerId = id; peerKey = request?.Key ?? "";
        token = request?.Token ?? Guid.NewGuid().ToString("N");
        inbox = Channel.CreateBounded<Signal>(8);
        string result = "Session ended";
        stopped = false; bool accepted = false; bool finished = false;
        DateTimeOffset started = default;
        long ticks = 0;
        Task Send(string kind, string value = "") => mail.Send(identity.Make(kind, id, token, value), ct);
        // Whether this PC lets that one in without asking.
        bool Trusted(Signal peer) =>
            !paused && !book.Unreadable && !book.StorageError && !book.IsBlocked(id) &&
            identity.Known(id) && identity.Matches(peer) &&
            book.Find(id) is { Imported: false } pc && pc.PublicKey == peer.Key &&
            pc.UnattendedPair == identity.Public + "." + peer.Key;
        // Each proof is a signed signal bound to this token, host, mode and ephemeral key, so only the
        // trusted PC itself can answer. The "2." marks one-way trust, which older builds never accept.
        async Task<bool> ConfirmPair(Signal incoming)
        {
            if (!Trusted(incoming)) return false;
            State("Checking trusted device", "Verifying both PCs", id);
            string nonce = "2." + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(5000);
            try
            {
                await mail.Send(identity.Make("trust-check", id, token, nonce), limit.Token);
                var proof = await inbox!.Reader.ReadAsync(limit.Token);
                return proof.Kind == "trust-proof" && proof.Key == incoming.Key && Trusted(proof)
                    && proof.Payload == nonce + "." + identity.Public + "." + incoming.Kind + "." + incoming.Payload;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
            catch (HttpRequestException) { return false; }
        }
        void Connected(Signal peer)
        {
            ct.ThrowIfCancellationRequested();
            cancel.CancelAfter(Timeout.Infinite);
            identity.Remember(peer);
            peerKey = peer.Key;
#if !PLAYGROUND
            if (!book.Favorites.Any() && !book.Recent.Any()) showBook = true;
#endif
            started = DateTimeOffset.UtcNow; sessionStart = ticks = Environment.TickCount64;
            var saved = book.Connected(peer, started);
            // They told us they trust this PC. Offer the same in return, once the viewer is up.
            if (request == null && trustedBy == peer.Key && !IsTrusted(saved) && !saved.NoTrustPrompt)
                BeginInvoke(() => OfferTrust(saved));
            availability.Remove(id); pendingChecks.Remove(id);
            usage = new Usage(); transfers = []; nextReminder = ticks + 900000; Diagnostics.Add(EventCode.Connected);
            established = true; KeepAwake(true);
        }
        // Retain the original approval and peer identity only while this session is alive.
        // Each replacement path gets fresh connection material and fresh input state.
        async Task LocalSession(Signal peer, bool host, RSA keys, string relay, string? firstInvite = null)
        {
            adaptive = true;
            var access = SessionAccess(mode);
            var quality = new AdaptiveQuality();
#if PLAYGROUND
            var route = "Simulation";
#else
            var route = mail is Lan ? "Local P2P" : "Private relay";
#endif
            Viewer? viewer = null;
            int serial = 0;
            bool recovering = false;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    using var path = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    if (established) path.CancelAfter(10000);
                    void Progress() => path.CancelAfter(12000);
                    pathChanged = () => { if (established) path.CancelAfter(2400); };
                    async Task Use(Stream stream)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!established)
                        {
                            Connected(peer);
                            if (host)
                            {
                                access.Changed += () => SharingPage(access);
                                SharingPage(access);
                            }
                            else
                            {
                                viewer = NewViewer(mode);
                                viewer.OnName(RecordName); viewer.OnAdapters(RecordAdapters);
                                viewer.FormClosed += (_, _) => StopSession();
                                Hide(); viewer.Show();
                            }
                        }
                        recovering = false;
                        cancel.CancelAfter(Timeout.Infinite);
                        usage.Route(route); Route = route; Text = "Fawntastiq · " + route;
                        Progress();
                        if (host) await Sharing.Run(stream, access.Control, path.Token, access, progress: Progress, quality: quality);
                        else
                        {
                            viewer!.SetRoute(route); viewer.Text = Text;
                            await viewer.Run(stream, path.Token, progress: Progress);
                        }
                    }
                    try
                    {
                        if (host)
                        {
                            await Link.Host(mail is Lan local ? local.Local(peer) : relay, mail is Lan, async invite =>
                            {
                                string payload = Convert.ToBase64String(keys.Encrypt(Encoding.UTF8.GetBytes(invite), RSAEncryptionPadding.OaepSHA256));
                                if (established) await Send("resume", (++serial) + "." + payload);
                                else await Send("ready", payload);
                            }, Use, path.Token);
                        }
                        else
                        {
                            string address;
                            if (firstInvite != null) { address = firstInvite; firstInvite = null; }
                            else
                            {
                                var signal = await inbox!.Reader.ReadAsync(path.Token);
                                var parts = signal.Payload.Split('.', 2);
                                if (signal.Kind != "resume" || signal.Key != peer.Key || parts.Length != 2 || !int.TryParse(parts[0], out int n) || n <= serial) continue;
                                address = Encoding.UTF8.GetString(keys.Decrypt(Convert.FromBase64String(parts[1]), RSAEncryptionPadding.OaepSHA256));
                                if (mail is Lan network ? !network.Allowed(signal, address) : !address.StartsWith("R@" + relay + "@", StringComparison.Ordinal)) throw new InvalidDataException();
                                serial = n;
                            }
                            await Link.Join(address, Use, path.Token);
                        }
                    }
                    catch (Exception e) when (established && !ct.IsCancellationRequested && e is IOException or OperationCanceledException or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException or ObjectDisposedException) { }
                    finally { pathChanged = null; }
                    if (ct.IsCancellationRequested) return;
                    if (!recovering)
                    {
                        recovering = true;
                        if (access.Pending) access.Decide(false);
                        cancel.CancelAfter(TimeSpan.FromMinutes(2));
                        Text = "Fawntastiq · Reconnecting…"; fawn?.Rest("searching");
                        if (viewer is { IsDisposed: false }) { viewer.PauseInput(); viewer.SetRoute("Reconnecting…"); viewer.Text = Text; }
                    }
                    await Task.Delay(600, ct);
                }
            }
            finally
            {
                if (viewer != null)
                {
                    viewer.Close(); viewer.Dispose();
                    if (!closing && !IsDisposed && !shutdown.IsCancellationRequested) Show();
                }
            }
        }
        void ShowCheck(string key)
        {
            string tag = Convert.ToHexString(SHA256.HashData(Convert.FromBase64String(key)))[16..24];
            if (request == null)
                Note(mode ? "Remote control" : "View only", 42, 110, 208, 26, 15, false, Style.Muted, true);
            Note("Caller key   " + tag, 270, 74, 200, 36, 16, true, Style.Ink, true).TextAlign = ContentAlignment.MiddleRight;
            Note(request == null ? "Share this key with the host" : "Compare before approving", 258, 110, 212, 26, 14, false, Style.Muted, true).TextAlign = ContentAlignment.MiddleRight;
        }
        try
        {
            if (request != null)
            {
                bool paired = await ConfirmPair(request);
                ct.ThrowIfCancellationRequested();
                if (paused || book.IsBlocked(id)) return;
                trustedPeer = paired;
                if (paired) allowFiles = false;
                else
                {
                    State(mode ? "Allow remote control?" : "Allow screen viewing?", "", id, true);
                    ShowCheck(request.Key);
                    var known = identity.Known(id) || book.Find(id) is { Imported: false };
                    Note(known ? "Key matched" : "First contact", 42, 110, 208, 26, 15, true, known ? Style.Apricot : Style.Muted, true);
                    WindowState = FormWindowState.Normal; TopMost = true;
                    var choice = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var block = Btn("Block ID", 382, 14, 102, () => { SetBlocked(id, true); choice.TrySetResult(false); }, false, 40);
                    block.Flat = true;
                    CheckBox Option(string text, int x, int w) => Place(new FawnCheck { Text = text, ForeColor = Style.Ink, Font = Style.Face(15), Checked = true }, x, 154, w, 38);
                    var keys = Option("Keyboard", mode ? 32 : 230, 130);
                    var mouse = Option("Mouse", mode ? 170 : 368, 106);
                    var files = Option("File transfers", mode ? 292 : 32, 188);
                    keys.Visible = mouse.Visible = mode;
                    // One quiet line, with the shield button they will find on the sharing screen.
                    const string before = "You can change permissions later from the", after = "button.";
                    var later = Place(new Control { AccessibleName = before + " shield " + after, Font = Style.Face(14), ForeColor = Style.Muted }, 32, 196, 456, 24);
                    later.Paint += (_, e) =>
                    {
                        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
                        var g = e.Graphics;
                        float scale = DeviceDpi / 96f;
                        int Width(string text) => TextRenderer.MeasureText(g, text, later.Font, later.Size, flags).Width;
                        int gap = (int)(4 * scale), icon = (int)(18 * scale), first = Width(before), last = Width(after);
                        int left = Math.Max(0, (later.Width - first - last - icon - 2 * gap) / 2);
                        TextRenderer.DrawText(g, before, later.Font, new Rectangle(left, 0, first, later.Height), later.ForeColor, flags);
                        TextRenderer.DrawText(g, after, later.Font, new Rectangle(left + first + 2 * gap + icon, 0, last, later.Height), later.ForeColor, flags);
                        g.TranslateTransform(left + first + gap + icon / 2f, later.Height / 2f); g.ScaleTransform(.85f * scale, .85f * scale);
                        Icons.Draw(g, "shield", later.ForeColor);
                    };
                    var no = Btn("Decline", 28, 232, 222, () => choice.TrySetResult(false), false, 44);
                    var allow = Btn(mode ? "Allow control" : "Allow viewing", 262, 232, 222, () =>
                    {
                        allowKeys = keys.Checked; allowMouse = mouse.Checked; allowFiles = files.Checked;
                        choice.TrySetResult(true);
                    }, true, 44);
                    void RefreshApproval(object? sender, EventArgs args) => allow.Text = mode && (mouse.Checked || keys.Checked) ? "Allow control" : "Allow viewing";
                    keys.CheckedChanged += RefreshApproval; mouse.CheckedChanged += RefreshApproval;
                    no.Focus();
                    if (!await choice.Task.WaitAsync(ct))
                    {
                        finished = true; result = book.IsBlocked(id) ? "Blocked ID " + id : "Request declined";
                        await Send("decline"); return;
                    }
                }
                cancel.CancelAfter(120000);
                State("Connecting", paired ? "Trusted device verified" : "Setting up the encrypted session", id);
                accepted = true; await Send("accept");
                var relay = Environment.GetEnvironmentVariable("DESKPAIR_RELAY") ?? "";
                using var recipient = RSA.Create();
                recipient.ImportSubjectPublicKeyInfo(Convert.FromBase64String(request.Payload), out _);
                if (mail is not Lan && relay == "")
                {
                    State("Connecting", "Opening a Cloudflare tunnel", id);
                    await Internet(request, recipient, true, mode, null, null, Connected, cancel);
                    return;
                }
                await LocalSession(request, true, recipient, relay);
            }
            else
            {
                State("Waiting for approval", "", id);
                ShowCheck(identity.Public);
                using var rsa = RSA.Create(2048);
                string kind = mode ? "control" : "view";
                string ephemeral = Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo());
                var ask = identity.Make(kind, id, token, ephemeral);
                await mail.Send(ask, ct);
                // A sleeping PC never saw that. Wake it and repeat the same request until it answers;
                // one that did hear it ignores the repeats.
                using var answered = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (book.Find(id) is { Adapters.Count: > 0 } asleep)
                {
                    SendWake(asleep.Adapters);
                    _ = Repeat(ask, asleep.Adapters, answered.Token);
                }
                bool answeredTrust = false;
                bool attempted = false;
                Signal reply;
                while (true)
                {
                    reply = await inbox.Reader.ReadAsync(ct);
                    answered.Cancel();
                    if (peerKey != "" && reply.Key != peerKey) continue;
                    bool oneWay = reply.Payload.Length == 66 && reply.Payload.StartsWith("2.", StringComparison.Ordinal);
                    if (reply.Kind == "trust-check" && !answeredTrust && !accepted && (oneWay || reply.Payload.Length == 64))
                    {
                        answeredTrust = true; trustedBy = reply.Key;
                        // Older hosts expect both sides to have opted in.
                        await Send("trust-proof", oneWay || Trusted(reply) ? reply.Payload + "." + reply.Key + "." + kind + "." + ephemeral : "manual");
                        continue;
                    }
                    if (reply.Kind == "offer" && !attempted && mail is not Lan && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DESKPAIR_RELAY")))
                    {
                        attempted = true;
                        accepted = true; peerKey = reply.Key;
                        using var direct = await ConnectPeer(reply, rsa, false, ct);
                        if (direct != null) { await Internet(reply, rsa, false, mode, direct, null, Connected, cancel); return; }
                        continue;
                    }
                    if (reply.Kind == "decline") { finished = true; result = book.IsBlocked(id) ? "Blocked ID " + id : "Request declined"; return; }
                    if (reply.Kind == "ready") break;
                    if (reply.Kind == "accept")
                    {
                        accepted = true; peerKey = reply.Key;
                        cancel.CancelAfter(120000);
                        State("Request accepted", "Setting up the encrypted session", id);
                    }
                }
                string invite = Encoding.UTF8.GetString(rsa.Decrypt(Convert.FromBase64String(reply.Payload), RSAEncryptionPadding.OaepSHA256));
                string? relay = Environment.GetEnvironmentVariable("DESKPAIR_RELAY");
                if (mail is Lan network ? !network.Allowed(reply, invite) : !invite.StartsWith("W@", StringComparison.Ordinal) &&
                    (string.IsNullOrEmpty(relay) || !invite.StartsWith("R@" + relay + "@", StringComparison.Ordinal))) throw new InvalidDataException();
                if (mail is not Lan && string.IsNullOrEmpty(relay))
                {
                    await Internet(reply, rsa, false, mode, null, invite, Connected, cancel);
                    return;
                }
                await LocalSession(reply, false, rsa, relay ?? "", invite);
            }
        }
        catch (Exception e)
        {
            if (!ct.IsCancellationRequested) Console.Error.WriteLine(e.GetType().Name);
            if (!established && !stopped && !remoteEnded) Diagnostics.Add(EventCode.RequestFailed);
            result = Diagnosis(e, offline, accepted, remoteEnded, stopped, ct.IsCancellationRequested, established, mail is Lan);
        }
        finally
        {
            if (!finished && !remoteEnded && (!established || adaptive) && !shutdown.IsCancellationRequested)
                endNotice ??= NotifyCancel(identity.Make("cancel", id, token));
            pathChanged = null;
            if (established && request == null) reconnect = (id, mode);
            if (established)
            {
                Diagnostics.Add(EventCode.Disconnected);
                book.Finish(new Visit(id, started, Math.Max(0, (Environment.TickCount64 - ticks) / 1000), request != null, mode, usage.Routes, usage.Sent, usage.Received, usage.Frames, options.RememberFiles ? transfers : null, usage.InitialControl, usage.ModeChanges));
            }
            KeepAwake(false); duration.Stop(); sessionTime = null;
            hostTools?.Dispose(); hostTools = null; trustedPeer = false;
            interruptTunnel = null; adaptive = false; life = null; inbox = null;
            if (!closing && !IsDisposed && !shutdown.IsCancellationRequested)
            {
                if (registered) { UnregisterHotKey(Handle, 71); registered = false; }
                var recenter = live; TopMost = false; StartPage(identityAlert ?? result);
                if (recenter) RestoreHome();
            }
        }
    }
    internal Action<IReadOnlyList<string>> SendWake = Wake.Send;
    internal TimeSpan WakeRetry = TimeSpan.FromSeconds(5);
    async Task Repeat(Signal request, IReadOnlyList<string> adapters, CancellationToken ct)
    {
        try
        {
            // A signed request is only accepted for 90 seconds, well past the time allowed to answer.
            while (true)
            {
                await Task.Delay(WakeRetry, ct);
                SendWake(adapters);
                try { await mail.Send(request, ct); }
                catch (Exception e) when (e is HttpRequestException or IOException) { }
            }
        }
        catch (OperationCanceledException) { }
    }
    async Task NotifyCancel(Signal notice)
    {
        try { await mail.Send(notice, shutdown.Token); } catch (Exception) { }
    }
}







