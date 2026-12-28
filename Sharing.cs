sealed class Access(bool initial)
{
    public SessionTools? Tools;
    public bool Control { get; private set; } = initial;
    public bool Pending { get; private set; }
    public bool Keyboard { get; private set; } = true;
    public bool Mouse { get; private set; } = true;
    public bool Hidden { get; private set; }
    // Set once this session's viewer has been allowed control, so switching back needs no new prompt.
    public bool Granted { get; set; } = initial;
    public int Revision { get; private set; }
    public int State => Hidden ? -21 : !Control ? -2 : !Mouse ? -23 : !Keyboard ? -24 : -1;
    public event Action? Changed;
    void Notify() { Revision++; Changed?.Invoke(); }
    public void Request()
    {
        if (Control || Pending || Hidden) return;
        if (Granted && (Keyboard || Mouse)) Control = true;
        else Pending = true;
        Notify();
    }
    public void Decide(bool grant)
    {
        if (grant && (!Pending || Hidden)) return;
        Control = grant && (Keyboard || Mouse);
        Granted |= Control;
        Pending = false; Notify();
    }
    // The host takes control back. The viewer has to be allowed again.
    public void Revoke() { Granted = false; Decide(false); }
    public void Inputs(bool keyboard, bool mouse)
    {
        Keyboard = keyboard; Mouse = mouse;
        if (!keyboard && !mouse) Control = false;
        Notify();
    }
    public void Privacy(bool value)
    {
        if (Hidden == value) return;
        Hidden = value;
        Control = Pending = Granted = false;
        Tools?.Privacy(value);
        Notify();
    }
}

static class Sharing
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct InputStamp { public uint Size, Time; }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetLastInputInfo(ref InputStamp stamp);
    static uint LastInput()
    {
        var stamp = new InputStamp { Size = 8 };
        return GetLastInputInfo(ref stamp) ? stamp.Time : 0;
    }

    public static async Task Run(Stream stream, bool control, CancellationToken ct, Access? access = null, Action? progress = null, AdaptiveQuality? quality = null)
    {
        access ??= new Access(control);
        bool hadControl = control;
        quality ??= new AdaptiveQuality();
        var budget = new VideoBudget();
        var outstanding = new Queue<(long Sent, bool Detail)>(5);
        var updates = new Queue<int>();
        using var active = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = active.Token;
        using var window = new SemaphoreSlim(5, 5);
        using var desktop = new Desktop();
        // Keep each header and body together when echoing a ping during capture.
        using var writer = new SemaphoreSlim(1, 1);
        async Task Packet(byte[] header, ReadOnlyMemory<byte> data = default, int? frameVersion = null, Func<bool>? valid = null, bool detail = false)
        {
            await writer.WaitAsync(token);
            try
            {
                if (valid != null && !valid()) return;
                if (frameVersion != null)
                {
                    if (access.Hidden || frameVersion != access.Revision) { window.Release(); return; }
                    outstanding.Enqueue((Environment.TickCount64, detail));
                }
                await stream.WriteAsync(header, token);
                if (!data.IsEmpty) await stream.WriteAsync(data, token);
            }
            finally { writer.Release(); }
        }
        var tools = access.Tools;
        if (tools != null) stream = new Metered(stream, tools.Usage);
        var messages = System.Threading.Channels.Channel.CreateBounded<(byte[] Data, int Version)>(64);
        tools?.Attach(packet => messages.Writer.TryWrite((packet, tools.Version)));
        async Task Extras()
        {
            await foreach (var packet in messages.Reader.ReadAllAsync(token)) await Packet(packet.Data, valid: () => tools!.CanTransmit(packet.Data, packet.Version));
        }
        long lastInput = Environment.TickCount64;
        bool restart = false;
        bool resetCapture = access.Hidden;
        bool wasHidden = access.Hidden;
        void Changed()
        {
            restart = true;
            if (access.Pending) { desktop.ReleaseInput(); return; }
            desktop.ReleaseInput();
            if (wasHidden != access.Hidden)
            {
                wasHidden = access.Hidden; resetCapture = true;
                if (!access.Hidden) updates.Enqueue(-22);
            }
            hadControl |= access.Control;
            updates.Enqueue(access.State);
        }
        if (progress != null) updates.Enqueue(access.State);
        access.Changed += Changed;
        bool video = false, rejected = false, hover = false;
        int lastShape = -1;
        async Task Capture()
        {
            using var encoder = new ScreenEncoder();
            using var pacing = new FrameClock();
            var time = Environment.TickCount64;
            long ping = time, lastCapture = 0, motionAt = time, previousUpdate = 0;
            bool checkMotion = false;
            bool refined = false;
            uint localInput = LastInput();
            Rectangle? lastDisplay = null;
            bool blocked = false;
            while (true)
            {
                await window.WaitAsync(token);
                // Keep ACKs, privacy changes and heartbeats independent of idle capture.
                // Check for input without asking the encoder to sample a full desktop.
                while (!access.Hidden && !resetCapture && !restart && updates.Count == 0 && tools?.Display == lastDisplay)
                {
                    long now = Environment.TickCount64;
                    uint stamp = LastInput();
                    if (stamp != localInput) { localInput = stamp; lastInput = now; }
                    int cadence = checkMotion ? quality.Rate : quality.CaptureRate(now - Math.Max(motionAt, lastInput));
                    if (cadence > 1) { await pacing.Wait(cadence, token); break; }
                    long remaining = 1000 - (now - lastCapture);
                    if (remaining <= 0) break;
                    if (progress != null && now - ping >= 400)
                    {
                        await Packet(BitConverter.GetBytes(-4)); ping = now;
                    }
                    await Task.Delay((int)Math.Min(40, remaining), token);
                }
                while (updates.Count > 0) await Packet(BitConverter.GetBytes(updates.Dequeue()));
                if (resetCapture)
                {
                    desktop.ResetCapture(); encoder.Restart(); time = 0; resetCapture = false; lastShape = -1;
                }
                if (access.Hidden)
                {
                    window.Release();
                    if (progress != null && Environment.TickCount64 - ping >= 400) { await Packet(BitConverter.GetBytes(-4)); ping = Environment.TickCount64; }
                    await Task.Delay(80, token);
                    continue;
                }
                int revision = access.Revision;
                lastCapture = Environment.TickCount64;
                lastDisplay = tools?.Display;
                if (desktop.SwitchDisplay(lastDisplay))
                {
                    desktop.ReleaseInput(); encoder.Restart(); time = 0; lastShape = -1;
                }
                var profile = quality.Current;
                int fps = quality.Rate;
                bool useVideo = video, force = time == 0 || (progress == null && Environment.TickCount64 - time >= 2000);
                bool localCursor = !desktop.LocalPriority && hover && access.Control && access.Mouse;
                if (restart) { encoder.Restart(); force = true; restart = false; }
                int scale = budget.Percent;
                bool reduced = quality.ReduceColor(scale);
                bool still = !refined && progress != null && outstanding.Count == 0 && Environment.TickCount64 - time >= 900;
                bool attempted = false;
                var frame = await Task.Run(() =>
                {
                    var update = encoder.Capture(desktop, profile, fps, useVideo, force, scale, localCursor, reduced);
                    if (update != null || !still || desktop.Unavailable) return update;
                    attempted = true;
                    return encoder.Refine(scale);
                }, token);
                if (frame != null) blocked = false;
                else if (desktop.Unavailable != blocked)
                {
                    blocked = desktop.Unavailable;
                    if (blocked) await Packet(BitConverter.GetBytes(-25));
                    // The screen may look exactly as before, so ask for a whole frame.
                    else { encoder.Restart(); time = 0; }
                }
                if (blocked) await Task.Delay(200, token);
                // A clock tick or a single still-picture refinement is not sustained motion.
                // Sample once more after an idle change so video can resume at full rate.
                checkMotion = false;
                if (frame != null && !attempted)
                {
                    if (lastCapture - previousUpdate < 450) motionAt = lastCapture;
                    else checkMotion = true;
                    previousUpdate = lastCapture;
                }
                if (attempted || frame != null) refined = attempted;
                token.ThrowIfCancellationRequested();
                if (revision != access.Revision || access.Hidden)
                {
                    window.Release(); encoder.Restart(); time = 0; continue;
                }
                if (localCursor && access.Control && hover)
                {
                    if (lastShape != desktop.CursorShape)
                    {
                        lastShape = desktop.CursorShape;
                        await Packet(BitConverter.GetBytes(-10 - lastShape));
                    }
                }
                else lastShape = -1;
                if (frame is null)
                {
                    if (progress != null && Environment.TickCount64 - ping >= 400)
                    {
                        await Packet(BitConverter.GetBytes(-4));
                        ping = Environment.TickCount64;
                    }
                    window.Release();
                }
                else
                {
                    ping = time = Environment.TickCount64;
                    await Packet(frame.Value.Header, frame.Value.Body, revision, detail: attempted);
                }
            }
        }
        async Task Input()
        {
            var b = new byte[9];
            while (true)
            {
                await stream.ReadExactlyAsync(b, token);
                token.ThrowIfCancellationRequested();
                if (b[0] == 20 && tools != null)
                {
                    await tools.Receive(stream, BitConverter.ToInt32(b, 1), token);
                    continue;
                }
                if (b[0] == 21) { tools?.Options(); continue; }
                if (b[0] == 13)
                {
                    lastInput = Environment.TickCount64;
                    quality.SetMode(BitConverter.ToInt32(b, 1));
                    hover = BitConverter.ToInt32(b, 5) == 1;
                    continue;
                }
                if (b[0] == 14) { restart = true; continue; }
                if (b[0] == 10)
                {
                    lastInput = Environment.TickCount64;
                    quality.Select(BitConverter.ToInt32(b, 1));
                    quality.SetRate(BitConverter.ToInt32(b, 5));
                    video = !rejected;
                    continue;
                }
                if (b[0] == 12) { rejected = true; video = false; continue; }
                if (b[0] == 11)
                {
                    byte[] pong = new byte[8];
                    BitConverter.TryWriteBytes(pong.AsSpan(), -5);
                    b.AsSpan(1, 4).CopyTo(pong.AsSpan(4));
                    await Packet(pong);
                    continue;
                }
                if (b[0] == 9 && progress != null) { progress(); continue; }
                if (b[0] == 0)
                {
                    if (!outstanding.TryDequeue(out var sample)) throw new InvalidDataException("Unexpected frame ACK");
                    long now = Environment.TickCount64;
                    if (tools != null) tools.Usage.Frames++;
                    if (!sample.Detail)
                    {
                        budget.Observe(now - sample.Sent, now);
                        quality.Observe(now - sample.Sent, now);
                    }
                    progress?.Invoke(); window.Release(); continue;
                }
                if (access.Hidden) continue;
                if (b[0] == 6) { access.Request(); continue; }
                if (b[0] == 7) { if (access.Control || access.Pending) access.Decide(false); continue; }
                if (!access.Control)
                {
                    if (hadControl) continue;
                    throw new IOException("View-only session ended");
                }
                if (desktop.LocalPriority || tools?.InUse == true && b[0] != 1) { desktop.ReleaseInput(); continue; }
                int value = BitConverter.ToInt32(b, 1);
                bool pointer = b[0] is 1 or 4 || (b[0] is 2 or 3 && value < 0);
                if (b[0] != 5 && !(pointer ? access.Mouse : access.Keyboard && tools?.KeyboardGuard != true)) continue;
                lastInput = Environment.TickCount64;
                switch (b[0])
                {
                    case 1: desktop.Move(value, BitConverter.ToInt32(b, 5)); break;
                    case 2: desktop.Press(value, true); break;
                    case 3: desktop.Press(value, false); break;
                    case 4: desktop.Scroll(value); break;
                    case 5: desktop.ReleaseInput(); break;
                    default: throw new IOException("Invalid input");
                }
            }
        }
        var extras = Extras();
        var frames = Capture();
        var input = Input();
        try { await Task.WhenAny(frames, input, extras).Unwrap(); }
        finally
        {
            access.Changed -= Changed;
            active.Cancel(); tools?.Detach();
            try { await Task.WhenAll(frames, input, extras); } catch { }
        }
    }
}




