using System.Threading.Channels;

// The test assembly substitutes these types at compile time. Nothing listens on a network port.
sealed class LocalPost : Mailbox
{
    readonly Dictionary<string,(Action<Signal> Receive,CancellationToken Token)> peers = new();
    public override Task Listen(string id, Action<bool> status, Action<Signal> receive, CancellationToken ct)
    {
        peers[id] = (receive,ct);
        status(true);
        return Task.CompletedTask;
    }
    public override async Task Send(Signal signal, CancellationToken ct)
    {
        await Task.Delay(40,ct);
        if (!peers.TryGetValue(signal.To,out var peer) || peer.Token.IsCancellationRequested)
            throw new IOException("Choose one of the two simulated PCs.");
        peer.Receive(signal);
    }
}

static class Link
{
    sealed class Wire(Channel<byte[]> incoming, Channel<byte[]> outgoing) : Stream
    {
        ReadOnlyMemory<byte> pending;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            if (buffer.IsEmpty) return 0;
            if (pending.IsEmpty)
            {
                try { pending = await incoming.Reader.ReadAsync(ct); }
                catch (ChannelClosedException) { return 0; }
            }
            int n = Math.Min(buffer.Length,pending.Length);
            pending[..n].CopyTo(buffer);
            pending = pending[n..];
            return n;
        }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> data,CancellationToken ct=default)
        {
            if (data.IsEmpty) return;
            try { await outgoing.Writer.WriteAsync(data.ToArray(),ct); }
            catch (ChannelClosedException) { throw new IOException("Simulation ended"); }
        }
        protected override void Dispose(bool disposing)
        {
            outgoing.Writer.TryComplete(); incoming.Writer.TryComplete();
            base.Dispose(disposing);
        }
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] b,int offset,int count) => throw new NotSupportedException();
        public override void Write(byte[] b,int offset,int count) => throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
    static readonly Dictionary<string, Wire> invites = new();
    public static async Task Host(string address,bool direct,Func<string,Task> ready,Func<Stream,Task> session,CancellationToken ct)
    {
        var a = Channel.CreateBounded<byte[]>(64);
        var b = Channel.CreateBounded<byte[]>(64);
        using var host = new Wire(a,b);
        using var viewer = new Wire(b,a);
        string id = "R@playground@" + Guid.NewGuid().ToString("N");
        invites.Add(id,viewer);
        try { await ready(id); ct.ThrowIfCancellationRequested(); await session(host); }
        finally { invites.Remove(id); }
    }
    public static async Task Join(string id,Func<Stream,Task> session,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!invites.Remove(id,out var viewer)) throw new IOException("Expired simulation");
        using (viewer) await session(viewer);
    }
}

sealed class SessionAudio : IDisposable
{
    public bool Stereo { get; set; }
    public static bool CanPlayStereo => false;
    public void PlayStereo(byte[] data) { }
    public void Start(bool host,Action<byte[]> send,Action failed) => failed();
    public void Play(byte[] data) { }
    public void Dispose() { }
}

sealed partial class SessionTools
{
    internal string OwnerName => owner is Home home ? home.ComputerName : ((Viewer)owner).SimulatedName;
    void SimulateDevices()
    {
        Displays = () => [new Rectangle(0,0,1280,720),new Rectangle(1280,0,1280,720)];
        uint revision = 0;
        string buffer = "";
        Revision = () => revision;
        ReadText = () => buffer;
        WriteText = value => { buffer = value; revision++; };
        ClearClipboard = () => { buffer = ""; revision++; };
        ReadPicture = () => null;
        WritePicture = _ => { };
        Shown += (_,_) =>
        {
            var area = Screen.FromControl(this).WorkingArea;
            Left = host ? area.Left+8 : area.Right-Width-8;
            Top = area.Top+Math.Max(0,(area.Height-Height)/2);
            Text = OwnerName + "   /   Chat";
            Log("Practice chat · Send a message from either PC.");
        };
    }
}
sealed partial class Viewer
{
    internal string SimulatedName = "";
    internal void CheckPracticeInput()
    {
        var content = screen.Content;
        var click = new MouseEventArgs(MouseButtons.Left,1,content.Left+content.Width/5,content.Top+content.Height*305/720,0);
        PointerDown(click); PointerUp(click);
        Send(2,79); Send(3,79); Send(2,75); Send(3,75); Send(4,120);
    }
    internal void SetSimulatedName(string name)
    {
        SimulatedName = name;
        Playground.LabelWindow(this,name + "   /   Viewer");
        StartPosition = FormStartPosition.Manual;
        var area = Screen.FromControl(this).WorkingArea;
        int gap = (int)(144*DeviceDpi/96f);
        Size = new Size(Math.Min(area.Width,1080),Math.Min(area.Height-gap,720));
        Location = new Point(area.Left+(area.Width-Width)/2,area.Top+gap);
    }
}
