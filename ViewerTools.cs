using System.Drawing.Drawing2D;
using static Style;

sealed class Marks
{
    readonly List<(int mode, Point start, Point end)> strokes = new();
    Point? laser, start, last;
    public (int mode, Point end)? Preview;
    long deadline;
    public bool HasLaser => laser.HasValue;
    public void Add(int code, Point p)
    {
        if (code == 0) { strokes.Clear(); Preview = null; laser = start = last = null; deadline = 0; return; }
        if (code == 1) { laser = p; deadline = Environment.TickCount64 + 650; return; }
        if (code == 2) { start = last = p; return; }
        if (start == null || last == null) return;
        if (strokes.Count >= 2000) strokes.RemoveRange(0, 500);
        strokes.Add((code, code == 3 ? last.Value : start.Value, p));
        last = p;
    }
    public bool Expire()
    {
        if (laser == null || Environment.TickCount64 < deadline) return false;
        laser = null; return true;
    }
    public void Paint(Graphics g, Rectangle r)
    {
        if (r.IsEmpty) return;
        Point Map(Point p) => new(r.X + (int)((long)p.X * r.Width / 65535), r.Y + (int)((long)p.Y * r.Height / 65535));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(Color.FromArgb(255, 88, 65), 4) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var arrow = new Pen(pen.Color, 4) { EndCap = LineCap.ArrowAnchor };
        using var edge = new Pen(Color.FromArgb(150, 40, 16, 12), 6) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        void Stroke(int mode, Point from, Point to)
        {
            var a = Map(from); var b = Map(to);
            if (mode == 5)
            {
                var box = new Rectangle(Math.Min(a.X,b.X), Math.Min(a.Y,b.Y), Math.Max(1,Math.Abs(a.X-b.X)), Math.Max(1,Math.Abs(a.Y-b.Y)));
                g.DrawEllipse(edge, box); g.DrawEllipse(pen, box);
            }
            else { g.DrawLine(edge, a, b); g.DrawLine(mode == 4 ? arrow : pen, a, b); }
        }
        foreach (var line in strokes) Stroke(line.mode, line.start, line.end);
        if (Preview is { } preview && start is Point anchor) Stroke(preview.mode, anchor, preview.end);
        if (laser is Point pt)
        {
            var p = Map(pt);
            g.FillEllipse(Brushes.White, p.X - 9, p.Y - 9, 18, 18);
            g.FillEllipse(Brushes.OrangeRed, p.X - 7, p.Y - 7, 14, 14);
        }
    }
}

sealed class Annotation : Form
{
    readonly Marks marks = new();
    readonly System.Windows.Forms.Timer clock = new() { Interval = 100 };
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x080800A0; return cp; } }
    public Annotation(Rectangle bounds)
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
        BackColor = TransparencyKey = Color.Magenta; DoubleBuffered = true;
        StartPosition = FormStartPosition.Manual; Bounds = bounds;
        clock.Tick += (_, _) => { if (marks.Expire()) { clock.Stop(); Invalidate(); } };
    }
    public void Mark(int code, int x, int y)
    {
        marks.Add(code, new Point(x, y));
        clock.Enabled = marks.HasLaser;
        if (code == 0) Hide(); else if (!Visible) Show();
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e) => marks.Paint(e.Graphics, ClientRectangle);
    protected override void Dispose(bool disposing) { if (disposing) clock.Dispose(); base.Dispose(disposing); }
}

sealed class RemoteScreen : PictureBox
{
    bool concealed, blocked, searching;
    FawnView? fawn;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool Concealed { get => concealed; set { concealed = value; ShowFawn(); } }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool Blocked { get => blocked; set { blocked = value; ShowFawn(); } }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool Searching { get => searching; set { searching = value; ShowFawn(); } }
    // The fawn explains a picture that has stopped: above the words, or in a card over the frozen frame.
    void ShowFawn()
    {
        string state = concealed ? "paused" : blocked ? "locked" : searching ? "searching" : "";
        if (state == "" || !FawnView.Shown) { if (fawn != null) { fawn.Visible = false; } return; }
        if (fawn == null) { fawn = new FawnView(); Controls.Add(fawn); }
        bool card = !concealed && !blocked;
        fawn.BackColor = BG;
        fawn.Under = card ? g => PaintUnder(g, fawn) : null;
        int size = Math.Min((int)(150 * DeviceDpi / 96f), Math.Max(1, Height / 2 - (int)(44 * DeviceDpi / 96f)));
        fawn.Bounds = new Rectangle((Width - size) / 2, card ? (Height - size) / 2 : Height / 2 - size - (int)(34 * DeviceDpi / 96f), size, size);
        fawn.Visible = true; fawn.Rest(state);
    }
    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); ShowFawn(); }
    public readonly Marks Marks = new();
    public int Percent;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] internal Point Offset { get; set; }
    public Rectangle Content
    {
        get
        {
            if (Image == null || Width <= 0 || Height <= 0) return Rectangle.Empty;
            double ratio = Percent == 0 ? Math.Min((double)Width / Image.Width, (double)Height / Image.Height) : Percent / 100d;
            int w = Math.Max(1, (int)Math.Round(Image.Width * ratio)), h = Math.Max(1, (int)Math.Round(Image.Height * ratio));
            int dx = Math.Max(0, (w - Width + 1) / 2), dy = Math.Max(0, (h - Height + 1) / 2);
            Offset = new Point(Math.Clamp(Offset.X, -dx, dx), Math.Clamp(Offset.Y, -dy, dy));
            return new Rectangle((Width - w) / 2 + Offset.X, (Height - h) / 2 + Offset.Y, w, h);
        }
    }
    public bool Map(Point p, out Point normalized)
    {
        normalized = Point.Empty;
        var r = Content; if (!r.Contains(p)) return false;
        normalized = new Point((p.X - r.X) * 65535 / Math.Max(1, r.Width - 1), (p.Y - r.Y) * 65535 / Math.Max(1, r.Height - 1)); return true;
    }
    // Paints the part of the picture behind a control that floats over it.
    internal void PaintUnder(Graphics g, Control over)
    {
        g.Clear(Concealed || Blocked ? BG : BackColor);
        if (Concealed || Blocked || Image == null) return;
        var at = PointToClient(over.PointToScreen(Point.Empty));
        g.TranslateTransform(-at.X, -at.Y);
        g.InterpolationMode = InterpolationMode.Bilinear;
        g.DrawImage(Image, Content, 0, 0, Image.Width, Image.Height, GraphicsUnit.Pixel);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Concealed)
        {
            e.Graphics.Clear(BG);
            using var heading = Face(22 * DeviceDpi / 96f, true);
            TextRenderer.DrawText(e.Graphics, "Screen sharing paused", heading, ClientRectangle, Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        if (Blocked)
        {
            e.Graphics.Clear(BG);
            float scale = DeviceDpi / 96f;
            using var heading = Face(22 * scale, true);
            using var detail = Face(15 * scale);
            var half = new Rectangle(0, 0, Width, Height / 2);
            TextRenderer.DrawText(e.Graphics, "Their screen is locked", heading, half, Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.Bottom);
            half.Offset(0, Height / 2 + (int)(10 * scale));
            TextRenderer.DrawText(e.Graphics, "A lock screen or admin prompt is open. The picture returns when they close it.", detail, half, Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak);
            return;
        }
        if (Image == null) return;
        var r = Content;
        e.Graphics.InterpolationMode = InterpolationMode.Bilinear;
        e.Graphics.DrawImage(Image, r, 0, 0, Image.Width, Image.Height, GraphicsUnit.Pixel);
        Marks.Paint(e.Graphics, r);
    }
}

sealed partial class Viewer
{
    readonly SessionTools tools;
    readonly FawnMenu actions = new(254), zoomMenu = new(224), penMenu = new(294), keyboardMenu = new(248);
    IEnumerable<FawnMenu> ViewerMenus => [actions, zoomMenu, penMenu, keyboardMenu, qualityMenu, customize];
    bool MenuOpen => customize.Visible || qualityMenu.Visible || actions.Visible || zoomMenu.Visible || penMenu.Visible || keyboardMenu.Visible;
    KeyButton penButton = null!;
    readonly System.Windows.Forms.Timer motionClock = new() { Interval = 80 };
    int mark;
    bool localShortcuts, drawing;
    Point? pan;
    long lastMark, hideAt;
    KeyButton MenuButton(string name, string glyph, FawnMenu menu)
    {
        var button = (KeyButton)Home.ActionButton("", () => { }, false, 36, 36);
        button.Glyph = glyph; button.Flat = true;
        barTips.SetToolTip(button, name);
        button.AccessibleName = name;
        button.ContextMenuStrip = menu;
        ToggleMenu(button, menu, () =>
        {
            Send(5);
            tools.Reveal(SessionTools.Section.None);
            menu.Show(button, new Point(0, button.Height + 4));
        });
        menu.Opening += (_, e) => { if (privacy || paused) e.Cancel = true; };
        return button;
    }
    // A second click on the button puts its menu away. Windows has already closed the menu by the
    // time the button hears the press, so remember that and don't open it again.
    static void ToggleMenu(Control button, ToolStripDropDown menu, Action open)
    {
        long closed = long.MinValue / 2;
        bool shut = false;
        menu.Closed += (_, _) => closed = Environment.TickCount64;
        button.MouseDown += (_, _) => shut = Environment.TickCount64 - closed < 200;
        button.MouseUp += (_, _) => shut = false;
        button.Click += (_, _) => { if (shut) shut = false; else open(); };
    }
    void BuildActions(FlowLayoutPanel bar)
    {
        ToolStripMenuItem Row(FawnMenu menu, string title, Action action)
        {
            var item = new ToolStripMenuItem(title) { ForeColor = Ink, BackColor = Surface, Padding = new Padding(6, 6, 14, 6) };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }
        void Choice(FawnMenu menu, string text, int value, Action<int> choose)
        {
            var item = Row(menu, text, () => choose(value));
            menu.Opening += (_, _) =>
            {
                item.Checked = (menu == zoomMenu ? screen.Percent : mark) == value;
                item.ForeColor = item.Checked ? Apricot : Ink;
            };
        }
        for (int i = 0; i < 16; i++)
        {
            int index = i;
            var row = Row(actions, i == 0 ? "Main display" : $"Display {i + 1}", () => tools.ChooseDisplay(index));
            actions.Opening += (_, _) =>
            {
                row.Available = index < tools.DisplayCount;
                row.Checked = index == tools.SelectedDisplay;
            };
        }
        var oneDisplay = Row(actions, "The other PC can allow more displays", () => { });
        oneDisplay.Enabled = false;
        actions.Opening += (_, _) => oneDisplay.Available = tools.DisplayCount < 2;
        foreach (int n in new[] { 0, 50, 75, 100, 125, 150, 200, 300 })
            Choice(zoomMenu, n == 0 ? "Fit to window" : n == 100 ? "Original size (100%)" : n + "%", n, Zoom);
        Row(zoomMenu, "Custom zoom…", CustomZoom);
        string[] labels = ["No drawing", "Laser pointer", "Pen", "Arrow", "Ellipse"];
        int[] ids = [0, 1, 3, 4, 5];
        for (int i = 0; i < ids.Length; i++) Choice(penMenu, labels[i] + "     Ctrl + Shift + " + (i+1), ids[i], SelectMark);
        penMenu.Items.Add(new ToolStripSeparator());
        Row(penMenu, "Clear drawings     Ctrl + Shift + 0", ClearMarks);
        penMenu.Opening += (_, _) =>
        {
            foreach (ToolStripItem item in penMenu.Items) item.Enabled = tools.CanDraw || item == penMenu.Items[0];
        };
        var shortcuts = Row(keyboardMenu, "Keep shortcuts on this PC", () => { localShortcuts = !localShortcuts; Send(5); });
        var altTab = Row(keyboardMenu, "Send Alt + Tab", () => { if (control && keyboard && mark == 0) { Send(2, 18); Send(2, 9); Send(3, 9); Send(3, 18); } });
        Row(keyboardMenu, "Shortcut list    F1", () => ShortcutGuide.Show(this));
        keyboardMenu.Opening += (_, _) => { shortcuts.Checked = localShortcuts; altTab.Enabled = control && keyboard && mark == 0; };
        motionClock.Tick += (_, _) =>
        {
            if (screen.Marks.Expire()) screen.Invalidate();
            if (toolbarFolded) { bar.Visible = true; motionClock.Enabled = screen.Marks.HasLaser; return; }
            if (!full && !autoHide) { motionClock.Enabled = screen.Marks.HasLaser; return; }
            var p = PointToClient(Cursor.Position);
            if (PointsAtToolbar(p, bar)) hideAt = Environment.TickCount64 + 3000;
            bar.Visible = tools.ChatUnread || tools.FileUnread || tools.Expanded != SessionTools.Section.None || MenuOpen || Environment.TickCount64 < hideAt;
        };
        tools.ClearRequested += () =>
        {
            screen.Marks.Add(0, Point.Empty); screen.Invalidate();
            if (mark != 0) SelectMark(0);
        };
    }
    // The toolbar starts below the window's own title bar, so measure from there. Pointing at the
    // title bar or just under it brings a hidden toolbar back.
    internal bool PointsAtToolbar(Point p, Control bar) => p.X >= 0 && p.X < Width && p.Y >= 0 &&
        p.Y < DisplayRectangle.Top + (bar.Visible ? bar.Height : (int)Math.Round(8 * DeviceDpi / 96d));
    void Screenshot()
    {
        if (screen.Image == null) return;
        using var image = new Bitmap(screen.Image);
        using var dialog = new SaveFileDialog { Filter = "PNG image|*.png", FileName = $"Fawntastiq-{DateTime.Now:yyyyMMdd-HHmmss}.png", RestoreDirectory = true };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            try { image.Save(dialog.FileName, System.Drawing.Imaging.ImageFormat.Png); }
            catch { FawnPrompt.Show(this, "Could not save the image. Choose another location.", "Fawntastiq"); }
        }
    }
    void CustomZoom()
    {
        using var f = new FawnWindow { Text = "Fawntastiq   /   Custom zoom", ClientSize = new Size(374, 160),
            StartPosition = FormStartPosition.CenterParent, MinimizeBox = false };
        var value = new FawnText { Text = (screen.Percent == 0 ? 100 : screen.Percent).ToString(),
            AccessibleName = "Zoom percentage", MaxLength = 3, Font = Face(18), TextAlign = HorizontalAlignment.Center };
        Theme.Field(f,value,66,20,88,40);
        var help = new Label { Text = "Choose 25% to 400%. Drag with the middle mouse button to pan.",
            Bounds = new Rectangle(20,80,334,60), ForeColor = Muted, Font = Face(14) };
        void Step(int n) => value.Text = Math.Clamp((int.TryParse(value.Text,out var current) ? current : 100)+n,25,400).ToString();
        var less = Home.ActionButton("−", () => Step(-1),false,40,40);
        var more = Home.ActionButton("+", () => Step(1),false,40,40);
        var apply = Home.ActionButton("Apply %", () =>
        {
            if (!int.TryParse(value.Text,out var n) || n is < 25 or > 400)
            {
                help.Text = "Enter a percentage from 25 to 400."; help.ForeColor = Apricot;
                value.Focus(); value.SelectAll(); return;
            }
            Zoom(n); f.Close();
        },true,132,40);
        value.KeyDown += (_,e) => { if (e.KeyCode is Keys.Up or Keys.Down) { Step(e.KeyCode == Keys.Up ? 1 : -1); e.SuppressKeyPress = true; } };
        less.Location = new Point(20,20); more.Location = new Point(160,20); apply.Location = new Point(222,20);
        f.Controls.AddRange([less,more,apply,help]); f.AcceptButton = apply;
        f.PrepareDialog(); f.ShowDialog(this);
    }
    void Zoom(int n) { screen.Percent = n; screen.Offset = Point.Empty; screen.Invalidate(); }
    void ClearMarks() { drawing = false; screen.Marks.Add(0, Point.Empty); screen.Invalidate(); tools.Ink(0, 0, 0); }
    void SelectMark(int n)
    {
        screen.Marks.Preview = null; screen.Invalidate();
        Send(5); mark = n; drawing = false;
        screen.Cursor = n == 0 ? Cursors.Default : Cursors.Cross;
        Preferences();
        penButton.Selected = n != 0; penButton.Invalidate();
        barTips.SetToolTip(penButton, n == 0 ? "Annotate" : "Leave annotation mode (Esc)");
    }
    void DrawAt(int kind, Point p)
    {
        if (!screen.Map(p, out var point)) return;
        screen.Marks.Add(kind, point);
        if (kind == 1) motionClock.Start();
        screen.Invalidate(); tools.Ink(kind, point.X, point.Y);
    }
    void PointerDown(MouseEventArgs e)
    {
        // Dismiss with the first click without sending a click to a newly resized screen.
        if (tools.Expanded != SessionTools.Section.None)
        {
            tools.Reveal(SessionTools.Section.None);
            dismissClick = true;
            return;
        }
        if (e.Button == MouseButtons.Middle && screen.Percent != 0) { pan = e.Location; return; }
        if (mark != 0)
        {
            if (e.Button == MouseButtons.Right) { SelectMark(0); return; }
            if (e.Button == MouseButtons.Left && mark >= 3 && screen.Map(e.Location, out _)) { drawing = true; DrawAt(2, e.Location); }
            return;
        }
        if (control && Position(e)) Send(2, ButtonCode(e.Button));
    }
    void PointerMove(MouseEventArgs e)
    {
        if (pan is Point p)
        {
            screen.Offset = new Point(screen.Offset.X + e.X - p.X, screen.Offset.Y + e.Y - p.Y);
            pan = e.Location; screen.Invalidate(); return;
        }
        if (mark == 0) { Position(e); return; }
        if (drawing && mark is 4 or 5 && screen.Map(e.Location, out var end))
        {
            screen.Marks.Preview = (mark, end);
            screen.Invalidate();
        }
        if ((mark == 1 || drawing && mark == 3) && Environment.TickCount64 - lastMark >= 15)
        {
            lastMark = Environment.TickCount64; DrawAt(mark, e.Location);
        }
    }
    bool dismissClick;
    void PointerUp(MouseEventArgs e)
    {
        if (dismissClick) { dismissClick = false; return; }
        if (pan != null) { pan = null; return; }
        if (mark != 0) { if (drawing) { screen.Marks.Preview = null; screen.Invalidate(); DrawAt(mark, e.Location); } drawing = false; return; }
        Position(e); Send(3, ButtonCode(e.Button));
    }
}
