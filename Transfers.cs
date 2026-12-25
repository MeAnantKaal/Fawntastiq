using System.IO.Compression;
using System.Text;

static class FolderPackage
{
    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase) { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$" };
    public static bool SafeName(string name)
    {
        if (name.Length is < 1 or > 240 || name.Trim() != name || name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Any(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)) return false;
        var stem = name.Split('.')[0].TrimEnd();
        return !Reserved.Contains(stem) && !(stem.Length == 4 && ("COM".Equals(stem[..3], StringComparison.OrdinalIgnoreCase) || "LPT".Equals(stem[..3], StringComparison.OrdinalIgnoreCase)) && "0123456789¹²³".Contains(stem[3]));
    }
    static void Copy(Stream source, Stream target, long count, CancellationToken ct)
    {
        byte[] b = new byte[(int)Math.Min(count, 81920)];
        while (count > 0)
        {
            ct.ThrowIfCancellationRequested();
            int n = source.Read(b, 0, (int)Math.Min(count, b.Length));
            if (n == 0) throw new EndOfStreamException();
            target.Write(b, 0, n); count -= n;
        }
        if (source.ReadByte() != -1) throw new InvalidDataException();
    }
    public static FileStream Pack(string root, CancellationToken ct)
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
        try
        {
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
            {
                int total = 0;
                void Visit(DirectoryInfo dir, string prefix, int depth)
                {
                    if (depth > 60 || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
                    foreach (var item in dir.EnumerateFileSystemInfos())
                    {
                        ct.ThrowIfCancellationRequested();
                        if (++total > 10000 || !SafeName(item.Name) || item.Attributes.HasFlag(FileAttributes.ReparsePoint) || item.FullName.Equals(path, StringComparison.OrdinalIgnoreCase)) throw new IOException();
                        string name = prefix + item.Name;
                        if (item is DirectoryInfo child)
                        {
                            zip.CreateEntry(name + "/"); Visit(child, name + "/", depth + 1);
                        }
                        else
                        {
                            using var input = File.OpenRead(item.FullName);
                            using var stream = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                            Copy(input, stream, input.Length, ct);
                        }
                    }
                }
                Visit(new DirectoryInfo(root), "", 0);
            }
            output.Position = 0; return output;
        }
        catch { output.Dispose(); throw; }
    }
    public static void Mark(string path)
    {
        try { File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { }
    }
    public static string Unpack(string path, string target, CancellationToken ct)
    {
        string stage = Path.Combine(Path.GetDirectoryName(target)!, Guid.NewGuid().ToString("N"));
        if (Directory.Exists(stage) || Directory.Exists(target) || File.Exists(target)) throw new IOException();
        Directory.CreateDirectory(stage);
        try
        {
            using var zip = ZipFile.OpenRead(path);
            long remaining = new FileInfo(path).Length;
            if (zip.Entries.Count > 10000) throw new InvalidDataException();
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var parts = entry.FullName.TrimEnd('/').Split('/');
                if (parts.Length > 61 || parts.Any(s => !SafeName(s)) || entry.Length > remaining) throw new InvalidDataException();
                remaining -= entry.Length;
                string dest = Path.GetFullPath(Path.Combine(stage, Path.Combine(parts)));
                if (!dest.StartsWith(stage + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                if (entry.FullName.EndsWith('/')) { Directory.CreateDirectory(dest); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                using (var input = entry.Open())
                using (var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None)) Copy(input, output, entry.Length, ct);
                Mark(dest);
            }
            return stage;
        }
        catch { Discard(stage); throw; }
    }
    public static void Discard(string stage) { try { Directory.Delete(stage, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}

sealed partial class SessionTools
{
    bool folder, suspended;
    Guid transferId; string sourceName = "";
    CancellationTokenSource? work;

    bool Busy => file != null || offered != null || work != null;
    async void PrepareFolder(string path)
    {
        using var job = work = new CancellationTokenSource();
        transfer.Text = "Preparing folder…"; stop.Enabled = true;
        try
        {
            var package = await Task.Run(() => FolderPackage.Pack(path, job.Token));
            if (job != work || !connected || !FilesAllowed || IsDisposed) { package.Dispose(); return; }
            work = null; folder = true; file = package;
            StartOffer(new DirectoryInfo(path).Name);
        }
        catch { if (work == job || file != null && folder && !IsDisposed && !job.IsCancellationRequested) ResetFile("Cannot send folder. Check names, links or access."); }
    }
    void StartOffer(string name)
    {
        if (!FolderPackage.SafeName(name)) throw new IOException();
        sourceName = name; transferId = Guid.NewGuid();
        size = file!.Length; sending = true; waiting = true;
        if (!Send(Op.Offer, [.. transferId.ToByteArray(), (byte)(folder ? 1 : 0), .. BitConverter.GetBytes(size), .. Encoding.UTF8.GetBytes(name)])) throw new IOException();
        transfer.Text = "Waiting for acceptance   " + name; stop.Enabled = true;
        AddCard(ChatView.Who.Mine, name, "Waiting for them to accept");
    }
    void ResumeAfterOptions()
    {
        if (!suspended) return;
        suspended = false;
        if (!FilesAllowed || file == null) { Cancel(true); return; }
        if (!sending && !Send(Op.Resume, [.. transferId.ToByteArray(), .. BitConverter.GetBytes(file.Position)])) Cancel(true);
    }
    async void FinishFolder()
    {
        using var job = work = new CancellationTokenSource();
        var archive = partial!; var final = destination!;
        string? stage = null;
        transfer.Text = "Checking folder…";
        try
        {
            stage = await Task.Run(() => FolderPackage.Unpack(archive, final, job.Token));
            if (work != job || IsDisposed || !FilesAllowed || !connected) return;
            Directory.Move(stage, final); Completed?.Invoke(Path.GetFileName(final), false, true); stage = null;
            Send(Op.Done, []); if (card?.Body != Path.GetFileName(final)) Log("Saved folder   " + Path.GetFileName(final)); ResetFile("Folder saved");
        }
        catch { if (work == job && !IsDisposed) { Cancel(true); Log("Folder could not be saved. Check names and available space."); } }
        finally { if (stage != null) FolderPackage.Discard(stage); try { File.Delete(archive); } catch { } }
    }
}
