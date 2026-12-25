using System.Net;
using System.Security.Cryptography;
using static Style;

sealed partial class Home
{
    Form? updateWindow;
    bool checking, installing;
    // An app left in the tray for days still has to notice a new release.
    readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 4 * 60 * 60 * 1000 };
    string offeredVersion = "", announcedVersion = "";
    void WatchForUpdates()
    {
        updateTimer.Tick += (_, _) => CheckUpdates(false);
        FormClosed += (_, _) => updateTimer.Dispose();
        updateTimer.Start();
        CheckUpdates(false);
    }
    bool IdleForUpdate => !IsDisposed && onHome && life == null && !closing && !shutdown.IsCancellationRequested;
    async void CheckUpdates(bool manual)
    {
        if (!IdleForUpdate) return;
        if (updateWindow != null) { updateWindow.Activate(); return; }
        if (checking) { if (manual) FawnPrompt.Show(this, "Checking GitHub for updates…", "Fawntastiq"); return; }
        if (!manual && (!options.AutoUpdate || mail is Lan || LocalOnly)) return;
        checking = true;
        // A check you asked for shows that it is working, and can be cancelled.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
        var waiting = manual ? CheckingWindow(stop.Cancel) : null;
        void Done() { var window = waiting; waiting = null; window?.Dispose(); }
        void Notice(string message) { Done(); if (manual && IdleForUpdate) FawnPrompt.Show(this, message, "Fawntastiq " + Feed.Current); }
        try
        {
            var feed = Feed.Load();
            var version = await feed.Latest(stop.Token);
            Done();
            if (!IdleForUpdate) return;
            if (!version.Newer) { Notice("You have the latest release."); return; }
            if (!manual)
            {
                if (options.SkipVersion == version.Id || offeredVersion == version.Id || mail is Lan || !options.AutoUpdate) return;
                if (!Visible) { Announce(version.Version); return; }
                if (!Enabled) return;
            }
            offeredVersion = version.Id;
            OfferUpdate(feed, version);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { Notice("No published update file was found on GitHub."); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Notice(e is CryptographicException or InvalidDataException or FormatException or System.Text.Json.JsonException ?
                "The update could not be verified. Your current version is unchanged." : "Could not check for updates. Check your internet connection or try again later.");
        }
        finally { Done(); checking = false; }
    }
    internal FawnWindow CheckingWindow(Action cancel)
    {
        int top = FawnView.Shown ? 132 : 0;
        var f = new FawnWindow { Text = "Fawntastiq   /   Update", BackColor = BG, ForeColor = Ink, ClientSize = new Size(360, 124 + top),
            StartPosition = FormStartPosition.CenterParent, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false };
        if (top != 0)
        {
            var mascot = new FawnView { BackColor = BG, Bounds = new Rectangle(125, 22, 110, 110) };
            f.Controls.Add(mascot); mascot.Rest("searching");
        }
        f.Controls.Add(new Label { Text = "Checking for updates…", Font = Face(17, true), ForeColor = Ink,
            TextAlign = ContentAlignment.MiddleCenter, Bounds = new Rectangle(20, 12 + top, 320, 34) });
        var button = ActionButton("Cancel", cancel, false, 120, 40);
        button.Location = new Point(120, 62 + top); f.Controls.Add(button); f.CancelButton = button;
        // Closing the window any other way stops the check too.
        f.FormClosed += (_, e) => { if (e.CloseReason == CloseReason.UserClosing) cancel(); };
        f.PrepareDialog();
        // A window shown without ShowDialog has to be centred by hand.
        f.StartPosition = FormStartPosition.Manual;
        f.Location = new Point(Left + (Width - f.Width) / 2, Top + (Height - f.Height) / 2);
        f.Show(this);
        return f;
    }
    void Announce(string version)
    {
        if (tray is not { Visible: true } || announcedVersion == version) return;
        announcedVersion = version;
        tray.ShowBalloonTip(8000, "Fawntastiq " + version + " is available", "Click to open Fawntastiq and update.", ToolTipIcon.Info);
    }
    void OfferUpdate(Feed feed, Release version)
    {
        var f = new FawnWindow { Text = "Fawntastiq   /   Update", BackColor = BG, ForeColor = Ink, ClientSize = new Size(448, 365), StartPosition = FormStartPosition.CenterParent, MaximizeBox = false, MinimizeBox = false, AutoScaleMode = AutoScaleMode.None };
        updateWindow = f;
        // The fawn sits above the words and shows how the update is going.
        int top = FawnView.Shown ? 120 : 0;
        FawnView? mascot = null;
        if (top != 0)
        {
            f.ClientSize = new Size(448, 365 + top);
            mascot = new FawnView { BackColor = BG, Bounds = new Rectangle(169, 18, 110, 110) };
            f.Controls.Add(mascot); mascot.Rest("update");
        }
        void Add(Control c, int x, int y, int w, int h, int size = 15, bool bold = false)
        {
            c.SetBounds(x, y + top, w, h); c.Font = Face(size, bold); f.Controls.Add(c);
        }
        Add(new Label { Text = version.SameVersion ? "A newer " + version.Version + " is available" : "Fawntastiq " + version.Version + " is available", ForeColor = Apricot }, 22, 20, 408, 36, 22, true);
        Add(new Label { Text = $"Installed {Feed.Current}     /     {version.Size / 1048576d:0.#} MB     /     GitHub Releases", ForeColor = Muted }, 23, 61, 405, 25, 14);
        Theme.Field(f, new FawnText { Text = version.Notes.ReplaceLineEndings(), ReadOnly = true, TabStop = false, Multiline = true,
            Font = Face(15), AccessibleName = "Release notes" },24,96 + top,400,102);
        var status = new Label { Text = "Fawntastiq will restart after verifying the download.", ForeColor = Muted };
        Add(status, 23, 207, 402, 44, 14);
        var bar = new FawnProgress { Visible = false, AccessibleName = "Update download progress" };
        Add(bar, 24, 261, 400, 9);

        var cancel = new CancellationTokenSource();
        bool running = false;
        var manualDownload = ActionButton("GitHub downloads", () =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(feed.Root + "tag/v" + version.Version) { UseShellExecute = true }); }
            catch { status.Text = "Open github.com/" + feed.Repository + "/releases in a browser."; }
        }, false, 158, 36);
        manualDownload.Visible = false;
        Add(manualDownload, 23, 252, 164, 36, 14, true);
        var later = ActionButton("Later", f.Close, false, 90, 44);
        var skip = ActionButton("Skip version", () =>
        {
            options.SkipVersion = version.Id;
            if (options.Save(optionsPath)) f.Close(); else status.Text = "Cannot save this preference. Check local storage.";
        }, false, 126, 44);
        var now = ActionButton("Update now", () => { }, true, 154, 44);
        Add(skip, 22, 294, 132, 44, 15, true); Add(later, 164, 294, 94, 44, 15, true); Add(now, 268, 294, 158, 44, 15, true);
        f.CancelButton = later; f.Shown += (_,_) => later.Focus();
        f.FormClosing += (_, e) => { if (installing && running) e.Cancel = true; else cancel.Cancel(); };
        f.FormClosed += (_, _) => { updateWindow = null; cancel.Dispose(); };
        now.Click += async (_, _) =>
        {
            if (running || !IdleForUpdate) return;
            manualDownload.Visible = false;
            bool transferred = false;
            running = true; now.Enabled = skip.Enabled = false; bar.Visible = true; bar.Value = 0; later.Text = "Cancel";
            string id = Guid.NewGuid().ToString("N");
            string path = Environment.ProcessPath + "." + id + ".partial";
            var ct = cancel.Token;
            try
            {
                status.Text = "Downloading from GitHub…"; mascot?.Rest("installing");
                await feed.Download(version, path, new Progress<int>(n =>
                {
                    if (!f.IsDisposed && !installing && running) { bar.Value = n; status.Text = $"Downloading   {n}%"; }
                }), ct);
                ct.ThrowIfCancellationRequested();
                if (!IdleForUpdate || f.IsDisposed) return;
                status.Text = "Verifying download…";
                await Task.Run(() => version.ValidateFile(path), ct);
                if (!IdleForUpdate || f.IsDisposed || ct.IsCancellationRequested) return;
                installing = true; later.Enabled = false; status.Text = "Preparing to restart…";
                RememberHome(); Enabled = false;
                await Upgrade.PrepareRestart(version, path, id);
                transferred = true;
                running = false; f.Close(); Close(); return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (!f.IsDisposed)
                {
                    manualDownload.Visible = true; mascot?.Rest("failed");
                    status.Text = ex switch
                    {
                        CryptographicException or InvalidDataException => "Verification failed. The download was rejected.",
                        UnauthorizedAccessException => "Move Fawntastiq to a writable folder and try again.",
                        HttpRequestException or OperationCanceledException => "Download interrupted. Check your connection and try again.",
                        _ => Upgrade.UpdateFailure(ex, Environment.ProcessPath!)
                    };
                }
            }
            finally
            {
                try { if (!transferred) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                if (!IsDisposed && installing) { Enabled = true; installing = false; }
                if (!f.IsDisposed) { running = false; now.Enabled = skip.Enabled = later.Enabled = true; later.Text = "Later"; bar.Visible = false; }
            }
        };
        f.PrepareDialog(); f.Show(this);
    }
}
