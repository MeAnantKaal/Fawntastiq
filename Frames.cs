using System.Diagnostics;
using System.Runtime.InteropServices;

// Ticks once for every picture the screen shows, so motion is as smooth as the monitor allows.
sealed class FrameTimer : IDisposable
{
    static readonly List<FrameTimer> running = [];
    static bool pumping;
    SynchronizationContext? context;
    int posted;
    public event Action? Tick;
    public bool Enabled { get; private set; }
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    public void Start()
    {
        if (Enabled) return;
        context = SynchronizationContext.Current ?? throw new InvalidOperationException("No UI thread");
        Enabled = true;
        lock (running)
        {
            running.Add(this);
            if (pumping) return;
            pumping = true;
            new Thread(Pump) { IsBackground = true, Name = "Frames" }.Start();
        }
    }
    public void Stop()
    {
        if (!Enabled) return;
        Enabled = false;
        lock (running) running.Remove(this);
    }
    public void Dispose() => Stop();
    static void Pump()
    {
        long last = Stopwatch.GetTimestamp();
        while (true)
        {
            FrameTimer[] timers;
            lock (running)
            {
                if (running.Count == 0) { pumping = false; return; }
                timers = running.ToArray();
            }
            // Waits for the compositor, which runs at the screen's refresh rate.
            // Never spin if it returns at once, as it can while the screen is off.
            if (DwmFlush() != 0 || Stopwatch.GetElapsedTime(last).TotalMilliseconds < 2) Thread.Sleep(2);
            last = Stopwatch.GetTimestamp();
            foreach (var timer in timers) timer.Post();
        }
    }
    // A busy UI thread skips frames instead of queueing them.
    void Post()
    {
        if (Interlocked.Exchange(ref posted, 1) != 0) return;
        context!.Post(_ => { Volatile.Write(ref posted, 0); if (Enabled) Tick?.Invoke(); }, null);
    }
}
