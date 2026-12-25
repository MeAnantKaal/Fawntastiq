using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class Desktop : IDisposable
{

    readonly LocalInput priority;
    public Desktop() => priority = new LocalInput(ReleaseInput);
    public bool LocalPriority => priority.Active;
    readonly HashSet<int> held = [];
    public Rectangle Bounds { get; private set; } = Screen.PrimaryScreen!.Bounds;
    public void ResetCapture()
    {
        if (capture != 0) stop!(capture);
        capture = 0; primed = false;
    }
    /// True while Windows will not let this app see the screen: lock screen, admin prompt or a failed capture.
    public bool Unavailable { get; private set; }
    internal Func<bool> Hidden = SecureDesktop;
    static bool SecureDesktop()
    {
        nint desktop = OpenInputDesktop(0, false, 0x100);
        if (desktop == 0) return true;
        CloseDesktop(desktop);
        return false;
    }
    bool Block()
    {
        ResetCapture(); ReleaseInput();
        Unavailable = true; return false;
    }
    // Desktop duplication drops out on screen switches. Try it again, less often each time it fails.
    long retryAt, retryWait = 2000;
    public bool SwitchDisplay(Rectangle? display)
    {
        var next = display ?? Screen.PrimaryScreen!.Bounds;
        if (Bounds == next) return false;
        if (capture != 0) stop!(capture);
        capture = 0; primed = false;
        fallback = display != null || Environment.GetEnvironmentVariable("DESKPAIR_SOFTWARE") == "1";
        Bounds = next; return true;
    }

    delegate int Start(int w, int h, out nint handle);
    delegate int Read(nint handle, nint pixels, int w, int h, int force);
    delegate void Stop(nint handle);
    nint capture;
    Read? read;
    Stop? stop;
    bool fallback = Environment.GetEnvironmentVariable("DESKPAIR_SOFTWARE") == "1";
    internal bool Accelerated => capture != 0;
    bool lastLocal, primed;
    CursorInfo prior;
    public int CursorShape { get; private set; }
    static int Shape(nint h)
    {
        if (h == Cursors.IBeam.Handle) return 1;
        if (h == Cursors.Hand.Handle) return 2;
        if (h == Cursors.SizeWE.Handle) return 3;
        if (h == Cursors.SizeNS.Handle) return 4;
        if (h == Cursors.Cross.Handle) return 5;
        if (h == Cursors.SizeNWSE.Handle) return 6;
        if (h == Cursors.SizeNESW.Handle) return 7;
        if (h == Cursors.WaitCursor.Handle) return 8;
        return 0;
    }
    public bool DrawTo(Bitmap target, nint pixels, bool force, bool local)
    {
        if (Hidden()) return Block();
        var cursor = new CursorInfo { size = Marshal.SizeOf<CursorInfo>() };
        bool visible = GetCursorInfo(ref cursor) && cursor.flags == 1;
        CursorShape = visible ? Shape(cursor.handle) : 0;
        force |= lastLocal != local || (!local && (cursor.position != prior.position || cursor.handle != prior.handle || cursor.flags != prior.flags));
        lastLocal = local; prior = cursor;
        bool copied = false;
        if (!fallback && Environment.TickCount64 >= retryAt)
        {
            try
            {
                if (capture == 0)
                {
                    stop = MediaCodec.Entry<Stop>("EndCapture");
                    read = MediaCodec.Entry<Read>("ReadCapture");
                    int hr = MediaCodec.Entry<Start>("StartCapture")(Bounds.Width, Bounds.Height, out capture);
                    if (hr < 0) throw new IOException($"Desktop duplication unavailable ({hr:X8})");
                }
                int status = read!(capture, pixels, target.Width, target.Height, force ? 1 : 0);
                if (status < 0) throw new IOException($"Desktop duplication lost ({status:X8})");
                retryWait = 2000;
                if (status == 1) { Unavailable = false; return false; }
                // The first duplication surface can predate the approved session.
                // Use a fresh GDI frame until duplication has been primed.
                copied = primed;
                primed = true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Console.Error.WriteLine(ex.GetBaseException().Message);
                if (capture != 0) stop!(capture);
                capture = 0; primed = false;
                retryAt = Environment.TickCount64 + retryWait;
                retryWait = Math.Min(60000, retryWait * 2);
            }
        }
        if (copied && (local || !visible)) { Unavailable = false; return true; }
        var bounds = Bounds;
        using var g = Graphics.FromImage(target);
        nint source = copied ? 0 : GetDC(0);
        if (!copied && source == 0) return Block();
        bool failed = false;
        var dc = g.GetHdc();
        try
        {
            if (!copied)
            {
                bool native = target.Size == bounds.Size;
                if (!native) SetStretchBltMode(dc, 4);
                bool ok = native
                    ? BitBlt(dc, 0, 0, target.Width, target.Height, source, bounds.Left, bounds.Top, 0x00CC0020)
                    : StretchBlt(dc, 0, 0, target.Width, target.Height, source, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x00CC0020);
                failed = !ok;
            }
            if (!failed && !local && visible)
            {
                int x = (cursor.position.X - bounds.Left) * target.Width / bounds.Width;
                int y = (cursor.position.Y - bounds.Top) * target.Height / bounds.Height;
                DrawIconEx(dc, x, y, cursor.handle, 32 * target.Width / bounds.Width, 32 * target.Height / bounds.Height, 0, 0, 3);
            }
        }
        finally { g.ReleaseHdc(dc); if (source != 0) ReleaseDC(0, source); }
        if (failed) return Block();
        Unavailable = false;
        return true;
    }
    [DllImport("user32")] static extern nint OpenInputDesktop(int flags, bool inherit, int access);
    [DllImport("user32")] static extern bool CloseDesktop(nint desktop);
    [DllImport("user32")] static extern nint GetDC(nint hwnd);
    [DllImport("user32")] static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32")] static extern int SetStretchBltMode(nint dc, int mode);
    [DllImport("gdi32")] static extern bool BitBlt(nint dc, int x, int y, int w, int h, nint src, int sx, int sy, int rop);
    [DllImport("gdi32")] static extern bool StretchBlt(nint dc, int x, int y, int w, int h, nint src, int sx, int sy, int sw, int sh, int rop);
    public void Move(int x, int y) => SetCursorPos(Bounds.Left + Math.Clamp(x, 0, 65535) * (Bounds.Width - 1) / 65535,
        Bounds.Top + Math.Clamp(y, 0, 65535) * (Bounds.Height - 1) / 65535);
    public void Scroll(int delta) => mouse_event(0x800, 0, 0, Math.Clamp(delta, -1200, 1200), LocalInput.Tag);
    // Negative codes represent mouse buttons. Release only keys pressed by this session.
    public void Press(int code, bool down)
    {
        if (code is < -3 or 0 or > 254) return;
        if (down) held.Add(code);
        else if (!held.Remove(code)) return;
        if (code < 0) mouse_event((down ? 2 : 4) << ((-code - 1) * 2), 0, 0, 0, LocalInput.Tag);
        else
        {
            int extended = code is >= 33 and <= 40 or 45 or 46 or 91 or 92 or 111 or 163 or 165 ? 1 : 0;
            keybd_event((byte)code, 0, extended | (down ? 0 : 2), LocalInput.Tag);
        }
    }
    public void Dispose() { priority.Dispose(); ReleaseInput(); if (capture != 0) stop!(capture); capture = 0; }
    public void ReleaseInput() { foreach (var key in held.ToArray()) Press(key, false); }

    [StructLayout(LayoutKind.Sequential)]
    struct CursorInfo { public int size, flags; public nint handle; public Point position; }
    [DllImport("user32")] static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32")] static extern bool DrawIconEx(nint dc, int x, int y, nint icon, int w, int h, int step, nint brush, int flags);
    [DllImport("user32")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] static extern void mouse_event(int flags, int x, int y, int data, nuint extra);
    [DllImport("user32")] static extern void keybd_event(byte key, byte scan, int flags, nuint extra);
}


 // Session-scoped raw input sink. No key values are stored or sent.
sealed class LocalInput : NativeWindow, IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Registration(ushort usage, nint target)
    {
        public ushort Page = 1, Usage = usage;
        public uint Flags = target == 0 ? 1u : 0x100u; // REMOVE / INPUTSINK
        public nint Target = target;
    }
    [DllImport("user32")] static extern bool RegisterRawInputDevices(Registration[] devices, uint count, uint size);
    [DllImport("user32")] static extern uint GetRawInputData(nint input, uint command, [Out] byte[] data, ref uint size, uint header);
    internal const uint Tag = 0x4641574E;
    readonly byte[] packet = new byte[64];
    readonly Action release;
    readonly bool registered;
    long until;
    int buttons;
    public bool Active => !registered || buttons != 0 || Environment.TickCount64 < until;
    static bool Register(nint target) => RegisterRawInputDevices([new(2,target),new(6,target)],2,(uint)Marshal.SizeOf<Registration>());
    public LocalInput(Action release)
    {
        this.release = release;
        CreateHandle(new CreateParams { Parent = (nint)(-3) });
        registered = Register(Handle);
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0xFF)
        {
            uint size = (uint)packet.Length;
            int header = 8 + 2 * IntPtr.Size;
            uint read = GetRawInputData(m.LParam, 0x10000003, packet, ref size, (uint)header);
            if (read != uint.MaxValue && read >= header + 16)
            {
                bool mouse = BitConverter.ToUInt32(packet) == 0;
                if ((!mouse || read >= header + 24) && BitConverter.ToUInt32(packet, header + (mouse ? 20 : 12)) != Tag)
                {
                    if (mouse)
                    {
                        int flags = BitConverter.ToUInt16(packet, header + 4);
                        buttons |= flags & 0x55;
                        buttons &= ~((flags >> 1) & 0x55);
                    }
                    until = Environment.TickCount64 + 2000;
                    release();
                }
            }
        }
        base.WndProc(ref m);
    }
    public void Dispose() { if (registered) Register(0); DestroyHandle(); }
}
