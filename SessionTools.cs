using System.Runtime.InteropServices;
using System.Text;
using static Style;

// Chat has its own window. The session owns the inline toolbar controls across route changes.
sealed partial class SessionTools : FawnWindow
{
    enum Op : byte { Options = 1, Chat, Text, Offer, Accept, Data, Next, Done, Cancel, Sound, Display, Ink, Clear, DeviceName, Resume, Picture, PictureNext, Stereo, Adapters }
    const int Chunk = 49152;
    // Several file chunks travel at once. The number grows while replies come back quickly and
    // shrinks when they slow down, so a large file does not bury the screen picture or input.
    const int MaxInFlight = 16;
    readonly Queue<long> flight = new();
    int allowed = 2;
    long quickest = long.MaxValue;
    readonly bool host;
    readonly FawnCheck keys = new() { Text = "Keyboard" }, mouse = new() { Text = "Mouse" }, files = new() { Text = "File transfers", Checked = true };
    readonly Button sendFile;
    bool hidden;
    internal int Version { get; private set; }
    bool FilesAllowed => !hidden && (host ? files.Checked : (peer & 8) != 0);
    public void BindAccess(Access access, bool allowFiles)
    {
        files.Checked = allowFiles;
        keys.Checked = access.Keyboard; mouse.Checked = access.Mouse;
        void Update(object? _, EventArgs e) => access.Inputs(keys.Checked, mouse.Checked);
        keys.CheckedChanged += Update; mouse.CheckedChanged += Update;
    }
    string FilesOff => host ? "File transfers are off. Turn them on under the shield button." : "File transfers are off";
    void FilePolicy()
    {
        sendFile.Enabled = FilesAllowed;
        if (!FilesAllowed)
        {
            if (Busy) Cancel(true);
            transfer.Text = FilesOff;
        }
        else if (file == null && offered == null && transfer.Text == FilesOff) transfer.Text = "Drop a file here, or paste with Ctrl + V";
    }
    public void Privacy(bool pause)
    {
        if (hidden == pause) return;
        hidden = pause; Version++; serial++;
        if (pause)
        {
            kept = default; earlier = 0;
            StopAudio(); overlay?.Dispose(); overlay = null;
            refreshing = true; clock.Stop(); ClearPictures(); pictures.Checked = clipboard.Checked = sound.Checked = all.Checked = false; refreshing = false;
            Display = null; selected = 0; peer = 0; textActive = false;
            if (Busy) ResetFile("Transfer cancelled");
            Reveal(Section.None); Activity?.Invoke(false); Hide(); Enabled = false;
        }
        else if (connected)
        {
            Enabled = true; Options(); UpdateOptions(); FilePolicy();
        }
    }
    public bool CanTransmit(byte[] packet, int version)
    {
        if (!connected || hidden || version != Version) return false;
        return (Op)packet[host ? 8 : 9] switch
        {
            Op.Sound or Op.Stereo => SoundOn,
            Op.Text => TextOn,
            Op.Picture or Op.PictureNext => ImagesOn,
            Op.Offer or Op.Accept or Op.Next or Op.Data or Op.Resume => FilesAllowed,
            _ => true
        };
    }
    readonly Form owner;
    readonly ChatView history = new();
    readonly FawnText draft = new() { MaxLength = 1500, PlaceholderText = "Write a message" };
    readonly Label transfer = new();
    readonly FawnCheck clipboard = new(), sound = new(), all = new(), draw = new() { Checked = true };
    internal enum Section { None, Files, Permissions, Details }
    internal readonly Panel Tray = new() { BackColor = BG, Visible = false, Margin = Padding.Empty };
    readonly Dictionary<Control, (Section Section, Rectangle Bounds)> rows = new();
    internal Section Expanded { get; private set; }
    internal Action? LayoutBar;
    internal void AddDetail(Label label, Rectangle bounds)
    {
        rows.Add(label, (Section.Details, bounds));
        label.Visible = false;
        Tray.Controls.Add(label);
    }
    internal bool ChatUnread { get; private set; }
    internal bool FileUnread { get; private set; }
    internal Action? BadgesChanged;
    void ReadChat() { ChatUnread = false; BadgesChanged?.Invoke(); }
    internal void ToggleSection(Section section) => Reveal(Expanded == section ? Section.None : section);
    internal void Reveal(Section section)
    {
        if (section != Section.None && (hidden || !connected)) return;
        Expanded = section;
        if (section == Section.Files) { FileUnread = false; BadgesChanged?.Invoke(); }
        LayoutBar?.Invoke();
    }
    // Rows are laid out on a card 300 wide; full and half width rows stretch with a wider one.
    internal int ArrangeTray(int dpi, int width)
    {
        int Px(int n) => (int)Math.Round(n * dpi / 96d);
        int wide = width * 96 / dpi, bottom = 0;
        Tray.SuspendLayout();
        foreach (var (control, row) in rows)
        {
            bool show = row.Section == Expanded && (control != save && control != stop || control.Enabled)
                && (control != sendFile || !stop.Enabled);
            control.Visible = show;
            if (!show) continue;
            var r = row.Bounds;
            if (control == stop && !save.Enabled) r.Width = 276;
            if (r.Width == 276) r.Width = wide - 24;
            else if (r.Width == 134) { r.Width = (wide - 32) / 2; if (r.X > 12) r.X = wide - 12 - r.Width; }
            control.SetBounds(Px(r.X), Px(r.Y), Px(r.Width), Px(r.Height));
            if (control.Font.Unit != GraphicsUnit.Pixel || control.Font.Size != Px(14))
                control.Font = Face(Px(14), control is Button);
            bottom = Math.Max(bottom, r.Bottom);
        }
        int height = bottom == 0 ? 0 : Px(bottom + 10);
        if (height > 0) Tray.Size = new Size(width, height);
        Tray.Visible = height != 0;
        Tray.ResumeLayout();
        Tray.Invalidate();
        return height;
    }
    // Paints what the card floats over, for its corners. Null means a plain parent.
    internal Action<Graphics>? Under;
    void ShapeCard()
    {
        Tray.Paint += (_, e) =>
        {
            PaintCorners(e.Graphics, Tray, new RectangleF(0, 0, Tray.Width, Tray.Height), Radius * Tray.DeviceDpi / 96f, Under);
            using var outline = Rounded(new RectangleF(.5f, .5f, Tray.Width - 1.5f, Tray.Height - 1.5f), Radius * Tray.DeviceDpi / 96f);
            using var pen = new Pen(Rule, Tray.DeviceDpi / 96f);
            e.Graphics.DrawPath(pen, outline);
        };
    }
    readonly System.Windows.Forms.Timer clock = new() { Interval = 200 };
    Button save, stop;
    Func<byte[], bool>? transmit;
    bool connected, refreshing;
    int peer, selected;
    uint sequence;
    SessionAudio? audio;
    FileStream? file;
    string? partial, destination, offered;
    long size;
    bool sending, waiting;
    internal bool Transferring => file != null || offered != null;
    // A PC trusted for unattended access does not wait for anyone to click.
    internal bool Trusted;
    // The viewer wants to hear this PC and nobody here has answered yet.
    internal bool SoundRequested => host && connected && !hidden && !soundDeclined && !sound.Checked && (peer & 2) != 0;
    internal Action? SoundRequestChanged;
    bool soundDeclined, soundRequest;
    // What was being shared when the connection dropped, restored when it returns.
    (bool Text, bool Images, bool Sound) kept;
    int earlier;
    internal void AnswerSound(bool share)
    {
        if (share && SoundRequested) sound.Checked = true;
        else soundDeclined = true;
        CheckSoundRequest();
    }
    void CheckSoundRequest()
    {
        bool now = SoundRequested;
        if (now == soundRequest) return;
        soundRequest = now; SoundRequestChanged?.Invoke();
    }
    internal Action? TransferChanged;
    int serial;
    Annotation? overlay;
    public Rectangle? Display { get; private set; }
    // The other person's clicks and keys are dropped only where they would land on this app's own
    // windows, so they can't approve their own access. Minimizing is harmless and stays allowed.
    public bool InUse => Guards(WindowFromPoint(Cursor.Position));
    internal bool Guards(nint hit)
    {
        if (hit == 0 || GetWindowThreadProcessId(hit, out int process) == 0 || process != Environment.ProcessId) return false;
        var control = Control.FromChildHandle(hit);
        // A menu or a Windows dialog of ours has no window of its own kind to walk up from.
        if (control?.FindForm() is not Form form) return true;
        for (Form? f = form; f != null; f = f.Owner)
            if (f == owner || f == this) return !(Control.FromHandle(hit) is KeyButton b &&
                (b.AccessibleName == "Minimize" || f == this && b.AccessibleName == "Close"));
        return false;
    }
    [DllImport("user32")] static extern nint WindowFromPoint(Point point);
    [DllImport("user32")] static extern int GetWindowThreadProcessId(nint window, out int process);
    public bool KeyboardGuard => owner.ContainsFocus || ContainsFocus;
    public Action<string>? PeerName;
    public Action<List<string>>? PeerAdapters;
    // This PC's network adapter addresses, so the other one can wake it later.
    internal Func<byte[]> Adapters = Wake.Adapters;
    public event Action? ClearRequested;
    public Action<bool>? Activity;
    // What can be shared, each with its own button.
    internal enum Share { Text, Images, Audio }
    internal CheckBox Choice(Share kind) => kind switch { Share.Text => clipboard, Share.Images => pictures, _ => sound };
    static int Flag(Share kind) => kind switch { Share.Text => 1, Share.Images => 16, _ => 2 };
    internal static string NameOf(Share kind) => kind switch { Share.Text => "Text clipboard", Share.Images => "Images", _ => "System audio" };
    internal void ToggleShare(Share kind)
    {
        var choice = Choice(kind);
        if (connected && !hidden && choice.Enabled) choice.Checked = !choice.Checked;
    }
    // Chosen: turned on here. Active: turned on at both ends. Asked: only the other person turned it on.
    internal (bool Chosen, bool Active, bool Asked, string Tip) ShareState(Share kind)
    {
        bool chosen = Choice(kind).Checked, theirs = connected && (peer & Flag(kind)) != 0;
        bool active = kind switch { Share.Text => TextOn, Share.Images => ImagesOn, _ => SoundOn };
        string state = !Choice(kind).Enabled ? "Not available in practice mode" : active ? "On" : chosen ? "Waiting for the other person" :
            theirs ? "Off. The other person wants to share it" : "Off";
        string about = kind switch
        {
            Share.Text => "Copy and paste text between both PCs. Avoid secrets.",
            Share.Images => "Copy and paste pictures between both PCs.",
            _ => host ? "Lets them hear all sound from this PC." : "Hear all sound from the other PC. They are asked to share it."
        };
        return (chosen, active, theirs && !chosen, $"{NameOf(kind)}: {state}{Environment.NewLine}{about}");
    }
    public bool Sharing => ImagesOn || TextOn || SoundOn || (host && all.Checked);
    protected override bool ShowWithoutActivation => true;
    internal Func<Rectangle[]> Displays = () => Screen.AllScreens.OrderByDescending(s => s.Primary).Take(16).Select(s => s.Bounds).ToArray();
    public int DisplayCount { get; private set; }
    public int SelectedDisplay { get; private set; }
    public void ChooseDisplay(int index)
    {
        if (host || index < 0 || index >= DisplayCount || index == SelectedDisplay) return;
        SelectedDisplay = index;
        Send(Op.Display, [(byte)index]);
    }
    public bool CanDraw => host ? draw.Checked : (peer & 4) != 0;
    internal Func<SessionAudio> CreateAudio = () => new SessionAudio();
    internal Func<uint> Revision = GetClipboardSequenceNumber;
    internal Func<string> ReadText = () => Clipboard.GetText();
    internal Action<string> WriteText = t => Clipboard.SetText(t);
    [DllImport("user32")] static extern uint GetClipboardSequenceNumber();
    public SessionTools(Form owner, bool host)
    {
        this.host = host; this.owner = owner;
#if PLAYGROUND
        SimulateDevices();
#endif
        Text = "Fawntastiq   /   Chat";
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false; BackColor = BG; ForeColor = Style.Ink;
        Font = Face(14); ClientSize = new Size(374, 440);
        history.Font = draft.Font = Face(14);
        history.SetBounds(18, 16, 338, 360); Controls.Add(history);
        Theme.Field(this, draft, 62, 386, 204, 36);
        var attachMenu = new FawnMenu(190);
        void Attachment(string name, Action pick)
        {
            var item = new ToolStripMenuItem(name) { Padding = new Padding(6, 6, 14, 6) };
            item.Click += (_, _) => pick();
            attachMenu.Items.Add(item);
        }
        // The chat's paperclip and the toolbar's send button offer the same two choices.
        Control from = null!;
        Attachment("Send a file", () => Attach(false, from.FindForm()!));
        Attachment("Send a folder", () => Attach(true, from.FindForm()!));
        void Choose(Control at)
        {
            from = at;
            foreach (ToolStripItem item in attachMenu.Items) item.ForeColor = Style.Ink;
            attachMenu.Show(at, new Point(0, 0), ToolStripDropDownDirection.AboveRight);
        }
        KeyButton attach = null!;
        attach = (KeyButton)Home.ActionButton("", () =>
        {
            if (!FilesAllowed) { Log(FilesOff); return; }
            if (Busy) { Log("Wait for the current transfer to finish."); return; }
            Choose(attach);
        }, false, 36, 36);
        attach.Glyph = "paperclip"; attach.Flat = true; attach.AccessibleName = "Attach a file or folder";
        attach.Location = new Point(18, 386); Controls.Add(attach);
        Disposed += (_, _) => attachMenu.Dispose();
        chatAccept = (KeyButton)Home.ActionButton("Accept", Save, true, 165, 34);
        chatCancel = (KeyButton)Home.ActionButton("Cancel", () => Cancel(true), false, 165, 34);
        chatAccept.Location = new Point(191, 344); chatCancel.Location = new Point(18, 344);
        chatAccept.Visible = chatCancel.Visible = false;
        Controls.Add(chatAccept); Controls.Add(chatCancel);
        var send = Home.ActionButton("Send", Chat, true, 82, 36);
        send.Location = new Point(274, 386); Controls.Add(send); chatSend = send;
        draft.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Chat(); } };

        void Add(Section page, Control c, int x, int y, int w, int h)
        {
            rows.Add(c, (page, new Rectangle(x,y,w,h)));
            c.ForeColor = Style.Ink; c.Visible = false;
            Tray.Controls.Add(c);
        }
        Button Key(Section page, string text, Action click, int x, int y, int w, bool primary = false)
        {
            var b = Home.ActionButton(text, click, primary, w, 34);
            Add(page, b, x, y, w, 34); return b;
        }
        ShapeCard();
        transfer.AutoEllipsis = true; transfer.UseMnemonic = false;
        transfer.TextAlign = ContentAlignment.MiddleLeft;
        Add(Section.Files, transfer, 12, 8, 276, 40);
        sendFile = Key(Section.Files, "Send a file or folder", () => { if (!Busy) Choose(sendFile); }, 12, 52, 276, true);
        save = Key(Section.Files, "Accept", Save, 154, 52, 134, true);
        stop = Key(Section.Files, "Cancel", () => Cancel(true), 12, 52, 134);
        var inbox = Key(Section.Files, "Open folder", OpenInbox, 12, 92, 276);
        var tip = new ToolTip();
        tip.SetToolTip(inbox, "Received items go to Downloads  /  Fawntastiq");
        Disposed += (_, _) => tip.Dispose();
        void RefreshTransfer(object? _, EventArgs e)
        { TransferChanged?.Invoke(); ShowChoices();
            stop.Text = save.Enabled ? "Decline" : "Cancel";
            if (Expanded == Section.Files && !Tray.IsDisposed) LayoutBar?.Invoke();
        }
        save.EnabledChanged += RefreshTransfer;
        stop.EnabledChanged += RefreshTransfer;
        Activated += (_, _) => ReadChat();
        transfer.TextChanged += (_, _) => FollowTransfer();
        history.Opened += OpenInbox;
        EnableDrop(history); EnableDrop(draft);
        if (host)
        {
            files.CheckedChanged += (_, _) => { FilePolicy(); Options(); };
            Add(Section.Permissions, keys, 12, 8, 134, 30);
            Add(Section.Permissions, mouse, 154, 8, 134, 30);
            var note = new Label { Text = "Requires control approval", TextAlign = ContentAlignment.MiddleLeft };
            Add(Section.Permissions, note, 12, 40, 276, 22); note.ForeColor = Muted;
            all.Text = "Allow display switching";
            Add(Section.Permissions, files, 12, 66, 276, 30);
            Add(Section.Permissions, all, 12, 98, 276, 30);
            all.Enabled = Displays().Length > 1;
            draw.Text = "Allow annotations";
            Add(Section.Permissions, draw, 12, 130, 276, 30);
            Key(Section.Permissions, "Clear marks", ClearHost, 12, 166, 276);
            draw.CheckedChanged += (_, _) =>
            {
                if (!draw.Checked) ClearHost();
                if (connected) Options();
            };
        }
        EnableDrop(Tray);
        EnableDrop(sendFile);
        foreach (var option in new[] { clipboard, pictures, sound, all }) option.CheckedChanged += (_, _) =>
        {
            if (!connected || refreshing) return;
            if (host && !all.Checked && selected != 0) SetDisplay(0);
            Options(); UpdateOptions(); CheckSoundRequest();
        };
        clock.Tick += (_, _) => { CheckText(); CheckPicture(); };
        FormClosing += (_, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.F1) { e.SuppressKeyPress = true; ShortcutGuide.Show(this); return; }
        };
        ResetFile("Drop a file here, or paste with Ctrl + V");
#if PLAYGROUND
        sound.Enabled = clipboard.Enabled = pictures.Enabled = false;
#endif
        PrepareDialog();
        laidOut = true;
    }
    internal bool HandleTrayKey(Keys key)
    {
        if (Expanded == Section.None) return false;
        if (key == Keys.Escape) { Reveal(Section.None); return true; }
        if (Expanded != Section.Files || key != (Keys.Control | Keys.V)) return false;
        if (!FilesAllowed || Busy) return true;
        try
        {
            var paths = Clipboard.GetFileDropList();
            if (paths.Count == 1 && paths[0] is string path) Offer(path);
            else transfer.Text = "Copy one file or folder first.";
        }
        catch (ExternalException) { transfer.Text = "Clipboard unavailable."; }
        return true;
    }
    // The chat button shows the window, and hides it when it is already up.
    internal void ToggleChat() { if (Visible && WindowState != FormWindowState.Minimized && !ChatUnread) Hide(); else Open(); }
    public void Open()
    {
        if (IsDisposed || hidden) return;
        ReadChat();
        if (!Visible) Show(owner);
        BringToFront(); Activate(); draft.Focus();
    }
    void Notify()
    {
        if (ContainsFocus || IsDisposed) return;
        ChatUnread = true;
        BadgesChanged?.Invoke();
    }
    [DllImport("user32")] static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32")] static extern bool IsWindowVisible(nint window);
    // A new message brings the chat up without taking the keyboard from whatever is being typed.
    void Announce()
    {
        if (IsDisposed || hidden || ContainsFocus) return;
        bool ownerShown = owner.Visible && owner.WindowState != FormWindowState.Minimized;
        if (!Visible || WindowState == FormWindowState.Minimized || !IsWindowVisible(Handle))
        {
            if (Visible) Hide();
            Owner = ownerShown ? owner : null;
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            var area = Screen.FromControl(owner).WorkingArea;
            StartPosition = FormStartPosition.Manual;
            Show();
            Location = new Point(area.Right - Width - 16, area.Bottom - Height - 16);
        }
        // Above other programs for a moment, then an ordinary window again.
        const uint keep = 0x1 | 0x2 | 0x10; // no size, move or activation
        SetWindowPos(Handle, -1, 0, 0, 0, 0, keep);
        SetWindowPos(Handle, -2, 0, 0, 0, 0, keep);
    }
    internal void EnableDrop(Control target)
    {
        target.AllowDrop = true;
        target.DragEnter += Drag;
        target.DragDrop += Drop;
    }
    public void Drag(object? sender, DragEventArgs e)
    {
        if (connected && FilesAllowed && !Busy && e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy;
    }
    public void Drop(object? sender, DragEventArgs e)
    {
        if (!connected || !FilesAllowed || Busy) return;
        if (e.Data?.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            // A drop on the chat stays in the chat.
            bool chat = sender == history || sender == draft;
            if (!chat) Reveal(Section.Files);
            if (paths.Length != 1) { if (chat) Log("Send one file or folder at a time."); else transfer.Text = "Send one file or folder at a time."; return; }
            Offer(paths[0], !chat);
        }
    }
    public void Attach(Func<byte[], bool> write)
    {
        transmit = write; connected = true;
        if (!hidden)
        {
            refreshing = true;
            (clipboard.Checked, pictures.Checked, sound.Checked) = kept;
            refreshing = false; kept = default;
        } Enabled = !hidden; serial++; Version++; if (!suspended) FilePolicy();
        textActive = false; sequence = Revision(); Options(); UpdateOptions();
#if PLAYGROUND
        Send(Op.DeviceName,Encoding.UTF8.GetBytes(OwnerName));
#elif SMOKE
        Send(Op.DeviceName,Encoding.UTF8.GetBytes(host?"Studio PC":"Work laptop"));
#else
        Send(Op.DeviceName, Encoding.UTF8.GetBytes(Environment.MachineName));
#endif
        var adapters = Adapters();
        if (adapters.Length > 0) Send(Op.Adapters, adapters);
    }
    public void Detach()
    {
        if (!connected) return;
        if (!hidden) { kept = (clipboard.Checked, pictures.Checked, sound.Checked); earlier = peer; }
        connected = false; Reveal(Section.None); serial++; transmit = null; clock.Stop(); peer = 0;
        Activity?.Invoke(false); StopAudio(); overlay?.Dispose(); overlay = null;
        clock.Stop(); ClearPictures(); pictures.Checked = clipboard.Checked = sound.Checked = all.Checked = false;
        selected = 0; Display = null; CheckSoundRequest();
        if (file != null) { suspended = true; transfer.Text = "Paused until the connection returns"; } else if (Busy) ResetFile("Transfer interrupted");
        if (!IsDisposed) { Enabled = false; }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { LayoutBar = null; SoundRequestChanged = null; ClearReceived(); Detach(); if (Busy) ResetFile("Session ended"); Tray.Dispose(); clock.Dispose(); }
        base.Dispose(disposing);
    }
    bool Send(Op op, byte[] data)
    {
        if (!connected || hidden || data.Length > 65536) return false;
        int header = host ? 8 : 9;
        byte[] packet = new byte[header + 1 + data.Length];
        if (host) BitConverter.TryWriteBytes(packet.AsSpan(), -20);
        else
        {
            packet[0] = 20;
            // Use the unused second argument to discard queued tools traffic across privacy transitions.
            BitConverter.TryWriteBytes(packet.AsSpan(5), Version);
        }
        BitConverter.TryWriteBytes(packet.AsSpan(host ? 4 : 1), data.Length + 1);
        packet[header] = (byte)op; data.CopyTo(packet, header + 1);
        return transmit?.Invoke(packet) == true;
    }
    static string Amount(long bytes) => bytes >= 1048576 ? $"{bytes / 1048576d:0.#} MB" : bytes >= 1024 ? $"{bytes / 1024d:0.#} KB" : $"{bytes} bytes";
    static string Now => DateTime.Now.ToString("t");
    internal Action<string> ShowFolder = path => System.Diagnostics.Process.Start("explorer.exe", "\"" + path + "\"")?.Dispose();
    void OpenInbox()
    {
        try { ShowFolder(InboxFolder()); }
        catch (Exception e) when (e is not OutOfMemoryException) { transfer.Text = "Could not open the folder."; }
    }
    void Log(string message) => history.Add(ChatView.Who.Notice, message);
    internal void Chat()
    {
        var message = draft.Text.Trim();
        if (message.Length > 0 && Send(Op.Chat, Encoding.UTF8.GetBytes(message)))
        {
            history.Add(ChatView.Who.Mine, message, Now); draft.Clear();
        }
    }
    void ClearHost()
    {
        overlay?.Dispose(); overlay = null;
        Send(Op.Clear, []);
    }
    internal void Options()
    {
        int count = host && all.Checked ? Displays().Length : 1;
        Send(Op.Options, [(byte)((clipboard.Checked ? 1 : 0) | (sound.Checked ? 2 : 0) | (host && draw.Checked ? 4 : 0) | (host && files.Checked ? 8 : 0) | (pictures.Checked ? 16 : 0) | (file != null ? 32 : 0) | (SessionAudio.CanPlayStereo ? 64 : 0)), (byte)count, (byte)selected]);
    }
    void SetDisplay(int n)
    {
        if (!host || n != 0 && !all.Checked) return;
        var screens = Displays();
        if (n < 0 || n >= screens.Length) return;
        selected = n; Display = n == 0 ? null : screens[n];
        overlay?.Dispose(); overlay = null;
        Send(Op.Clear, []); Options();
        transfer.Text = n == 0 ? "Sharing the main display" : $"Sharing display {n + 1}";
    }
    bool TextOn => !hidden && connected && clipboard.Checked && (peer & 1) != 0;
    bool SoundOn => !hidden && connected && sound.Checked && (peer & 2) != 0;
    bool textActive;
    void UpdateOptions()
    {
        if (ImagesOn != pictureActive) { ClearPictures(); pictureActive = ImagesOn; pictureSequence = Revision(); }
        if (TextOn != textActive) { textActive = TextOn; sequence = Revision(); }
        clock.Enabled = TextOn || ImagesOn; Activity?.Invoke(Sharing);
        if (!SoundOn) { StopAudio(); return; }
        if (audio != null) return;
        var current = audio = CreateAudio();
        // Stereo only for a viewer that says it can play it; older builds hear the mono stream.
        current.Stereo = host && (peer & 64) != 0 && SessionAudio.CanPlayStereo;
        var ui = SynchronizationContext.Current!;
        void Failed() => ui.Post(_ =>
        {
            if (current != audio || !connected) return;
            sound.Checked = false; Log("PC audio unavailable. Check the audio device."); Notify();
        }, null);
        try { current.Start(host, b => ui.Post(_ => { if (current == audio && SoundOn) Send(current.Stereo ? Op.Stereo : Op.Sound, b); }, null), Failed); }
        catch { Failed(); }
    }
    void StopAudio() { var old = audio; audio = null; old?.Dispose(); }
    void CheckText()
    {
        if (!TextOn || sequence == Revision()) return;
        try
        {
            string text = ReadText();
            sequence = Revision();
            if (text.Length > 65536 || Encoding.UTF8.GetByteCount(text) > 65536) { Warn("Text exceeds 65,536 UTF-8 bytes. Copy a smaller selection."); return; }
            if (text.Length > 0) Send(Op.Text, Encoding.UTF8.GetBytes(text));
        }
        catch (ExternalException) { }
    }
    void Attach(bool directory, Form window)
    {
        if (Busy) return;
        int id = serial;
        string? path = null;
        if (directory)
        {
            using var dialog = new FolderBrowserDialog { Description = "Send a folder to the other PC", UseDescriptionForTitle = true };
            if (dialog.ShowDialog(window) == DialogResult.OK) path = dialog.SelectedPath;
        }
        else
        {
            using var dialog = new OpenFileDialog { Title = "Send a file to the other PC", RestoreDirectory = true };
            if (dialog.ShowDialog(window) == DialogResult.OK) path = dialog.FileName;
        }
        if (path != null && id == serial) Offer(path, false);
    }
    internal void Offer(string path, bool reveal = true)
    {
        if (!FilesAllowed) { transfer.Text = FilesOff; return; }
        if (!connected || Busy) return;
        try
        {
            if (reveal) Reveal(Section.Files);
            if (Directory.Exists(path)) { PrepareFolder(path); return; }
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            StartOffer(Path.GetFileName(path));
        }
        catch { ResetFile("Could not send this file."); }
    }
    void ResetFile(string text)
    {
        work?.Cancel(); work = null; folder = suspended = false; transferId = Guid.Empty;
        try { file?.Dispose(); } catch { }
        if (partial != null) try { File.Delete(partial); } catch { }
        partial = destination = offered = null; file = null; sending = waiting = false;
        FileUnread = false; BadgesChanged?.Invoke();
        save.Enabled = stop.Enabled = false; transfer.Text = text;
        FollowTransfer(); card = null;
    }
    // Each transfer also appears in the chat, where its line follows what happens to it.
    ChatView.Message? card;
    KeyButton chatAccept = null!, chatCancel = null!;
    Control chatSend = null!;
    bool laidOut;
    void AddCard(ChatView.Who from, string name, string status)
    {
        card = history.AddFile(from, name, status, Now);
        ShowChoices();
    }
    void FollowTransfer()
    {
        if (card == null) return;
        string text = transfer.Text;
        history.Update(card, text switch
        {
            "File saved" or "Folder saved" => "Saved  ·  click to open the folder",
            "File sent" => "Sent",
            _ when text.StartsWith("Waiting for acceptance") => "Waiting for them to accept",
            _ => text.Replace("   ", "  ·  ")
        }, opens: text is "File saved" or "Folder saved");
    }
    void ShowChoices()
    {
        // Before the window is scaled to the display, the sizes here would be scaled a second time.
        if (!laidOut) return;
        bool answer = save.Enabled, cancel = stop.Enabled;
        chatAccept.Visible = answer; chatCancel.Visible = cancel;
        // Alone, Cancel takes the whole row.
        chatCancel.Width = answer ? chatAccept.Width : chatAccept.Right - chatCancel.Left;
        chatCancel.Text = answer ? "Decline" : "Cancel"; chatCancel.Invalidate();
        // The buttons take their room from the bottom of the conversation.
        history.Height = (answer || cancel ? chatAccept.Top : chatSend.Top) - history.Top - 10 * DeviceDpi / 96;
    }
    void Cancel(bool notify)
    {
        if (notify) Send(Op.Cancel, []);
        ResetFile("Transfer cancelled");
    }
    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath(in Guid folderId, uint flags, nint token, out nint path);
    static string InboxFolder()
    {
        Guid downloads = new("374DE290-123F-4565-9164-39C4925E467B");
        int result = SHGetKnownFolderPath(in downloads, 0x8000, 0, out var path);
        try
        {
            Marshal.ThrowExceptionForHR(result);
            return Directory.CreateDirectory(Path.Combine(Marshal.PtrToStringUni(path)!, "Fawntastiq")).FullName;
        }
        finally { Marshal.FreeCoTaskMem(path); }
    }
    void Save()
    {
        if (!FilesAllowed || offered == null || file != null || !FolderPackage.SafeName(offered)) return;
        try
        {
            string root = InboxFolder(), path = Path.Combine(root, offered);
            string ext = folder ? "" : Path.GetExtension(offered);
            for (int n = 2; File.Exists(path) || Directory.Exists(path); n++)
                path = Path.Combine(root, offered[..^ext.Length] + $" ({n})" + ext);
            Accept(path);
        }
        catch { transfer.Text = "Cannot access Downloads. Check folder access."; }
    }
    internal void Accept(string path)
    {
        if (!FilesAllowed || offered == null || file != null) return;
        try
        {
            if (File.Exists(path) || Directory.Exists(path)) throw new IOException();
            destination = path;
            string temp = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ".partial");
            file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            partial = temp; save.Enabled = false;
            if (!Send(Op.Accept, [])) throw new IOException();
        }
        catch { Cancel(true); transfer.Text = "Cannot save to Downloads. Check folder access."; }
    }
    void Progress()
    {
        transfer.Text = $"{(sending ? "Sending" : "Receiving")}   {file!.Position * 100d / Math.Max(1, size):0}%   /   {size / 1048576d:0.##} MB";
    }
    void Next()
    {
        if (file == null || !sending) return;
        while (flight.Count < allowed && file.Position < size)
        {
            byte[] bytes = new byte[(int)Math.Min(Chunk, size - file.Position)];
            file.ReadExactly(bytes); Progress();
            flight.Enqueue(Environment.TickCount64);
            if (!Send(Op.Data, bytes)) throw new IOException();
        }
    }
    void RestartFlight() { flight.Clear(); allowed = 2; quickest = long.MaxValue; }
    void Acknowledged()
    {
        if (!flight.TryDequeue(out long sent)) return;
        long wait = Environment.TickCount64 - sent;
        quickest = Math.Min(quickest, wait);
        allowed = wait <= quickest + Math.Max(80, quickest / 2) ? Math.Min(MaxInFlight, allowed + 1) : Math.Max(1, allowed - 1);
    }
    void ReceiveData(byte[] bytes)
    {
        if (sending || file == null || partial == null || destination == null) return;
        if (bytes.Length != Math.Min(Chunk, size - file.Position)) throw new IOException();
        file.Write(bytes); Progress();
        if (file.Position < size) { if (!Send(Op.Next, [])) throw new IOException(); return; }
        file.Dispose(); file = null;
        if (folder) { FinishFolder(); return; }
        FolderPackage.Mark(partial);
        File.Move(partial, destination, false); partial = null;
        Completed?.Invoke(Path.GetFileName(destination), false, false); Send(Op.Done, []); if (card?.Body != Path.GetFileName(destination)) Log("Saved   " + Path.GetFileName(destination)); ResetFile("File saved");
    }
    public void Ink(int kind, int x, int y)
    {
        if (!host) Send(Op.Ink, [(byte)kind, .. BitConverter.GetBytes(x), .. BitConverter.GetBytes(y)]);
    }
    public async Task Receive(Stream stream, int length, CancellationToken ct)
    {
        if (length is < 1 or > 65537) throw new InvalidDataException();
        var data = new byte[length];
        await stream.ReadExactlyAsync(data, ct);
        ct.ThrowIfCancellationRequested();
        if (!connected) return;
        Dispatch((Op)data[0], data[1..]);
    }
    void Dispatch(Op op, byte[] b)
    {
        if (hidden) return;
        if (!FilesAllowed && op is Op.Offer or Op.Accept or Op.Next or Op.Data or Op.Resume)
        {
            if (op == Op.Offer) Send(Op.Cancel, []);
            return;
        }
        switch (op)
        {
            case Op.DeviceName when b.Length is > 0 and <= 256: PeerName?.Invoke(Encoding.UTF8.GetString(b)); break;
            case Op.Options when b.Length == 3:
                // What they shared before a dropped connection is not a new request.
                int added = b[0] & ~(peer | earlier);
                peer = b[0] & 127; earlier = 0;
                if (suspended) { if ((peer & 32) == 0) Cancel(true); else ResumeAfterOptions(); }
                FilePolicy();
                if (!host)
                {
                    refreshing = true;
                    DisplayCount = Math.Clamp((int)b[1],1,16);
                    SelectedDisplay = b[2] < DisplayCount ? b[2] : 0;
                    refreshing = false;
                }
                UpdateOptions();
                if ((added & 2) != 0)
                {
                    soundDeclined = false;
                    // Sharing sound needs the host's yes. Once given, the viewer simply hears it.
                    if ((!host || Trusted) && !sound.Checked && sound.Enabled) sound.Checked = true;
                }
                CheckSoundRequest();
                // A dot on the button says the other person wants to share something.
                if (Enum.GetValues<Share>().Any(kind => (added & Flag(kind)) != 0 && !Choice(kind).Checked)) BadgesChanged?.Invoke();
                break;
            case Op.Display when host && b.Length == 1: SetDisplay(b[0]); break;
            case Op.Chat when b.Length is > 0 and <= 6000:
                history.Add(ChatView.Who.Theirs, Encoding.UTF8.GetString(b).ReplaceLineEndings(" "), Now); Notify(); Announce(); break;
            case Op.Text when TextOn && b.Length > 0:
                try { var text = Encoding.UTF8.GetString(b); if (!text.Contains('\0')) { WriteText(text); lastReceived = sequence = Revision(); } }
                catch (ExternalException) { Log("Could not update the clipboard."); }
                break;
            case Op.Picture when ImagesOn: ReceivePicture(b); break;
            case Op.PictureNext when ImagesOn: NextPicture(); break;
            case Op.Sound when !host && SoundOn: audio?.Play(b); break;
            case Op.Stereo when !host && SoundOn: audio?.PlayStereo(b); break;
            case Op.Adapters when b.Length is > 0 and <= 24 && b.Length % 6 == 0:
                PeerAdapters?.Invoke(b.Chunk(6).Select(System.Convert.ToHexString).ToList()); break;
            case Op.Clear when !host: ClearRequested?.Invoke(); break;
            case Op.Ink when host && draw.Checked && b.Length == 9:
                int x = BitConverter.ToInt32(b, 1), y = BitConverter.ToInt32(b, 5);
                if (x is < 0 or > 65535 || y is < 0 or > 65535 || b[0] > 5) return;
#if !PLAYGROUND
                overlay ??= new Annotation(Display ?? Screen.PrimaryScreen!.Bounds);
                overlay.Mark(b[0], x, y);
#endif
                break;
            case Op.Offer when b.Length is > 25 and <= 1049:
                if (Busy) { Cancel(true); break; }
                transferId = new Guid(b.AsSpan(0, 16)); folder = b[16] == 1;
                size = BitConverter.ToInt64(b, 17);
                var name = Encoding.UTF8.GetString(b, 25, b.Length - 25);
                if (size < 0 || b[16] > 1 || !FolderPackage.SafeName(name))
                {
                    Cancel(true); break;
                }
                offered = name; save.Enabled = stop.Enabled = true;
                transfer.Text = (folder ? "Incoming folder   " : "Incoming file   ") + name;
                transfer.Text += $"  ({size:N0} bytes)";
                AddCard(ChatView.Who.Theirs, name, $"{Amount(size)}  ·  accept it below");
                FileUnread = Expanded != Section.Files || owner.WindowState == FormWindowState.Minimized;
                BadgesChanged?.Invoke();
                break;
            case Op.Resume when sending && file != null && b.Length == 24:
                long offset = BitConverter.ToInt64(b, 16);
                if (new Guid(b.AsSpan(0, 16)) != transferId || offset < 0 || offset > file.Position) { Cancel(true); break; }
                try { file.Position = offset; waiting = false; RestartFlight(); Next(); } catch { Cancel(true); }
                break;
            case Op.Accept when sending && waiting:
                try
                {
                    waiting = false; RestartFlight();
                    if (size == 0 && !Send(Op.Data, [])) throw new IOException();
                    Next();
                }
                catch { Cancel(true); }
                break;
            case Op.Next when sending && !waiting && file != null:
                try { Acknowledged(); Next(); } catch { Cancel(true); }
                break;
            case Op.Data:
                try { ReceiveData(b); } catch { Cancel(true); Log("Could not save file."); }
                break;
            case Op.Done when sending && !waiting && file?.Position == size: Completed?.Invoke(sourceName, true, folder); ResetFile("File sent"); break;
            case Op.Cancel: Cancel(false); break;
        }
    }
}

