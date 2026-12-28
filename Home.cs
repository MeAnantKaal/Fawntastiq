using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using static Style;

sealed partial class Home : FawnWindow
{
    readonly CanvasPanel body = new() { Dock = DockStyle.Fill, BackColor = BG };
    readonly CancellationTokenSource shutdown = new();
    readonly Device identity;
    Mailbox mail;
    CancellationTokenSource? listen;
    static string LocalFlag => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskPair", "local-mode");
    static bool LocalOnly => Path.GetFileNameWithoutExtension(Environment.ProcessPath) is "Fawntastiq-Local" or "DeskPair-Local";
    internal string Id => identity.Id;
    internal string ComputerName = Environment.MachineName;
    readonly bool preview;
    readonly ToolTip tips = Theme.Tips();
    CancellationTokenSource? life;
    bool live, registered, online, paused, control, onHome;
    string target = "";
    Label? status;
    KeyButton? connect, retryButton;
    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint window, int id);
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && m.WParam == 71 && registered) StopSession();
        // Alt + F4 and the taskbar's Close. Exit in the tray menu, updates and Windows still close the app.
        if (m.Msg == 0x112 && (m.WParam & 0xFFF0) == 0xF060 && HideOnClose()) return;
        base.WndProc(ref m);
    }
    int Px(int n) => (int)Math.Round(n * DeviceDpi / 96.0);
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.FirstOrDefault() == "--prepare-update")
        {
            Upgrade.FinishRestart(args);
            return;
        }
        if (args.Contains("--licenses"))
        {
            var asm = typeof(Home).Assembly;
            var text = string.Join(Environment.NewLine, new[] { "NOTICE.txt", "Fredoka-OFL.txt", "libdatachannel-LICENSE.txt", "Cloudflare-LICENSE.txt", "Tabler-LICENSE.txt" }.Select(n =>
            {
                using var r = new StreamReader(asm.GetManifestResourceStream(n)!); return r.ReadToEnd();
            }));
            using var window = new FawnWindow { Text = "Fawntastiq   /   Licenses", MaximizeBox = true, MinimumSize = new Size(360,240), Width = 800, Height = 640 };
            var licenses = new FawnText { Font = Face(16), Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, Text = text.ReplaceLineEndings() };
            window.Controls.Add(licenses);
            window.Controls.Add(new FawnScroll(licenses) { Dock = DockStyle.Right, Width = 18, BackColor = Surface });
            Application.Run(window); return;
        }
        bool preview = args.Contains("--preview");
        var ticket = Upgrade.Ticket(args);
        bool created = true; using var instance = preview ? null : new Mutex(ticket == null, Upgrade.Instance, out created);
        if (ticket != null && created) return;
        bool quiet = args.Contains("--tray");
        const string showSignal = Upgrade.Instance + ".Show";
        if (ticket == null && instance != null && !created)
        {
            if (quiet) return;
            if (EventWaitHandle.TryOpenExisting(showSignal, out var running))
            {
                AllowSetForegroundWindow(-1);
                running.Set(); running.Dispose();
            }
            // An older copy is running and cannot be asked.
            else FawnPrompt.Show(null, "Fawntastiq is already running. Open it from the taskbar or system tray.", "Fawntastiq");
            return;
        }
        using var device = new Device(!preview);
        using var home = new Home(device, LocalOnly || (File.Exists(LocalFlag) && File.ReadAllText(LocalFlag) == "local") ? new Lan() : new Mailbox(), preview);
        bool acquired = ticket == null && !preview;
        home.handoff = () =>
        {
            if (ticket == null) return true;
            acquired = Upgrade.Acknowledge(ticket, instance!);
            if (acquired) _ = Upgrade.CleanBackup(ticket);
            return acquired;
        };
        using var show = preview ? null : new EventWaitHandle(false, EventResetMode.AutoReset, showSignal);
        if (show != null) home.ShowWhenSignalled(show);
        // Started at sign-in: stay invisible until the tray icon is there to take its place.
        if (quiet && !preview) { home.startHidden = true; home.Opacity = 0; }
        Application.Run(home);
        if (acquired) instance!.ReleaseMutex();
    }
    Func<bool>? handoff;
    bool startHidden;
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int process);
    internal void ShowWhenSignalled(EventWaitHandle signal)
    {
        RegisteredWaitHandle? wait = null;
        void Listen() => wait = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
        {
            try { BeginInvoke(ShowFromShortcut); }
            catch (InvalidOperationException) { }
        }, null, Timeout.Infinite, false);
        // A signal sent before the window exists stays set until this picks it up.
        if (IsHandleCreated) Listen(); else Shown += (_, _) => Listen();
        FormClosed += (_, _) => wait?.Unregister(null);
    }
    void ShowFromShortcut()
    {
        if (IsDisposed || closing) return;
        startHidden = false; Opacity = 1;
        if (Application.OpenForms.OfType<Viewer>().FirstOrDefault(v => v.Visible) is { } viewer)
        {
            if (viewer.WindowState == FormWindowState.Minimized) viewer.WindowState = FormWindowState.Normal;
            viewer.Activate();
        }
        else BringBack();
    }
    public Home(Device device, Mailbox mailbox, bool mock = false)
    {
        identity = device; mail = mailbox; preview = mock;
        var root = Path.GetDirectoryName(LocalFlag)!;
        optionsPath = device.Persistent && !mock ? Path.Combine(root, "settings.json") : null;
        options = AppOptions.Load(optionsPath);
        FawnView.Shown = options.Fawn;
        book = new ConnectionBook(device.Persistent && !mock ? Path.Combine(root, "connections.json") : null, Path.Combine(root, "peers"));
        showBook = options.Drawer ?? (book.Favorites.Any() || book.Recent.Any());
        freshness.Tick += (_, _) => RefreshIndicators();
        if (showBook) freshness.Start();
        duration.Tick += (_, _) => UpdateElapsed();
        Text = "Fawntastiq"; StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None; BackColor = BG;
        Controls.Add(body);
        Shown += (_, _) =>
        {
            if (preview) options.Light = !Environment.GetCommandLineArgs().Contains("--cocoa");
            ApplyTheme();
            online = preview;
            StartPage(); RestoreHome();
            if (preview)
            {
                using var image = new Bitmap(Width, Height);
                DrawToBitmap(image, ClientRectangle);
                image.Save(Light ? "preview.png" : "cocoa.png"); Close(); return;
            }
            if (handoff?.Invoke() == false) { Close(); return; }
            Diagnostics.Configure(optionsPath, options.Diagnostics); Diagnostics.Add(EventCode.Started);
            if (optionsPath != null) _ = Task.Run(() => Maintenance.Clean(root));
#if PLAYGROUND
            NetworkRefresh(true);
#else
            SetupTray(); WatchNetwork(); NetworkRefresh(!offline);
            if (optionsPath != null) RefreshStartup();
#endif
            if (startHidden && tray != null) { tray.Visible = true; Hide(); }
            startHidden = false; Opacity = 1;
            if (optionsPath != null) WatchForUpdates();
        };
        FormClosing += async (_, e) =>
        {
            if (installing && updateWindow != null) { e.Cancel = true; return; }
            RememberHome(); KeepAwake(false); StopSession();
            if (!closing && endNotice is { IsCompleted: false } notice && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                closing = true;
                Hide();
                await Task.WhenAny(notice, Task.Delay(1800));
                if (!IsDisposed) Close();
                return;
            }
            shutdown.Cancel();
        };
        FormClosed += (_, _) => { freshness.Dispose(); duration.Dispose(); tips.Dispose(); };
        body.Paint += Draw;
    }
    void StartListening()
    {
        listen?.Cancel(); listen?.Dispose();
        listen = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
        var ct = listen.Token;
        _ = mail.Listen(Id, v => { if (!ct.IsCancellationRequested) { serviceLost = !v; offline = !v && InternetUnavailable(); SetOnline(v); } }, s => { if (!ct.IsCancellationRequested) Receive(s); }, ct);
    }
    void Network(bool local)
    {
        if (local == (mail is Lan)) return;
        if (!local && LocalOnly) { StartPage("Use the full Fawntastiq package for Internet mode"); return; }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LocalFlag)!);
            File.WriteAllText(LocalFlag, local ? "local" : "internet");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { StartPage("Could not save your network choice"); return; }
        mail = local ? new Lan() : new Mailbox();
        offline = InternetUnavailable(); serviceLost = false; online = false; availability.Clear(); pendingChecks.Clear(); nextCheck = 0;
        StartPage(); StartListening();
    }
    // The fawn on the page now showing, when there is one.
    FawnView? fawn;
    bool greeted;
    FawnView? PlaceFawn(int x, int y, int size, string rest, Color back)
    {
        if (!FawnView.Shown) return null;
        fawn = Place(new FawnView { BackColor = back }, x, y, size, size);
        fawn.Rest(rest);
        return fawn;
    }
    string HomeRest => paused ? "paused" : !online && (offline || serviceLost) ? "offline" : "ready";
    void Draw(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(DeviceDpi / 96f, DeviceDpi / 96f);
        if (!live && !onHome)
        {
            using var card = Rounded(new RectangleF(28, 66, 456, 82), Radius);
            using var fill = new SolidBrush(Surface);
            g.FillPath(fill, card);
        }
        if (onHome)
        {
            using var dot = new SolidBrush(online && !paused ? Apricot : Muted);
            g.FillEllipse(dot, 232, 32, 8, 8);
            using var panel = Rounded(new RectangleF(32, 76, 448, 148), Radius);
            using var fill = new SolidBrush(Surface);
            g.FillPath(fill, panel);
            using var field = Rounded(new RectangleF(32, 288, 448, 56), Radius);
            using var border = new Pen(body.Controls.OfType<TextBox>().Any(t => t.Focused) ? Apricot : Rule, 1.3f);
            g.DrawPath(border, field);
        }
    }
    public static Button ActionButton(string text, Action click, bool primary, int w, int h)
    {
        var b = new KeyButton { Text = text, Primary = primary, Width = w, Height = h, Font = Face(15, true) };
        b.Click += (_, _) => click(); return b;
    }
    T Place<T>(T c, int x, int y, int w, int h) where T : Control
    {
        c.SetBounds(Px(x), Px(y), Px(w), Px(h));
        if (DeviceDpi != 96 && c.Font.Unit == GraphicsUnit.Pixel)
            c.Font = new Font(c.Font.FontFamily, c.Font.Size * DeviceDpi / 96f, c.Font.Style, GraphicsUnit.Pixel);
        body.Controls.Add(c); return c;
    }
    Label Note(string text, int x, int y, int w, int h, int size = 15, bool strong = false, Color? color = null, bool panel = false) =>
        Place(new Label { Text = text, Font = Face(size, strong), ForeColor = color ?? Muted, BackColor = panel ? Surface : BG, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false }, x, y, w, h);
    KeyButton Btn(string name, int x, int y, int w, Action click, bool primary = false, int h = 48, string glyph = "")
    {
        var b = (KeyButton)ActionButton(name, click, primary, w, h);
        b.Glyph = glyph; return Place(b, x, y, w, h);
    }
    static string Group(string s) => s;
    void Page(int height, bool home = false, bool active = false)
    {
        if (!home) freshness.Stop(); body.SuspendLayout(); BackColor = body.BackColor = BG; onHome = home; live = active;
        fawn = null; retryButton=null;
        status = null; connect = null; remoteInput = null; devicePane = null;
        foreach (Control c in body.Controls.Cast<Control>().ToArray()) c.Dispose();
        ClientSize = new Size(Px(512), Px(height) + CaptionHeight);
        body.ResumeLayout(); body.Invalidate();
    }
    void SetOnline(bool value)
    {
        bool started = value && !online; online = value;
        RefreshIndicators();
        if (started && mail is Lan && showBook && onHome) CheckStatus();
        if (status != null) status.Text = paused ? "Paused" : online ? (mail is Lan ? "Local" : "Online") : offline ? "Offline" : serviceLost ? "Retrying" : "Starting";
        if (status != null) tips.SetToolTip(status, mail is Lan ? "Local network only. Change this in Settings." : offline ? "No network connection. Check Wi-Fi or Ethernet." : serviceLost ? "Cannot reach the request service. Retrying automatically." : status.Text);
        if (retryButton != null && !retryButton.IsDisposed) retryButton.Enabled = online;
        if (connect != null) connect.Enabled = online;
        if (onHome) fawn?.Rest(HomeRest);
        body.Invalidate();
    }
    void StartPage(string message = "")
    {
        if (book.Unreadable) message = "Saved privacy settings unreadable. Incoming requests are disabled.";
        else if (book.StorageError) message = "Local changes could not be saved. Check storage.";
        string notice = message switch
        {
            "Session ended" or "Request cancelled" or "Request declined" => message,
            "The other PC ended the session." => "Other PC ended the session",
            "The other PC cancelled the request." => "Other PC cancelled the request",
            _ => ""
        };
        if (notice != "") message = "";
        bool small = Screen.FromControl(this).WorkingArea.Height < Px(566) + CaptionHeight + Height - ClientSize.Height;
        Page(message == "" || small ? 502 : 566, true);
        var privacy = Btn("", 24, 16, 40, Security, false, 40, "shield");
        privacy.AccessibleName = "Privacy";
        privacy.Flat = true; tips.SetToolTip(privacy, "Privacy · blocked IDs and device identity");
        var settings = Btn("", 68, 16, 40, Settings, false, 40, "settings");
        settings.Flat = true; settings.AccessibleName = "Settings"; tips.SetToolTip(settings, "Settings");
        status = Note("", 248, 16, 88, 40, 14, true);
        var toggle = Btn("", 336, 16, 40, () => { paused = !paused; StartPage(); }, false, 40, paused ? "play" : "pause");
        toggle.Flat = true;
        toggle.AccessibleName = paused ? "Resume incoming requests" : "Pause incoming requests";
        tips.SetToolTip(toggle, toggle.AccessibleName);
        var theme = Btn("", 380, 16, 40, () => { }, false, 40);
        theme.Flat = true;
        void UpdateThemeButton()
        {
            theme.Glyph = options.Light ? "moon" : "sun";
            theme.AccessibleName = options.Light ? "Switch to dark mode" : "Switch to light mode";
            tips.SetToolTip(theme, theme.AccessibleName);
        }
        UpdateThemeButton();
        theme.Click += (_, _) =>
        {
            options.Light = !options.Light;
            UpdateThemeButton();
            ApplyTheme();
#if PLAYGROUND
            Playground.SyncTheme(this);
#endif
            if (!options.Save(optionsPath))
                tips.Show("Theme changed for this session only. Could not save settings.", theme, 3000);
        };
        Note("Your ID", 52, 92, 200, 24, 15, true, Muted, true);
        Note(Group(Id), 48, 116, 164, 60, 44, true, Ink, true);
        Note(preview ? "Home PC" : ComputerName, 52, 180, 238, 24, 14, false, Muted, true).AutoEllipsis = true;
        KeyButton? copy = null;
        copy = Btn("", 216, 124, 44, async () =>
        {
            try
            {
                Clipboard.SetText(Id); fawn?.Once("copied"); copy!.Glyph = "check"; copy.Invalidate(); await Task.Delay(1400);
                if (!copy.IsDisposed) { copy.Glyph = "copy"; copy.Invalidate(); }
            }
            catch (ExternalException) { tips.Show("Clipboard busy", copy!, 1500); }
        }, false, 44, "copy");
        copy.BackColor = Surface; copy.Accent = true; copy.AccessibleName = "Copy ID"; tips.SetToolTip(copy, "Copy ID");
        retryButton = null;
        // Reconnect sits beside the connect heading, leaving the card to the ID and the fawn.
        if (!(small && message != "") && reconnect is { } last && !book.IsBlocked(last.Id) && book.Find(last.Id) != null)
        {
            retryButton = Btn("Reconnect " + last.Id, 292, 244, 188, () => Begin(last.Id, last.Mode, null), false, 36);
            retryButton.Accent = true;
            tips.SetToolTip(retryButton, last.Mode ? "Request remote control again" : "Request viewing again");
        }
        int heading = retryButton == null ? 450 : 254;
        var prompt = Note(small && message != "" ? message : "Connect to a PC", 30, 244, heading, 36, small && message != "" ? 15 : 20, true, Ink);
        prompt.AutoEllipsis = true;
        Label? transient = null;
        if (notice != "")
        {
            // Beside Reconnect there is room for one line, so the news takes the heading's place for a while.
            if (retryButton == null) prompt.Width = Px(194); else prompt.Visible = false;
            transient = retryButton == null ? Note(notice, 224, 244, 256, 36, 14, true, Apricot) : Note(notice, 30, 244, heading, 36, 15, true, Apricot);
            if (retryButton == null) transient.TextAlign = ContentAlignment.MiddleRight;
            transient.Disposed += (_, _) => prompt.Visible = true;
            var timeout = new System.Windows.Forms.Timer { Interval = 5000 };
            timeout.Tick += (_, _) => transient.Dispose();
            transient.Disposed += (_, _) => timeout.Dispose();
            timeout.Start();
        }
        var input = Place(new RemoteIdField(PasteId)
        {
            Text = target,
            AccessibleName = "Remote ID",
            BorderStyle = BorderStyle.None,
            Font = Face(21),
            ForeColor = Ink,
            BackColor = BG,
            MaxLength = 32,
            PlaceholderText = ""
        }, 152, 300, 212, 32);

        remoteInput = input;
        var paste = Btn("Paste", 380, 297, 88, () =>
        {
            try { if (PasteId(Clipboard.GetText())) return; }
            catch (ExternalException) { tips.Show("Clipboard busy", input, 1400); return; }
            input.Focus(); tips.Show("Copy a five-digit ID first", input, 1800);
        }, false, 38);
        paste.Accent = true;
        paste.AccessibleName = "Paste remote ID";
        var prefix = Note("Remote ID", 48, 296, 104, 40, 16);
        prefix.Click += (_, _) => input.Focus();
        input.TextChanged += (_, _) => target = input.Text;
        input.Enter += (_, _) => body.Invalidate(); input.Leave += (_, _) => body.Invalidate();
        var view = Btn("View only", 32, 356, 216, () => { }, false, 48, "eye");
        var full = Btn("Remote control", 260, 356, 220, () => { }, false, 48, "mouse");
        void SetMode(bool value) { control = value; view.Selected = !value; full.Selected = value; view.Invalidate(); full.Invalidate(); }
        view.Click += (_, _) => SetMode(false); full.Click += (_, _) => SetMode(true);
        SetMode(control);
        var feedback = small ? prompt : Note(message, 32, 494, 448, 56, 14, false, Ink);
        feedback.Visible = small || message != "";
        var hint = Note("You can switch to view only or request control during a session.", 32, 470, 448, 24, 13);
        hint.TextAlign = ContentAlignment.MiddleCenter;
        connect = Btn("Connect", 32, 416, 448, () =>
        {
            var digits = Digits(target);
            if (digits.Length != 5 || !digits.All(char.IsAsciiDigit) || digits == Id)
            {
                transient?.Dispose();
                prompt.Width = Px(heading);
                feedback.Text = digits == Id ? "Enter the other PC’s ID" : "Enter a five-digit ID";
                feedback.Visible = true; if (!small) ClientSize = new Size(ClientSize.Width, Px(566) + CaptionHeight); input.Focus(); input.SelectAll(); return;
            }
            Begin(digits, control, null);
        }, true, 52, "arrow");
        input.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; connect?.PerformClick(); } };
        connect.Font = Face(Px(18),true);
        drawerToggle = Btn("", 444, 16, 40, ToggleBook, false, 40, "sidebar");
        drawerToggle.Flat = true;
        ShowBook(); SetOnline(online);
        PlaceFawn(322, 84, 132, HomeRest, Surface);
        // What just happened gets a moment of its own.
        string moment = !greeted ? "launch" : message.StartsWith("Blocked ID") ? "blocked" : notice switch
        {
            "Session ended" or "Other PC ended the session" => "ended",
            "Request declined" => "declined",
            "" when message != "" => "declined",
            _ => ""
        };
        greeted = true;
        if (moment != "") fawn?.Once(moment);
        if (!showBook || !compactBook) input.Focus();
    }
    void State(string title, string detail, string peer, bool approval = false)
    {
        bool below = !approval && FawnView.Shown;
        Page(approval ? (FawnView.Shown ? 408 : 296) : below ? 376 : 236);
        Note(title, 26, 14, approval ? 348 : 460, 40, 23, true, Ink);
        Note(Group(peer), 42, 74, 114, 36, 26, true, Apricot, true);
        if (book.Find(peer) is { } saved)
        {
            var name = Note(saved.Title, 156, 76, 110, 34, 14, true, Ink, true);
            name.AutoEllipsis = true;
            tips.SetToolTip(name, saved.Title);
        }
        if (detail != "") Note(detail, 42, 110, 428, 26, 15, false, Muted, true);
        // The card and the choices fill the approval page, so the fawn waits under the buttons.
        if (approval) PlaceFawn(196, 280, 120, "incoming", BG);
        else
        {
            PlaceFawn(181, 154, 150, title == "Waiting for approval" ? "waiting" : "connecting", BG);
            Btn("Cancel", 28, below ? 312 : 166, 456, StopSession, false, 44);
        }
    }

    SessionTools? hostTools;
    void SharingPage(Access access)
    {
        if (!access.Hidden) usage.RecordMode(access.Control);
        bool first = !live;
        if (hostTools == null)
        {
            hostTools = new SessionTools(this, true) { Usage = usage, Completed = (name, sent, folder) => { RecordTransfer(name, sent, folder); fawn?.Once("received"); }, ClearShared = options.ClearShared };
            hostTools.BindAccess(access, allowFiles);
            hostTools.Trusted = trustedPeer;
            var asking = hostTools;
            asking.SoundRequestChanged = () => BeginInvoke(() =>
            {
                if (!live || hostTools != asking) return;
                if (asking.SoundRequested) BringBack();
                SharingPage(access);
            });
        }
        var tools = hostTools;
        access.Tools = tools;
        tools.PeerName = RecordName; tools.PeerAdapters = RecordAdapters;
        inputLabel = access.Control ? (access.Mouse && access.Keyboard ? "Keyboard   Mouse" : access.Mouse ? "Mouse" : "Keyboard") : "View only";
        // Keep the normal app frame, location and taskbar entry during sharing.
        TopMost = false;
        if (access.Pending) BringBack();
        tools.Tray.Parent = null;
        bool hearing = !access.Pending && tools.SoundRequested;
        Page(access.Pending || hearing ? 292 : 236, active: true);
        if (first)
        {
            emergency = Keys.F10;
            registered = RegisterHotKey(Handle, 71, 3, (uint)emergency);
            if (!registered) { emergency = Keys.F9; registered = RegisterHotKey(Handle, 71, 3, (uint)emergency); }
            duration.Start();
        }
        string title = access.Hidden ? "Sharing paused" : access.Pending ? "Allow control?" : hearing ? "Share system audio?" : access.State switch
        {
            -23 => "Keyboard only",
            -24 => "Mouse only",
            -1 => "Remote control is on",
            _ => "Sharing your screen"
        };
        bool room = FawnView.Shown;
        Note(title, 24, 16, room ? 276 : 340, 36, 22, true, access.Hidden ? Apricot : Ink);
        sessionTime = Note("", room ? 296 : 364, 16, room ? 112 : 124, 36, 15);
        sessionTime.TextAlign = ContentAlignment.MiddleRight;
        sessionTime.AccessibleName = "Session duration";
        permissionStrip = Note("", 24, 54, room ? 386 : 464, 26, 14);
        permissionStrip.AutoEllipsis = true;
        permissionStrip.AccessibleName = "Active permissions";
        UpdateElapsed();
        string HostRest() => access.Hidden ? "paused" : access.Pending ? "incoming" : Text.Contains("Reconnecting") ? "searching" :
            tools.ChatUnread ? "chat" : tools.Transferring ? "moving" : "sharing";
        PlaceFawn(414, 10, 76, HostRest(), BG);
        if (first) fawn?.Once("connected");
        var mascot = fawn;
        int y = 92;
        if (access.Pending)
        {
            var decline = Btn("Decline", 24, y, 226, () => access.Decide(false), false, 42);
            var allow = Btn("Allow control", 262, y, 226, () => access.Decide(true), true, 42);
            allow.Enabled = access.Keyboard || access.Mouse;
            if (!allow.Enabled) tips.SetToolTip(allow, "Enable keyboard or mouse in Permissions first");
            decline.Focus();
            y += 56;
        }
        else if (hearing)
        {
            var notNow = Btn("Not now", 24, y, 226, () => tools.AnswerSound(false), false, 42);
            Btn("Share sound", 262, y, 226, () => tools.AnswerSound(true), true, 42);
            notNow.Focus();
            y += 56;
        }
        KeyButton Tool(string name, string glyph, int x, Action click)
        {
            var b = Btn("", x, y, 42, click, false, 42, glyph);
            b.AccessibleName = name; b.Enabled = !access.Hidden; b.Lively = true;
            tips.SetToolTip(b, name);
            return b;
        }
        var chat = Tool("Chat", "chat", 24, tools.ToggleChat);
        if (!body.AllowDrop)
        {
            body.AllowDrop = true;
            body.DragEnter += (sender,e) => hostTools?.Drag(sender,e);
            body.DragDrop += (sender,e) => hostTools?.Drop(sender,e);
        }
        var files = Tool("Files", "files", 72, () => tools.ToggleSection(SessionTools.Section.Files));
        tools.EnableDrop(files);
        var shares = Enum.GetValues<SessionTools.Share>().Select((kind, i) => (Kind: kind,
            Button: Tool(SessionTools.NameOf(kind), "clipboard", 120 + 48*i, () => tools.ToggleShare(kind)))).ToArray();
        void ShowShares()
        {
            foreach (var (kind, button) in shares)
            {
                if (button.IsDisposed) return;
                var (chosen, active, asked, tip) = tools.ShareState(kind);
                button.Selected = active; button.Accent = chosen && !active; button.Unread = asked;
                button.Glyph = kind switch { SessionTools.Share.Text => "clipboard", SessionTools.Share.Images => "image", _ => chosen ? "speaker" : "speaker-off" };
                tips.SetToolTip(button, tip); button.Invalidate();
            }
        }
        tools.BadgesChanged = () =>
        {
            if (chat.IsDisposed) return;
            mascot?.Rest(HostRest());
            chat.Unread = tools.ChatUnread; files.Unread = tools.FileUnread;
            chat.Invalidate(); files.Invalidate();
            ShowShares();
        };
        tools.BadgesChanged();
        var permissions = Tool("Permissions", "shield", 264, () => tools.ToggleSection(SessionTools.Section.Permissions));
        // Also offered after they switch to view only, since they could switch back without asking.
        if (access.Control || access.Granted) Btn("Revoke control", 316, y, 172, access.Revoke, false, 42);
        y += 54;
        var pause = Btn(access.Hidden ? "Resume" : "Pause", 24, y, 226, () => access.Privacy(!access.Hidden), false, 44, access.Hidden ? "play" : "pause");
        tips.SetToolTip(pause, access.Hidden ? "Resume in view only" : "Pause screen, input, audio and transfers");
        var stop = Btn("Stop sharing", 262, y, 226, StopSession, true, 44);
        var shortcut = Note(registered ? $"Stop sharing with Ctrl + Alt + {emergency}" : "Stop shortcut unavailable", 24, y+50, 464, 26, 13);
        shortcut.TextAlign = ContentAlignment.MiddleCenter;
        body.Controls.Add(tools.Tray);
        void Arrange()
        {
            if (stop.IsDisposed || !live) return;
            body.SuspendLayout();
            files.Selected = tools.Expanded == SessionTools.Section.Files;
            permissions.Selected = tools.Expanded == SessionTools.Section.Permissions;
            files.Invalidate(); permissions.Invalidate();
            tools.Tray.Location = new Point(Px(24),Px(y));
            int height = tools.ArrangeTray(DeviceDpi, Px(464));
            if (height > 0) height += Px(8);
            pause.Top = stop.Top = Px(y) + height;
            shortcut.Top = Px(y+50) + height;
            ClientSize = new Size(Px(512),Px(y+90) + height + CaptionHeight);
            body.ResumeLayout();
            if (WindowState == FormWindowState.Normal)
            {
                var area = Screen.FromControl(this).WorkingArea;
                if (Bottom > area.Bottom) Top = Math.Max(area.Top,area.Bottom-Height);
            }
        }
        tools.Activity = _ => { ShowShares(); if (mascot is { IsDisposed: false }) mascot.Rest(HostRest()); };
        tools.TransferChanged = () => { if (mascot is { IsDisposed: false }) mascot.Rest(HostRest()); };
        tools.Activity(tools.Sharing);
        tools.LayoutBar = Arrange;
        Arrange();
    }
}
