using System.Diagnostics;
using static Style;

sealed partial class Viewer
{
    static readonly string[] Presets = ["Auto", "Very high", "High", "Balanced", "Low", "Data saver", "Original"];
    readonly Label modeText = Info(Ink, 10), routeText = Info(Apricot, 10), stats = Info(Muted, 9);
    readonly Label elapsed = Info(Muted, 11);
    readonly long openedAt = Environment.TickCount64;
    readonly ViewerTips barTips = new();
    readonly FawnMenu qualityMenu = new(284);
    readonly System.Windows.Forms.Timer metricsClock = new() { Interval = 500 };
    readonly Queue<long> frames = new();
    KeyButton qualityButton = null!, fullscreen = null!;
    KeyButton viewButton = null!, controlButton = null!;
    readonly FawnMenu customize = new(270);
    readonly HashSet<string> hiddenTools = [];
    bool toolbarFolded, autoHide = true;
    Action layoutToolbar = () => { };
    readonly Label bandwidth = Info(Muted, 9);
    int selection, sequence, fpsLimit, contentMode;
    internal string Codec { get; private set; } = "";
    static readonly int[] Rates = [0, 15, 30, 45, 60, 120];
    long pingSent, lastProbe, started;
    double? rtt;
    Size resolution;

    static Label Info(Color color, float size) => new()
    {
        ForeColor = color,
        TextAlign = ContentAlignment.MiddleLeft,
        Font = Face(size,size == 10,GraphicsUnit.Point),
        AutoSize = false,
        UseMnemonic = false
    };
    KeyButton themeButton = null!;
    // Set by the home window, which owns the setting and recolours every window.
    internal Action? ThemeToggle;
    void ShowTheme()
    {
        themeButton.Glyph = Style.Light ? "moon" : "sun";
        barTips.SetToolTip(themeButton, Style.Light ? "Switch to dark mode" : "Switch to light mode");
        themeButton.Invalidate();
    }
    // Recolours what the window's own controls don't reach: the hidden chat window and the menus.
    internal void Retheme(Func<Color, Color> recolor, Action<Control> refresh)
    {
        refresh(tools);
        void Items(ToolStripItemCollection items)
        {
            foreach (ToolStripItem item in items)
            {
                item.ForeColor = recolor(item.ForeColor); item.BackColor = recolor(item.BackColor);
                if (item is ToolStripDropDownItem { HasDropDownItems: true } parent) Items(parent.DropDownItems);
            }
        }
        foreach (var menu in ViewerMenus) Items(menu.Items);
        ShowTheme(); screen.Invalidate();
    }
    FlowLayoutPanel BuildToolbar()
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, BackColor = BG, ForeColor = Ink };
        var status = new Panel { Margin = Padding.Empty, Height = 48 };
        modeText.AutoEllipsis = true;
        status.Controls.AddRange([modeText, elapsed]);
        modeText.TextChanged += (_, _) => PlaceStatus(status);
        tools.AddDetail(routeText, new Rectangle(12, 10, 276, 24));
        stats.TextAlign = ContentAlignment.MiddleLeft;
        tools.AddDetail(stats, new Rectangle(12, 36, 276, 40));
        bandwidth.AutoEllipsis = true;
        tools.AddDetail(bandwidth, new Rectangle(12, 78, 276, 40));
        elapsed.AccessibleName = "Session duration";
        elapsed.TextAlign = ContentAlignment.MiddleLeft;
        barTips.SetToolTip(elapsed, "Session duration");

        qualityButton = (KeyButton)Home.ActionButton("", () => { }, false, 36, 36);
        ToggleMenu(qualityButton, qualityMenu, OpenQuality);
        qualityButton.Glyph = "hd"; qualityButton.Flat = true;
        qualityButton.ContextMenuStrip = qualityMenu;
        qualityButton.AccessibleName = "Stream quality";
        UpdateQualityHint();
        // Listed from sharpest to lightest. The number sent to the other PC stays the same.
        foreach (int choice in QualityOrder)
        {
            string item = choice == 0 ? "Auto    ·    Recommended" : choice == AdaptiveQuality.Native ? "Original    ·    Up to 2560 × 1440" : $"{Presets[choice]}    ·    {AdaptiveQuality.WidthAt(choice - 1)} px wide";
            var option = new ToolStripMenuItem(item) { Checked = choice == 0, Padding = new Padding(6, 7, 16, 7), ForeColor = choice == 0 ? Apricot : Ink };
            option.Click += (_, _) => ChooseQuality(choice);
            qualityMenu.Items.Add(option);
        }
        qualityMenu.Items.Add(new ToolStripSeparator());
        void Options(string name, string[] labels, Action<int> apply)
        {
            var group = new ToolStripMenuItem { Name = name, ForeColor = Ink, Padding = new Padding(6,6,16,6) };
            qualityMenu.Items.Add(group);
            FawnMenu.Configure(group.DropDown, 172);
            void SelectOption(int value)
            {
                group.Text = name + ": " + labels[value];
                for (int j=0; j<labels.Length; j++)
                {
                    var item = (ToolStripMenuItem)group.DropDownItems[j];
                    item.Checked = j == value;
                    item.ForeColor = item.Checked ? Apricot : Ink;
                }
            }
            for (int i=0; i<labels.Length; i++)
            {
                int choice = i;
                var item = new ToolStripMenuItem(labels[i]) { BackColor = Surface, Padding = new Padding(6,5,16,5) };
                item.Click += (_,_) => { SelectOption(choice); apply(choice); qualityChanged?.Invoke(); };
                group.DropDownItems.Add(item);
            }
            SelectOption(0);
        }
        Options("Frame rate", Rates.Select(rate => rate == 0 ? "Auto (60 FPS)" : $"{rate} FPS").ToArray(), i =>
        {
            fpsLimit = Rates[i];
            Send(10, selection, fpsLimit);
        });
        Options("Optimize for", ["Standard", "Sharp text", "Smooth motion"], i =>
        {
            contentMode = i;
            Preferences();
        });

        fullscreen = (KeyButton)Home.ActionButton("", Toggle, false, 36, 36);
        fullscreen.Flat = true;
        SetFullscreenIcon(false);
        KeyButton IconButton(string name, string glyph, Action action, bool primary = false)
        {
            // Using any other button puts an open card away.
            var b = (KeyButton)Home.ActionButton("", () =>
            {
                Send(5);
                if (name is not ("Connection details" or "Files")) tools.Reveal(SessionTools.Section.None);
                action();
            }, primary, 36, 36);
            b.AccessibleName = name; b.Glyph = glyph; b.Flat = !primary;
            barTips.SetToolTip(b, name);
            return b;
        }
        viewButton = IconButton("View only", "eye", () => { if (control) SwitchMode(); });
        controlButton = IconButton("Remote control", "mouse", () => { if (!control) SwitchMode(); });
        viewButton.Segment = 1; controlButton.Segment = 2;
        var details = signalButton = IconButton("Connection details", "signal", () => tools.ToggleSection(SessionTools.Section.Details));
        var chat = IconButton("Chat", "chat", tools.ToggleChat);
        var files = IconButton("Files", "files", () => tools.ToggleSection(SessionTools.Section.Files));
        var shares = Enum.GetValues<SessionTools.Share>().Select(kind => (Kind: kind,
            Button: IconButton(SessionTools.NameOf(kind), ShareGlyph(kind, false), () => tools.ToggleShare(kind)))).ToArray();
        var displays = MenuButton("Displays", "display", actions);
        var screenshot = IconButton("Screenshot", "camera", Screenshot);
        barTips.SetToolTip(screenshot, "Click to take a screenshot");
        var zoom = MenuButton("Zoom", "zoom", zoomMenu);
        penButton = MenuButton("Annotate", "pen", penMenu);
        var shortcuts = MenuButton("Keyboard", "keyboard", keyboardMenu);
        BuildActions(bar);
        themeButton = IconButton("Dark or light mode", "moon", () => ThemeToggle?.Invoke());
        ShowTheme();
        var disconnect = IconButton("Disconnect", "exit", Close, true);
        var fold = IconButton("Collapse toolbar", "collapse", () =>
        {
            toolbarFolded = !toolbarFolded;
            tools.Reveal(SessionTools.Section.None);
        });
        var settings = MenuButton("Customize toolbar", "sliders", customize);
        bar.ContextMenuStrip = status.ContextMenuStrip = fold.ContextMenuStrip = customize;
        tools.EnableDrop(bar);
        tools.EnableDrop(files);
        var (textShare, imageShare, audioShare) = (shares[0].Button, shares[1].Button, shares[2].Button);
        KeyButton[] optional = [details, qualityButton, chat, files, textShare, imageShare, audioShare, displays, screenshot, zoom, penButton, shortcuts, fullscreen, themeButton];
        var checks = new List<Action>();
        void Option(string name, Func<bool> check, Action click, bool box = true)
        {
            var item = new ToolStripMenuItem(name) { ForeColor = Ink, Padding = new Padding(6,5,12,5) };
            if (box) { item.Tag = FawnMenu.Box; checks.Add(() => item.Checked = check()); }
            item.Click += (_,_) => { click(); layoutToolbar(); foreach (var refresh in checks) refresh(); customize.Invalidate(); };
            customize.Items.Add(item);
        }
        customize.Opening += (_,_) => { foreach (var refresh in checks) refresh(); };
        // Ticking a box keeps the list open, so several can be changed at once.
        customize.Closing += (_,e) =>
        {
            if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked &&
                customize.Items.Cast<ToolStripItem>().Any(i => i.Selected && i.Tag == FawnMenu.Box)) e.Cancel = true;
        };
        Option("Auto-hide toolbar", () => autoHide, () => autoHide = !autoHide);
        customize.Items.Add(new ToolStripSeparator());
        foreach (var button in optional)
        {
            string name = button.AccessibleName!;
            Option(name, () => !hiddenTools.Contains(name), () =>
            {
                if (!hiddenTools.Remove(name)) hiddenTools.Add(name);
                tools.Reveal(SessionTools.Section.None);
            });
        }
        customize.Items.Add(new ToolStripSeparator());
        Option("Show all tools", () => false, hiddenTools.Clear, false);
        KeyButton[] buttons = [viewButton, controlButton, details, qualityButton, chat, files, textShare, imageShare, audioShare,
                            displays, zoom, fullscreen, screenshot, penButton, shortcuts, themeButton, settings, fold, disconnect];
        foreach (var b in buttons)
        {
            if (b == details) bar.Controls.Add(status);
            b.Font = Face(10,true,GraphicsUnit.Point);
            b.Lively = true;
            bar.Controls.Add(b);
        }
        // The open section floats over the picture as a small card under its button.
        Controls.Add(tools.Tray);
        tools.Under = g => screen.PaintUnder(g, tools.Tray);
        repaintTab = () => { if (fold.TabUnder != null) fold.Invalidate(); };
        int Px(int n) => (int)Math.Round(n * DeviceDpi / 96.0);
        bool Hidden(KeyButton b) => optional.Contains(b) && !b.Unread &&
            !(b == files && tools.Expanded == SessionTools.Section.Files) &&
            hiddenTools.Contains(b == fullscreen ? "Full screen" : b.AccessibleName!);
        bool arranging = false;
        List<KeyButton> dividers = [];
        bar.Paint += (_, e) =>
        {
            using var line = new Pen(Rule, Math.Max(1, Px(1)));
            foreach (var b in dividers)
            {
                if (!b.Visible) continue;
                int x = b.Left - b.Margin.Left / 2;
                e.Graphics.DrawLine(line, x, b.Top + b.Height / 4, x, b.Bottom - b.Height / 4);
            }
        };
        void Arrange()
        {
            if (arranging || bar.IsDisposed || ClientSize.Width <= 0) return;
            arranging = true;
            bar.SuspendLayout();
            if (tools.Expanded != SessionTools.Section.None) toolbarFolded = false;
            if ((full || autoHide) && !toolbarFolded)
            {
                hideAt = Environment.TickCount64 + 3000;
                motionClock.Start();
            }
            bool folded = toolbarFolded;
            bool overlay = folded || full || autoHide;
            if (overlay)
            {
                bar.Dock = DockStyle.None;
                bar.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            }
            else bar.Dock = DockStyle.Top;
            if (overlay) bar.BringToFront(); else screen.BringToFront();
            bar.Visible = true;
            var bounds = DisplayRectangle;
            int width = Math.Max(0,bounds.Width - 2*Px(8));
            int gap = width < Px(740) ? Px(2) : Px(5);
            // The switch halves are a little wider than the other buttons.
            // Each group starts at its first button still on show, with room for a thin divider.
            KeyButton[][] groups = [[chat, files], [textShare, imageShare, audioShare], [displays, zoom, fullscreen, screenshot],
                [penButton, shortcuts], [themeButton, settings, fold], [disconnect]];
            dividers = folded ? [] : groups.Select(g => g.FirstOrDefault(b => !Hidden(b))).OfType<KeyButton>().ToList();
            int space = width >= Px(820) ? Px(10) : Px(5);
            int side = Math.Clamp((width-Px(160)-Px(16)-dividers.Count*space)/buttons.Count(b => !Hidden(b))-gap, Px(26), Px(36));
            // Name the halves when the words fit beside the status text; otherwise just the icons.
            int half = Math.Max(TextRenderer.MeasureText("Viewing", viewButton.Font).Width, TextRenderer.MeasureText("Controlling", viewButton.Font).Width) + Px(36);
            bool named = width - (buttons.Count(b => !Hidden(b)) - 2)*(side+gap) - 2*half - dividers.Count*space >= Px(100);
            namedSwitch = named; NameSwitch();
            int group = 0;
            foreach (var b in buttons)
            {
                b.Visible = folded ? b == fold : !Hidden(b);
                if (Hidden(b)) continue;
                b.Size = folded && b == fold ? new Size(Px(42),Px(24)) : b.Segment == 0 ? new Size(side,side) :
                    new Size(named ? half : side+Px(8), side);
                int margin = folded || b == viewButton || b == controlButton ? 0 : gap;
                if (dividers.Contains(b)) margin += space;
                b.Margin = new Padding(margin,0,0,0);
                group += b.Width + margin;
                if (b.Segment != 0) b.Invalidate();
            }
            int cardHeight = tools.ArrangeTray(DeviceDpi, Px(300));
            bar.Padding = folded ? Padding.Empty : new Padding(Px(8), Px(6), Px(8), Px(6));
            status.Visible = !folded;
            if (folded)
            {
                bar.SetBounds(bounds.Left + (bounds.Width-fold.Width)/2, bounds.Top, fold.Width, fold.Height);
            }
            else
            {
                int height = side + 2*Px(6);
                if (overlay) bar.SetBounds(bounds.Left,bounds.Top,bounds.Width,height);
                else bar.Height = height;
                status.Size = new Size(Math.Max(0,width-group), side);
                status.Padding = Padding.Empty;
                modeText.Height = elapsed.Height = side;
                PlaceStatus(status);
            }
            // Folded, the bar is a small tab hanging from the top edge, with the picture around its rounded end.
            fold.TabUnder = folded ? g => screen.PaintUnder(g, fold) : null;
            details.Selected = tools.Expanded == SessionTools.Section.Details;
            details.Invalidate();
            files.Selected = tools.Expanded == SessionTools.Section.Files;
            files.Invalidate();
            fold.Flat = true;
            fold.Glyph = folded ? "unfold" : "collapse";
            fold.AccessibleName = folded ? "Expand toolbar" : "Collapse toolbar";
            barTips.SetToolTip(fold, fold.AccessibleName); fold.Invalidate();
            bar.ResumeLayout(true);
            bar.Invalidate();
            if (cardHeight > 0)
            {
                var opener = tools.Expanded switch { SessionTools.Section.Files => files, _ => details };
                int left = bar.Left + opener.Left + opener.Width/2 - tools.Tray.Width/2;
                tools.Tray.Location = new Point(Math.Clamp(left, bounds.Left + Px(8), Math.Max(bounds.Left + Px(8), bounds.Right - Px(8) - tools.Tray.Width)), bar.Bottom + Px(4));
                tools.Tray.BringToFront();
            }
            arranging = false;
        }
        // Filled: shared by both. Coloured: waiting for them. A dot: they are waiting for you.
        void ShowShares()
        {
            foreach (var (kind, button) in shares)
            {
                var (chosen, active, asked, tip) = tools.ShareState(kind);
                button.Selected = active; button.Accent = chosen && !active; button.Unread = asked;
                button.Glyph = ShareGlyph(kind, chosen);
                button.AccessibleDescription = tip;
                if (barTips.GetToolTip(button) != tip) barTips.SetToolTip(button, tip);
                button.Invalidate();
            }
        }
        ShowShares();
        tools.BadgesChanged = () =>
        {
            if (bar.IsDisposed || IsDisposed || Disposing) return;
            chat.Unread = tools.ChatUnread; files.Unread = tools.FileUnread;
            ShowShares();
            fold.Unread = chat.Unread || files.Unread || shares.Any(x => x.Button.Unread);
            chat.Invalidate(); files.Invalidate();
            Arrange();
        };
        tools.Activity = active =>
        {
            if (bar.IsDisposed) return;
            ShowShares();
            details.Enabled = chat.Enabled = files.Enabled = textShare.Enabled = imageShare.Enabled = audioShare.Enabled =
                displays.Enabled = screenshot.Enabled = zoom.Enabled = penButton.Enabled = shortcuts.Enabled = tools.Enabled && !privacy;
        };
        tools.LayoutBar = () => { if (tools.Expanded != SessionTools.Section.None) Send(5); Arrange(); };
        layoutToolbar = Arrange;
        ClientSizeChanged += (_, _) => Arrange();
        Shown += (_, _) => Arrange();
        DpiChanged += (_, _) => BeginInvoke(Arrange);
        metricsClock.Tick += (_, _) => UpdateMetrics();
        return bar;
    }
    static string ShareGlyph(SessionTools.Share kind, bool chosen) => kind switch
    {
        SessionTools.Share.Text => "clipboard", SessionTools.Share.Images => "image", _ => chosen ? "speaker" : "speaker-off"
    };
    // The mode label is only as wide as its words, so the session time sits right beside them.
    void PlaceStatus(Control status)
    {
        int Px(int n) => (int)Math.Round(n * DeviceDpi / 96.0);
        // The switch already says view or control, so words appear only for anything else.
        bool news = modeText.Text is not ("View only" or "Remote control" or "");
        int timerWidth = status.Width >= Px(news ? 242 : 94) ? Px(90) : 0;
        int words = news ? TextRenderer.MeasureText(modeText.Text, modeText.Font).Width + Px(2) : 0;
        modeText.Visible = news;
        modeText.SetBounds(Px(10), 0, Math.Clamp(words, 0, Math.Max(0, status.Width - timerWidth - Px(10))), modeText.Height);
        elapsed.Visible = timerWidth > 0;
        elapsed.SetBounds(news ? modeText.Right + Px(6) : Px(10), 0, Math.Max(0, timerWidth - Px(6)), elapsed.Height);
    }
    void SetFullscreenIcon(bool expanded)
    {
        fullscreen.Glyph = expanded ? "shrink" : "expand";
        fullscreen.AccessibleName = expanded ? "Exit full screen" : "Full screen";
        barTips.SetToolTip(fullscreen, fullscreen.AccessibleName + "  (F11)");
        fullscreen.Invalidate();
    }
    bool namedSwitch;
    // The side in use says what is happening; the other says what a click would do.
    void NameSwitch()
    {
        viewButton.Caption = !namedSwitch ? "" : control ? "View" : "Viewing";
        controlButton.Caption = !namedSwitch ? "" : control ? "Controlling" : "Control";
    }
    void UpdateModeButtons(bool enabled)
    {
        viewButton.Selected = !control;
        controlButton.Selected = control;
        viewButton.Enabled = controlButton.Enabled = enabled;
        NameSwitch();
        viewButton.AccessibleName = control ? "Switch to view only" : "View only";
        controlButton.AccessibleName = control ? "Remote control" : "Request control";
        barTips.SetToolTip(viewButton, viewButton.AccessibleName);
        barTips.SetToolTip(controlButton, controlButton.AccessibleName);
        viewButton.Invalidate(); controlButton.Invalidate();
    }
    void UpdateQualityHint()
    {
        qualityButton.AccessibleDescription = Presets[selection];
        barTips.SetToolTip(qualityButton, "Stream quality · " + Presets[selection]);
    }
    static readonly int[] QualityOrder = [0, AdaptiveQuality.Native, 1, 2, 3, 4, 5];
    void OpenQuality()
    {
        tools.Reveal(SessionTools.Section.None);
        qualityMenu.Show(qualityButton, new Point(0, qualityButton.Height + 4));
    }
    void ChooseQuality(int choice)
    {
        selection = choice;
        for (int i = 0; i < Presets.Length; i++)
        {
            var item = (ToolStripMenuItem)qualityMenu.Items[i];
            item.Checked = QualityOrder[i] == choice;
            item.ForeColor = item.Checked ? Apricot : Ink;
        }
        UpdateQualityHint(); qualityChanged?.Invoke();
        Send(10, selection, fpsLimit);
    }
    internal void SetRoute(string route)
    {
        routeText.Text = route switch { "Direct WebRTC" => "P2P", "Local P2P" => "Local P2P", "Reconnecting…" => "Reconnecting", _ => route };
        routeName = route; health = new(); ShowHealth("Checking");
    }
    void StartMetrics()
    {
        started = Environment.TickCount64;
        qualityButton.Enabled = true;
        Send(10, selection, fpsLimit);
        metricsClock.Start();
        UpdateMetrics();
    }
    void StopMetrics()
    {
        metricsClock.Stop();
        received.Clear(); rollingBytes = 0; Codec = "";
        frames.Clear(); resolution = Size.Empty;
        pingSent = lastProbe = 0; rtt = null;
        bandwidth.Text = "";
        stats.Text = "—  ×  —     ·     — FPS     ·     — ms";
        qualityButton.Enabled = false;
        qualityMenu.Close();
    }
    readonly Queue<(long Time, int Bytes)> received = new();
    long videoBytes, rollingBytes;
    void TrackVideo(int bytes)
    {
        received.Enqueue((Environment.TickCount64, bytes));
        rollingBytes += bytes;
        videoBytes += bytes;
    }
    void RecordFrame(Size size, string codec)
    {
        Codec = codec;
        frames.Enqueue(Environment.TickCount64);
        if (size == resolution) return;
        resolution = size;
        UpdateMetrics();
    }
    void ReceivePing(int id)
    {
        if (id != sequence || pingSent == 0) return;
        rtt = Stopwatch.GetElapsedTime(pingSent).TotalMilliseconds;
        health.Sample(rtt.Value); pingSent = 0;
    }
    void UpdateMetrics()
    {
        long now = Environment.TickCount64; elapsed.Text = SessionDuration.Since(openedAt);
        while (received.TryPeek(out var sample) && sample.Time <= now - 2000) rollingBytes -= received.Dequeue().Bytes;
        while (frames.Count > 0 && frames.Peek() <= now - 2000) frames.Dequeue();
        var fps = frames.Count * 1000.0 / Math.Clamp(now - started, 1000, 2000);
        string frameRate = now - started < 1000 ? "—" : fps.ToString("0.#");
        string pixels = resolution.IsEmpty ? "— × —" : $"{resolution.Width} × {resolution.Height}";
        ShowHealth(health.Grade(pingSent != 0 && now - lastProbe > 1500));
        if (now - lastProbe >= 5000) { pingSent = 0; rtt = null; }
        if (pingSent == 0 && (lastProbe == 0 || now - lastProbe >= 1500))
        {
            lastProbe = now;
            Send(11, ++sequence);
        }
        string detail = "Session duration   " + elapsed.Text + Environment.NewLine + "Session data   " + tools.Usage.Total + "   /   " + tools.Permissions;
        if (barTips.GetToolTip(elapsed) != detail) barTips.SetToolTip(elapsed, detail);
        string ping = rtt.HasValue ? Math.Max(1, Math.Round(rtt.Value)).ToString("0") : "—";
        double mbps = rollingBytes * .008 / Math.Clamp(now - started, 1000, 2000);
        bandwidth.Text = $"{Presets[selection]}   ·   {Codec}   ·   {mbps:0.00} Mbps   ·   {videoBytes / 1000000d:0.0} MB video   ·   {tools.Usage.Total} total";
        stats.Text = $"{pixels}    ·    {frameRate} FPS    ·    {ping} ms";
    }
}

