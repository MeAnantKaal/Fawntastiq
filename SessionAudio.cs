using System.Runtime.InteropServices;
using NAudio.MediaFoundation;
using NAudio.Wave;

// Only the default Windows render device. No microphone or saved recordings.
class SessionAudio : IDisposable
{
    WasapiLoopbackCapture? capture;
    WasapiOut? output;
    BufferedWaveProvider? buffer;
    Aac? decoder;
    Action? broken;
    int accumulator;
    double position;
    // The host sends 48 kHz stereo AAC when the viewer can play it, otherwise 16 kHz mono PCM.
    public bool Stereo { get; set; }
    public static bool CanPlayStereo => Aac.Available;
    public static byte[] Mono(byte[] data, int count, WaveFormat format, ref int phase)
    {
        int stride = format.BlockAlign;
        if (format.BitsPerSample != 32 || stride < 4 || format.SampleRate < 16000) throw new NotSupportedException();
        byte[] result = new byte[2 * (count / stride + 1)];
        int n = 0;
        for (int i = 0; i + stride <= count; i += stride)
        {
            phase += 16000;
            if (phase < format.SampleRate) continue;
            phase -= format.SampleRate;
            float value = BitConverter.ToSingle(data, i);
            if (format.Channels > 1) value = (value + BitConverter.ToSingle(data, i + 4)) * .5f;
            BitConverter.TryWriteBytes(result.AsSpan(n), (short)(32767 * Math.Clamp(value, -1, 1)));
            n += 2;
        }
        return result[..n];
    }
    // The first two channels of the float mix as 48 kHz 16 bit stereo. `at` carries the fraction of
    // a sample left over between blocks when the device runs at another rate.
    public static byte[] Wide(byte[] data, int count, WaveFormat format, ref double at)
    {
        int stride = format.BlockAlign, frames = count / Math.Max(1, stride), right = format.Channels > 1 ? 4 : 0;
        if (format.BitsPerSample != 32 || stride < 4 || format.SampleRate < 16000) throw new NotSupportedException();
        double step = format.SampleRate / 48000d;
        using var result = new MemoryStream((int)(frames / step + 2) * 4);
        Span<byte> pair = stackalloc byte[4];
        for (; at < frames; at += step)
        {
            int i = (int)at, next = Math.Min(i + 1, frames - 1);
            float part = (float)(at - i);
            for (int channel = 0; channel < 2; channel++)
            {
                int offset = channel * right;
                float a = BitConverter.ToSingle(data, i * stride + offset), b = BitConverter.ToSingle(data, next * stride + offset);
                BitConverter.TryWriteBytes(pair[(channel * 2)..], (short)(32767 * Math.Clamp(a + (b - a) * part, -1, 1)));
            }
            result.Write(pair);
        }
        at -= frames;
        return result.ToArray();
    }
    public virtual void Start(bool host, Action<byte[]> send, Action failed)
    {
        broken = failed;
        if (!host) return;
        var input = capture = new WasapiLoopbackCapture();
        var fmt = input.WaveFormat;
        if (fmt.BitsPerSample != 32 || fmt.SampleRate < 16000) throw new NotSupportedException();
        // Made on the capture thread, which is the only one that uses it.
        Aac? encoder = null;
        input.DataAvailable += (_, e) =>
        {
            if (capture != input) return;
            try
            {
                if (Stereo)
                {
                    encoder ??= new Aac(encode: true);
                    foreach (var frame in encoder.Convert(Wide(e.Buffer, e.BytesRecorded, fmt, ref position))) send(frame);
                    return;
                }
                var data = Mono(e.Buffer, e.BytesRecorded, fmt, ref accumulator);
                if (data.Length > 0 && data.Length <= 64000) send(data);
            }
            catch { failed(); }
        };
        input.RecordingStopped += (_, _) => { if (capture == input) failed(); };
        input.StartRecording();
    }
    // The speaker opens with the first sound, in whichever form the other PC sends.
    BufferedWaveProvider Speaker(WaveFormat format)
    {
        if (buffer != null && buffer.WaveFormat.SampleRate == format.SampleRate) return buffer;
        var old = output; output = null; old?.Dispose();
        buffer = new BufferedWaveProvider(format) { BufferDuration = TimeSpan.FromMilliseconds(600), DiscardOnBufferOverflow = true };
        var player = new WasapiOut(NAudio.CoreAudioApi.AudioClientShareMode.Shared, true, 80);
        player.Init(buffer);
        player.PlaybackStopped += (_, _) => { if (output == player) broken?.Invoke(); };
        output = player;
        player.Play();
        return buffer;
    }
    void Queue(BufferedWaveProvider speaker, byte[] data)
    {
        if (speaker.BufferedDuration.TotalMilliseconds > 350) speaker.ClearBuffer();
        speaker.AddSamples(data, 0, data.Length);
    }
    public virtual void Play(byte[] data)
    {
        if (broken == null || data.Length == 0 || data.Length % 2 != 0) return;
        try { Queue(Speaker(new WaveFormat(16000, 16, 1)), data); }
        catch (Exception e) when (e is not OutOfMemoryException) { broken(); }
    }
    public virtual void PlayStereo(byte[] frame)
    {
        if (broken == null || frame.Length is 0 or > 8192) return;
        try
        {
            decoder ??= new Aac(encode: false);
            foreach (var data in decoder.Convert(frame)) Queue(Speaker(new WaveFormat(48000, 16, 2)), data);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { broken(); }
    }
    public virtual void Dispose()
    {
        var input = capture; capture = null;
        var player = output; output = null; buffer = null; broken = null; decoder = null;
        try { input?.Dispose(); } catch { }
        try { player?.Dispose(); } catch { }
    }

    // AAC at 128 kbit/s through the codec built into Windows.
    internal sealed class Aac
    {
        static readonly Guid EncoderClass = new("93AF0C51-2275-45d2-A35B-F2BA21CAED00"), DecoderClass = new("32D186A7-218F-4C75-8876-DD77273A8999");
        static readonly Guid Audio = new("73647561-0000-0010-8000-00AA00389B71"), Pcm = new("00000001-0000-0010-8000-00AA00389B71"),
            Compressed = new("00001610-0000-0010-8000-00AA00389B71");
        const int NeedMoreInput = unchecked((int)0xC00D6D72);
        static bool? available;
        public static bool Available
        {
            get
            {
                if (available is bool known) return known;
                try { MediaFoundationApi.Startup(); _ = new Aac(true); _ = new Aac(false); available = true; }
                catch (Exception e) when (e is not OutOfMemoryException) { available = false; }
                return available.Value;
            }
        }
        readonly IMFTransform transform;
        readonly int room;
        readonly bool encoding;
        long clock;
        public Aac(bool encode)
        {
            encoding = encode;
            MediaFoundationApi.Startup();
            transform = (IMFTransform)Activator.CreateInstance(Type.GetTypeFromCLSID(encode ? EncoderClass : DecoderClass, true)!)!;
            var plain = Format(Pcm);
            var packed = Format(Compressed);
            if (encode)
            {
                packed.SetUInt32(MediaFoundationAttributes.MF_MT_AUDIO_AVG_BYTES_PER_SECOND, 16000);
                transform.SetInputType(0, plain.MediaFoundationObject, 0);
                transform.SetOutputType(0, packed.MediaFoundationObject, 0);
            }
            else
            {
                // Raw frames: the rest of HEAACWAVEINFO, then the AudioSpecificConfig for AAC LC, 48 kHz, stereo.
                packed.SetUInt32(MediaFoundationAttributes.MF_MT_AAC_PAYLOAD_TYPE, 0);
                byte[] config = [0, 0, 0x29, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x11, 0x90];
                packed.MediaFoundationObject.SetBlob(MediaFoundationAttributes.MF_MT_USER_DATA, config, config.Length);
                transform.SetInputType(0, packed.MediaFoundationObject, 0);
                transform.SetOutputType(0, plain.MediaFoundationObject, 0);
            }
            transform.GetOutputStreamInfo(0, out var info);
            room = Math.Max(info.cbSize, 16384);
        }
        static MediaType Format(Guid format)
        {
            var type = new MediaType { MajorType = Audio, SubType = format, SampleRate = 48000, ChannelCount = 2, BitsPerSample = 16 };
            return type;
        }
        // Takes PCM and returns AAC frames, or the other way round.
        public List<byte[]> Convert(byte[] data)
        {
            var results = new List<byte[]>();
            if (data.Length == 0) return results;
            var input = MediaFoundationApi.CreateMemoryBuffer(data.Length);
            input.Lock(out var at, out _, out _);
            Marshal.Copy(data, 0, at, data.Length);
            input.Unlock(); input.SetCurrentLength(data.Length);
            var sample = MediaFoundationApi.CreateSample();
            sample.AddBuffer(input);
            // Media Foundation wants times, in 100 ns units. An AAC frame holds 1024 samples.
            long length100 = encoding ? data.Length * 10_000_000L / 192000 : 1024 * 10_000_000L / 48000;
            sample.SetSampleTime(clock); sample.SetSampleDuration(length100); clock += length100;
            transform.ProcessInput(0, sample, 0);
            while (true)
            {
                var store = MediaFoundationApi.CreateMemoryBuffer(room);
                var made = MediaFoundationApi.CreateSample();
                made.AddBuffer(store);
                var outputs = new[] { new MFT_OUTPUT_DATA_BUFFER { pSample = made } };
                int result = transform.ProcessOutput(0, 1, outputs, out _);
                if (result == 0)
                {
                    store.Lock(out var from, out _, out int length);
                    if (length > 0) { var bytes = new byte[length]; Marshal.Copy(from, bytes, 0, length); results.Add(bytes); }
                    store.Unlock();
                }
                Marshal.ReleaseComObject(made); Marshal.ReleaseComObject(store);
                if (result == NeedMoreInput) break;
                if (result != 0) Marshal.ThrowExceptionForHR(result);
            }
            Marshal.ReleaseComObject(sample); Marshal.ReleaseComObject(input);
            return results;
        }
    }
}
