using static Style;

// Told to the viewer when the other PC already trusts this one.
sealed partial class Home
{
    Form? trustPrompt;
    void OfferTrust(SavedPc pc)
    {
        if (IsDisposed || closing || trustPrompt != null || book.Find(pc.Id) != pc || IsTrusted(pc) || !CanTrust(pc)) return;
        string key = pc.PublicKey;
        var window = new FawnWindow
        {
            Text = "Fawntastiq   /   Trust",
            ClientSize = new Size(424, 412),
            StartPosition = FormStartPosition.CenterScreen,
            MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, TopMost = true,
            BackColor = BG, ForeColor = Ink, Font = Face(14)
        };
        void Text(string text, int top, int height, int size, bool strong, Color color) =>
            window.Controls.Add(new Label { Text = text, Bounds = new Rectangle(22, top, 380, height), Font = Face(size, strong), ForeColor = color, UseMnemonic = false });
        Text("PC " + pc.Id + " trusts this PC", 16, 32, 20, true, Ink);
        Text("You can view and control it without anyone there approving.", 54, 44, 14, false, Muted);
        Text("Trust it back?", 108, 26, 16, true, Ink);
        Text("It could then view and control this PC without asking, whenever Fawntastiq is running, even while you are away. With trust both ways, neither PC has to approve the other.", 138, 88, 14, false, Muted);
        Text("If you don't, it still needs your approval each time. Files always need accepting. The shield beside it in your device list changes this later.", 232, 72, 14, false, Muted);
        var again = new FawnCheck { Text = "Don't ask again for this PC", Bounds = new Rectangle(22, 312, 380, 30), Font = Face(14), ForeColor = Ink, BackColor = BG };
        var later = ActionButton("Not now", () =>
        {
            if (again.Checked && book.Find(pc.Id) == pc) { pc.NoTrustPrompt = true; book.Save(); }
            window.Close();
        }, false, 184, 42);
        var trust = ActionButton("Trust back", () =>
        {
            window.Close();
            if (book.Find(pc.Id) != pc || pc.PublicKey != key || !CanTrust(pc)) return;
            pc.UnattendedPair = identity.Public + "." + key;
            book.Save();
            if (book.StorageError)
            {
                pc.UnattendedPair = "";
                FawnPrompt.Show(null, "Could not save trust settings.", "Device settings");
            }
            else OfferStartup();
            if (onHome) RenderDevices();
        }, true, 184, 42);
        later.Location = new Point(22, 354); trust.Location = new Point(218, 354);
        window.Controls.AddRange([again, later, trust]);
        // A stray Enter must never grant access.
        window.AcceptButton = later;
        window.FormClosed += (_, _) => { if (trustPrompt == window) trustPrompt = null; window.Dispose(); };
        window.Shown += (_, _) => later.Focus();
        window.PrepareDialog();
        trustPrompt = window;
        window.Show();
    }
}
