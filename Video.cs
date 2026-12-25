using System.Drawing.Imaging;
using System.Runtime.InteropServices;

sealed class MediaCodec : IDisposable
{
    delegate int Create(int encoder, int w, int h, int rate, int bitrate, out nint handle);
    delegate int Process(nint handle, nint rgb, int stride, [In, Out] byte[] buffer, int size, out int used);
    delegate int Adjust(nint handle, int bits);
    delegate void Free(nint handle);

    static class Api
    {
        static readonly nint module = NativeLibrary.Load(Components.Extract("DeskPairVideo.dll", "C5456FF60F9133A755C1C5B7ADC1A33B99D0C31347030E880C7873B78AC16A77"), typeof(MediaCodec).Assembly, DllImportSearchPath.System32);
        internal static T Get<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module, name));
        internal static readonly Create Open = Get<Create>("CreateVideo");
        internal static readonly Process Frame = Get<Process>("VideoFrame");
        internal static readonly Adjust Change = Get<Adjust>("SetVideoRate");
        internal static readonly Free Close = Get<Free>("FreeVideo");
    }
    internal static T Entry<T>(string name) where T : Delegate => Api.Get<T>(name);
    nint handle;
    public readonly Size Size;
    public bool Hardware { get; }
    readonly int ceiling;
    int percent;
    int TargetBits(int value) => Math.Max(200000, ceiling / 100 * value);
    public void Tune(int value)
    {
        if (percent == value) return;
        if (Api.Change(handle, TargetBits(value)) < 0) Console.Error.WriteLine("Dynamic rate unavailable");
        percent = value;
    }
    public MediaCodec(bool encoder, Size size, int rate, int quality = 70, int engine = 0, int scale = 100)
    {
        Size = size;
        ceiling = (int)Math.Clamp(size.Width * (double)size.Height * (2.2 + rate * .075) * quality / 70, 450000, 32000000);
        Hardware = engine != 0;
        percent = scale;
        int hr = Api.Open(engine != 0 ? engine : encoder ? 1 : 0, size.Width, size.Height, rate, TargetBits(scale), out handle);
        if (hr < 0) throw new IOException($"Windows video initialization failed ({hr:X8})");
    }
    public int Run(nint pixels, int stride, byte[] packet)
    {
        int hr = Api.Frame(handle, pixels, stride, packet, packet.Length, out int length);
        if (hr < 0) throw new IOException($"Windows codec failed ({hr:X8})");
        return length;
    }
    public void Dispose() { if (handle != 0) Api.Close(handle); handle = 0; }
}

readonly record struct VideoPacket(byte[] Header, ReadOnlyMemory<byte> Body);

sealed class ScreenEncoder : IDisposable
{
    static readonly ImageCodecInfo JPEG = ImageCodecInfo.GetImageEncoders().Single(i => i.FormatID == ImageFormat.Jpeg.Guid);
    MediaCodec? codec;
    Bitmap? image, priorImage;
    bool rotate;
    int engineIndex;
    static int preferred;
    static int[] Ordered()
    {
        int[] candidates = Engines();
        int last = Volatile.Read(ref preferred);
        return last != 0 && Array.IndexOf(candidates, last) > 0 ? [last, .. candidates.Where(x => x != last)] : candidates;
    }
    static int[] Engines() => Environment.GetEnvironmentVariable("DESKPAIR_SOFTWARE") == "1" ? [0] :
        Environment.GetEnvironmentVariable("DESKPAIR_ENCODER") switch { "intel" => [3, 0], "amd" => [4, 0], _ => [2, 3, 4, 0] };
    readonly int[] engines = Ordered();
    internal int Engine { get; private set; }
    public void Restart() { hasFrame = false; codec?.Dispose(); codec = null; empty = 0; }
    internal bool Hardware => codec?.Hardware == true;
    static Bitmap Wrap(Size size, byte[] memory) => new Bitmap(size.Width, size.Height, 4 * size.Width, PixelFormat.Format32bppRgb, Marshal.UnsafeAddrOfPinnedArrayElement(memory, 0));
    byte[] pixels = [], previous = [], scratch = [];
    int rate, quality, empty;
    byte[] filtered = [];
    Bitmap? processed;
    bool lastReduced, hasFrame;
    // Work on a separate output surface so duplicate detection compares unmodified captures.
    internal static void Filter(ReadOnlySpan<byte> source, Span<byte> result, int width, bool sharpen, bool reduced)
    {
        int stride = width * 4;
        source.CopyTo(result);
        if (sharpen)
        {
            for (int y = stride; y < source.Length - stride; y += stride)
                for (int i = y + 4; i < y + stride - 4; i += 4)
                {
                    int g = source[i + 1];
                    int edge = 4 * g - source[i - 3] - source[i + 5] - source[i + 1 - stride] - source[i + 1 + stride];
                    if (Math.Abs(edge) < 24 || Math.Abs(edge) > 780) continue;
                    int boost = Math.Clamp(edge / 10, -18, 18);
                    for (int c = 0; c < 3; c++) result[i + c] = (byte)Math.Clamp(source[i + c] + boost, 0, 255);
                }
        }
        if (reduced)
        {
            var words = MemoryMarshal.Cast<byte, uint>(result);
            for (int i = 0; i < words.Length; i++) words[i] = (words[i] & 0xfff8fcf8u) | 0x00040204u;
        }
    }
    VideoPacket Jpeg(Bitmap input, int detail)
    {
        using var stream = new MemoryStream();
        using var settings = new EncoderParameters(1);
        settings.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)detail);
        input.Save(stream, JPEG, settings);
        return new VideoPacket(BitConverter.GetBytes((int)stream.Length), stream.GetBuffer().AsMemory(0, (int)stream.Length));
    }
    public VideoPacket? Refine(int budget)
    {
        if (!hasFrame || empty != 0 || lastReduced || budget < 70) return null;
        var source = rotate ? image : priorImage;
        if (source == null) return null;
        var packet = Jpeg(source, Math.Max(92, quality));
        return packet.Body.Length <= budget * 8192 ? packet : null;
    }
    bool unsupported, reset;
    public static Size Target(Size source, int width)
    {
        int w = source.Width, h = source.Height;
        int maxW = w >= h ? Math.Min(2560, width) : width == 2560 ? 1440 : Math.Min(width, 1440);
        int maxH = w >= h ? 1440 : 2560;
        double scale = Math.Min(1, Math.Min((double)maxW / w, (double)maxH / h));
        if (scale >= 1) return source;
        return new Size(Math.Max(2, (int)Math.Round(w * scale) & ~1), Math.Max(2, (int)Math.Round(h * scale) & ~1));
    }
    public VideoPacket? Capture(Desktop desktop, AdaptiveQuality.Profile profile, int fps, bool video, bool force, int scale = 100, bool localCursor = false, bool reduced = false)
    {
        Size size = Target(desktop.Bounds.Size, profile.Width);
        bool resize = image == null || image.Size != size;
        if (lastReduced != reduced) { force = true; lastReduced = reduced; }
        bool restart = resize || fps != rate || quality != profile.Quality || (!video && codec != null);
        if (restart)
        {
            if (resize) { engineIndex = 0; unsupported = false; }
            codec?.Dispose(); codec = null; rate = fps; quality = profile.Quality; force = true; empty = 0;
            if (resize)
            {
                image?.Dispose(); priorImage?.Dispose(); processed?.Dispose(); processed = null; filtered = []; hasFrame = false; rotate = false;
                pixels = GC.AllocateUninitializedArray<byte>(checked(size.Width * size.Height * 4), pinned: true);
                previous = GC.AllocateUninitializedArray<byte>(pixels.Length, pinned: true);
                image = Wrap(size, pixels);
                priorImage = Wrap(size, previous);
            }
        }
        // Compare with the last submitted frame without copying the entire screen.
        if (rotate)
        {
            (image, priorImage) = (priorImage, image);
            (pixels, previous) = (previous, pixels);
            rotate = false;
        }

        if (video && !unsupported && codec == null && ((size.Width | size.Height) & 1) == 0) force = true;
        bool drawn = desktop.DrawTo(image!, Marshal.UnsafeAddrOfPinnedArrayElement(pixels, 0), force || empty != 0, localCursor);
        GC.KeepAlive(pixels);
        if (!drawn) return null;
        if (!force && empty == 0 && pixels.AsSpan().SequenceEqual(previous)) return null;
        rotate = true; hasFrame = true;
        var output = pixels;
        var bitmap = image!;
        bool sharpen = size.Width <= 1280 && size.Width < desktop.Bounds.Width && profile.Quality >= 45 && !reduced;
        if (sharpen || reduced)
        {
            if (processed == null)
            {
                filtered = GC.AllocateUninitializedArray<byte>(pixels.Length, pinned: true);
                processed = Wrap(size, filtered);
            }
            Filter(pixels, filtered, size.Width, sharpen, reduced);
            output = filtered; bitmap = processed;
        }
        if (video && !unsupported && ((size.Width | size.Height) & 1) == 0)
        {
            while (engineIndex < engines.Length)
            {
                int engine = size.Width * size.Height >= 921600 ? engines[engineIndex] : 0;
                try
                {
                    if (codec == null)
                    {
                        codec = new MediaCodec(true, size, rate, quality, engine, scale);
                        Engine = engine;
                        reset = true;
                        int bufferSize = Math.Clamp(size.Width * size.Height * 2, 512 * 1024, 4 * 1024 * 1024);
                        if (scratch.Length != bufferSize) scratch = new byte[bufferSize];
                    }
                    codec.Tune(scale);
                    int len = codec.Run(Marshal.UnsafeAddrOfPinnedArrayElement(output, 0), size.Width * 4, scratch);
                    GC.KeepAlive(output);
                    if (len == 0)
                    {
                        if (++empty <= 4) return null;
                        throw new IOException("Encoder buffered too many frames");
                    }
                    empty = 0;
                    byte[] header = new byte[20];
                    BitConverter.TryWriteBytes(header.AsSpan(), -6);
                    BitConverter.TryWriteBytes(header.AsSpan(4), len);
                    BitConverter.TryWriteBytes(header.AsSpan(8), size.Width);
                    BitConverter.TryWriteBytes(header.AsSpan(12), size.Height);
                    BitConverter.TryWriteBytes(header.AsSpan(16), reset ? -rate : rate);
                    reset = false;
                    if (engine != 0) Volatile.Write(ref preferred, engine);
                    return new VideoPacket(header, scratch.AsMemory(0, len));
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    Console.Error.WriteLine(e.GetBaseException().Message);
                    codec?.Dispose(); codec = null; empty = 0;
                    if (engine != 0)
                    {
                        Diagnostics.Add(EventCode.HardwareFallback);
                        Interlocked.CompareExchange(ref preferred, 0, engine);
                        engineIndex++; continue;
                    }
                    unsupported = true;
                    break;
                }
            }
        }
        return Jpeg(bitmap, profile.Quality);
    }
    public void Dispose() { codec?.Dispose(); image?.Dispose(); priorImage?.Dispose(); processed?.Dispose(); }
}

sealed class ScreenDecoder : IDisposable
{
    MediaCodec? codec;
    Bitmap? spare;
    int buffered;
    bool software = Environment.GetEnvironmentVariable("DESKPAIR_SOFTWARE") == "1";
    public bool Hardware => codec?.Hardware == true;
    public void UseCpu() { software = true; codec?.Dispose(); codec = null; }
    public Bitmap? Decode(Size size, int rate, byte[] packet)
    {
        if (rate < 0)
        {
            codec?.Dispose(); codec = null;
            if (!software && size.Width * size.Height >= 921600)
            {
                try { codec = new MediaCodec(false, size, -rate, engine: -1); }
                catch (IOException) { software = true; }
            }
            codec ??= new MediaCodec(false, size, -rate);
            buffered = 0;
        }
        if (codec == null || codec.Size != size) throw new InvalidDataException("Missing key frame");
        if (spare?.Size != size)
        {
            spare?.Dispose();
            spare = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
        }
        var data = spare.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        int decoded;
        try { decoded = codec.Run(data.Scan0, data.Stride, packet); }
        finally { spare.UnlockBits(data); }
        if (decoded == 0)
        {
            if (++buffered > 4) throw new IOException("Decoder did not output a frame");
            return null;
        }
        buffered = 0;
        var result = spare; spare = null;
        return result;
    }
    public void Recycle(Image? old)
    {
        if (old is Bitmap b && spare == null && b.PixelFormat == PixelFormat.Format32bppRgb) spare = b;
        else old?.Dispose();
    }
    public void Dispose() { spare?.Dispose(); codec?.Dispose(); }
}

sealed class FrameClock : IDisposable
{
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint n);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint n);
    readonly bool enabled = timeBeginPeriod(1) == 0;
    readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    double due;
    public async Task Wait(int rate, CancellationToken ct)
    {
        double period = 1000.0 / rate;
        double now = clock.Elapsed.TotalMilliseconds;
        // Drop missed slots after backpressure and limit catch-up to a quarter frame.
        if (now > due + period * .25 || due - now > period * 1.25) due = now;
        double delay = due - now;
        if (delay > .5) await Task.Delay((int)Math.Round(delay), ct);
        due = Math.Max(due + period, clock.Elapsed.TotalMilliseconds + period * .75);
    }
    public void Dispose() { if (enabled) timeEndPeriod(1); }
}
