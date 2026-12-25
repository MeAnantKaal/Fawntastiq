using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using static Style;

// The chat history, drawn as message bubbles: yours on the right, theirs on the left and notices
// from the app in the middle. Consecutive messages from one side in the same minute share a time.
sealed class ChatView : Control
{
    public enum Who { Mine, Theirs, Notice }
    // A file is a message with a second line that changes as the transfer goes on.
    internal sealed class Message(Who from, string body, string time)
    {
        public Who From { get; } = from;
        public string Body { get; } = body;
        public string Time { get; } = time;
        public string? Status;
        public bool Opens;
    }
    // A received file was clicked.
    internal event Action? Opened;
    const int Limit = 500;
    const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
    readonly List<Message> messages = [];
    // Positions are measured from the top of the whole conversation, not of the visible part.
    readonly List<(Rectangle Bubble, Rectangle Time)> places = [];
    readonly FawnMenu menu = new(190);
    Font? small;
    int height, top, arranged = -1;
    int? grab;
    Message? picked;

    public ChatView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = false; AccessibleName = "Chat messages"; AccessibleRole = AccessibleRole.List;
        var copy = new ToolStripMenuItem("Copy message") { ForeColor = Ink, Padding = new Padding(6, 6, 14, 6) };
        copy.Click += (_, _) =>
        {
            try { if (picked != null) Clipboard.SetText(picked.Body); }
            catch (ExternalException) { }
        };
        menu.Items.Add(copy);
        menu.Opening += (_, e) =>
        {
            copy.ForeColor = Ink;
            var point = PointToClient(Cursor.Position);
            point.Y += top - Edge;
            int index = places.FindIndex(p => p.Bubble.Contains(point));
            picked = index < 0 ? null : messages[index];
            e.Cancel = picked == null;
        };
        ContextMenuStrip = menu;
    }
    int Px(int n) => (int)Math.Round(n * DeviceDpi / 96d);
    int Edge => Px(10);
    int View => Math.Max(1, Height - 2 * Edge);
    int Furthest => Math.Max(0, height - View);
    Font Small => small ??= new Font(Font.FontFamily, Font.Size * .78f, Font.Style, Font.Unit);

    internal Message AddFile(Who from, string name, string status, string time) => Append(new(from, name, time) { Status = status });
    internal void Update(Message entry, string status, bool opens)
    {
        entry.Status = status; entry.Opens = opens;
        Transcribe(); Invalidate();
    }
    public void Add(Who from, string body, string time = "") => Append(new(from, body, time));
    void Transcribe() =>
        // A plain transcript, for screen readers.
        Text = string.Join(Environment.NewLine, messages.Select(m => m.From == Who.Notice ? m.Body :
            $"{m.Time}   {(m.From == Who.Mine ? "You" : "Peer")}   {m.Body}{(m.Status == null ? "" : "   " + m.Status)}"));
    Message Append(Message added)
    {
        Arrange();
        bool atEnd = top >= Furthest - Px(8);
        messages.Add(added);
        if (messages.Count > Limit) messages.RemoveRange(0, Limit / 5);
        arranged = -1; Arrange();
        // Keep the reader's place in older messages, but follow your own and follow along at the end.
        if (atEnd || added.From == Who.Mine) top = Furthest;
        Transcribe(); Invalidate();
        return added;
    }
    void Arrange()
    {
        if (arranged == Width || Width <= 0) return;
        arranged = Width;
        places.Clear();
        int width = Math.Max(Px(60), Width - 2 * Edge - Px(6)), widest = width * 4 / 5, y = 0;
        for (int i = 0; i < messages.Count; i++)
        {
            var m = messages[i];
            if (i > 0) y += Px(messages[i - 1].From == m.From ? 3 : 10);
            bool notice = m.From == Who.Notice;
            var size = TextRenderer.MeasureText(m.Body, notice ? Small : Font, new Size(notice ? width : widest - Px(24), int.MaxValue), Wrap);
            var bubble = notice ? new Rectangle(Edge, y, width, size.Height)
                : new Rectangle(0, y, Math.Min(widest, size.Width + Px(24)), size.Height + Px(14));
            // A file card has a fixed shape: its name over its status, beside an icon.
            if (m.Status != null) bubble = new Rectangle(0, y, widest, Font.Height + Small.Height + Px(20));
            if (!notice) bubble.X = m.From == Who.Mine ? Edge + width - bubble.Width : Edge;
            y = bubble.Bottom;
            var time = Rectangle.Empty;
            bool last = i == messages.Count - 1 || messages[i + 1].From != m.From || messages[i + 1].Time != m.Time;
            if (!notice && last && m.Time != "")
            {
                time = new Rectangle(Edge + Px(4), y + Px(2), width - Px(8), Small.Height);
                y = time.Bottom;
            }
            places.Add((bubble, time));
        }
        height = y;
        top = Math.Clamp(top, 0, Furthest);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Arrange();
        var g = e.Graphics;
        g.Clear(BG);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = DeviceDpi / 96f;
        using (var frame = Rounded(new RectangleF(0, 0, Width - 1, Height - 1), Radius * s))
        {
            using var fill = new SolidBrush(Surface); g.FillPath(fill, frame);
            using var line = new Pen(Rule, s); g.DrawPath(line, frame);
        }
        if (messages.Count == 0)
        {
            TextRenderer.DrawText(g, "No messages yet", Font, ClientRectangle, Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        g.SetClip(new Rectangle(1, Edge, Width - 2, View));
        const TextFormatFlags clipped = Wrap | TextFormatFlags.PreserveGraphicsClipping;
        for (int i = 0; i < places.Count; i++)
        {
            var (bubble, time) = places[i];
            var m = messages[i];
            bubble.Y += Edge - top;
            int bottom = time.IsEmpty ? bubble.Bottom : time.Bottom + Edge - top;
            if (bottom < 0 || bubble.Top > Height) continue;
            if (m.From == Who.Notice)
                TextRenderer.DrawText(g, m.Body, Small, bubble, Muted, clipped | TextFormatFlags.HorizontalCenter);
            else
            {
                bool mine = m.From == Who.Mine;
                using (var shape = Rounded(bubble, Math.Min(Px(14), bubble.Height / 2f)))
                {
                    using var fill = new SolidBrush(mine ? Apricot : BG);
                    g.FillPath(fill, shape);
                }
                if (m.Status == null)
                    TextRenderer.DrawText(g, m.Body, Font, Rectangle.FromLTRB(bubble.Left + Px(12), bubble.Top + Px(7), bubble.Right - Px(10), bubble.Bottom),
                        mine ? Dark : Ink, clipped);
                else
                {
                    var state = g.Save();
                    g.TranslateTransform(bubble.Left + Px(22), bubble.Top + bubble.Height / 2f); g.ScaleTransform(s, s);
                    Icons.Draw(g, "files", mine ? Dark : Apricot);
                    g.Restore(state);
                    int left = bubble.Left + Px(42), room = bubble.Right - Px(8) - left;
                    TextRenderer.DrawText(g, m.Body, Font, new Rectangle(left, bubble.Top + Px(7), room, Font.Height), mine ? Dark : Ink,
                        TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping);
                    TextRenderer.DrawText(g, m.Status, Small, new Rectangle(left, bubble.Top + Px(9) + Font.Height, room, bubble.Height - Font.Height - Px(11)),
                        mine ? Dark : Muted, clipped | TextFormatFlags.EndEllipsis);
                }
                if (time.IsEmpty) continue;
                time.Y += Edge - top;
                TextRenderer.DrawText(g, m.Time, Small, time, Muted, TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping |
                    (mine ? TextFormatFlags.Right : TextFormatFlags.Left));
            }
        }
        if (Furthest == 0) return;
        using var thumb = new SolidBrush(Rule);
        using var bar = Rounded(Thumb(), Px(2));
        g.FillPath(thumb, bar);
    }
    RectangleF Thumb()
    {
        float size = Math.Max(Px(24), (float)View * View / Math.Max(1, height));
        return new RectangleF(Width - Px(8), Edge + (View - size) * top / Math.Max(1, Furthest), Px(4), size);
    }
    internal (int Top, int Max) Position => (top, Furthest);
    internal void ScrollTo(int value) { top = Math.Clamp(value, 0, Furthest); Invalidate(); }
    protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); ScrollTo(top - e.Delta * Px(48) / 120); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        var at = new Point(e.X, e.Y + top - Edge);
        int hit = places.FindIndex(p => p.Bubble.Contains(at));
        if (e.Button == MouseButtons.Left && hit >= 0 && messages[hit].Opens) { Opened?.Invoke(); return; }
        if (e.Button != MouseButtons.Left || Furthest == 0 || e.X < Width - Px(16)) return;
        var thumb = Thumb();
        grab = e.Y >= thumb.Top && e.Y <= thumb.Bottom ? (int)(e.Y - thumb.Top) : (int)(thumb.Height / 2);
        Drag(e.Y);
    }
    void Drag(int y)
    {
        var thumb = Thumb();
        ScrollTo((int)((y - grab!.Value - Edge) * Furthest / Math.Max(1, View - thumb.Height)));
    }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (grab != null) Drag(e.Y); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); grab = null; }
    protected override bool IsInputKey(Keys key) => key is Keys.Up or Keys.Down || base.IsInputKey(key);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Up or Keys.Down) ScrollTo(top + Px(e.KeyCode == Keys.Up ? -36 : 36));
        else if (e.KeyCode is Keys.PageUp or Keys.PageDown) ScrollTo(top + (e.KeyCode == Keys.PageUp ? -View : View));
    }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); small?.Dispose(); small = null; arranged = -1; }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { menu.Dispose(); small?.Dispose(); }
        base.Dispose(disposing);
    }
}
