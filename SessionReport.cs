using static Style;

sealed class Usage
{
    public long Sent, Received, Frames;
    public bool? InitialControl { get; private set; }
    public int ModeChanges { get; private set; }
    bool lastControl;
    public void RecordMode(bool control)
    {
        if (InitialControl == null) InitialControl = control;
        else if (lastControl != control) ModeChanges++;
        lastControl = control;
    }
    readonly List<string> routes = new();
    public string Routes => string.Join(" / ", routes);
    public void Route(string route) { if (!routes.Contains(route)) routes.Add(route); }
    public static string Bytes(long value) => value >= 1048576 ? $"{value / 1048576d:0.##} MB" : $"{value / 1024d:0.#} KB";
    public string Total => Bytes(Sent + Received);
}

// Count session payload only, leaving transport ownership with the route manager.
sealed class Metered(Stream inner, Usage usage) : Stream
{
    public override async ValueTask<int> ReadAsync(Memory<byte> bytes, CancellationToken ct = default)
    {
        int read = await inner.ReadAsync(bytes, ct); Interlocked.Add(ref usage.Received, read); return read;
    }
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct = default)
    {
        await inner.WriteAsync(bytes, ct); Interlocked.Add(ref usage.Sent, bytes.Length);
    }
    public override int Read(byte[] b, int offset, int count) { int n = inner.Read(b, offset, count); Interlocked.Add(ref usage.Received, n); return n; }
    public override void Write(byte[] b, int offset, int count) { inner.Write(b, offset, count); Interlocked.Add(ref usage.Sent, count); }
    public override void Flush() => inner.Flush();
    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long n, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long n) => throw new NotSupportedException();
}

sealed record TransferName(string Name, bool Sent, bool Folder);
sealed partial class Home
{
    Usage usage = new();
    List<TransferName> transfers = [];
    long nextReminder;
    void RecordTransfer(string name, bool sent, bool folder)
    {
        if (options.RememberFiles && transfers.Count < 100) transfers.Add(new(ConnectionBook.Clean(name, 240), sent, folder));
    }
    void Report(Visit visit)
    {
        using var f = new FawnWindow { Text = "Fawntastiq   /   Session summary", BackColor = BG, ForeColor = Ink, ClientSize = new Size(440, 424), StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false };
        void Row(string title, string value, int y)
        {
            f.Controls.Add(new Label { Text = title, Font = Face(15), ForeColor = Muted, Bounds = new Rectangle(20, y, 120, 25) });
            f.Controls.Add(new Label { Text = value, Font = Face(15, true), UseMnemonic = false, AutoEllipsis = true, Bounds = new Rectangle(148, y, 274, 26) });
        }
        Row(visit.Incoming ? "Shared with" : "Viewed", visit.Id + "    " + visit.Started.LocalDateTime.ToString("g"), 18);
        Row("Duration", TimeSpan.FromSeconds(Math.Min(visit.Seconds, 315360000)).ToString("c"), 50);
        Row("Access", visit.AccessSummary(), 82);
        Row("Connection", visit.Route, 114);
        Row("Average FPS", visit.Frames < 0 ? "Unavailable" : $"{visit.Frames / Math.Max(1d, visit.Seconds):0.##}   across the session", 146);
        Row("Session data", visit.Sent < 0 ? "Unavailable" : $"{Usage.Bytes(visit.Sent)} up   /   {Usage.Bytes(visit.Received)} down", 178);
        Row("Total", visit.Sent < 0 ? "Unavailable" : Usage.Bytes(visit.Sent + visit.Received), 210);
        f.Controls.Add(new Label { Text = "Excludes network overhead and standby traffic.", Font = Face(13), ForeColor = Muted, Bounds = new Rectangle(20, 242, 400, 24) });
        var names = new FawnText { Font = Face(14), AccessibleName = "Transferred files", ReadOnly = true, Multiline = true, TabStop = false };
        names.Text = visit.Files is { Count: > 0 }
            ? string.Join(Environment.NewLine, visit.Files.Select(item => (item.Sent ? "Sent   " : "Received   ") + (item.Folder ? "Folder   " : "") + item.Name))
            : "No transfer names recorded";
        Theme.Field(f,names,20,278,400,126);
        f.Shown += (_,_) => names.Select(0,0);
        f.PrepareDialog(); f.ShowDialog(this);
    }
    void PrivacyChoices(Form parent)
    {
        using var f = new FawnWindow { Text = "Fawntastiq   /   Session privacy", BackColor = BG, ForeColor = Ink, ClientSize = new Size(448, 410), StartPosition = FormStartPosition.CenterParent, MaximizeBox = false, MinimizeBox = false };
        CheckBox Option(string title, string detail, int y, bool value)
        {
            var box = new FawnCheck { Text = title, Font = Face(15, true), Checked = value, Bounds = new Rectangle(20, y, 410, 28) };
            f.Controls.Add(box); f.Controls.Add(new Label { Text = detail, Font = Face(13), ForeColor = Muted, Bounds = new Rectangle(40, y + 31, 385, 42) }); return box;
        }
        var clear = Option("Clear synced clipboard on disconnect", "Only clears the last item received from the other PC if it is still on your clipboard.", 14, options.ClearShared);
        var history = Option("Remember transfer names", "Save up to 100 names per session in History. Switching this off also erases saved names.", 94, options.RememberFiles);
        var remind = Option("Remind me while sharing", "Show a reminder in the main window every 15 minutes.", 174, options.Reminders);
        var log = Option("Local diagnostic log", "Stores event codes and times only. Switching this off deletes the log.", 246, options.Diagnostics);
        var show = ActionButton("View log", () => FawnPrompt.Show(f, Diagnostics.Tail(), "Recent diagnostics"), false, 120, 40);
        show.Location = new Point(20, 346); f.Controls.Add(show);
        var save = ActionButton("Save", () =>
        {
            options.ClearShared = clear.Checked; options.RememberFiles = history.Checked; options.Reminders = remind.Checked; options.Diagnostics = log.Checked;
            if (!history.Checked) { book.ClearNames(); transfers.Clear(); }
            if (!options.Save(optionsPath) || book.StorageError) { FawnPrompt.Show(f, "Could not save all changes. Check local storage."); return; }
            if (!Diagnostics.Configure(optionsPath, log.Checked)) FawnPrompt.Show(f, "Could not remove the previous log. Check local storage.");
            f.Close();
        }, true, 116, 40); save.Location = new Point(310, 346); f.Controls.Add(save); f.PrepareDialog(); f.ShowDialog(parent);
    }
}
sealed partial class ConnectionBook
{
    public void ClearNames()
    {
        for (int i = 0; i < data.History.Count; i++) data.History[i] = data.History[i] with { Files = null };
        Save();
    }
}
sealed partial class SessionTools
{
    internal Action<string, bool, bool>? Completed;
    internal Usage Usage = new();
    internal bool ClearShared;
    internal Action ClearClipboard = Clipboard.Clear;
    uint? lastReceived;
    internal void ClearReceived()
    {
        try { if (ClearShared && lastReceived is uint revision && revision == Revision()) ClearClipboard(); }
        catch (System.Runtime.InteropServices.ExternalException) { Diagnostics.Add(EventCode.ClipboardBusy); }
        lastReceived = null;
    }
    public string Permissions => hidden ? "Paused" : !connected ? "Reconnecting" : string.Join("   ", new[] { TextOn ? "Text" : null, ImagesOn ? "Images" : null, SoundOn ? "Audio" : null, FilesAllowed ? "Files" : null, CanDraw ? "Draw" : null, (host ? all.Checked : DisplayCount > 1) ? "Displays" : null }.Where(s => s != null));
}
