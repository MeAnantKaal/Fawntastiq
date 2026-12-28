using static Style;

static class SessionDuration
{
    public static string Since(long started)
    {
        long seconds = Math.Max(0, Environment.TickCount64 - started) / 1000;
        return $"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}";
    }
}

sealed partial class Home
{
    readonly System.Windows.Forms.Timer duration = new() { Interval = 500 };
    string inputLabel = ""; Label? sessionTime, permissionStrip;
    Keys emergency;
    long sessionStart;
    string? identityAlert;
    bool allowKeys = true, allowMouse = true, allowFiles = true, trustedPeer;
    Access SessionAccess(bool control)
    {
        var access = new Access(control);
        access.Inputs(allowKeys, allowMouse);
        access.Granted |= trustedPeer;
        return access;
    }

    void UpdateElapsed()
    {
        if (permissionStrip is { IsDisposed: false } && hostTools != null)
        {
            var now = Environment.TickCount64;
            if (options.Reminders && now >= nextReminder + 12000) nextReminder = now + 900000;
            permissionStrip.Text = options.Reminders && now >= nextReminder ? "Session still active with " + peerId + "    /    Use Stop sharing to end" : usage.Total + "    /    " + inputLabel + "   " + hostTools.Permissions;
        }
        if (sessionTime is { IsDisposed: false }) sessionTime.Text = SessionDuration.Since(sessionStart);
    }
    internal bool Recognized(Signal signal)
    {
        try
        {
            var saved = book.Find(signal.From);
            return (saved == null || saved.PublicKey == signal.Key) && identity.Matches(signal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
    void IdentityWarning(string id)
    {
        var alert = "ID " + id + " failed its saved key check. Connection refused.";
        if (life != null)
        {
            if (peerId == id && !established) { identityAlert = alert; life.Cancel(); }
            return;
        }
        if (onHome && identityAlert != alert) { identityAlert = alert; StartPage(alert); }
    }
    internal void SetBlocked(string id, bool value)
    {
        if (id == Id) return;
        book.Block(id, value);
        availability.Remove(id); pendingChecks.Remove(id);
        RefreshIndicators();
    }
    void Security()
    {
        // The PCs used most recently, so blocking one does not need its number.
        var rows = new List<(SavedPc Pc, KeyButton Button)>();
        var recent = book.All.Take(4).ToArray();
        int extra = 30 + Math.Max(1, recent.Length) * 44;
        using var f = new FawnWindow
        {
            Text = "Fawntastiq   /   Privacy",
            ClientSize = new Size(414, 424 + extra),
            StartPosition = FormStartPosition.CenterParent,
            BackColor = BG,
            ForeColor = Ink,
            Font = Face(15),
            MinimizeBox = false,
            MaximizeBox = false
        };
        void Caption(string text, int top, int height, int size, bool bold = false)
        {
            f.Controls.Add(new Label { Text = text, Bounds = new Rectangle(22, top, bold ? 190 : 368, height), Font = Face(size, bold), ForeColor = bold ? Ink : Muted, UseMnemonic = false });
        }
        Caption("Blocked IDs", 18, 33, 21, true);
        var privacy = ActionButton("Session privacy", () => PrivacyChoices(f), false, 168, 36);
        privacy.Location = new Point(224, 14); f.Controls.Add(privacy); privacy.BringToFront();
        Caption("Blocked PCs cannot request access, check your status or receive connection requests from you.", 56, 52, 14);
        var field = new FawnText { MaxLength = 16, AccessibleName = "ID to block", PlaceholderText = "Five-digit ID", Font = Face(17) };
        var list = new FawnList { AccessibleName = "Blocked IDs", Font = Face(16) };
        Theme.Field(f,field,22,116,226,40);
        Theme.Field(f,list,22,170,370,106);
        var empty = new Label { Text = "No blocked IDs", TextAlign = ContentAlignment.MiddleCenter,
            BackColor = Surface, ForeColor = Muted, Font = Face(15), Bounds = new Rectangle(36,188,342,70) };
        f.Controls.Add(empty); empty.BringToFront();
        var feedback = new Label { ForeColor = Muted, Font = Face(13), Bounds = new Rectangle(22, 290, 220, 52) };
        var unblock = ActionButton("Unblock", () => { }, false, 132, 38);
        unblock.Click += (_, _) => { if (list.SelectedItem is string selected) { SetBlocked(selected, false); Reload(); } };
        unblock.Location = new Point(260, 286);
        f.Controls.Add(new Label { Text = "Recently connected", Font = Face(15, true), ForeColor = Ink, Bounds = new Rectangle(22, 346, 368, 26) });
        if (recent.Length == 0)
            f.Controls.Add(new Label { Text = "PCs you connect to appear here.", Font = Face(14), ForeColor = Muted, Bounds = new Rectangle(22, 376, 368, 30) });
        foreach (var (pc, row) in recent.Select((pc, row) => (pc, row)))
        {
            f.Controls.Add(new Label { Text = pc.Title + "    \u00b7    " + pc.Id, Font = Face(14), ForeColor = Ink, UseMnemonic = false, AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft, Bounds = new Rectangle(22, 376 + row * 44, 250, 36) });
            var toggle = (KeyButton)ActionButton("Block", () => { SetBlocked(pc.Id, !book.IsBlocked(pc.Id)); Reload(); }, false, 108, 36);
            toggle.Location = new Point(284, 376 + row * 44);
            rows.Add((pc, toggle)); f.Controls.Add(toggle);
        }
        void Reload()
        {
            foreach (var (pc, toggle) in rows)
            {
                bool blocked = book.IsBlocked(pc.Id);
                toggle.Text = blocked ? "Unblock" : "Block";
                toggle.AccessibleName = toggle.Text + " " + pc.Title + " " + pc.Id;
                toggle.Invalidate();
            }
            list.Items.Clear();
            foreach (var id in book.Blocked) list.Items.Add(id);
            empty.Visible = list.Items.Count == 0; list.Visible = list.Items.Count != 0;
            unblock.Enabled = false;
            feedback.Text = book.StorageError ? "Cannot save changes. Check local storage." : list.Items.Count == 0 ? "" : "Select an ID to unblock it.";
        }
        list.SelectedIndexChanged += (_, _) => unblock.Enabled = list.SelectedIndex >= 0;
        var block = ActionButton("Block ID", () =>
        {
            string id = Digits(field.Text);
            if (id.Length != 5 || !id.All(char.IsAsciiDigit) || id == Id) { feedback.Text = "Enter another PC's five-digit ID."; return; }
            SetBlocked(id, true); field.Clear(); Reload();
        }, true, 132, 38);
        block.Location = new Point(260, 116);
        Caption("Fawntastiq checks saved device keys on every connection. Only PCs you trust can skip your approval.", 352 + extra, 62, 14);
        f.Controls.AddRange([unblock, block, feedback]);
        f.AcceptButton = block; Reload();
        f.Shown += (_, _) => { field.Focus(); };
        f.PrepareDialog(); f.ShowDialog(this);
        if (onHome) RenderDevices();
    }
}
