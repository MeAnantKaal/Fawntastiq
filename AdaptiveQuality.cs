// Sample each complete frame until its viewer decode acknowledgement arrives.
// Step down quickly, but wait for sustained headroom before increasing traffic.
sealed class AdaptiveQuality
{
    internal readonly record struct Profile(int Width, int Quality, int Delay);
    static readonly Profile[] ladder = [
        new(1600,70,17), new(1280,62,42), new(1024,55,50),
        new(800,47,67), new(640,38,100)
    ];
    // Keep wire preset numbers stable. Auto starts one step above Max.
    const int NativeLevel = -1;
    int level = NativeLevel, slow, fast;
    long lastChange;
    int selection;
    public static int Count => ladder.Length;
    public static int WidthAt(int index) => ladder[index].Width;
    public const int Native = 6;
    public bool ReduceColor(int budget) => selection == 0 && level >= 3 && (budget <= 70 || level == 4 && slow >= 3);
    public int Mode { get; private set; }
    public void SetMode(int value)
    {
        if (value is < 0 or > 2) throw new InvalidDataException("Invalid content mode");
        Mode = value;
    }
    public Profile Current
    {
        get
        {
            var profile = Selected;
            if (Mode == 1) return profile with { Quality = Math.Min(100, profile.Quality + 20), Delay = Math.Max(profile.Delay, 50) };
            if (Mode == 2) return profile with { Quality = profile.Quality - 8, Delay = Math.Max(17, profile.Delay / 2) };
            return profile;
        }
    }
    Profile Selected => selection == Native || (selection == 0 && level == NativeLevel)
        ? new(2560, 85, 17) : ladder[selection == 0 ? level : selection - 1];
    internal int CaptureRate(long idleMs) => idleMs >= 5000 ? 1 : idleMs >= 1200 ? Math.Min(12, Rate) : Rate;
    public int Fps { get; private set; }
    public int Rate => Fps != 0 ? Fps : Current.Delay == 17 ? 60 : (int)Math.Round(1000.0 / Current.Delay);
    public void SetRate(int fps)
    {
        if (fps is not (0 or 15 or 30 or 45 or 60 or 120)) throw new InvalidDataException("Invalid FPS limit");
        Fps = fps;
    }

    // Zero resumes the adaptive profile. A manual choice never changes permissions.
    public void Select(int value)
    {
        if (value < 0 || value > Native) throw new InvalidDataException("Invalid quality profile");
        if (selection == value) return;
        if (value == 0) level = NativeLevel;
        selection = value;
        fast = slow = 0;
        lastChange = Environment.TickCount64;
    }

    public void Observe(long latency, long now)
    {
        if (selection != 0 || now - lastChange < 800) return;
        slow = latency >= 260 ? slow + 1 : 0;
        fast = latency <= 145 ? fast + 1 : 0;
        int previous = level;
        if (latency >= 650 || slow >= 3) level = Math.Min(ladder.Length - 1, level + 1);
        else if (fast >= 12 && now - lastChange >= 3500) level = Math.Max(NativeLevel, level - 1);
        if (previous == level) return;
        slow = fast = 0;
        lastChange = now;
    }
}



// Use excess acknowledgement delay above the best observed route latency.
// Reduce bitrate before changing resolution, including for fixed-size streams.
sealed class VideoBudget
{
    public int Percent { get; private set; } = 100;
    long minimum = long.MaxValue, changed;
    int congested, healthy;
    public void Observe(long delay, long now)
    {
        minimum = Math.Min(minimum, delay);
        long extra = delay - minimum;
        congested = extra >= 70 ? congested + 1 : 0;
        healthy = extra <= 25 ? healthy + 1 : 0;
        int before = Percent;
        if (congested >= 3 && now - changed >= 900) Percent = Math.Max(20, Percent * 7 / 10);
        else if (healthy >= 20 && now - changed >= 2500) Percent = Math.Min(100, Percent + 10);
        if (before == Percent) return;
        changed = now;
        congested = healthy = 0;
    }
}
