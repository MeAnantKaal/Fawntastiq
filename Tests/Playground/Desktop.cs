using System.Drawing.Drawing2D;
using static Style;

// Draw a practice board directly into the encoder. All input stays on this object.
sealed class Desktop : IDisposable
{
    static readonly Rectangle primary = new(0,0,1280,720);
    public bool LocalPriority => false;
    public bool Unavailable => false;
    public Rectangle Bounds { get; private set; } = primary;
    public int CursorShape => 1;
    internal static Desktop? Current { get; private set; }
    public Desktop() => Current = this;
    internal bool VerifiedInput => tasks[0] && note=="OK" && wheel!=0;
    Point cursor = new(987,380);
    int clicks, wheel, palette;
    string note = "";
    volatile bool dirty = true;
    long lastTick;
    bool localCursor;
    readonly bool[] tasks = new bool[3];
    static readonly string[] items = ["Review the handoff", "Try a second monitor", "Send a chat message"];
    public bool SwitchDisplay(Rectangle? selection)
    {
        if ((selection ?? primary) == Bounds) return false;
        Bounds = selection ?? primary; dirty = true; return true;
    }
    public void ReleaseInput() { }
    public void ResetCapture() => dirty = true;
    public void Move(int x,int y)
    {
        cursor = new Point(x*1279/65535,y*719/65535);
        dirty = true;
    }
    public void Scroll(int delta) { wheel += Math.Sign(delta); dirty = true; }
    public void Press(int key,bool down)
    {
        if (!down) return;
        dirty = true;
        if (key < 0)
        {
            clicks++;
            if (key != -1) return;
            for(int i=0;i<3;i++)
                if (new Rectangle(104,276+72*i,550,58).Contains(cursor)) tasks[i]=!tasks[i];
            if (new Rectangle(764,462,392,60).Contains(cursor)) palette=(palette+1)%3;
            if (new Rectangle(1054,52,138,54).Contains(cursor))
            {
                note = ""; wheel = clicks = palette = 0; Array.Clear(tasks);
            }
        }
        else if (key == 8 && note.Length > 0) note = note[..^1];
        else if (key == 13) note = "";
        else if (key is >= 65 and <= 90 or >= 48 and <= 57 or 32)
            note = (note + (char)key)[Math.Max(0,note.Length-27)..];
    }
    public bool DrawTo(Bitmap image,nint pixels,bool force,bool local)
    {
        long tick=Environment.TickCount64/1000;
        if (!dirty && !force && tick==lastTick && localCursor==local) return false;
        dirty=false; lastTick=tick;localCursor=local;
        using var g=Graphics.FromImage(image);
        g.ScaleTransform(image.Width/1280f,image.Height/720f);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        Color accent=Hex(new[]{"FFAF7D","94DFC8","C5BCFF"}[palette]);
        Color ink=Hex("FFF5E9"),muted=Hex("DEBFAF"),card=Hex("3B2928"),soft=Hex("4E3733"),brown=Hex("251B1C");
        g.Clear(Bounds==primary ? brown : Hex("172C33"));
        void Box(int x,int y,int w,int h,int radius,Color color)
        {
            using var shape=Rounded(new Rectangle(x,y,w,h),radius);
            using var fill=new SolidBrush(color);g.FillPath(fill,shape);
        }
        void Label(string text,float x,float y,int size,Color color,bool bold=false)
        {
            using var font=Face(size,bold);
            using var brush=new SolidBrush(color);g.DrawString(text,font,brush,x,y);
        }
        Fawn.Draw(g,74,40,80);
        Label(Bounds==primary ? "Practice desktop" : "Second display",169,50,38,ink,true);
        Label("SIMULATION",172,101,16,accent,true);
        Label(DateTime.Now.ToString("HH:mm:ss"),914,66,24,muted);
        // Update once per second so the idle cadence can be exercised in practice.
        Box(917,103,112,4,2,soft);
        Box(917+(int)(tick%25)*4,103,12,4,2,accent);
        Box(1054,52,138,54,14,soft);Label("Reset",1089,62,24,ink,true);
        Box(76,160,608,410,26,card);
        Label("Project checklist",106,188,32,ink,true);
        Label("Click a row to check it off.",107,233,20,muted);
        for(int i=0;i<3;i++)
        {
            int y=276+72*i;
            Box(104,y,550,58,14,soft);
            Box(122,y+15,28,28,7,tasks[i]?accent:muted);
            if (!tasks[i]) Box(125,y+18,22,22,5,soft);
            else Label("✓",124,y+11,23,brown,true);
            Label(items[i],166,y+11,24,tasks[i]?accent:ink);
        }
        Label($"{tasks.Count(t=>t)} of 3 complete",108,503,21,accent,true);
        Box(720,160,472,410,26,card);
        Label("Keyboard test",758,188,32,ink,true);
        Label("Type letters or numbers. Enter clears.",760,233,20,muted);
        Box(760,278,398,72,14,brown);
        Label(note==""?"Type here…":note,775,299,20,note==""?muted:ink);
        Label($"Clicks   {clicks}         Scroll   {wheel}",760,389,24,ink,true);
        Box(764,462,392,60,14,accent);Label("Change accent color",842,474,24,brown,true);
        Label("To change access, use the toolbar and approve requests on the sharing PC.",80,611,26,ink,true);
        Label("Mouse and keyboard input only affect this practice board.",81,654,21,muted);
        if (!local)
        {
            using var pen=new Pen(accent,3);
            g.DrawEllipse(pen,cursor.X-10,cursor.Y-10,20,20);
        }
        return true;
    }
    public void Dispose() { if (Current == this) Current = null; }
}
