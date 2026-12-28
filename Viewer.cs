using System.Threading.Channels;

sealed partial class Viewer : FawnWindow, IMessageFilter
{
    internal void SetupReport(Usage usage, bool clear, Action<string, bool, bool> done) { tools.Usage = usage; tools.ClearShared = clear; tools.Completed = done; }
    internal void OnName(Action<string> notify) => tools.PeerName = notify;
    internal void OnAdapters(Action<List<string>> notify) => tools.PeerAdapters = notify;
    Action? repaintTab;
    readonly RemoteScreen screen = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.FromArgb(32, 23, 23) };
    readonly Channel<byte[]> queue = Channel.CreateUnbounded<byte[]>();
    // The newest queued message, when it is a mouse move that has not been sent yet.
    byte[]? queuedMove;

    bool privacy, keyboard = true, mouse = true;
    bool control, paused, releasePending, inside;
    static readonly Cursor[] shapes = [Cursors.Default, Cursors.IBeam, Cursors.Hand, Cursors.SizeWE, Cursors.SizeNS, Cursors.Cross, Cursors.SizeNWSE, Cursors.SizeNESW, Cursors.WaitCursor];
    void Preferences()
    {
        bool local = control && mouse && inside && !paused && mark == 0;
        if (!local) screen.Cursor = mark == 0 ? Cursors.Default : Cursors.Cross;
        Send(13, contentMode, local ? 1 : 0);
    }
    public void PauseInput()
    {
        ClearWheel(); paused = true; control = false; mark = 0; drawing = false; pan = null; screen.Marks.Add(0, Point.Empty); screen.Cursor = Cursors.Default;
        StopMetrics();
        UpdateModeButtons(false);
        penButton.Selected = false; penButton.Invalidate();
        modeText.Text = "Reconnecting…"; screen.Searching = true;
        lock (queue) { while (queue.Reader.TryRead(out _)) { } queuedMove = null; }
    }
    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        tools.BadgesChanged = null; motionClock.Dispose(); tools.Dispose(); customize.Dispose(); actions.Dispose(); zoomMenu.Dispose(); penMenu.Dispose(); keyboardMenu.Dispose();
        StopMetrics(); metricsClock.Dispose(); qualityMenu.Dispose(); barTips.Dispose();
        screen.Image?.Dispose(); screen.Image = null;
        base.OnFormClosed(e);
    }

    bool full;
    Rectangle previous;
    FormWindowState state;

    public Viewer(bool control)
    {
        MaximizeBox = true;
        this.control = control;
        Text = "Fawntastiq";
        Width = 1120; Height = 740; MinimumSize = new Size(644, 360);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        tools = new SessionTools(this, false);
        screen.AllowDrop = true; screen.DragEnter += tools.Drag; screen.DragDrop += tools.Drop;
        var bar = BuildToolbar();
        SetMode(control);
        Controls.Add(screen); Controls.Add(bar);
        Shown += (_, _) => Application.AddMessageFilter(this);
        FormClosed += (_, _) => Application.RemoveMessageFilter(this);

        screen.MouseEnter += (_, _) => { inside = true; Preferences(); };
        screen.MouseLeave += (_, _) => { inside = false; Preferences(); };
        screen.MouseMove += (_, e) => PointerMove(e);
        screen.MouseDoubleClick += (_, e) =>
        {
            if (!control && !paused && !privacy && mark == 0 && e.Button == MouseButtons.Left) Toggle();
        };
        screen.MouseDown += (_, e) => PointerDown(e);
        screen.MouseUp += (_, e) => PointerUp(e);
        SetupWheel();
        SetupSystemKeys();
        Deactivate += (_, _) => { pan = null; drawing = false; screen.Marks.Preview = null; screen.Invalidate(); Send(5); };
    }

    void SwitchMode()
    {
        if (control)
        {
            control = false;
            releasePending = true; Preferences();
            Send(7);
        }
        else Send(6);
        modeText.Text = releasePending ? "View only" : "Awaiting approval";
        UpdateModeButtons(false);
    }
    string ModeDescription => !control ? "View only" : !keyboard ? "Mouse only" : !mouse ? "Keyboard only" : "Remote control";
    void SetMode(bool enabled)
    {
        if (!enabled) releasePending = false;
        if (releasePending) { Send(7); return; }
        ClearWheel(); control = enabled; Preferences();
        modeText.Text = ModeDescription;
        UpdateModeButtons(true);
    }
    static int ButtonCode(MouseButtons b) => b switch { MouseButtons.Left => -1, MouseButtons.Right => -2, MouseButtons.Middle => -3, _ => 0 };

    readonly HashSet<Keys> inkKeys = [];
    public bool PreFilterMessage(ref Message m)
    {
        if (MenuOpen) return false;
        if (Form.ActiveForm == this && m.Msg is 256 or 257 or 260 or 261)
        {
            var code = (Keys)(int)m.WParam;
            bool down = m.Msg is 256 or 260;
            if (!down && inkKeys.Remove(code)) return true;
            if (down && !paused && !privacy && tools.CanDraw && code is >= Keys.D0 and <= Keys.D5 &&
                ModifierKeys == (Keys.Control | Keys.Shift))
            {
                if (inkKeys.Add(code))
                {
                    Send(5);
                    if (code == Keys.D0) ClearMarks();
                    else SelectMark(code switch { Keys.D1 => 0, Keys.D2 => 1, Keys.D3 => 3, Keys.D4 => 4, _ => 5 });
                }
                return true;
            }
            if (code == Keys.F1) { if (down && ((long)m.LParam & (1L << 30)) == 0) { Send(5); ShortcutGuide.Show(this); } return true; }
            if (code == Keys.F11) { if (down && ((long)m.LParam & (1L << 30)) == 0) Toggle(); return true; }
            if (tools.Expanded != SessionTools.Section.None)
                return down && tools.HandleTrayKey(code | ModifierKeys);
            if (mark != 0) { if (code == Keys.Escape && down) SelectMark(0); return true; }
            if (control && keyboard)
            {
                if (localShortcuts && ((ModifierKeys & (Keys.Control | Keys.Alt)) != 0 || code is Keys.LControlKey or Keys.RControlKey or Keys.ControlKey or Keys.Menu or Keys.LWin or Keys.RWin or >= Keys.F1 and <= Keys.F24)) return false;
                if (code == Keys.F4 && ModifierKeys.HasFlag(Keys.Alt)) return false;
                Send(down ? 2 : 3, (int)code);
                return true;
            }
        }
        return false;
    }

    void Toggle()
    {
        SetFullscreenIcon(!full);
        if (!full)
        {
            state = WindowState; WindowState = FormWindowState.Normal;
            previous = Bounds;
            var bounds = Screen.FromControl(this).Bounds;
            FullScreenFrame(true);
            Bounds = bounds;
        }
        else { FullScreenFrame(false); Bounds = previous; WindowState = state; }
        full = !full; motionClock.Enabled = autoHide || full || screen.Marks.HasLaser; hideAt = Environment.TickCount64 + 1800;
        layoutToolbar();
    }
    bool Position(MouseEventArgs e)
    {
        if (!control || !mouse || !screen.Map(e.Location, out var p)) return false;
        Send(1, p.X, p.Y); return true;
    }
    void Send(int kind, int x = 0, int y = 0)
    {
        if (paused) return;
        if (!control && kind is >= 1 and <= 5) return;
        if (kind is 1 or 4 && !mouse) return;
        if (kind is 2 or 3 && !(x < 0 ? mouse : keyboard)) return;
        byte[] buffer = new byte[9]; buffer[0] = (byte)kind;
        BitConverter.TryWriteBytes(buffer.AsSpan(1), x);
        BitConverter.TryWriteBytes(buffer.AsSpan(5), y);
        lock (queue)
        {
            // A newer position replaces an unsent one, so a slow link cannot pile up moves.
            if (kind == 1 && queuedMove != null) { buffer.CopyTo(queuedMove, 0); return; }
            queuedMove = kind == 1 ? buffer : null;
            queue.Writer.TryWrite(buffer);
        }
    }
    bool Enqueue(byte[] message)
    {
        lock (queue) { queuedMove = null; return queue.Writer.TryWrite(message); }
    }
    async Task Write(Stream stream, CancellationToken ct)
    {
        await foreach (var b in queue.Reader.ReadAllAsync(ct))
        {
            if (b[0] == 20 && !tools.CanTransmit(b, BitConverter.ToInt32(b, 5))) continue;
            lock (queue) if (b == queuedMove) queuedMove = null;
            if (b[0] == 11) pingSent = System.Diagnostics.Stopwatch.GetTimestamp();
            await stream.WriteAsync(b, ct);
        }
    }
    async Task Read(Stream stream, CancellationToken ct, bool tunnel, Action? progress)
    {
        using var decoder = new ScreenDecoder();
        using var precision = new FrameClock();
        bool rejected = false, waitingForKey = false;
        var size = new byte[4];
        while (true)
        {
            await stream.ReadExactlyAsync(size, ct);
            int length = BitConverter.ToInt32(size);
            if (length == -20)
            {
                await stream.ReadExactlyAsync(size, ct);
                await tools.Receive(stream, BitConverter.ToInt32(size), ct); continue;
            }
            if (length is <= -10 and >= -18)
            {
                if (control && inside && !paused && mark == 0) screen.Cursor = shapes[-length - 10];
                continue;
            }
            if (length == -5)
            {
                await stream.ReadExactlyAsync(size, ct);
                ReceivePing(BitConverter.ToInt32(size)); continue;
            }
            if (length == -25) { screen.Blocked = true; screen.Invalidate(); continue; }
            if (length == -4 && progress != null) { progress(); Send(9); continue; }
            if (length == -3 && tunnel) { Enqueue(await PathProbe.Decline(stream, ct)); continue; }
            if (length is -21 or -22)
            {
                privacy = length == -21;
                screen.Concealed = privacy;
                tools.Privacy(privacy);
                if (privacy)
                {
                    releasePending = false; mark = 0; drawing = false; pan = null;
                    screen.Marks.Add(0, Point.Empty);
                    var last = screen.Image; screen.Image = null; last?.Dispose();
                    resolution = Size.Empty; frames.Clear(); SetMode(false);
                    modeText.Text = "Sharing paused"; UpdateModeButtons(false); penButton.Selected = false; penButton.Invalidate();
                    qualityButton.Enabled = false; foreach (var menu in ViewerMenus) menu.Close();
                }
                else { qualityButton.Enabled = true; Send(21); }
                screen.Invalidate(); continue;
            }
            if (length is -1 or -2 or -23 or -24)
            {
                if (privacy)
                {
                    if (length != -2) continue;
                    privacy = false; screen.Concealed = false; tools.Privacy(false); qualityButton.Enabled = true; Send(21);
                }
                keyboard = length != -24; mouse = length != -23;
                // Only count host-confirmed permissions, never a request or a reconnect pause.
                tools.Usage.RecordMode(length != -2);
                SetMode(length != -2);
                continue;
            }
            if (privacy) throw new InvalidDataException("Video received while paused");
            Bitmap? picture;
            bool video = length == -6;
            if (video)
            {
                byte[] info = new byte[16];
                await stream.ReadExactlyAsync(info, ct);
                int count = BitConverter.ToInt32(info), w = BitConverter.ToInt32(info, 4), h = BitConverter.ToInt32(info, 8), rate = BitConverter.ToInt32(info, 12);
                if (count is <= 0 or > 4194304 || w is <= 0 or > 2560 || h is <= 0 or > 2560 || Math.Min(w, h) > 1440 || ((w | h) & 1) != 0 || rate is 0 or < -60 or > 60)
                    throw new InvalidDataException("Invalid video frame");
                byte[] packet = new byte[count];
                await stream.ReadExactlyAsync(packet, ct);
                TrackVideo(count);
                progress?.Invoke();
                if (rejected || (waitingForKey && rate > 0)) { Send(0); continue; }
                waitingForKey = false;
                try { picture = await Task.Run(() => decoder.Decode(new Size(w, h), rate, packet), ct); }
                catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
                {
                    Console.Error.WriteLine(e.GetBaseException().Message);
                    if (decoder.Hardware)
                    {
                        decoder.UseCpu();
                        waitingForKey = true; Send(14); Send(0); continue;
                    }
                    rejected = true;
                    Send(12); Send(0); continue;
                }
                if (picture == null) { Send(0); continue; }
            }
            else
            {
                if (length is <= 0 or > 16000000) throw new IOException("Invalid frame");
                byte[] b = new byte[length];
                await stream.ReadExactlyAsync(b, ct);
                TrackVideo(length);
                progress?.Invoke();
                using var data = new MemoryStream(b);
                using var image = Image.FromStream(data, false, true);
                picture = new Bitmap(image);
            }
            if (ct.IsCancellationRequested || IsDisposed) { picture.Dispose(); return; }
            var old = screen.Image;
            screen.Image = picture; screen.Blocked = false;
            // Their corners show the picture, so a new one repaints them too.
            if (tools.Tray.Visible) tools.Tray.Invalidate(false);
            repaintTab?.Invoke();
            decoder.Recycle(old);
            tools.Usage.Frames++; RecordFrame(picture.Size, video ? "H.264" : "JPEG");
            Send(0);
        }
    }

    public async Task Run(Stream stream, CancellationToken ct, Action? progress = null, bool tunnel = false)
    {
        using var life = CancellationTokenSource.CreateLinkedTokenSource(ct);
        paused = false; screen.Blocked = false; screen.Searching = false; stream = new Metered(stream, tools.Usage);
        tools.Attach(Enqueue);
        StartMetrics(); Preferences();
        var read = Read(stream, life.Token, tunnel, progress);
        var write = Write(stream, life.Token);
        try { await Task.WhenAny(read, write).Unwrap(); }
        finally
        {
            tools.Detach(); life.Cancel();
            try { await Task.WhenAll(read, write); } catch { }
            if (!IsDisposed) PauseInput();
        }
    }
}


