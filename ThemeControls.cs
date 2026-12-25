using System.Drawing.Drawing2D;
using static Style;

static class Theme
{
    const TextFormatFlags TipFlags = TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak;
    static Font TipFont(Control? c) => Face(14 * (c?.DeviceDpi ?? 96) / 96f);
    internal static Size TipSize(Control c, string text)
    {
        using var font = TipFont(c);
        int maxWidth = Math.Min(480 * c.DeviceDpi / 96, (c.FindForm()?.ClientSize.Width ?? 512) - 48);
        var size = TextRenderer.MeasureText(text, font, new Size(Math.Max(100, maxWidth), int.MaxValue), TipFlags);
        return size + new Size(24, 14);
    }
    public static ToolTip Tips(Func<string>? currentText = null)
    {
        var tip = new ToolTip { OwnerDraw = true, BackColor = Surface, ForeColor = Ink, UseAnimation = false, UseFading = false };
        tip.Popup += (_, e) =>
        {
            if (e.AssociatedControl is not Control c) return;
            string text = currentText?.Invoke() ?? tip.GetToolTip(c) ?? "";
            e.ToolTipSize = text.Length == 0 ? e.ToolTipSize + new Size(24,14) : TipSize(c,text);
        };
        tip.Draw += (_, e) =>
        {
            using var bg = new SolidBrush(Surface);
            using var edge = new Pen(Rule);
            e.Graphics.FillRectangle(bg, e.Bounds);
            e.Graphics.DrawRectangle(edge, 0, 0, e.Bounds.Width-1, e.Bounds.Height-1);
            using var font = TipFont(e.AssociatedControl);
            TextRenderer.DrawText(e.Graphics, e.ToolTipText, font, Rectangle.Inflate(e.Bounds,-7,-4), Ink,
                TextFormatFlags.VerticalCenter | TipFlags);
        };
        return tip;
    }

    // Fields stay direct children so native editing, tab order and accessibility remain intact.
    public static void Field(Control parent, Control input, int x, int y, int width, int height, int right = 12)
    {
        input.BackColor = Surface;
        input.ForeColor = Ink;
        if (input is TextBox text) text.BorderStyle = BorderStyle.None;
        if (input is FawnText { Multiline:true } or FawnList)
        {
            var scroll = new FawnScroll(input) { BackColor=Surface, Bounds=new Rectangle(x+width-18,y+9,14,height-18) };
            parent.Controls.Add(scroll);
            right = 20;
        }
        int inset = input is TextBox { Multiline:false } ? (height-input.PreferredSize.Height)/2 : 8;
        input.SetBounds(x+12, y+inset, width-12-right, height-2*inset);
        parent.Controls.Add(input);
        RectangleF Bounds()
        {
            float s = parent.DeviceDpi/96f;
            return new RectangleF(input.Left-12*s, input.Top-inset*s, width*s, height*s);
        }
        parent.Paint += (_, e) =>
        {
            var g = e.Graphics;
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var shape = Rounded(Bounds(), Radius*parent.DeviceDpi/96f);
            using var fill = new SolidBrush(Surface);
            using var border = new Pen(input.Focused ? Apricot : Rule, parent.DeviceDpi/96f);
            g.FillPath(fill,shape);
            g.DrawPath(border,shape);
            g.Restore(state);
        };
        parent.MouseDown += (_, e) => { if (Bounds().Contains(e.Location)) input.Focus(); };
        input.Enter += (_, _) => parent.Invalidate();
        input.Leave += (_, _) => parent.Invalidate();
    }
}

sealed class FawnMenu : ContextMenuStrip
{
    // Tag a menu item with this to draw it as a checkbox.
    public static readonly object Box = new Marker();
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    sealed class Marker;
    public FawnMenu(int width = 224)
    {
        Configure(this, width);
    }
    public static void Configure(ToolStripDropDown menu, int width)
    {
        menu.Renderer = new MenuRenderer();
        menu.BackColor = Surface;
        menu.ForeColor = Ink;
        if (menu is ToolStripDropDownMenu dropdown)
        {
            dropdown.ShowImageMargin = false;
            dropdown.ShowCheckMargin = false;
        }
        // Windows rounds the menu window smoothly. A region is only for systems that can't.
        bool rounded = false;
        menu.HandleCreated += (_, _) =>
        {
            int round = 2, edge = ColorTranslator.ToWin32(Rule);
            rounded = DwmSetWindowAttribute(menu.Handle, 33, ref round, sizeof(int)) == 0;
            if (rounded) DwmSetWindowAttribute(menu.Handle, 34, ref edge, sizeof(int));
        };
        menu.Opening += (_, _) =>
        {
            int edge = ColorTranslator.ToWin32(Rule);
            if (rounded) DwmSetWindowAttribute(menu.Handle, 34, ref edge, sizeof(int));
        };
        void Round()
        {
            if (rounded) { menu.Region = null; return; }
            if (menu.Width < 32 || menu.Height < 32) return;
            float radius = Math.Min(Radius*menu.DeviceDpi/96f, Math.Min(menu.Width,menu.Height)/2f);
            using var shape = Rounded(new RectangleF(0,0,menu.Width,menu.Height), radius);
            menu.Region = new Region(shape);
        }
        menu.SizeChanged += (_, _) => Round();
        menu.Opening += (_, _) =>
        {
            int Px(int n) => (int)Math.Round(n*menu.DeviceDpi/96d);
            menu.SuspendLayout();
            menu.MinimumSize = new Size(Px(width),0);
            menu.Padding = new Padding(0,Px(5),0,Px(5));
            menu.BackColor = Surface; menu.ForeColor = Ink;
            if (menu.Font.Unit != GraphicsUnit.Pixel || menu.Font.Size != Px(14)) menu.Font = Face(Px(14),true);
            foreach (ToolStripItem item in menu.Items)
            {
                if (item is ToolStripSeparator) continue;
                item.AutoSize = false;
                item.Padding = Padding.Empty;
                item.Size = new Size(Px(width),Px(36));
            }
            menu.ResumeLayout(true);
            Round();
        };
    }
    sealed class MenuRenderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(Surface);
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            // A region marks the older way of rounding, which needs its own outline.
            if (e.ToolStrip.Region == null) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var outline = Rounded(new RectangleF(1,1,e.ToolStrip.Width-2,e.ToolStrip.Height-2), Radius*g.DpiX/96f);
            using var pen = new Pen(Rule);
            g.DrawPath(pen,outline);
        }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Rule);
            int y = e.Item.Height/2;
            e.Graphics.DrawLine(pen,14,y,e.ToolStrip!.Width-14,y);
        }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected && (e.Item is not ToolStripMenuItem { Checked:true } || e.Item.Tag == Box)) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var shape = Rounded(new RectangleF(5,2,Math.Min(e.Item.Width,e.ToolStrip!.Width)-12,e.Item.Height-4),10*g.DpiX/96f);
            using var brush = new SolidBrush(Highlight);
            g.FillPath(brush,shape);
        }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Apricot;
            base.OnRenderArrow(e);
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            bool active = e.Item is ToolStripMenuItem { Checked:true };
            bool nested = e.Item is ToolStripMenuItem { HasDropDownItems:true };
            int margin = (int)(15*e.Graphics.DpiX/96f);
            var rect = new Rectangle(margin,0,Math.Min(e.Item.Width,e.ToolStrip!.Width)-(nested ? 3 : 2)*margin,e.Item.Height);
            if (e.Item.Tag == Box)
            {
                var g = e.Graphics;
                float s = g.DpiX/96f;
                var saved = g.Save();
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TranslateTransform(margin, e.Item.Height/2f-8*s); g.ScaleTransform(s,s);
                FawnCheck.DrawBox(g, active, e.Item.Enabled);
                g.Restore(saved);
                rect.X += (int)(26*s); rect.Width -= (int)(26*s);
                TextRenderer.DrawText(g, e.Item.Text, e.TextFont, rect, e.Item.Enabled ? Ink : Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                return;
            }
            TextRenderer.DrawText(e.Graphics,(active ? "✓  " : "") + e.Item.Text, e.TextFont,rect,
                !e.Item.Enabled ? Muted : active || e.Item.Selected ? Apricot : Ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}

class FawnText : TextBox
{
    internal FawnScroll? ScrollThumb;
    readonly FawnMenu edit = new(172);
    public FawnText()
    {
        BorderStyle = BorderStyle.None;
        BackColor = Surface; ForeColor = Ink;
        ContextMenuStrip = edit;
        ToolStripItem Command(string name, Action run)
        {
            var item = new ToolStripMenuItem(name);
            item.Click += (_, _) => run();
            edit.Items.Add(item);
            return item;
        }
        var undo = Command("Undo", Undo);
        var cut = Command("Cut", Cut);
        var copy = Command("Copy", Copy);
        var paste = Command("Paste", Paste);
        var delete = Command("Delete", () => SelectedText = "");
        var all = Command("Select all", SelectAll);
        edit.Opening += (_, _) =>
        {
            undo.Visible = cut.Visible = paste.Visible = delete.Visible = !ReadOnly;
            undo.Enabled = CanUndo;
            cut.Enabled = copy.Enabled = delete.Enabled = SelectionLength > 0;
            all.Enabled = TextLength > 0;
        };
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x20A && ScrollThumb != null) { ScrollThumb.Wheel((short)(m.WParam >> 16)); return; }
        base.WndProc(ref m);
        if (m.Msg is 0xF or 0x115 or 0x100 or 0xB6) ScrollThumb?.Invalidate();
        if (m.Msg is not (0xF or 0x317 or 0x318) || PlaceholderText.Length == 0 || TextLength != 0 || !IsHandleCreated) return;
        using var g = m.Msg == 0xF ? CreateGraphics() : Graphics.FromHdc(m.WParam);
        using var background = new SolidBrush(BackColor);
        g.FillRectangle(background, ClientRectangle);
        TextRenderer.DrawText(g,PlaceholderText,Font,ClientRectangle,Muted,TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) edit.Dispose();
        base.Dispose(disposing);
    }
}

sealed class FawnList : ListBox
{
    internal FawnScroll? ScrollThumb;
    protected override CreateParams CreateParams
    {
        get { var cp=base.CreateParams; cp.Style &= ~0x300000; return cp; }
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x20A && ScrollThumb != null) { ScrollThumb.Wheel((short)(m.WParam >> 16)); return; }
        base.WndProc(ref m);
        if (m.Msg is 0xF or 0x115 or 0x100 or 0x197) ScrollThumb?.Invalidate();
    }
    public FawnList()
    {
        BorderStyle = BorderStyle.None;
        IntegralHeight = false;
        DrawMode = DrawMode.OwnerDrawFixed;
        BackColor = Surface; ForeColor = Ink;
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ItemHeight = Math.Max(Font.Height+6, 28*DeviceDpi/96);
    }
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count) return;
        var g = e.Graphics;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using var bg = new SolidBrush(Surface);
        g.FillRectangle(bg,e.Bounds);
        if (selected)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var shape = Rounded(Rectangle.Inflate(e.Bounds,-1,-1),e.Bounds.Height/3f);
            using var fill = new SolidBrush(Highlight);
            g.FillPath(fill,shape);
        }
        TextRenderer.DrawText(g,GetItemText(Items[e.Index]),Font,Rectangle.Inflate(e.Bounds,-8,0),
            selected ? Apricot : Ink,TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }
}

sealed class FawnProgress : Control
{
    int percent;
    [System.ComponentModel.DefaultValue(0)]
    public int Value { get => percent; set { percent = Math.Clamp(value,0,100); Invalidate(); } }
    public FawnProgress() { DoubleBuffered = true; AccessibleRole = AccessibleRole.ProgressBar; TabStop = false; }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var track = Rounded(ClientRectangle, Height/2f);
        using var background = new SolidBrush(Surface);
        using var progress = new SolidBrush(Apricot);
        g.FillPath(background,track);
        g.SetClip(track);
        g.FillRectangle(progress,0,0,Width*percent/100,Height);
    }
}

static class FawnPrompt
{
    public static DialogResult Show(Form? owner, string message, string title = "Fawntastiq",
        MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None,
        MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1)
    {
        using var dialog = new FawnWindow { Text = title, MinimizeBox = false, ShowInTaskbar = owner == null,
            StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent };
        bool question = buttons == MessageBoxButtons.YesNo;
        using var font = Face(15);
        int height = Math.Max(48, TextRenderer.MeasureText(message,font,new Size(390,0),TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + 12);
        bool scroll = height > 230 || message.Contains('\n');
        if (scroll) height = 232;
        dialog.ClientSize = new Size(448, height+108);
        if (scroll) Theme.Field(dialog,new FawnText { ReadOnly=true, Multiline=true, Text=message.ReplaceLineEndings(), Font=font, TabStop=false },24,20,400,height);
        else dialog.Controls.Add(new Label { Font=font, Text=message, UseMnemonic=false, TextAlign=ContentAlignment.MiddleLeft,
            Bounds=new Rectangle(24,20,400,height) });
        Button Option(string text,DialogResult result,int x,bool primary)
        {
            var b = Home.ActionButton(text,() => dialog.DialogResult = result,primary,108,42);
            b.Location = new Point(x,height+44);
            dialog.Controls.Add(b);
            return b;
        }
        var accept = Option(question ? "Yes" : "OK",question ? DialogResult.Yes : DialogResult.OK,316,true);
        var cancel = buttons == MessageBoxButtons.OK ? accept : Option(question ? "No" : "Cancel",question ? DialogResult.No : DialogResult.Cancel,196,false);
        dialog.CancelButton = cancel;
        dialog.AcceptButton = defaultButton == MessageBoxDefaultButton.Button2 ? cancel : accept;
        dialog.Shown += (_, _) => ((Button)dialog.AcceptButton).Focus();
        dialog.PrepareDialog();
        return dialog.ShowDialog(owner);
    }
}

// Scroll the underlying native editor/list so selection and keyboard navigation stay intact.
sealed class FawnScroll : Control
{
    readonly Control target;
    int? grab;
    int wheel;
    bool hover;
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern nint SendMessageW(nint hwnd,int message,nint wParam,nint lParam);

    public FawnScroll(Control target)
    {
        this.target = target;
        TabStop = false;
        SetStyle(ControlStyles.Selectable,false);
        DoubleBuffered = true;
        ResizeRedraw = true;
        AccessibleRole = AccessibleRole.ScrollBar;
        AccessibleName = (target.AccessibleName ?? "Content") + " scroll";
        target.SizeChanged += (_,_) => Invalidate();
        target.VisibleChanged += (_,_) => Invalidate();
        target.TextChanged += (_,_) => Invalidate();
        target.FontChanged += (_,_) => Invalidate();
        if (target is FawnText text) text.ScrollThumb = this;
        if (target is FawnList list) list.ScrollThumb = this;
        if (target is FawnScrollPanel panel) panel.ScrollThumb = this;
    }
    int Lines(int message) => (int)SendMessageW(target.Handle,message,0,0);
    internal (int Top,int Page,int Max) Range()
    {
        if (!target.IsHandleCreated || target.IsDisposed || !target.Visible) return (0,1,0);
        int page = target.ClientSize.Height;
        int count,top;
        switch (target)
        {
            case TextBox text:
                count = Lines(0xBA); // EM_GETLINECOUNT includes wrapped lines
                top = Lines(0xCE);   // EM_GETFIRSTVISIBLELINE
                page /= Math.Max(1,text.Font.Height);
                break;
            case ListBox list:
                count = list.Items.Count; top = list.TopIndex;
                page /= Math.Max(1,list.ItemHeight);
                break;
            case FawnScrollPanel panel:
                count = panel.Content.Height; top = -panel.Content.Top;
                break;
            default: return (0,1,0);
        }
        page = Math.Max(1,page);
        int max = Math.Max(0,count-page);
        return (Math.Clamp(top,0,max),page,max);
    }
    internal void ScrollTo(int value)
    {
        var (top,_,max) = Range();
        int next = Math.Clamp(value,0,max);
        if (next == top) return;
        if (target is TextBox) SendMessageW(target.Handle,0xB6,0,next-top); // EM_LINESCROLL
        else if (target is ListBox list) list.TopIndex = next;
        else if (target is FawnScrollPanel panel) panel.Content.Top = -next;
        Invalidate();
    }
    internal void Wheel(int delta)
    {
        wheel += delta;
        int steps = wheel / 120;
        wheel %= 120;
        var (top,page,_) = Range();
        int lines = SystemInformation.MouseWheelScrollLines;
        int amount = lines < 0 ? page : lines * (target is Panel ? DeviceDpi/4 : 1);
        ScrollTo(top-steps*amount);
    }
    (int Y,int Length) Thumb()
    {
        var (top,page,max) = Range();
        if (max == 0 || Height < 4) return (0,0);
        int length = Math.Clamp((int)(Height*(double)page/(max+page)),Math.Min(Height/2,DeviceDpi/4),Height-1);
        return ((int)Math.Round((Height-length)*(double)top/max),length);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var (y,h) = Thumb();
        if (h == 0) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float w = Math.Min(Width-1,(hover || grab!=null ? 7 : 5)*DeviceDpi/96f);
        using var shape = Rounded(new RectangleF((Width-w)/2,y,w,h),Math.Min(w,h)/2);
        using var brush = new SolidBrush(hover || grab!=null ? Apricot : Rule);
        g.FillPath(brush,shape);
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        var (y,h) = Thumb();
        if (h == 0 || e.Button != MouseButtons.Left) return;
        if (e.Y >= y && e.Y < y+h) { grab=e.Y-y; Capture=true; }
        else { var (top,page,_) = Range(); ScrollTo(top+(e.Y<y ? -page : page)); }
        Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (grab is int offset)
            ScrollTo((int)Math.Round((e.Y-offset)*(double)Range().Max/Math.Max(1,Height-Thumb().Length)));
    }
    protected override void OnMouseWheel(MouseEventArgs e) => Wheel(e.Delta);
    protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) { grab=null; Invalidate(); } }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover=true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover=false; Invalidate(); }
}

sealed class FawnScrollPanel : Panel
{
    internal readonly CanvasPanel Content = new();
    internal FawnScroll? ScrollThumb;
    public FawnScrollPanel()
    {
        DoubleBuffered = true;
        Controls.Add(Content);
        Content.ControlAdded += (_, e) =>
        {
            if (e.Control is not Control row) return;
            row.Enter += (_, _) =>
            {
                int y = row.Top + Content.Top;
                if (y < 0) ScrollThumb?.ScrollTo(row.Top);
                else if (y+row.Height > Height) ScrollThumb?.ScrollTo(row.Bottom-Height);
            };
        };
    }
    internal void MeasureRows()
    {
        Content.Size = new Size(Width,Content.Controls.Cast<Control>().Select(c=>c.Bottom).DefaultIfEmpty(0).Max());
        Content.Top = 0;
        ScrollThumb?.Invalidate();
    }
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (Content == null) return;
        Content.Width = Width;
        Content.Top = Math.Max(Content.Top,Math.Min(0,Height-Content.Height));
    }
    protected override void OnMouseWheel(MouseEventArgs e) => ScrollThumb?.Wheel(e.Delta);
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (ScrollThumb != null && keyData is Keys.PageDown or Keys.PageUp or Keys.Home or Keys.End)
        {
            var (top,page,max) = ScrollThumb.Range();
            ScrollThumb.ScrollTo(keyData switch { Keys.Home=>0, Keys.End=>max, Keys.PageDown=>top+page, _=>top-page });
            return true;
        }
        return base.ProcessCmdKey(ref msg,keyData);
    }
}

// Anchor viewer hints to the icon and clamp them to the visible client area.
// Cursor-relative Windows tooltips can otherwise extend past the right edge.
sealed class ViewerTips : IDisposable
{
    readonly Dictionary<Control, string> hints = new();
    readonly ToolTip tip;
    string current = "";
    Form? owner;
    public ViewerTips() => tip = Theme.Tips(() => current);
    public string? GetToolTip(Control c) => hints.GetValueOrDefault(c);
    public void SetToolTip(Control c, string? text)
    {
        if (!hints.ContainsKey(c))
        {
            c.MouseHover += Show;
            c.MouseLeave += Hide;
            c.MouseDown += Hide;
            c.VisibleChanged += Hide;
        }
        hints[c] = text ?? "";
    }
    void Show(object? sender, EventArgs e)
    {
        if (sender is not Control c || c.FindForm() is not Form form || !c.Visible ||
            !hints.TryGetValue(c, out var text) || text.Length == 0) return;
        var area = Rectangle.Intersect(form.RectangleToScreen(form.ClientRectangle), Screen.FromControl(c).WorkingArea);
        if (area.IsEmpty) return;
        var icon = c.RectangleToScreen(c.ClientRectangle);
        var size = Theme.TipSize(form, text);
        int gap = Math.Max(6, form.DeviceDpi/12);
        int x = Math.Clamp(icon.Left + (icon.Width-size.Width)/2, area.Left+gap, Math.Max(area.Left+gap, area.Right-size.Width-gap));
        int y = icon.Bottom+gap;
        if (y+size.Height+gap > area.Bottom) y = Math.Max(area.Top+gap, icon.Top-size.Height-gap);
        owner = form;
        current = text;
        tip.Show(text, form, form.PointToClient(new Point(x,y)), 5000);
    }
    void Hide(object? sender, EventArgs e)
    {
        if (owner is { IsDisposed: false } form) tip.Hide(form);
        owner = null;
    }
    public void Dispose()
    {
        foreach (var c in hints.Keys)
        {
            c.MouseHover -= Show;
            c.MouseLeave -= Hide;
            c.MouseDown -= Hide;
            c.VisibleChanged -= Hide;
        }
        hints.Clear();
        tip.Dispose();
    }
}
