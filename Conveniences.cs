using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Text.Json;
using static Style;

sealed record Placement(int X, int Y, int Width, int Height, bool Maximized = false)
{
    public static Placement From(Rectangle r, bool maximized = false) => new(r.X, r.Y, r.Width, r.Height, maximized);
    public Rectangle Fit(Size minimum, Size? fixedSize = null)
    {
        var area = Screen.FromPoint(new Point(X, Y)).WorkingArea;
        var size = fixedSize ?? new Size(Math.Clamp(Width, minimum.Width, Math.Max(minimum.Width, area.Width)), Math.Clamp(Height, minimum.Height, Math.Max(minimum.Height, area.Height)));
        return new Rectangle(new Point(Math.Clamp(X, area.Left, Math.Max(area.Left, area.Right - size.Width)), Math.Clamp(Y, area.Top, Math.Max(area.Top, area.Bottom - size.Height))), size);
    }
}

sealed class AppOptions
{
    public bool FoldToolbar { get; set; }
    public bool AutoHideToolbar { get; set; } = true;
    public string[] HiddenTools { get; set; } = [];
    public bool RememberFiles { get; set; }
    public bool ClearShared { get; set; }
    public bool Reminders { get; set; }
    public bool Diagnostics { get; set; }
    public bool AutoUpdate { get; set; } = true;
    public string SkipVersion { get; set; } = "";
    public bool Tray { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool Chime { get; set; } = true;
    public bool Awake { get; set; } = true;
    public bool Light { get; set; } = true;
    public bool Fawn { get; set; } = true;
    public Placement? Home { get; set; }
    public Placement? Viewer { get; set; }
    public bool? Drawer { get; set; }
    public static AppOptions Load(string? path)
    {
        try { if (path != null && File.Exists(path)) return JsonSerializer.Deserialize<AppOptions>(File.ReadAllText(path)) ?? new(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        return new();
    }
    public bool Save(string? path)
    {
        if (path == null) return true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this));
            File.Move(path + ".tmp", path, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

sealed partial class Home
{
    readonly AppOptions options;
    readonly string? optionsPath;
    NotifyIcon? tray;
    Form? settingsDialog;
    const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
    bool holding;
    void KeepAwake(bool active)
    {
        if (active && options.Awake && !holding) holding = SetThreadExecutionState(0x80000001) != 0;
        else if (!active && holding) { SetThreadExecutionState(0x80000000); holding = false; }
    }
    void RememberHome()
    {
        if (!onHome || WindowState != FormWindowState.Normal || !Visible) return;
        options.Home = Placement.From(Bounds);
        options.Drawer = showBook;
        options.Save(optionsPath);
    }
    void RestoreHome()
    {
        if (options.Home is { } placement) Location = placement.Fit(Size, Size).Location;
        else CenterToScreen();
    }
    void ToggleViewerTheme()
    {
        options.Light = !options.Light;
        ApplyTheme();
        options.Save(optionsPath);
    }
    void ApplyTheme()
    {
        // Owner-drawn controls read Style at paint time. Standard WinForms
        // controls retain the colors assigned when the page was created.
        static Color[] Palette() => [BG, Surface, Ink, Muted, Apricot, Rule, Highlight, Sidebar];
        var before = Palette();
        Style.Light = options.Light;
        var after = Palette();
        Color Recolor(Color color)
        {
            int index = Array.IndexOf(before, color);
            return index < 0 ? color : after[index];
        }
        void RefreshColors(Control c)
        {
            c.BackColor = Recolor(c.BackColor);
            c.ForeColor = Recolor(c.ForeColor);
            foreach (Control child in c.Controls) RefreshColors(child);
        }
        // Every window that is open follows, the viewer and its chat included.
        foreach (var window in Application.OpenForms.OfType<FawnWindow>().Append(this).Distinct().ToArray())
        {
            void Refresh(Control part)
            {
                RefreshColors(part);
                if (part is FawnWindow framed) framed.ThemeFrame();
                part.Invalidate(true);
            }
            Refresh(window);
            if (window is Viewer viewer) viewer.Retheme(Recolor, Refresh);
        }
    }
    void BringBack()
    {
        if (tray != null) tray.Visible = false;
        Show(); WindowState = FormWindowState.Normal; Activate();
        if (announcedVersion != offeredVersion) CheckUpdates(false);
    }
    [DllImport("user32.dll")] static extern bool DestroyIcon(nint icon);
    static Icon TrayMark()
    {
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            Fawn.Draw(graphics,0,0,32);
        }
        var handle = bitmap.GetHicon();
        try { using var icon = Icon.FromHandle(handle); return (Icon)icon.Clone(); }
        finally { DestroyIcon(handle); }
    }
    protected override void CloseByUser() { if (!HideOnClose()) Close(); }
    bool HideOnClose()
    {
        if (tray == null || !options.CloseToTray || closing || installing) return false;
        // A request still being answered ends here. A running session carries on in the tray.
        if (life != null && !established) StopSession();
        RememberHome();
        tray.Visible = true; Hide();
        if (life != null && established)
            tray.ShowBalloonTip(4000, "Still sharing your screen", "Click the Fawntastiq icon to open it, or stop sharing there.", ToolTipIcon.Info);
        return true;
    }
    // The Run entry, kept behind two calls so tests never touch the real one.
    internal Func<string?>? ReadStartup;
    internal Action<string?>? WriteStartup;
    static string OldStartup => "\"" + Environment.ProcessPath + "\"";
    static string Startup => OldStartup + " --tray";
    void UseRegistry()
    {
        if (optionsPath == null || ReadStartup != null) return;
        ReadStartup = () =>
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunPath);
            return key?.GetValue("DeskPair") as string;
        };
        WriteStartup = value =>
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunPath);
            if (value != null) key.SetValue("DeskPair", value);
            else key.DeleteValue("DeskPair", false);
        };
    }
    static bool Denied(Exception e) => e is UnauthorizedAccessException or IOException or System.Security.SecurityException;
    // Earlier builds opened the window at sign-in. Move their entry to the quiet start.
    void RefreshStartup()
    {
        UseRegistry();
        try { if (ReadStartup?.Invoke() == OldStartup) WriteStartup!(Startup); }
        catch (Exception e) when (Denied(e)) { }
    }
    // Trust only helps while the app is running, so offer to start it with Windows.
    void OfferStartup()
    {
        UseRegistry();
        try
        {
            if (ReadStartup == null || ReadStartup() == Startup) return;
            if (FawnPrompt.Show(null, "Trusted PCs can only reach this one while Fawntastiq is running. Start it quietly in the tray when you sign in to Windows? You can change this in Settings.",
                "Start with Windows?", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) WriteStartup!(Startup);
        }
        catch (Exception e) when (Denied(e))
        {
            FawnPrompt.Show(null, "Windows could not change startup.", "Start with Windows");
        }
    }
    void SetupTray()
    {
        var mark = TrayMark();
        Icon = mark;
        var menu = new FawnMenu(216);
        menu.Opening += (_, _) => menu.ForeColor = Ink;
        menu.Items.Add("Open Fawntastiq", null, (_, _) => BringBack());
        menu.Items.Add("Copy ID", null, (_, _) =>
        {
            try { Clipboard.SetText(Id); } catch (ExternalException) { BringBack(); StartPage("Clipboard busy"); }
        });
        menu.Items.Add("Exit", null, (_, _) => Close());
        tray = new NotifyIcon { Icon = Icon, Text = "Fawntastiq  ·  " + Id, ContextMenuStrip = menu };
        tray.BalloonTipClicked += (_, _) => BringBack();
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) BringBack(); };
        Resize += (_, _) =>
        {
            if (WindowState != FormWindowState.Minimized || !options.Tray || !onHome || life != null || closing || !Visible) return;
            options.Home = Placement.From(RestoreBounds); options.Drawer = showBook; options.Save(optionsPath);
            tray.Visible = true; Hide();
        };
        FormClosed += (_, _) => { tray.Dispose(); menu.Dispose(); mark.Dispose(); };
    }
    void Settings()
    {
        using var f = new FawnWindow
        {
            Text = "Fawntastiq   /   Settings",
            ClientSize = new Size(Px(412), Px(486)),
            StartPosition = FormStartPosition.CenterParent,
            BackColor = BG,
            ForeColor = Ink,
            MaximizeBox = false,
            MinimizeBox = false,
            AutoScaleMode = AutoScaleMode.None
        };
        void Add(Control c, int x, int y, int width, int height)
        {
            c.SetBounds(Px(x), Px(y), Px(width), Px(height)); c.Font = Face(Px(15), c is Button); f.Controls.Add(c);
        }
        int nextRow = 50;
        CheckBox Option(string text, bool value)
        {
            var box = new FawnCheck { Text = text, Checked = value, BackColor = BG, ForeColor = Ink };
            Add(box, 24, nextRow, 364, 36);
            nextRow += 36;
            return box;
        }
        var minimize = Option("Minimize to system tray", options.Tray);
        var closeToTray = Option("Keep running in the tray when closed", options.CloseToTray);
        var startup = Option("Open Fawntastiq when I sign in", false);
        bool enabled = false;
        UseRegistry();
        try
        {
            var current = ReadStartup?.Invoke();
            enabled = startup.Checked = current == Startup || current == OldStartup;
            startup.Enabled = ReadStartup != null;
        }
        catch (Exception e) when (Denied(e)) { startup.Enabled = false; }
        var sound = Option("Play a sound for incoming requests", options.Chime);
        var awake = Option("Keep this PC awake during sessions", options.Awake);
        var auto = Option("Check for updates automatically (Internet)", options.AutoUpdate);
        var local = Option("Local network only (both PCs)", mail is Lan);
        local.Enabled = !LocalOnly;
        var mascot = Option("Show the fawn", options.Fawn);
#if PLAYGROUND
        local.Enabled = auto.Enabled = minimize.Enabled = closeToTray.Enabled = startup.Enabled = awake.Enabled = false;
#endif
        using var help = Theme.Tips();
        help.SetToolTip(local, "Turn off to connect over the internet. Turn on for PCs on the same local network.");
        f.Paint += (_, e) =>
        {
            using var rule = new Pen(Surface, Px(1));
            foreach (int y in new[] { 348, 410 }) e.Graphics.DrawLine(rule, Px(24), Px(y), Px(388), Px(y));
        };
        var initial = f.Controls.OfType<FawnCheck>().Select(box => (box, box.Checked)).ToArray();
        var check = (KeyButton)ActionButton("Check for updates", () =>
        {
            if (initial.Any(item => item.box.Checked != item.Checked) &&
                FawnPrompt.Show(f, "Discard unsaved changes and check for updates?", "Settings",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            f.Close();
            BeginInvoke(() => CheckUpdates(true));
        }, false, 0, 0);
        check.Flat = check.Accent = true;
#if PLAYGROUND
        check.Enabled = false;
#endif
        Add(check, 226, 359, 162, 40);
        Add(new Label { Text = "Version " + Feed.DisplayVersion, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Muted }, 24, 359, 198, 40);
        var error = new Label { ForeColor = Apricot, TextAlign = ContentAlignment.MiddleLeft };
        Add(error, 24, 414, 146, 66);
        error.Font = Face(Px(13));
        var save = ActionButton("Save", () =>
        {
            if (startup.Enabled && enabled != startup.Checked)
            {
                try
                {
                    WriteStartup!(startup.Checked ? Startup : null);
                    enabled = startup.Checked;
                }
                catch (Exception e) when (Denied(e))
                {
                    error.Text = "Windows could not change startup."; return;
                }
            }
            bool wasAuto = options.AutoUpdate; options.AutoUpdate = auto.Checked; var previous = (options.Tray, options.Awake, options.Chime, options.Fawn);
            bool wasCloseToTray = options.CloseToTray; options.CloseToTray = closeToTray.Checked;
            options.Tray = minimize.Checked; options.Awake = awake.Checked; options.Chime = sound.Checked; options.Fawn = mascot.Checked;
            if (!options.Save(optionsPath)) { (options.Tray, options.Awake, options.Chime, options.Fawn) = previous; options.AutoUpdate = wasAuto; options.CloseToTray = wasCloseToTray; error.Text = "Could not save settings on this PC."; return; }
            FawnView.Shown = options.Fawn; Invalidate();
            f.DialogResult = DialogResult.OK;
        }, true, 0, 0);
        var cancel = ActionButton("Cancel", () => f.Close(), false, 0, 0);
        Add(cancel, 176, 426, 100, 44); Add(save, 288, 426, 100, 44); f.AcceptButton = save; f.CancelButton = cancel;
        settingsDialog = f;
        try { if (f.ShowDialog(this) == DialogResult.OK)
            {
                if (local.Checked != (mail is Lan)) Network(local.Checked);
                else StartPage();
            } }
        finally { settingsDialog = null; }
    }
    Viewer NewViewer(bool control)
    {
        var viewer = new Viewer(control); viewer.SetupReport(usage, options.ClearShared, RecordTransfer);
        viewer.ThemeToggle = ToggleViewerTheme;
        viewer.Configure(options, book.Find(peerId), () => { book.Save(); options.Save(optionsPath); });
#if PLAYGROUND
        viewer.SetSimulatedName(ComputerName);
#endif
        return viewer;
    }
}

sealed partial class Viewer
{
    public void Configure(AppOptions options, SavedPc? pc, Action save)
    {
        toolbarFolded = options.FoldToolbar;
        autoHide = options.AutoHideToolbar;
        hiddenTools.UnionWith(options.HiddenTools ?? []);
        layoutToolbar();
        if (options.Viewer is { } placement)
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = placement.Fit(MinimumSize);
            Load += (_, _) => { if (WindowState == FormWindowState.Normal) Bounds = placement.Fit(MinimumSize); };
            if (placement.Maximized) WindowState = FormWindowState.Maximized;
        }
        if (pc != null)
        {
            int rate = Array.IndexOf(Rates, pc.Fps);
            if (rate > 0) ((ToolStripMenuItem)qualityMenu.Items["Frame rate"]!).DropDownItems[rate].PerformClick();
            if (pc.Content is 1 or 2) ((ToolStripMenuItem)qualityMenu.Items["Optimize for"]!).DropDownItems[pc.Content].PerformClick();
            if (pc.Quality > 0 && pc.Quality < Presets.Length) ChooseQuality(pc.Quality);
            qualityChanged = () => { pc.Quality = selection; pc.Fps = fpsLimit; pc.Content = contentMode; save(); };
        }
        FormClosing += (_, _) =>
        {
            options.FoldToolbar = toolbarFolded;
            options.AutoHideToolbar = autoHide;
            options.HiddenTools = hiddenTools.ToArray();
            var bounds = full ? previous : WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            if (bounds.Width > 0 && bounds.Height > 0) options.Viewer = Placement.From(bounds, (full ? state : WindowState) == FormWindowState.Maximized);
            save();
        };
    }
    Action? qualityChanged;
}
