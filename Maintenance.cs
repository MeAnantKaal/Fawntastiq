enum EventCode { Started, Connected, Direct, Relay, Recovery, Disconnected, VersionMismatch, HardwareFallback, ClipboardBusy, NetworkChanged, RequestFailed }
static class Diagnostics
{
    static readonly object gate = new();
    static string? file;
    public static bool Configure(string? settings, bool enabled)
    {
        lock (gate)
        {
            file = null; if (settings == null) return true;
            string path = Path.Combine(Path.GetDirectoryName(settings)!, "diagnostics.log");
            if (enabled) { file = path; return true; }
            try { File.Delete(path); return true; } catch { return false; }
        }
    }
    public static void Add(EventCode code)
    {
        lock (gate)
        {
            if (file == null) return;
            try
            {
                if (File.Exists(file) && new FileInfo(file).Length >= 65536) File.WriteAllText(file, "");
                File.AppendAllText(file, $"{DateTime.UtcNow:u}  {code}{Environment.NewLine}");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
    public static string Tail()
    {
        lock (gate)
        {
            try { if (file != null && File.Exists(file)) return string.Join(Environment.NewLine, File.ReadLines(file).TakeLast(16)); } catch { }
            return "No diagnostic events recorded.";
        }
    }
}
static class Maintenance
{
    public static void Clean(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            foreach (var file in Directory.EnumerateFiles(root, "*.tmp"))
            {
                string name = Path.GetFileName(file);
                var fields = name.Split('.');
                if (name == "settings.json.tmp" || fields.Length == 4 && name.StartsWith("connections.json.", StringComparison.Ordinal) && Guid.TryParseExact(fields[2], "N", out _)) TryDelete(file);
            }
            var runtime = Path.Combine(root, "runtime");
            if (!Directory.Exists(runtime) || IsLink(runtime)) return;
            foreach (var dir in Directory.EnumerateDirectories(runtime))
            {
                if (IsLink(dir) || Path.GetFileName(dir).Length != 16) continue;
                foreach (var file in Directory.EnumerateFiles(dir))
                {
                    if (Path.GetFileNameWithoutExtension(file) is "cloudflared.exe" or "DeskPairVideo.dll" or "datachannel.dll" &&
                       Guid.TryParseExact(Path.GetExtension(file).TrimStart('.'), "N", out _)) TryDelete(file);
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    static bool IsLink(string path) => File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
    static void TryDelete(string file)
    {
        try { if (!IsLink(file) && File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddHours(-1)) File.Delete(file); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
