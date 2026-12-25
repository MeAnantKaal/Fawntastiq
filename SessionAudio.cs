using NAudio.Wave;

// Only the default Windows render device. No microphone or saved recordings.
class SessionAudio : IDisposable
{
    WasapiLoopbackCapture? capture;
    WasapiOut? output;
    BufferedWaveProvider? buffer;
    int accumulator;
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
    public virtual void Start(bool host, Action<byte[]> send, Action failed)
    {
        if (host)
        {
            var input = capture = new WasapiLoopbackCapture();
            var fmt = input.WaveFormat;
            if (fmt.BitsPerSample != 32 || fmt.SampleRate < 16000) throw new NotSupportedException();
            input.DataAvailable += (_, e) =>
            {
                if (capture != input) return;
                try
                {
                    var data = Mono(e.Buffer, e.BytesRecorded, fmt, ref accumulator);
                    if (data.Length > 0 && data.Length <= 64000) send(data);
                }
                catch { failed(); }
            };
            input.RecordingStopped += (_, _) => { if (capture == input) failed(); };
            input.StartRecording();
        }
        else
        {
            buffer = new BufferedWaveProvider(new WaveFormat(16000, 16, 1)) { BufferDuration = TimeSpan.FromMilliseconds(600), DiscardOnBufferOverflow = true };
            output = new WasapiOut(NAudio.CoreAudioApi.AudioClientShareMode.Shared, true, 80);
            output.Init(buffer);
            output.PlaybackStopped += (_, _) => { if (output != null) failed(); };
            output.Play();
        }
    }
    public virtual void Play(byte[] data)
    {
        if (buffer == null || data.Length % 2 != 0) return;
        if (buffer.BufferedDuration.TotalMilliseconds > 350) buffer.ClearBuffer();
        buffer.AddSamples(data, 0, data.Length);
    }
    public virtual void Dispose()
    {
        var input = capture; capture = null;
        var player = output; output = null; buffer = null;
        try { input?.Dispose(); } catch { }
        try { player?.Dispose(); } catch { }
    }
}
