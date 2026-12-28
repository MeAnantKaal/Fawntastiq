using System.Net.NetworkInformation;
using System.Net.Sockets;
using static Style;

sealed partial class Home
{
    bool offline, serviceLost, stopped;
    Action? pathChanged;
    readonly System.Windows.Forms.Timer settle = new() { Interval = 650 };
    // Windows' connectivity estimate is only a hint when the signaling socket is down.
    // An open socket always wins, including on networks that disable connectivity checks.
    bool InternetUnavailable()
    {
        if (!NetworkInterface.GetIsNetworkAvailable()) return true;
        if (mail is Lan || mail.GetType() != typeof(Mailbox)) return false;
        object? manager = null;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"));
            if (type == null) return false;
            manager = Activator.CreateInstance(type);
            return manager != null && !((dynamic)manager).IsConnectedToInternet;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; }
        finally { if (manager != null && System.Runtime.InteropServices.Marshal.IsComObject(manager)) System.Runtime.InteropServices.Marshal.ReleaseComObject(manager); }
    }
    void WatchNetwork()
    {
        var ui = SynchronizationContext.Current!;
        void Changed(object? sender, EventArgs args)
        {
            ui.Post(_ =>
            {
                if (IsDisposed || shutdown.IsCancellationRequested) return;
                if (!NetworkInterface.GetIsNetworkAvailable()) { offline = true; SetOnline(false); }
                settle.Stop(); settle.Start();
            }, null);
        }
        void Available(object? sender, NetworkAvailabilityEventArgs args) => Changed(sender, args);
        NetworkChange.NetworkAvailabilityChanged += Available;
        NetworkChange.NetworkAddressChanged += Changed;
        // After sleep the old request channel is dead, so open a new one at once.
        void Power(object sender, Microsoft.Win32.PowerModeChangedEventArgs args)
        {
            if (args.Mode == Microsoft.Win32.PowerModes.Resume) Changed(sender, args);
        }
        Microsoft.Win32.SystemEvents.PowerModeChanged += Power;
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            Diagnostics.Add(EventCode.NetworkChanged); NetworkRefresh(NetworkInterface.GetIsNetworkAvailable());
        };
        FormClosed += (_, _) =>
        {
            NetworkChange.NetworkAvailabilityChanged -= Available;
            NetworkChange.NetworkAddressChanged -= Changed;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= Power;
            settle.Dispose();
        };
        offline = !NetworkInterface.GetIsNetworkAvailable();
    }
    internal void NetworkRefresh(bool available)
    {
        offline = !available;
        serviceLost = false;
        SetOnline(false);
        if (available)
        {
            StartListening();
            pathChanged?.Invoke();
        }
        else listen?.Cancel();
    }
    internal static string Diagnosis(Exception error, bool offline, bool accepted, bool ended, bool stopped, bool timeout, bool connected, bool local)
    {
        if (ended) return connected ? "The other PC ended the session." : "The other PC cancelled the request.";
        if (stopped) return connected ? "Session ended" : "Request cancelled";
        if (offline) return local ? "No local network. Connect both PCs to the same network." : "No network. Reconnect Wi-Fi or Ethernet and try again.";
        if (timeout && connected) return "Connection lost. Neither PC could restore the session within two minutes.";
        if (timeout) return accepted ? "Approved, but no route opened. Check both networks and retry." : "No answer. Check the ID and that Fawntastiq is open on the other PC.";
        var cause = error.GetBaseException();
        if (cause is SocketException socket) return socket.SocketErrorCode switch
        {
            SocketError.HostNotFound or SocketError.TryAgain => "Address lookup failed. Check your DNS or internet connection.",
            SocketError.ConnectionRefused => "Connection refused. Check the other PC and firewall settings.",
            SocketError.NetworkUnreachable or SocketError.HostUnreachable => "No route to the other PC. Check both network connections.",
            _ => "Network connection interrupted. Check both PCs and retry."
        };
        if (error is HttpRequestException http) return (int?)http.StatusCode == 429 ? "Request service is busy. Wait a minute before retrying." : "Request service unreachable. Check your internet connection.";
        if (error is FileNotFoundException) return "A bundled component could not be loaded. Download Fawntastiq again.";
        if (error is System.Security.Authentication.AuthenticationException or System.Security.Cryptography.CryptographicException) return "Could not verify the secure connection. Check both PCs before retrying.";
        if (error is InvalidDataException) return "Unexpected connection data. Check both PCs use the same Fawntastiq version.";
        if (local) return "Local connection failed. Check that both PCs share a network.";
        return accepted ? "Could not open a session. Check both networks and try again." : "Could not send the request. Check your connection and try again.";
    }
    void RememberRoute(string route)
    {
        if (book.Find(peerId) is not { } pc) return;
        if (route == "Direct WebRTC") pc.RouteScore = Math.Min(3, Math.Max(1, pc.RouteScore + 1));
        else if (route == "Cloudflare") pc.RouteScore = Math.Max(-3, Math.Min(-1, pc.RouteScore - 1));
        else return;
        pc.RouteSeen = DateTimeOffset.UtcNow;
        book.Save();
    }
    int RouteHint(string id) => book.Find(id)?.RecentRoute ?? 0;
    (string Id, bool Mode)? reconnect;
}

sealed class LinkHealth
{
    double? previous;
    double jitter;
    public void Sample(double ms)
    {
        jitter = previous is double last ? jitter * .7 + Math.Abs(last - ms) * .3 : 0;
        previous = ms;
    }
    public string Grade(bool late) => late ? "Poor" : previous == null ? "Checking" : previous >= 300 || jitter >= 100 ? "Poor" : previous >= 140 || jitter >= 40 ? "Fair" : "Good";
}
sealed partial class Viewer
{
    LinkHealth health = new();
    Color dot = Muted;
    string routeName = "";
    KeyButton signalButton = null!;
    void ShowHealth(string grade)
    {
        var color = grade switch { "Good" => Apricot, "Fair" => Light ? Color.DarkGoldenrod : Color.Gold, "Poor" => Light ? Color.Firebrick : Color.Salmon, _ => Muted };
        if (color != dot || signalButton.Mark.IsEmpty)
        {
            dot = signalButton.Mark = color; signalButton.Invalidate();
        }
        string label = routeName + "  ·  " + grade;
        if (modeText.AccessibleDescription != label)
        {
            modeText.AccessibleDescription = label;
            barTips.SetToolTip(modeText, label);
            barTips.SetToolTip(signalButton, "Connection details  ·  " + label);
            barTips.SetToolTip(routeText, label);
        }
    }
    readonly System.Windows.Forms.Timer wheelTimer = new() { Interval = 15 };
    readonly WheelBuffer wheel = new();
    void ClearWheel() { wheelTimer.Stop(); wheel.Reset(); }
    void SetupWheel()
    {
        screen.MouseWheel += (_, e) =>
        {
            if (mark != 0 || pan != null || !control || !mouse || paused || privacy) return;
            wheel.Add(e.Delta);
            if (!wheelTimer.Enabled) { Step(); if (wheel.Pending != 0) wheelTimer.Start(); }
        };
        void Step()
        {
            if (mark != 0 || pan != null || !control || !mouse || paused || privacy) { ClearWheel(); return; }
            int delta = wheel.Take();
            if (delta != 0) Send(4, delta);
            if (wheel.Pending == 0) wheelTimer.Stop();
        }
        wheelTimer.Tick += (_, _) => Step();
        Deactivate += (_, _) => ClearWheel();
        FormClosed += (_, _) => wheelTimer.Dispose();
    }
}
sealed class WheelBuffer
{
    public int Pending { get; private set; }
    public void Reset() => Pending = 0;
    public void Add(int delta)
    {
        Pending = Math.Clamp(Pending + Math.Clamp(delta, -1200, 1200), -2400, 2400);
    }
    public int Take()
    {
        int step = Math.Sign(Pending) * Math.Min(Math.Abs(Pending), Math.Max(30, (Math.Abs(Pending) + 2) / 3));
        Pending -= step; return step;
    }
}
