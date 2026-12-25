using System.Security.Cryptography;
using System.Text.Json;
using static Style;

sealed partial class ConnectionBook
{
    sealed record FavoriteEntry(string Id, string PublicKey, string Nickname, string Name, string Group);
    public IEnumerable<SavedPc> All => data.Devices.OrderByDescending(p => p.Last);
    public IEnumerable<SavedPc> Filter(string query, string? group)
    {
        query = query.Trim();
        return All.Where(pc => (group == null || pc.Group.Equals(group, StringComparison.OrdinalIgnoreCase)) &&
            (pc.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || pc.Nickname.Contains(query, StringComparison.OrdinalIgnoreCase) || pc.Id.Contains(query.Replace(" ", "")) || pc.Group.Contains(query, StringComparison.OrdinalIgnoreCase)));
    }
    public byte[] Export() => JsonSerializer.SerializeToUtf8Bytes(Favorites.Select(p => new FavoriteEntry(p.Id, p.PublicKey, p.Nickname, p.Name, p.Group)), new JsonSerializerOptions { WriteIndented = true });
    public (int Added, int Skipped) Import(byte[] json, Device self)
    {
        if (Unreadable || json.Length > 2097152) throw new InvalidDataException();
        var records = JsonSerializer.Deserialize<FavoriteEntry[]>(json);
        if (records == null || records.Length > 2000) throw new InvalidDataException();
        int added = 0;
        var candidates = new List<SavedPc>();
        foreach (var entry in records)
        {
            if (entry == null) continue;
            var pc = new SavedPc { Id = entry.Id, PublicKey = entry.PublicKey, Name = Clean(entry.Name), Nickname = Clean(entry.Nickname), Group = Clean(entry.Group, 30), Favorite = true, Imported = true };
            if (!Valid(pc) || pc.Id == self.Id || IsBlocked(pc.Id) || !self.Matches(new Signal("view", self.Id, "", 0, pc.PublicKey, ""))) continue;
            try
            {
                using var key = ECDsa.Create();
                key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(pc.PublicKey), out int used);
                if (used != 91 || key.KeySize != 256) continue;
            }
            catch (CryptographicException) { continue; }
            candidates.Add(pc);
        }
        foreach (var set in candidates.GroupBy(x => x.Id))
        {
            if (set.Select(p => p.PublicKey).Distinct().Count() != 1) continue;
            var pc = set.First();
            if (Find(pc.Id) is { } existing)
            {
                if (existing.PublicKey != pc.PublicKey || existing.Favorite) continue;
                existing.Favorite = true;
            }
            else data.Devices.Add(pc);
            added++;
        }
        Save();
        return (added, records.Length - added);
    }
}
sealed partial class Home
{
    string deviceQuery = "";
    string? deviceGroup;
    ContextMenuStrip GroupMenu(Button anchor, Action<string> select, string? selected, bool filter = false)
    {
        var menu = new FawnMenu(230);
        menu.Closed += (_, _) => BeginInvoke(() => menu.Dispose());
        void Entry(string label, Action click, bool active = false)
        {
            var item = new ToolStripMenuItem(label) { Checked = active };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
        }
        if (filter) Entry("All devices", () => { deviceGroup = null; RenderDevices(); }, selected == null);
        foreach (var name in book.All.Select(p => p.Group).Distinct(StringComparer.OrdinalIgnoreCase).Order())
            Entry(name == "" ? "Ungrouped" : name, () => select(name), string.Equals(name, selected, StringComparison.OrdinalIgnoreCase));
        if (filter)
        {
            menu.Items.Add(new ToolStripSeparator());
            Entry("Import favorites…", () => FavoritesFile(true));
            if (book.Favorites.Any()) Entry("Export favorites…", () => FavoritesFile(false));
        }
        menu.Show(anchor, new Point(anchor.Width - Px(230), anchor.Height + Px(4)));
        return menu;
    }
    internal ContextMenuStrip DeviceMenu(Button anchor) =>
        GroupMenu(anchor, name => { deviceGroup = name; RenderDevices(); }, deviceGroup, true);

    void FavoritesFile(bool import)
    {
        using FileDialog picker = import ? new OpenFileDialog() : new SaveFileDialog { FileName = "Fawntastiq favorites.json" };
        picker.Filter = "Fawntastiq favorites (*.json)|*.json"; picker.RestoreDirectory = true;
        if (picker.ShowDialog(this) != DialogResult.OK || !onHome) return;
        try
        {
            if (import)
            {
                if (new FileInfo(picker.FileName).Length > 2097152) throw new InvalidDataException();
                var json = File.ReadAllBytes(picker.FileName);
                if (FawnPrompt.Show(this, "Import only files you trust. This adds favorites with public device keys and keeps existing names and blocks. Imported devices start without trust.", "Import favorites", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK || !onHome) return;
                var count = book.Import(json, identity);
                deviceQuery = ""; deviceGroup = null; RenderDevices();
                FawnPrompt.Show(this, $"Added {count.Added} favorites. Skipped {count.Skipped} duplicate, blocked or invalid entries.", "Fawntastiq");
            }
            else
            {
                File.WriteAllBytes(picker.FileName, book.Export());
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { FawnPrompt.Show(this, import ? "Choose a valid Fawntastiq favorites file up to 2 MB." : "Could not save favorites. Try another location.", "Fawntastiq"); }
    }
}
