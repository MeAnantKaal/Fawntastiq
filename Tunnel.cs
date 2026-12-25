using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

sealed class Tunnel : IDisposable
{
    CancellationTokenRegistration cancellation;
    readonly Process process = new();
    readonly TaskCompletionSource<string> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int LocalPort { get; private set; }

    public async Task<string> Start(int port, string? remote, CancellationToken ct)
    {
        string args;
        if (remote == null)
            args = $"tunnel --no-autoupdate --protocol http2 --url tcp://127.0.0.1:{port}";
        else
        {
            if (!Regex.IsMatch(remote, @"\A[a-z0-9-]{1,63}\z")) throw new FormatException("Invalid invite");
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            LocalPort = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            args = $"access tcp --hostname {remote}.trycloudflare.com --url 127.0.0.1:{LocalPort}";
        }
        string path = await Task.Run(() => Components.Extract("cloudflared.exe", "6957105ACAF646BD45A85F651057BDE93738A7124DC41D6324F8ABFE530A7264"), ct);
        ct.ThrowIfCancellationRequested();
        using var executable = File.OpenRead(path);
        var hash = await System.Security.Cryptography.SHA256.HashDataAsync(executable, ct);
        if (Convert.ToHexString(hash) != "6957105ACAF646BD45A85F651057BDE93738A7124DC41D6324F8ABFE530A7264")
            throw new InvalidDataException("Connection helper mismatch");
        process.StartInfo = new ProcessStartInfo(path, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        string? name = null;
        void Observe(object s, DataReceivedEventArgs e)
        {
            if (e.Data is not string line) return;
            if (line.Contains("ERR")) Console.Error.WriteLine(Regex.Replace(line, @"[a-z0-9-]+\.trycloudflare\.com", "[host]"));
            var match = Regex.Match(line, @"https://([a-z0-9-]+)\.trycloudflare\.com");
            if (match.Success) name = match.Groups[1].Value;
            if (remote != null && line.Contains("Start Websocket", StringComparison.OrdinalIgnoreCase)) ready.TrySetResult(remote);
            if (name != null && line.Contains("Registered tunnel connection")) ready.TrySetResult(name);
        }
        process.ErrorDataReceived += Observe;
        process.OutputDataReceived += Observe;
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => ready.TrySetException(new IOException("Cloudflare connection failed. Check your internet and retry."));
        process.Start();
        cancellation = ct.Register(Stop);
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        return await ready.Task.WaitAsync(TimeSpan.FromSeconds(45), ct);
    }

    void Stop()
    {
        try { if (!process.HasExited) process.Kill(); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
    public void Dispose()
    {
        cancellation.Dispose();
        Stop();
        process.Dispose();
    }
}




