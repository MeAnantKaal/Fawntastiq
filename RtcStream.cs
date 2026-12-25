using System.Runtime.InteropServices;
using System.Text;

// Reliable, ordered WebRTC data channel. One reader and one writer per session.
sealed class RtcStream : Stream
{
    const string Lib = "DeskPair.DataChannel";
    [StructLayout(LayoutKind.Sequential)]
    struct Configuration
    {
        public nint servers; public int count;
        public nint proxy, bind; public int certificate;
        public nint pem, key, pass; public int policy;
        public byte tcp, mux, manual, media;
        public ushort start, end;
        public int mtu, maxMessage;
        public byte disableVerification;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Negotiated
    {
        public byte unordered, unreliable; public uint ttl, retries;
        public nint protocol; public byte negotiated, manual;
        public ushort stream;
    }
    [DllImport(Lib)] static extern int rtcCreatePeerConnection(ref Configuration config);
    [DllImport(Lib)] static extern int rtcCreateDataChannelEx(int pc, string label, ref Negotiated options);
    [DllImport(Lib)] static extern int rtcSetLocalDescription(int pc, string type);
    [DllImport(Lib)] static extern int rtcSetRemoteDescription(int pc, string sdp, string type);
    [DllImport(Lib)] static extern int rtcGetLocalDescription(int pc, [Out] byte[] data, int length);
    [DllImport(Lib)] static extern byte rtcIsOpen(int id);
    [DllImport(Lib)] static extern byte rtcIsClosed(int id);
    [DllImport(Lib)] static extern int rtcGetBufferedAmount(int id);
    [DllImport(Lib)] static extern int rtcSendMessage(int id, byte[] b, int count);
    [DllImport(Lib)] static extern int rtcReceiveMessage(int id, [Out] byte[] b, ref int count);
    [DllImport(Lib)] static extern int rtcDeleteDataChannel(int id);
    [DllImport(Lib)] static extern int rtcDeletePeerConnection(int id);
    static RtcStream()
    {
        var path = Components.Extract("datachannel.dll", "2C80EDAF1900E09D62A8CC71C5495F91C2A2B4606565A49B4C0C248DDF5BF2BC");
        var dll = NativeLibrary.Load(path, typeof(RtcStream).Assembly, DllImportSearchPath.System32 | DllImportSearchPath.UseDllDirectoryForDependencies);
        NativeLibrary.SetDllImportResolver(typeof(RtcStream).Assembly, (name, _, _) => name == Lib ? dll : 0);
    }
    static int Check(int value) => value < 0 ? throw new IOException($"WebRTC error {value}") : value;
    int pc = -1, dc = -1;
    readonly byte[] input = new byte[65536], output = new byte[16384];
    int offset, remaining;
    public RtcStream()
    {
        nint stun = Marshal.StringToCoTaskMemUTF8("stun:stun.l.google.com:19302");
        var array = Marshal.AllocHGlobal(IntPtr.Size);
        try
        {
            Marshal.WriteIntPtr(array, stun);
            var config = new Configuration { servers = array, count = 1, manual = 1, maxMessage = 65536 };
            pc = Check(rtcCreatePeerConnection(ref config));
            var opts = new Negotiated { negotiated = 1, manual = 1, stream = 0 };
            dc = Check(rtcCreateDataChannelEx(pc, "deskpair", ref opts));
        }
        catch { Dispose(); throw; }
        finally { Marshal.FreeHGlobal(array); Marshal.FreeCoTaskMem(stun); }
    }
    public async Task<string> Describe(string type, CancellationToken ct)
    {
        Check(rtcSetLocalDescription(pc, type));
        byte[] buffer = new byte[32768];
        long started = Environment.TickCount64;
        while (true)
        {
            await Task.Delay(80, ct);
            int size = rtcGetLocalDescription(pc, buffer, buffer.Length);
            if (size == -3) continue;
            string sdp = Encoding.UTF8.GetString(buffer, 0, Check(size)).TrimEnd('\0');
            if (!sdp.Contains("a=candidate:")) continue;
            if (sdp.Contains("a=end-of-candidates") || Environment.TickCount64 - started > 4000)
            {
                Console.WriteLine("ICE gathering complete. STUN address available: " + sdp.Contains(" typ srflx"));
                return sdp;
            }
        }
    }
    public void Remote(string sdp, string type)
    {
        if (!sdp.Contains("a=fingerprint:sha-256 ", StringComparison.OrdinalIgnoreCase) || sdp.Contains('\0')) throw new InvalidDataException();
        Check(rtcSetRemoteDescription(pc, sdp, type));
    }
    public async Task Open(bool host, CancellationToken ct)
    {
        while (rtcIsOpen(dc) == 0) { if (rtcIsClosed(dc) != 0) throw new IOException(); await Task.Delay(35, ct); }
        var proof = new byte[1];
        if (!host) await WriteAsync(new byte[] { 1 }, ct);
        await this.ReadExactlyAsync(proof, ct);
        if (proof[0] != (host ? 1 : 2)) throw new IOException();
        if (host) await WriteAsync(new byte[] { 2 }, ct);
    }
#if SMOKE
    internal bool Stalled;
#endif
    public override async ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken ct = default)
    {
        if (b.Length == 0) return 0;
        while (remaining == 0)
        {
            ct.ThrowIfCancellationRequested();
#if SMOKE
            if(Stalled)await Task.Delay(Timeout.Infinite,ct);
#endif
            if (dc < 0) return 0;
            int n = input.Length;
            int status = rtcReceiveMessage(dc, input, ref n);
            if (status == -3)
            {
                if (rtcIsOpen(dc) == 0) return 0;
                await Task.Delay(6, ct); continue;
            }
            Check(status);
            if (n <= 0 || n > input.Length) throw new IOException();
            remaining = n; offset = 0;
        }
        int take = Math.Min(remaining, b.Length);
        input.AsMemory(offset, take).CopyTo(b);
        remaining -= take; offset += take; return take;
    }
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> b, CancellationToken ct = default)
    {
        while (!b.IsEmpty)
        {
            ct.ThrowIfCancellationRequested();
            if (dc < 0 || rtcIsOpen(dc) == 0) throw new IOException();
            if (Check(rtcGetBufferedAmount(dc)) > 512 * 1024) { await Task.Delay(8, ct); continue; }
            int count = Math.Min(b.Length, output.Length);
            b[..count].CopyTo(output);
            Check(rtcSendMessage(dc, output, count));
            b = b[count..];
        }
    }
    protected override void Dispose(bool disposing)
    {
        if (dc >= 0) { rtcDeleteDataChannel(dc); dc = -1; }
        if (pc >= 0) { rtcDeletePeerConnection(pc); pc = -1; }
        base.Dispose(disposing);
    }
    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Length => throw new NotSupportedException();
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override int Read(byte[] b, int start, int count) => throw new NotSupportedException();
    public override void Write(byte[] b, int start, int count) => throw new NotSupportedException();
}


