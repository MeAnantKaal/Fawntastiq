using System.Drawing.Drawing2D;
using static Style;

sealed class RemoteIdField(Func<string, bool> paste) : FawnText
{
    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x302)
        {
            try { if (paste(Clipboard.GetText())) return; } catch (System.Runtime.InteropServices.ExternalException) { }
        }
        base.WndProc(ref message);
    }
}

sealed class DeviceSearch : FawnText
{
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        // Native placeholder text uses the Windows gray, which is hard to read on Cocoa.
        if (m.Msg is not (0xF or 0x317 or 0x318) || Focused || TextLength != 0) return;
        using var g = m.Msg == 0xF ? CreateGraphics() : Graphics.FromHdc(m.WParam);
        TextRenderer.DrawText(g, "Search name or ID", Font, ClientRectangle, Muted,
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter);
    }
}

sealed class DeviceRow : Button
{
    public SavedPc Pc { get; }
    readonly Visit? visit;
    public string Availability = "";
    bool hovered;
    public DeviceRow(SavedPc pc, Visit? entry)
    {
        Pc = pc; visit = entry; AccessibleName = "Connect to " + pc.Title + " " + pc.Id;
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; Cursor = Cursors.Hand; DoubleBuffered = true;
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.Clear(BackColor); g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = DeviceDpi / 96f;
        int Px(int n) => (int)(s * n);
        using var shape = Rounded(new RectangleF(1, 1, Width - 2, Height - 2), Radius * s);
        if (hovered || Focused && ShowFocusCues)
        {
            using var fill = new SolidBrush(Surface); g.FillPath(fill, shape);
            if (Focused && ShowFocusCues) { using var edge = new Pen(Apricot); g.DrawPath(edge, shape); }
        }
        void TextAt(string text, int x, int y, int w, int h, Color color, int size, bool bold = false)
        {
            using var font = Face(size * s, bold);
            TextRenderer.DrawText(g, text, font, new Rectangle(Px(x), Px(y), Px(w), Px(h)), color,
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        var state = g.Save(); g.ScaleTransform(s, s);
        using var pen = new Pen(hovered ? Apricot : Muted, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        var icon = g.Save(); g.TranslateTransform(22, 29); g.ScaleTransform(1.3f, 1.3f);
        Icons.Draw(g, "display", hovered ? Apricot : Muted);
        g.Restore(icon);
        if (hovered) { g.DrawLine(pen,18,25,18,26); g.DrawLine(pen,26,25,26,26); g.DrawArc(pen,20,26,4,4,0,180); }
        if (visit == null && Availability != "")
        {
            using var dot = new SolidBrush(Availability == "Online" ? Apricot : Availability == "Busy" ? Color.SandyBrown : Muted);
            g.FillEllipse(dot, 30, 14, 9, 9);
        }
        g.Restore(state);
        if (visit == null)
        {
            TextAt(Pc.Title, 50, 7, Availability == "" ? 184 : 112, 23, Ink, 16, true);
            var age = DateTimeOffset.Now - Pc.LastSeen;
            var when = Pc.LastSeen == default ? "Not seen" : age.TotalMinutes < 1 ? "Just now" : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min ago" :
               age.TotalDays < 1 ? $"{(int)age.TotalHours} hr ago" : Pc.LastSeen.LocalDateTime.ToString("d MMM yyyy");
            TextAt(Pc.Id + "    \u00b7    " + when, 50, 31, 184, 21, Muted, 13);
            if (Availability != "") TextAt(Availability, 166, 8, 76, 21, Availability == "Online" ? Apricot : Muted, 12);
        }
        else
        {
            var time = TimeSpan.FromSeconds(Math.Min(visit.Seconds, 315360000));
            string length = time.TotalHours >= 1 ? $"{(int)time.TotalHours}h {time.Minutes}m" : time.TotalMinutes >= 1 ? $"{time.Minutes}m {time.Seconds}s" : $"{time.Seconds}s";
            TextAt(Pc.Title, 50, 5, 205, 23, Ink, 16, true);
            TextAt(Pc.Id, 264, 5, 70, 23, Muted, 14);
            TextAt(visit.Incoming ? "You shared your screen" : "You viewed their screen", 50, 30, 282, 21, Ink, 14);
            TextAt(visit.AccessSummary(), 50, 52, 282, 21, Apricot, 14, true);
            TextAt(visit.Started.LocalDateTime.ToString("'Started' d MMM yyyy 'at' HH:mm"), 50, 76, 284, 19, Muted, 13);
            TextAt("Duration  " + length, 50, 96, 284, 19, Muted, 13);
            using var line = new Pen(Surface);
            g.DrawLine(line, Px(10), Height-1, Width-Px(8), Height-1);
        }
    }
}

sealed partial class Home
{
    internal readonly ConnectionBook book;
    bool showBook, historyTab, compactBook;
    Panel? devicePane;
    TextBox? remoteInput;
    readonly Dictionary<string, (string nonce, long sent)> pendingChecks = new();
    readonly Dictionary<string, (string state, long time)> availability = new();
    readonly Dictionary<string, long> responded = new();
    readonly System.Windows.Forms.Timer freshness = new() { Interval = 5000 };
    long nextCheck;
    static Color Sidebar => Hex(Light ? "FFF0DE" : "30201F");
    internal void RecordName(string name)
    {
        if (!established || book.Find(peerId) is not SavedPc pc || pc.PublicKey != peerKey) return;
        name = ConnectionBook.Clean(name);
        if (name != "" && name != pc.Name) { pc.Name = name; book.Save(); }
    }
    internal void RecordAdapters(List<string> adapters)
    {
        if (!established || book.Find(peerId) is not SavedPc pc || pc.PublicKey != peerKey) return;
        var clean = Wake.Clean(adapters);
        if (!pc.Adapters.SequenceEqual(clean)) { pc.Adapters = clean; book.Save(); }
    }
    static string Digits(string text) => text.Trim().Replace(" ", "").Replace("-", "");
    internal bool PasteId(string value)
    {
        var id = Digits(value);
        if (!onHome || remoteInput is not { IsDisposed: false } box || id.Length != 5 || !id.All(char.IsAsciiDigit)) return false;
        if (compactBook && showBook) { showBook = false; StartPage(); box = remoteInput!; }
        box.Text = id; box.Focus(); box.SelectAll(); return true;
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F1) { ShortcutGuide.Show(this); return true; }
        if (live && hostTools?.HandleTrayKey(keyData) == true) return true;
        if (onHome && remoteInput?.Focused == true && keyData == (Keys.Control | Keys.V))
        {
            try { if (PasteId(Clipboard.GetText())) return true; }
            catch (System.Runtime.InteropServices.ExternalException) { }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
    void QuickConnect(SavedPc pc)
    {
        if (!onHome || life != null) return;
        target = pc.Id;
        if (remoteInput != null) remoteInput.Text = target;
        if (!online) { remoteInput?.Focus(); return; }
        connect?.PerformClick();
    }
    KeyButton? drawerToggle;
    void ToggleBook()
    {
        showBook = !showBook;
        ShowBook();
        if (!showBook) remoteInput?.Focus();
    }
    void ShowBook()
    {
        if (!onHome) return;
        if (drawerToggle != null)
        {
            drawerToggle.Selected = showBook;
            drawerToggle.AccessibleName = showBook ? "Hide devices and history" : "Show devices and history";
            tips.SetToolTip(drawerToggle, drawerToggle.AccessibleName);
            drawerToggle.Invalidate();
        }
        devicePane?.Dispose(); devicePane = null;
        var area = Screen.FromControl(this).WorkingArea;
        compactBook = area.Width < Px(900) + Width - ClientSize.Width;
        int width = Px(showBook && !compactBook ? 900 : 512);
        ClientSize = new Size(width, ClientSize.Height);
        if (Right > area.Right) Left = Math.Max(area.Left, area.Right - Width);
        if (Bottom > area.Bottom) Top = Math.Max(area.Top, area.Bottom - Height);
        if (!showBook) { freshness.Stop(); return; }
        freshness.Start();
        devicePane = new CanvasPanel { BackColor = Sidebar };
        devicePane.SetBounds(compactBook ? 0 : Px(512), 0, Px(compactBook ? 512 : 388), body.Height);
        devicePane.Anchor = AnchorStyles.Top | AnchorStyles.Right | AnchorStyles.Bottom;
        body.Controls.Add(devicePane); devicePane.BringToFront();
        RenderDevices();
    }
    void RenderDevices()
    {
        if (!onHome || devicePane is not { IsDisposed: false } pane) return;
        pane.SuspendLayout();
        foreach (Control c in pane.Controls.Cast<Control>().ToArray()) c.Dispose();
        T Put<T>(Control parent, T c, int x, int y, int w, int h) where T : Control
        {
            c.BackColor = Sidebar; c.SetBounds(Px(x), Px(y), Px(w), Px(h));
            parent.Controls.Add(c); return c;
        }
        KeyButton ButtonAt(Control parent, string text, int x, int y, int w, Action action, int size = 14)
        {
            var b = (KeyButton)ActionButton(text, action, false, 1, 1); b.Flat = true; b.BackColor = Sidebar;
            b.Font = Face(size * DeviceDpi / 96f, true);
            return Put(parent, b, x, y, w, 36);
        }
        void Caption(Control parent, string label, int y, int size = 13, int h = 24)
        {
            Put(parent, new Label { Text = label, UseMnemonic = false, ForeColor = Muted, Font = Face(size * DeviceDpi / 96f, true), TextAlign = ContentAlignment.MiddleLeft }, 10, y, 334, h);
        }
        var devices = ButtonAt(pane, "Devices", 22, 18, 105, () => { historyTab = false; RenderDevices(); }, 16);
        var history = ButtonAt(pane, "History", 132, 18, 98, () => { historyTab = true; RenderDevices(); }, 16);
        if (compactBook)
        {
            var close = ButtonAt(pane, "", 444, 18, 40, ToggleBook);
            close.Glyph = "sidebar";
            close.Selected = true;
            close.AccessibleName = "Hide devices and history";
            tips.SetToolTip(close, close.AccessibleName);
        }
        devices.Selected = !historyTab; history.Selected = historyTab;
        TextBox? search = null;
        if (!historyTab)
        {
            int left = compactBook ? 86 : 24;
            var field = Put(pane, new CanvasPanel(), left, 68, 176, 40);
            search = Put(field, new DeviceSearch { AccessibleName = "Search devices", Text = deviceQuery, MaxLength = 64,
                BorderStyle = BorderStyle.None, Font = Face(Px(14)), ForeColor = Ink }, 32, 10, 134, 22);
            search.BackColor = Surface;
            search.Top = (field.Height - search.Height) / 2;
            field.Click += (_, _) => search.Focus();
            search.Enter += (_, _) => field.Invalidate();
            search.Leave += (_, _) => field.Invalidate();
            field.Paint += (_, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.ScaleTransform(DeviceDpi / 96f, DeviceDpi / 96f);
                using var shape = Rounded(new RectangleF(1,1,174,38), Radius);
                using var fill = new SolidBrush(Surface);
                using var edge = new Pen(search.Focused ? Apricot : Rule, 1);
                g.FillPath(fill, shape);
                g.DrawPath(edge, shape);
                var spot = g.Save();
                g.TranslateTransform(19, 20); g.ScaleTransform(.85f, .85f);
                Icons.Draw(g, "search", Muted); g.Restore(spot);
            };
            KeyButton? menu = null;
            string caption = deviceGroup == null ? "Groups" : deviceGroup == "" ? "Ungrouped" : deviceGroup;
            menu = ButtonAt(pane, caption, left + 182, 68, 112, () => DeviceMenu(menu!));
            menu.Height = Px(40); menu.Glyph = "down"; menu.Flat = false; menu.Accent = true;
            menu.AccessibleName = "Groups and favorites";
            tips.SetToolTip(menu, "Filter groups, import or export favorites");
            var refresh = ButtonAt(pane, "", left + 300, 68, 40, () =>
            {
                if (!online) tips.Show("Connect to the network to check availability.", pane, 1800);
                else if (!book.Filter(deviceQuery, deviceGroup).Any()) tips.Show("No matching PCs to check.", pane, 1800);
                else CheckStatus();
            });
            refresh.Height = Px(40); refresh.Glyph = "refresh";
            refresh.AccessibleName = "Check saved PCs";
            tips.SetToolTip(refresh, "Check availability of up to five matching PCs, favorites first");
        }
        int top = historyTab ? 66 : 122;
        int bottom = historyTab && book.History.Count > 0 || book.StorageError ? 60 : 14;
        var viewport = Put(pane, new FawnScrollPanel(), compactBook ? 76 : 14, top, 350, body.Height * 96 / DeviceDpi - top - bottom);
        var list = viewport.Content;
        viewport.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Bottom;
        var thumb = Put(pane,new FawnScroll(viewport),compactBook ? 428 : 366,top,14,body.Height*96/DeviceDpi-top-bottom);
        thumb.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Bottom;
        int y = 0;
        void FillList()
        {
            list.SuspendLayout();
            list.Top = 0;
            foreach (Control c in list.Controls.Cast<Control>().ToArray()) c.Dispose();
            y = 0;
            void AddPc(SavedPc pc, Visit? entry = null)
            {
                var row = Put(list, new DeviceRow(pc, entry), 0, y, entry == null ? 236 : 338, entry == null ? 60 : 124);
                row.Click += (_, _) => { if (entry == null) QuickConnect(pc); else Report(entry); };
                if (entry == null) row.DoubleClick += (_, _) => QuickConnect(pc); else row.AccessibleName = $"Session summary for {pc.Title}, {entry.AccessSummary()}, started {entry.Started.LocalDateTime:g}, duration {entry.Seconds} seconds";
                row.MouseEnter += (_, _) =>
                {
                    string seen = pc.LastSeen == default ? "Not yet seen" : "Last seen " + pc.LastSeen.LocalDateTime.ToString("g");
                    tips.SetToolTip(row, entry != null ? "View session summary" : $"{pc.Title}   {pc.Id}   {pc.Group}\n{seen}\nClick to request a session");
                };
                if (entry == null)
                {
                    row.Availability = StateOf(pc.Id);
                    bool trusted = IsTrusted(pc);
                    var shield = ButtonAt(list, "", 236, y + 12, 34, () =>
                    {
                        if (ToggleTrust(this, pc)) RenderDevices();
                        else if (!CanTrust(pc)) tips.Show(book.IsBlocked(pc.Id) ? "Unblock this PC first." : "Connect to this PC once before trusting it.", pane, 2200);
                    }, 20);
                    shield.Glyph = trusted ? "shield" : "shield-plain"; shield.Accent = shield.Selected = trusted;
                    shield.AccessibleName = (trusted ? "Revoke trust in " : "Trust ") + pc.Title;
                    tips.SetToolTip(shield, trusted ? "It can connect here without asking. Click to revoke" : "Let this PC connect here without asking");
                    var star = ButtonAt(list, "", 272, y + 12, 36, () => { pc.Favorite = !pc.Favorite; book.Save(); RenderDevices(); }, 21);
                    star.Glyph = pc.Favorite ? "star-filled" : "star";
                    star.Accent = pc.Favorite;
                    star.AccessibleName = pc.Favorite ? "Unpin " + pc.Title : "Favorite " + pc.Title;
                    tips.SetToolTip(star, star.AccessibleName);
                    var edit = ButtonAt(list, "", 310, y + 12, 34, () => EditDevice(pc), 20);
                    edit.Glyph = "dots";
                    edit.AccessibleName = "Edit " + pc.Title;
                    tips.SetToolTip(edit, "Nickname, group, notes and availability");
                }
                row.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) EditDevice(pc); };
                y += entry == null ? 62 : 126;
            }
            if (historyTab)
            {
                if (book.History.Count != 0)
                {
                    var clear = ButtonAt(pane, "Clear history", compactBook ? 272 : 210, body.Height * 96 / DeviceDpi - 50, 154, () =>
                    {
                        if (FawnPrompt.Show(this, "Clear session history? Saved PCs and favorites will stay.", "Fawntastiq", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                        {
                            book.ClearHistory(); RenderDevices();
                        }
                    });
                    clear.Glyph = "trash";
                    clear.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
                }
                foreach (var visit in book.History) if (book.Find(visit.Id) is SavedPc pc) AddPc(pc, visit);
            }
            else
            {
                if (deviceQuery.Length != 0 || deviceGroup != null)
                {
                    foreach (var pc in book.Filter(deviceQuery, deviceGroup)) AddPc(pc);
                }
                else
                {
                    if (book.Favorites.Any()) { Caption(list, "Favorites", y); y += 30; foreach (var pc in book.Favorites) AddPc(pc); y += 12; }
                    if (book.Recent.Any()) { Caption(list, "Recent", y); y += 30; foreach (var pc in book.Recent) AddPc(pc); }
                    var others = book.All.Where(pc => !pc.Favorite).Skip(5).ToArray();
                    if (others.Length != 0) { y += 12; Caption(list, "Other devices", y); y += 30; foreach (var pc in others) AddPc(pc); }
                }

            }
            if (y == 0 && !historyTab && (deviceQuery.Length > 0 || deviceGroup != null)) Caption(list, "No matching devices", 84, 16, 32);
            else if (y == 0)
            {
                Caption(list, historyTab ? "No sessions yet" : "Your PCs will appear here", 104, 18, 32);
                Caption(list, historyTab ? "Completed sessions are recorded on this PC." : "Connect by ID once. Use the star to keep a PC at the top of this list.", 144, 14, 66);
            }
            list.ResumeLayout(true);
            viewport.MeasureRows();
        }
        FillList();
        if (book.StorageError)
        {
            var error = Put(pane, new Label { Text = "Could not save changes", ForeColor = Apricot,
                Font = Face(Px(13)), TextAlign = ContentAlignment.MiddleLeft }, 24, body.Height * 96 / DeviceDpi - 50, 180, 36);
            error.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
        }
        if (search != null) search.TextChanged += (_, _) =>
        {
            deviceQuery = search.Text;
            FillList();
        };
        pane.ResumeLayout(true);
    }
    bool IsTrusted(SavedPc pc) => pc.UnattendedPair == identity.Public + "." + pc.PublicKey;
    bool CanTrust(SavedPc pc) => !pc.Imported && !book.IsBlocked(pc.Id) && identity.Known(pc.Id);
    // Grants trust after asking, or takes it back. False when nothing was changed.
    bool ToggleTrust(Form owner, SavedPc pc)
    {
        if (!onHome || life != null || !CanTrust(pc)) return false;
        bool grant = !IsTrusted(pc);
        if (grant && FawnPrompt.Show(owner,
            $"PC {pc.Id} will be able to view and control this PC without asking, whenever Fawntastiq is running, even while you are away. When it next connects, it is told and invited to trust you back. Trust only a PC you control.",
            "Trust device " + pc.Id + "?", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
        if (!onHome || life != null || book.IsBlocked(pc.Id) || book.Find(pc.Id) != pc) return false;
        pc.UnattendedPair = grant ? identity.Public + "." + pc.PublicKey : "";
        book.Save();
        if (book.StorageError)
        {
            pc.UnattendedPair = "";
            FawnPrompt.Show(owner, "Could not save trust settings. Pause incoming requests until you can save your changes.", "Device settings");
        }
        else if (grant) OfferStartup();
        return true;
    }
    void EditDevice(SavedPc pc)
    {
        using var edit = new FawnWindow { Text = "Fawntastiq   /   Device", ClientSize = new Size(374, 502), MinimizeBox = false, MaximizeBox = false, StartPosition = FormStartPosition.CenterParent, BackColor = BG, ForeColor = Ink };
        var name = new FawnText { MaxLength = 36, Text = pc.Nickname, PlaceholderText = pc.Name == "" ? "Enter a nickname" : pc.Name, Font = Face(18), ForeColor = Ink, BackColor = Surface, BorderStyle = BorderStyle.None, Bounds = new Rectangle(32, 86, 310, 26) };
        var title = new Label { Text = "Nickname on this PC", Font = Face(18, true), Bounds = new Rectangle(20, 14, 334, 29) };
        var id = new Label { Text = pc.Id + "    " + pc.Name, UseMnemonic = false, AutoEllipsis = true, ForeColor = Muted, Font = Face(14), Bounds = new Rectangle(20, 49, 334, 28) };

        var pin = new FawnCheck { Text = "Favorite", Checked = pc.Favorite, Bounds = new Rectangle(20, 138, 170, 30), Font = Face(15) };
        var group = new FawnText { AccessibleName = "Device group", Bounds = new Rectangle(32, 207, 272, 24),
            BorderStyle = BorderStyle.None, Font = Face(16), BackColor = Surface, ForeColor = Ink, MaxLength = 30, Text = pc.Group };
        var choose = new KeyButton { AccessibleName = "Choose device group", Glyph = "down", Flat = true, BackColor = Surface,
            Bounds = new Rectangle(308, 204, 36, 26) };
        choose.Click += (_, _) => GroupMenu(choose, value => { group.Text = value; group.Focus(); }, group.Text);
        var groupLabel = new Label { Text = "Group   /   choose or type a name", Bounds = new Rectangle(20, 173, 334, 22), Font = Face(14), ForeColor = Muted };
        var notes = new FawnText { AccessibleName = "Private notes", Text = pc.Notes, Multiline = true, MaxLength = 400, BackColor = Surface, ForeColor = Ink, Font = Face(15), BorderStyle = BorderStyle.None, Bounds = new Rectangle(32, 287, 310, 70) };
        var noteLabel = new Label { Text = "Private notes on this PC", Bounds = new Rectangle(20, 249, 334, 24), Font = Face(14), ForeColor = Muted };
        Theme.Field(edit,name,20,77,334,42);
        Theme.Field(edit,group,20,198,334,40,46);
        Theme.Field(edit,notes,20,278,334,88);
        edit.Controls.AddRange([groupLabel,choose,noteLabel]);
        var save = ActionButton("Save", () => { pc.Group = ConnectionBook.Clean(group.Text, 30); pc.Notes = ConnectionBook.Clean(notes.Text.ReplaceLineEndings(" "), 400); pc.Favorite = pin.Checked; pc.Nickname = ConnectionBook.Clean(name.Text); book.Save(); edit.Close(); }, true, 112, 40);
        save.Location = new Point(242, 132);
        var forget = ActionButton("Remove device", () =>
        {
            if (FawnPrompt.Show(edit, "Remove this PC and its history? Its verified key will stay on this PC for ID checks.", "Fawntastiq", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            book.Remove(pc); availability.Remove(pc.Id); pendingChecks.Remove(pc.Id); edit.Close();
        }, false, 170, 38);
        forget.Location = new Point(16, 386);
        var check = ActionButton("Check status", () => { edit.Close(); CheckStatus(pc); }, false, 156, 38);
        check.Location = new Point(198, 386);
        var trust = ActionButton(IsTrusted(pc) ? "Revoke trust" : "Trust this device", () => { if (ToggleTrust(edit, pc)) edit.Close(); }, false, 334, 40);
        trust.Location = new Point(20, 442);
        trust.Enabled = CanTrust(pc);
        if (pc.Imported) trust.Text = "Connect once to enable trust";
        edit.Controls.AddRange([title, id, pin, save, forget, check, trust]);
        edit.AcceptButton = save; edit.Shown += (_, _) => { name.Focus(); name.SelectAll(); };
        edit.PrepareDialog();
        edit.ShowDialog(this);
        RenderDevices();
    }

    string StateOf(string id)
    {
        if (book.IsBlocked(id)) return "Blocked";
        if (!online) return "";
        long now = Environment.TickCount64;
        if (pendingChecks.TryGetValue(id, out var p) && now - p.sent < 15000) return "Checking";
        if (availability.TryGetValue(id, out var a) && now - a.time < 90000) return a.state;
        return pendingChecks.ContainsKey(id) ? "No reply" : "";
    }
    void RefreshIndicators()
    {
        if (!onHome || devicePane is not { IsDisposed: false }) return;
        foreach (var row in devicePane.Controls.OfType<FawnScrollPanel>().SelectMany(p => p.Content.Controls.OfType<DeviceRow>()))
        {
            row.Availability = StateOf(row.Pc.Id); row.Invalidate();
        }
    }
    internal async void CheckStatus(SavedPc? one = null)
    {
        if (!online || !onHome || preview || listen == null) return;
        long now = Environment.TickCount64;
        if (now < nextCheck)
        {
            if (devicePane is { IsDisposed: false }) tips.Show("Wait a few seconds before checking again", devicePane, 1300);
            return;
        }
        nextCheck = now + 15000;
        var ct = listen.Token;
        var targets = one != null ? new[] { one } : book.Filter(deviceQuery, deviceGroup).OrderByDescending(p => p.Favorite).Take(5).ToArray();
        foreach (var pc in targets)
        {
            if (book.IsBlocked(pc.Id) || pendingChecks.TryGetValue(pc.Id, out var check) && now - check.sent < 15000) continue;
            if (ct.IsCancellationRequested || !onHome) return;
            var nonce = Guid.NewGuid().ToString("N");
            pendingChecks[pc.Id] = (nonce, Environment.TickCount64);
            availability.Remove(pc.Id); RefreshIndicators();
            try { await mail.Send(identity.Make("available?", pc.Id, nonce), ct); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (ct.IsCancellationRequested) return;
                pendingChecks.Remove(pc.Id); availability[pc.Id] = ("Unknown", Environment.TickCount64); RefreshIndicators();
            }
        }
    }
    async void Presence(Signal s)
    {
        if (!online || listen == null || book.Find(s.From) is not SavedPc pc || pc.PublicKey != s.Key) return;
        long now = Environment.TickCount64;
        if (s.Kind == "available")
        {
            if (!pendingChecks.TryGetValue(pc.Id, out var pending) || pending.nonce != s.Token || now - pending.sent > 15000) return;
            pendingChecks.Remove(pc.Id);
            pc.Seen = DateTimeOffset.UtcNow; book.Save();
            availability[pc.Id] = (s.Payload == "busy" ? "Busy" : "Online", now);
            RefreshIndicators(); return;
        }
        if (paused || responded.TryGetValue(pc.Id, out long previous) && now - previous < 12000) return;
        responded[pc.Id] = now;
        try { await mail.Send(identity.Make("available", pc.Id, s.Token, life == null ? "ready" : "busy"), listen.Token); }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }
}
