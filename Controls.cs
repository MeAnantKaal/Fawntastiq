using System.Diagnostics;
using System.Drawing.Drawing2D;

static class Style
{
    public static Color Hex(string s) => ColorTranslator.FromHtml("#" + s);
    public static bool Light;
    public const int Radius = 14;
    public static Color BG => Hex(Light ? "FFF9F0" : "261B1B");
    public static Color Surface => Hex(Light ? "F9E7D4" : "402C29");
    public static Color Ink => Hex(Light ? "48261D" : "FFF4E5");
    public static Color Muted => Hex(Light ? "795649" : "D7B9AB");
    public static Color Apricot => Hex(Light ? "AC411D" : "FFA572");
    public static Color Dark => Hex(Light ? "FFFFFF" : "401C12");
    public static Color Rule => Hex(Light ? "D5AE96" : "805B4E");
    public static Color Highlight => Hex(Light ? "FFDBC0" : "633827");
    // Keep the two Fredoka weights and their backing memory alive for the process.
    // Native edits and TextRenderer use GDI, while DrawString uses GDI+.
    static class Fredoka
    {
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern nint AddFontMemResourceEx(nint data, uint size, nint reserved, out uint count);
        static readonly System.Drawing.Text.PrivateFontCollection Fonts = new();
        internal static readonly FontFamily Regular = Load("Regular");
        internal static readonly FontFamily Strong = Load("SemiBold");
        static FontFamily Load(string weight)
        {
            using var stream = typeof(Style).Assembly.GetManifestResourceStream($"Fredoka-{weight}.ttf")!;
            var bytes = GC.AllocateArray<byte>(checked((int)stream.Length), pinned: true);
            stream.ReadExactly(bytes);
            Data.Add(bytes);
            var ptr = System.Runtime.InteropServices.Marshal.UnsafeAddrOfPinnedArrayElement(bytes, 0);
            if (AddFontMemResourceEx(ptr, (uint)bytes.Length, 0, out _) == 0)
                throw new InvalidOperationException("Could not load Fredoka " + weight);
            Fonts.AddMemoryFont(ptr, bytes.Length);
            return Fonts.Families.Single(f => f.Name == "FawntastiqFredoka" + (weight == "Regular" ? "" : weight));
        }
    }
    static readonly List<byte[]> Data = new();
    internal static string Typeface = "Fredoka";
    public static Font Face(float size, bool semibold = false, GraphicsUnit unit = GraphicsUnit.Pixel)
    {
        if (Typeface == "Fredoka")
            return new Font(semibold ? Fredoka.Strong : Fredoka.Regular, size, FontStyle.Regular, unit);
        string family = Typeface;
        if (semibold && family is "Segoe UI" or "Poppins" or "Bahnschrift")
            return new Font(family+" Semibold",size,FontStyle.Regular,unit);
        return new Font(family,size,semibold ? FontStyle.Bold : FontStyle.Regular,unit);
    }
    // Rounds a control's corners by painting what lies under them. A window region would leave jagged edges.
    public static void PaintCorners(Graphics g, Control control, RectangleF shape, float radius, Action<Graphics>? under)
    {
        // The path fills alternately, so adding the whole control leaves only what is outside the shape.
        using var corners = Rounded(shape, radius);
        corners.AddRectangle(new Rectangle(-1, -1, control.Width + 2, control.Height + 2));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (under == null)
        {
            using var plain = new SolidBrush(control.Parent?.BackColor ?? control.BackColor);
            g.FillPath(plain, corners); return;
        }
        using var picture = new Bitmap(control.Width, control.Height);
        using (var canvas = Graphics.FromImage(picture)) under(canvas);
        using var brush = new TextureBrush(picture) { WrapMode = WrapMode.Clamp };
        g.FillPath(brush, corners);
    }
    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath(); float d = radius * 2;
        p.AddArc(r.Left, r.Top, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90); p.CloseFigure();
        return p;
    }
}

sealed class KeyButton : Button
{
    public bool Primary, Selected, Flat, Accent;
    internal bool Unread;
    public string Glyph = "";
    // Lively buttons use the hover look: they grow a soft pill under the pointer.
    public bool Lively;
    // Two buttons side by side make one switch: 1 is the left half, 2 the right.
    public int Segment;
    public string Caption = "";
    // A small status light in the corner.
    public Color Mark;
    // The folded toolbar is a tab hanging from the top edge. This paints what shows beside its rounded end.
    internal Action<Graphics>? TabUnder;
    bool hover, pressed;
    float warmth;
    FrameTimer? transition;
    long lastFrame;
    void Hover(bool value)
    {
        hover = value;
        if (!SystemInformation.IsMenuAnimationEnabled) { warmth = value ? 1 : 0; Invalidate(); return; }
        if (transition == null)
        {
            transition = new();
            transition.Tick += () =>
            {
                // The fade lasts the same time at any refresh rate.
                long now = Stopwatch.GetTimestamp();
                float step = (float)(Stopwatch.GetElapsedTime(lastFrame, now).TotalMilliseconds / 120);
                lastFrame = now;
                warmth = Math.Clamp(warmth + (hover ? step : -step),0,1);
                if (warmth == (hover ? 1 : 0)) transition.Stop();
                Invalidate(); Update();
            };
        }
        if (!transition.Enabled) { lastFrame = Stopwatch.GetTimestamp(); transition.Start(); }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) transition?.Dispose();
        base.Dispose(disposing);
    }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
    protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); pressed = false; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; base.OnMouseUp(e); Invalidate(); }
    public KeyButton()
    {
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand; DoubleBuffered = true; BackColor = Style.BG;
        UseVisualStyleBackColor = false;
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Hover(true); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Hover(false); }
    // Lets tests draw the hover look without a pointer.
    internal void Pose(float warm) { warmth = warm; Invalidate(); }
    static Color Blend(Color a, Color b, float t) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    void PaintLively(Graphics g, float s)
    {
        float warm = Enabled ? warmth : 0;
        // A soft pill grows in behind the icon.
        Color back = Primary ? Blend(Style.Apricot, Style.Light ? Color.Black : Color.White, warm * .12f)
            : Selected ? Style.Highlight : Blend(Flat ? BackColor : Style.Surface, Style.Highlight, warm);
        float inset = pressed && hover ? 3 * s : Primary || Selected || !Flat ? 1 : 1 + 4 * s * (1 - warm) * (1 - warm);
        var pill = new RectangleF(inset, inset, Width - 2 * inset, Height - 2 * inset);
        using (var brush = new SolidBrush(back))
        using (var path = Style.Rounded(pill, Math.Min(pill.Height / 2, Style.Radius * s)))
        {
            g.FillPath(brush, path);
            if (Focused && ShowFocusCues) { using var edge = new Pen(Primary ? Style.Ink : Style.Apricot, 1.2f * s); g.DrawPath(edge, path); }
        }
        Color ink = !Enabled ? Style.Rule : Primary ? Style.Dark : Selected || Accent ? Style.Apricot : Blend(Style.Muted, Style.Apricot, warm);
        var state = g.Save();
        float size = s * (1 + .08f * warm) * (pressed && hover ? .9f : 1) * Math.Min(1, Height / (32 * s) + .1f);
        g.TranslateTransform(Width / 2f, Height / 2f); g.ScaleTransform(size, size);
        Icons.Draw(g, Glyph, ink);
        g.Restore(state);
        if (!Mark.IsEmpty) Light(g, s, Mark, Height - 10.5f * s);
        if (!Unread) return;
        using var ring = new SolidBrush(BackColor);
        using var dot = new SolidBrush(Style.Apricot);
        g.FillEllipse(ring, Width - 11.5f * s, .5f * s, 11 * s, 11 * s);
        g.FillEllipse(dot, Width - 10 * s, 2 * s, 8 * s, 8 * s);
    }
    void Light(Graphics g, float s, Color color, float y)
    {
        using var ring = new SolidBrush(BackColor);
        using var light = new SolidBrush(color);
        g.FillEllipse(ring, Width - 10.5f * s, y, 10 * s, 10 * s);
        g.FillEllipse(light, Width - 9 * s, y + 1.5f * s, 7 * s, 7 * s);
    }
    void PaintSegment(Graphics g, float s)
    {
        float warm = Enabled ? warmth : 0;
        // The track runs past the inner edge, so the two halves join into one pill.
        var track = Segment == 1 ? new RectangleF(0, 0, Width + Height, Height - 1) : new RectangleF(-Height, 0, Width + Height - 1, Height - 1);
        using (var path = Style.Rounded(track, (Height - 1) / 2f))
        using (var brush = new SolidBrush(Style.Surface)) g.FillPath(brush, path);
        float inset = pressed && hover ? 4 * s : 3 * s;
        var pill = new RectangleF(inset, inset, Width - 2 * inset, Height - 1 - 2 * inset);
        using (var path = Style.Rounded(pill, pill.Height / 2))
        {
            if (Selected || warm > 0)
            {
                using var brush = new SolidBrush(Selected ? (Enabled ? Style.Apricot : Style.Rule) : Blend(Style.Surface, Style.Highlight, warm));
                g.FillPath(brush, path);
            }
            if (Focused && ShowFocusCues) { using var edge = new Pen(Selected ? Style.Ink : Style.Apricot, 1.2f * s); g.DrawPath(edge, path); }
        }
        Color ink = Selected ? Style.Dark : !Enabled ? Style.Rule : Blend(Style.Muted, Style.Apricot, warm);
        int words = Caption == "" ? 0 : TextRenderer.MeasureText(g, Caption, Font, Size, TextFormatFlags.NoPadding).Width;
        float left = (Width - (words == 0 ? 0 : words + 6 * s) - 18 * s) / 2;
        var state = g.Save();
        g.TranslateTransform(left + 9 * s, (Height - 1) / 2f); g.ScaleTransform(.85f * s, .85f * s);
        Icons.Draw(g, Glyph, ink);
        g.Restore(state);
        if (words > 0)
            TextRenderer.DrawText(g, Caption, Font, new Rectangle((int)(left + 24 * s), 0, words + (int)(4 * s), Height - 1), ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        PaintKey(e);
        if (TabUnder == null) return;
        e.Graphics.ResetTransform();
        // The shape starts above the button, so only the bottom corners are rounded.
        Style.PaintCorners(e.Graphics, this, new RectangleF(0, -Height, Width, 2 * Height), 12 * DeviceDpi / 96f, TabUnder);
    }
    void PaintKey(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = DeviceDpi / 96f;
        g.Clear(BackColor);
        if (Segment != 0) { PaintSegment(g, s); return; }
        if (Lively && Text == "") { PaintLively(g, s); return; }
        Color bg = Primary ? Style.Apricot : Selected ? Style.Highlight : Flat ? BackColor : Style.Surface;
        if (warmth > 0 && Enabled)
        {
            int tone = Style.Light ? 0 : 255;
            int Mix(int c) => (int)(c+(tone-c)*warmth*.10f);
            bg = Color.FromArgb(Mix(bg.R),Mix(bg.G),Mix(bg.B));
        }
        Color fg = Primary ? Style.Dark : Selected || Accent ? Style.Apricot : Flat ? Style.Muted : Style.Ink;
        if (!Enabled) { bg = Style.Surface; fg = Style.Muted; }
        using var brush = new SolidBrush(bg);
        float inset = pressed && hover ? 2*s : 0;
        using var path = Style.Rounded(new RectangleF(1+inset, 1+inset, Width - 2-2*inset, Height - 2-2*inset), Math.Min((Height-2-2*inset)/2, Style.Radius*s));
        g.FillPath(brush, path);
        if (Selected && !Flat || !Primary && Focused && ShowFocusCues) { using var edge = new Pen(Style.Apricot, 1.2f * s); g.DrawPath(edge, path); }
        if (Primary && Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle,-10,-6),fg,bg);
        if (Unread)
        {
            using var dot = new SolidBrush(Style.Apricot);
            g.FillEllipse(dot, Width - 10*s, 2*s, 8*s, 8*s);
        }
        int gap = Glyph == "" ? 0 : (int)(28 * s);
        var textRect = new Rectangle(gap, 0, Width - gap, Height);
        if (Glyph is "arrow" or "down") textRect.X = 0;
        var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
        if (Glyph == "down") flags |= TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        TextRenderer.DrawText(g, Text, Font, textRect, fg, flags);
        if (Glyph == "") return;
        float tw = TextRenderer.MeasureText(Text, Font).Width;
        float x = Glyph is "arrow" or "down" ? Width / 2f + tw / 2 + 3 * s : Width / 2f - tw / 2 - 11 * s;
        if (Glyph == "down") x = Width - 16*s;
        if (Text == "") x = Width / 2f;
        g.TranslateTransform(x, Height / 2f); g.ScaleTransform(s, s);
        Icons.Draw(g, Glyph == "sidebar" && Selected ? "sidebar-close" : Glyph, fg);
    }
}




sealed class FawnCheck : CheckBox
{
    public FawnCheck()
    {
        DoubleBuffered = true; Cursor = Cursors.Hand;
        UseVisualStyleBackColor = false;
    }
    // A 16 x 16 box at the origin, shared with checkbox items in menus.
    internal static void DrawBox(Graphics g, bool ticked, bool enabled)
    {
        using var box = Style.Rounded(new RectangleF(0,0,16,16),5);
        using var edge = new Pen(enabled ? Style.Muted : Style.Rule,1.5f);
        if (ticked)
        {
            using var fill = new SolidBrush(enabled ? Style.Apricot : Style.Muted);
            g.FillPath(fill,box);
            using var tick = new Pen(Style.Dark,2) { LineJoin=LineJoin.Round };
            g.DrawLines(tick,new Point[]{new(3,8),new(7,12),new(13,5)});
        }
        else g.DrawPath(edge,box);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = DeviceDpi / 96f;
        var state = g.Save();
        g.TranslateTransform(2*s, Height/2f-8*s); g.ScaleTransform(s,s);
        DrawBox(g, Checked, Enabled);
        g.Restore(state);
        int x = (int)(26*s);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(x,0,Width-x,Height),
            Enabled ? Style.Ink : Style.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g,ClientRectangle,Style.Ink,BackColor);
    }
}

sealed class CanvasPanel : Panel
{
    public CanvasPanel() { DoubleBuffered = true; }
}

class FawnWindow : Form
{
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    static readonly Lazy<Icon?> Mark = new(() => Icon.ExtractAssociatedIcon(Application.ExecutablePath));
    readonly List<KeyButton> captionButtons = new();
    KeyButton? maximize;
    bool fullScreen;
    int Edge => MaximizeBox && WindowState == FormWindowState.Normal && !fullScreen ? Math.Max(4, DeviceDpi / 20) : 0;
    public FawnWindow()
    {
        Font = Style.Face(15);
        Icon = Mark.Value;
        FormBorderStyle = FormBorderStyle.None;
        MaximizeBox = false;
        BackColor = Style.BG;
        ForeColor = Style.Ink;
        DoubleBuffered = true;
        ResizeRedraw = true;
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ThemeFrame();
    }
    internal void ThemeFrame()
    {
        if (!IsHandleCreated) return;
        void Set(int attribute, int value) => DwmSetWindowAttribute(Handle, attribute, ref value, sizeof(int));
        Set(20, Style.Light ? 0 : 1); // Immersive dark mode
        Set(33, fullScreen ? 1 : 2); // Rounded window corners
        Set(34, ColorTranslator.ToWin32(Style.Rule));
        Set(35, ColorTranslator.ToWin32(Style.BG));
        Set(36, ColorTranslator.ToWin32(Style.Ink));
    }
    const int Header = 38;
    protected int CaptionHeight => (int)Math.Round(Header * DeviceDpi / 96d);
    // For dialogs laid out in logical pixels, reserve the header before DPI scaling.
    internal void PrepareDialog()
    {
        SuspendLayout();
        AutoScaleMode = AutoScaleMode.None;
        int Px(int n) => (int)Math.Round(n*DeviceDpi/96d);
        foreach (Control child in Controls)
        {
            var bounds = child.Bounds;
            if (child.Font.Unit == GraphicsUnit.Pixel)
                child.Font = new Font(child.Font.FontFamily,child.Font.Size*DeviceDpi/96f,child.Font.Style,GraphicsUnit.Pixel);
            child.SetBounds(Px(bounds.X),Px(bounds.Y+Header),Px(bounds.Width),Px(bounds.Height));
        }
        ClientSize = new Size(Px(ClientSize.Width),Px(ClientSize.Height+Header));
        ResumeLayout();
    }
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            if (MinimizeBox) cp.Style |= 0x20000; // WS_MINIMIZEBOX for taskbar restore
            return cp;
        }
    }
    protected void FullScreenFrame(bool hide)
    {
        fullScreen = hide;
        foreach (var button in captionButtons) button.Visible = !hide;
        LayoutFrame();
        ThemeFrame();
        Invalidate();
    }
    void LayoutFrame()
    {
        if (captionButtons == null || captionButtons.Count == 0) return;
        var edge = Edge;
        Padding = fullScreen ? Padding.Empty : new Padding(edge, CaptionHeight, edge, edge);
        int w = (int)Math.Round(42 * DeviceDpi / 96d);
        for (int i = 0; i < captionButtons.Count; i++)
            captionButtons[i].SetBounds(ClientSize.Width - w*(i+1) - Math.Max(edge,4), Math.Max(edge,2), w, CaptionHeight - Math.Max(edge,2) - 2);
        if (maximize != null)
        {
            bool restore = WindowState == FormWindowState.Maximized;
            maximize.Glyph = restore ? "restore" : "maximize";
            maximize.AccessibleName = restore ? "Restore" : "Maximize";
            maximize.Invalidate();
        }
    }
    protected virtual void CloseByUser() => Close();
    void ToggleSize()
    {
        if (WindowState == FormWindowState.Maximized) WindowState = FormWindowState.Normal;
        else
        {
            var screen = Screen.FromControl(this);
            var area = screen.WorkingArea;
            area.Offset(-screen.Bounds.Left, -screen.Bounds.Top);
            MaximizedBounds = area;
            WindowState = FormWindowState.Maximized;
        }
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutFrame(); }
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
    protected override void OnLoad(EventArgs e)
    {
        KeyButton CaptionButton(string name, string glyph, Action action)
        {
            var button = new KeyButton { AccessibleName = name, Glyph = glyph, Flat = true, TabStop = false };
            button.Click += (_, _) => action();
            captionButtons.Add(button);
            Controls.Add(button);
            return button;
        }
        var close = CaptionButton("Close", "close", CloseByUser);
        if (Modal && CancelButton == null) CancelButton = close;
        if (MaximizeBox) maximize = CaptionButton("Maximize", "maximize", ToggleSize);
        if (MinimizeBox) CaptionButton("Minimize", "minimize", () => WindowState = FormWindowState.Minimized);
        LayoutFrame();
        base.OnLoad(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (fullScreen) return;
        var g = e.Graphics;
        float scale = DeviceDpi / 96f;
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(scale, scale);
        if (FawnView.Shown) Fawn.Draw(g, 12, 6, 26);
        g.Restore(state);
        using var font = Style.Face(15 * scale, true);
        TextRenderer.DrawText(g, Text, font, new Rectangle((int)(42*scale), 0, Math.Max(0, ClientSize.Width - (int)((52+42*captionButtons.Count)*scale)), CaptionHeight),
            Style.Ink, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        using var line = new Pen(Style.Surface);
        g.DrawLine(line, 0, CaptionHeight-1, Width, CaptionHeight-1);
    }
    protected override void WndProc(ref Message m)
    {
        if (!fullScreen && MaximizeBox && m.Msg == 0xA3 && m.WParam == 2) { ToggleSize(); return; }
        base.WndProc(ref m);
        if (!fullScreen && m.Msg == 0x84 && m.Result == 1) // WM_NCHITTEST, HTCLIENT
        {
            var point = PointToClient(new Point(unchecked((int)m.LParam)));
            if (Edge > 0)
            {
                int col = point.X < Edge ? -1 : point.X >= ClientSize.Width-Edge ? 1 : 0;
                int row = point.Y < Edge ? -1 : point.Y >= ClientSize.Height-Edge ? 1 : 0;
                // HTLEFT through HTBOTTOMRIGHT for the resizable desktop and licenses.
                if (row != 0 || col != 0)
                {
                    m.Result = row < 0 ? (col == 0 ? 12 : col < 0 ? 13 : 14)
                        : row > 0 ? (col == 0 ? 15 : col < 0 ? 16 : 17) : col < 0 ? 10 : 11;
                    return;
                }
            }
            if (point.Y < CaptionHeight && GetChildAtPoint(point) == null) m.Result = 2; // HTCAPTION
        }
    }
}
