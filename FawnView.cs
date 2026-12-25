using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Runtime.InteropServices;

// One exported animation: a Brotli stream holding a palette, then each frame as its difference from the last.
sealed class FawnFilm : IDisposable
{
    readonly string name;
    Stream data = null!;
    int[] colours = [];
    byte[] pixels = [], change = [];
    int[] shown = [];
    int current;
    public int Size { get; private set; }
    public int Rate { get; private set; }
    public int Count { get; private set; }
    public Bitmap Picture { get; private set; } = null!;
    public string Id => name;
    FawnFilm(string name) => this.name = name;
    static Stream? Resource(string name) => typeof(FawnFilm).Assembly.GetManifestResourceStream("fawn/" + name + ".fawn");
    // States with a sign have a second drawing for the dark theme.
    public static string Name(string state)
    {
        if (Style.Light) return state;
        using var dark = Resource(state + ".dark");
        return dark == null ? state : state + ".dark";
    }
    public static FawnFilm Load(string name)
    {
        var film = new FawnFilm(name); film.Open();
        film.Picture = new Bitmap(film.Size, film.Size, PixelFormat.Format32bppPArgb);
        return film;
    }
    void Open()
    {
        data?.Dispose();
        data = new BrotliStream(Resource(name) ?? throw new InvalidDataException("Missing animation " + name), CompressionMode.Decompress);
        var head = new byte[12]; data.ReadExactly(head);
        if (head[0] != 'F' || head[1] != 'A' || head[2] != 'W' || head[3] != 'N') throw new InvalidDataException("Not an animation");
        Size = BitConverter.ToUInt16(head, 4); Rate = BitConverter.ToUInt16(head, 6); Count = BitConverter.ToUInt16(head, 8);
        var palette = new byte[BitConverter.ToUInt16(head, 10) * 4]; data.ReadExactly(palette);
        colours = new int[256];
        for (int i = 0; i < palette.Length / 4; i++)
        {
            int a = palette[i * 4 + 3];
            colours[i] = a << 24 | palette[i * 4] * a / 255 << 16 | palette[i * 4 + 1] * a / 255 << 8 | palette[i * 4 + 2] * a / 255;
        }
        pixels = new byte[Size * Size]; change = new byte[Size * Size]; shown = new int[Size * Size];
        current = -1;
    }
    public bool Seek(int frame)
    {
        frame = Math.Clamp(frame, 0, Count - 1);
        if (frame == current) return false;
        if (frame < current) Open();
        while (current < frame)
        {
            data.ReadExactly(change);
            for (int i = 0; i < pixels.Length; i++) pixels[i] ^= change[i];
            current++;
        }
        for (int i = 0; i < pixels.Length; i++) shown[i] = colours[pixels[i]];
        var bits = Picture.LockBits(new Rectangle(0, 0, Size, Size), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        Marshal.Copy(shown, 0, bits.Scan0, shown.Length);
        Picture.UnlockBits(bits);
        return true;
    }
    public void Dispose() { data.Dispose(); Picture?.Dispose(); }
}

// The fawn. It loops its resting state, plays one-off moments over it and answers clicks.
sealed class FawnView : Control
{
    // Turned off in Settings, the fawn is left out of every window.
    public static bool Shown = true;
    static readonly string[] reactions = ["copied", "connected", "incoming", "chat", "launch"];
    // A rebuilt page picks a loop up where the old one left it.
    static (string State, long Start) last;
    readonly FrameTimer clock = new();
    FawnFilm? film;
    string rest = "ready", state = "";
    long start, clicked;
    int quick, next;
    bool once;
    // Set where the view floats over a picture, to round its corners over it.
    internal Action<Graphics>? Under;
    internal string Playing => state;
    public FawnView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        SetStyle(ControlStyles.Selectable, false);
        Cursor = Cursors.Hand; TabStop = false;
        AccessibleRole = AccessibleRole.Graphic; AccessibleName = "Fawn";
        clock.Tick += Advance;
    }
    // The state to loop until something else happens.
    public void Rest(string value)
    {
        if (rest == value && state != "") return;
        rest = value;
        if (!once) Start(value, false);
    }
    public void Once(string value)
    {
        if (!SystemInformation.IsMenuAnimationEnabled) return;
        Start(value, true);
    }
    void Start(string value, bool single)
    {
        state = value; once = single;
        start = !single && last.State == value ? last.Start : Stopwatch.GetTimestamp();
        if (!single) last = (value, start);
        Advance(); Invalidate(); Run();
    }
    void Run()
    {
        if (IsHandleCreated && Visible && SystemInformation.IsMenuAnimationEnabled) clock.Start();
    }
    void Advance()
    {
        if (state == "") return;
        if (clock.Enabled && (!Visible || FindForm() is { WindowState: FormWindowState.Minimized })) { clock.Stop(); return; }
        var name = FawnFilm.Name(state);
        bool fresh = film?.Id != name;
        if (fresh) { film?.Dispose(); film = FawnFilm.Load(name); }
        int frame = (int)(Stopwatch.GetElapsedTime(start).TotalSeconds * film!.Rate);
        if (!SystemInformation.IsMenuAnimationEnabled) frame = film.Count / 2;
        else if (once && frame >= film.Count) { Start(rest, false); return; }
        else frame %= film.Count;
        if (film.Seek(frame) || fresh) { Invalidate(); if (clock.Enabled) Update(); }
    }
    // Each click gets an answer; a flurry of them gets a turned back.
    internal void Poke()
    {
        long now = Environment.TickCount64;
        quick = now - clicked < 700 ? quick + 1 : 1; clicked = now;
        if (quick >= 4) { quick = 0; Once("blocked"); }
        else if (rest == "paused") Once("incoming");
        else if (rest is "offline" or "searching") Once("declined");
        else Once(reactions[next++ % reactions.Length]);
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) Poke();
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Run(); }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) Run(); else clock.Stop(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        // Restoring a minimised window paints it, which is the moment to move again.
        Run();
        if (film == null) return;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(film.Picture, ClientRectangle);
        if (Under != null) Style.PaintCorners(g, this, new RectangleF(0, 0, Width, Height), Style.Radius * DeviceDpi / 96f, Under);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { clock.Dispose(); film?.Dispose(); film = null; }
        base.Dispose(disposing);
    }
}
