using System.Text.Json;

sealed class SavedPc
{
    public string Id { get; set; } = "";
    public string PublicKey { get; set; } = "";
    public string Name { get; set; } = "";
    public string Group { get; set; } = "";
    public string Notes { get; set; } = "";
    // This key pair when this PC lets the other one in without asking. Trust saved by earlier builds
    // only counted when both PCs gave it, so it is deliberately not carried over to this field.
    public string UnattendedPair { get; set; } = "";
    public bool NoTrustPrompt { get; set; }
    // Network adapter addresses it sent in an approved session, used to wake it.
    public List<string> Adapters { get; set; } = [];
    public bool Imported { get; set; }
    public DateTimeOffset Seen { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTimeOffset LastSeen => Seen > Last ? Seen : Last;
    public string Nickname { get; set; } = "";
    public int RouteScore { get; set; }
    public DateTimeOffset RouteSeen { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public int RecentRoute => RouteSeen > DateTimeOffset.UtcNow.AddDays(-14) ? Math.Clamp(RouteScore, -3, 3) : 0;
    public int Quality { get; set; }
    public int Fps { get; set; }
    public int Content { get; set; }
    public bool Favorite { get; set; }
    public DateTimeOffset Last { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string Title => Nickname.Length > 0 ? Nickname : Name.Length > 0 ? Name : "PC " + Id;
}

sealed record Visit(string Id, DateTimeOffset Started, long Seconds, bool Incoming, bool Control, string Route, long Sent = -1, long Received = -1, long Frames = -1, List<TransferName>? Files = null,
    bool? InitialControl = null, int ModeChanges = 0)
{
    public string AccessSummary()
    {
        if (InitialControl is not bool first)
            return Control ? "Requested remote control" : "Requested view only";
        if (ModeChanges == 0) return first ? "Remote control" : "View only";
        if (ModeChanges == 1) return first ? "Control → View only" : "View only → Control";
        if (ModeChanges == 2) return first ? "Control → View only → Control" : "View only → Control → View only";
        bool last = first ^ (ModeChanges % 2 != 0);
        return $"{ModeChanges} switches · ended in " + (last ? "control" : "view only");
    }
}

sealed partial class ConnectionBook
{
    sealed class Data
    {
        public List<SavedPc> Devices { get; set; } = [];
        public List<string> Blocked { get; set; } = [];
        public List<Visit> History { get; set; } = [];
    }
    Data data = new();
    readonly string? path;
    public IEnumerable<string> Blocked => data.Blocked.Order();
    public bool IsBlocked(string id) => data.Blocked.Contains(id);
    public void Block(string id, bool block)
    {
        if (id.Length != 5 || !id.All(char.IsAsciiDigit)) return;
        if (block && Find(id) is SavedPc pc) pc.UnattendedPair = "";
        if (block && !IsBlocked(id)) data.Blocked.Add(id);
        if (!block) data.Blocked.Remove(id);
        Save();
    }
    public bool Unreadable { get; private set; }
    public bool StorageError { get; private set; }
    public IEnumerable<SavedPc> Favorites => data.Devices.Where(p => p.Favorite).OrderByDescending(p => p.Last);
    public IEnumerable<SavedPc> Recent => data.Devices.Where(p => !p.Favorite).OrderByDescending(p => p.Last).Take(5);
    public IReadOnlyList<Visit> History => data.History;
    public SavedPc? Find(string id) => data.Devices.FirstOrDefault(p => p.Id == id);
    public static string Clean(string? value, int max = 36)
    {
        var text = new string((value ?? "").Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).Take(max).ToArray()).Trim();
        return text.Length > 0 && char.IsHighSurrogate(text[^1]) ? text[..^1] : text;
    }
    static bool Valid(SavedPc? pc)
    {
        if (pc?.Id is not { Length: 5 } || pc.PublicKey is not { Length: 124 }) return false;
        try { return Device.Number(pc.PublicKey) == pc.Id; } catch (FormatException) { return false; }
    }
    public ConnectionBook(string? file, string? legacy = null)
    {
        path = file;
        if (path == null) return;
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<Data>(File.ReadAllBytes(path)) ?? throw new JsonException();
                if (loaded.Devices == null || loaded.History == null) throw new JsonException();
                data.Blocked = (loaded.Blocked ?? []).Where(id => id is { Length: 5 } && id.All(char.IsAsciiDigit)).Distinct().ToList();
                data.Devices = loaded.Devices.Where(Valid).DistinctBy(x => x.Id).ToList();
                foreach (var pc in data.Devices) { pc.Name = Clean(pc.Name); pc.Nickname = Clean(pc.Nickname); pc.Group = Clean(pc.Group, 30); pc.Adapters = Wake.Clean(pc.Adapters); pc.Notes = Clean(pc.Notes, 400); }
                data.History = loaded.History.Where(h => h != null && Find(h.Id) != null && h.Seconds >= 0).Take(100).ToList();
                return;
            }
            if (legacy == null || !Directory.Exists(legacy)) return;
            foreach (var f in Directory.EnumerateFiles(legacy, "?????"))
            {
                var pc = new SavedPc { Id = Path.GetFileName(f), PublicKey = File.ReadAllText(f), Last = File.GetLastWriteTimeUtc(f) };
                if (Valid(pc)) data.Devices.Add(pc);
            }
            Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            StorageError = true;
            // Keep a malformed or unreadable file intact.
            Unreadable = true; path = null;
        }
    }
    public SavedPc Connected(Signal peer, DateTimeOffset now)
    {
        var pc = Find(peer.From);
        if (pc != null && pc.PublicKey != peer.Key) throw new InvalidDataException("Saved device identity changed");
        if (pc == null) { pc = new SavedPc { Id = peer.From, PublicKey = peer.Key }; data.Devices.Add(pc); }
        pc.Imported = false; pc.Last = now; pc.Seen = now; Save(); return pc;
    }
    public void Finish(Visit visit)
    {
        data.History.Insert(0, visit);
        if (data.History.Count > 100) data.History.RemoveRange(100, data.History.Count - 100);
        Save();
    }
    public void Remove(SavedPc pc)
    {
        data.Devices.Remove(pc);
        data.History.RemoveAll(v => v.Id == pc.Id);
        Save();
    }
    public void ClearHistory() { data.History.Clear(); Save(); }
    public void Save()
    {
        if (path == null) return;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(data));
            File.Move(temp, path, true);
            StorageError = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StorageError = true;
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
