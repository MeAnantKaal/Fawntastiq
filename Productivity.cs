using System.Buffers.Binary;
using System.Drawing.Imaging;
using static Style;

sealed partial class SessionTools
{
    readonly FawnCheck pictures = new() { Text = "Share images" };
    bool ImagesOn => connected && !hidden && pictures.Checked && (peer & 16) != 0;
    internal Func<Image?> ReadPicture = () => Clipboard.ContainsImage() ? Clipboard.GetImage() : null;
    internal Action<Image> WritePicture = Clipboard.SetImage;
    uint pictureSequence;
    bool pictureActive;
    const int ImageLimit = 8 * 1024 * 1024;
    byte[]? outgoing, incoming;
    int sent, received;
    int imageVersion;
    void ClearPictures()
    {
        pictureActive = false; imageVersion++; incoming = outgoing = null; sent = received = 0;
    }
    void Warn(string message) { Log(message); Notify(); }
    static bool ValidSize(int w, int h) => w is > 0 and <= 8192 && h is > 0 and <= 8192 && (long)w * h <= 12000000;
    async void CheckPicture()
    {
        if (!ImagesOn || pictureSequence == Revision() || outgoing != null) return;
        int generation = ++imageVersion;
        try
        {
            using var image = ReadPicture();
            pictureSequence = Revision();
            if (image == null) return;
            if (!ValidSize(image.Width, image.Height)) { Warn("Image exceeds the clipboard limit of 12 MP or 8192 pixels per side."); return; }
            byte[] png = await Task.Run(() =>
            {
                using var stream = new MemoryStream();
                image.Save(stream, ImageFormat.Png); return stream.ToArray();
            });
            if (IsDisposed || !ImagesOn || generation != imageVersion || pictureSequence != Revision()) return;
            if (png.Length > ImageLimit) { Warn("Image exceeds the 8 MB clipboard limit. Send it as a file."); return; }
            outgoing = png; sent = 0; NextPicture();
        }
        catch (Exception e) when (e is not OutOfMemoryException) { if (!IsDisposed && ImagesOn) Warn("Could not copy the image."); }
    }
    void NextPicture()
    {
        if (outgoing == null) return;
        int n = Math.Min(Chunk, outgoing.Length - sent);
        var packet = new byte[8 + n];
        BitConverter.TryWriteBytes(packet.AsSpan(), outgoing.Length);
        BitConverter.TryWriteBytes(packet.AsSpan(4), sent);
        outgoing.AsSpan(sent, n).CopyTo(packet.AsSpan(8));
        if (!Send(Op.Picture, packet)) { outgoing = null; Warn("Image transfer interrupted. Copy it again."); return; }
        sent += n; if (sent == outgoing.Length) outgoing = null;
    }
    void ReceivePicture(byte[] b)
    {
        if (b.Length <= 8) return;
        int length = BitConverter.ToInt32(b), offset = BitConverter.ToInt32(b, 4);
        if (length is < 24 or > ImageLimit || offset < 0 || offset >= length || b.Length - 8 != Math.Min(Chunk, length - offset)) return;
        if (offset == 0) { incoming = new byte[length]; received = 0; }
        if (incoming == null || length != incoming.Length || offset != received) return;
        b.AsSpan(8).CopyTo(incoming.AsSpan(offset)); received += b.Length - 8;
        if (received != length) { Send(Op.PictureNext, []); return; }
        var png = incoming; incoming = null;
        if (!png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !png.AsSpan(12, 4).SequenceEqual("IHDR"u8) ||
            !ValidSize(BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)))) return;
        try
        {
            using var data = new MemoryStream(png);
            using var picture = Image.FromStream(data, false, true);
            using var bitmap = new Bitmap(picture);
            WritePicture(bitmap); lastReceived = sequence = pictureSequence = Revision(); imageVersion++;
        }
        catch (Exception) { Log("Could not update the clipboard image."); }
    }
}

static class ShortcutGuide
{
    public static void Show(Form owner)
    {
        using var f = new FawnWindow
        {
            Text = "Fawntastiq   /   Keyboard shortcuts",
            StartPosition = FormStartPosition.CenterParent,
            BackColor = BG,
            ForeColor = Ink,
            ClientSize = new Size(486, 482),
            MaximizeBox = false,
            MinimizeBox = false
        };
        int y = 18;
        foreach (var (key, action) in new[] { ("F1", "Show keyboard shortcuts"), ("F11", "Toggle full screen in viewer"), ("Ctrl + Shift + 1–3", "Pointer, laser, pen"), ("Ctrl + Shift + 4–5", "Arrow, ellipse"), ("Ctrl + Shift + 0", "Clear all annotations"), ("Esc", "Leave annotation mode"), ("Ctrl + V", "Paste an ID on Home"), ("Ctrl + V", "Paste a file or folder in Files"), ("Enter", "Connect or send a chat message"), ("Ctrl + Alt + F10", "Stop sharing on the host¹"), ("Alt + Tab, Windows", "Go to their PC while pointing at it") })
        {
            f.Controls.Add(new Label { Text = key, ForeColor = Apricot, Font = Face(15, true), Bounds = new Rectangle(18, y, 166, 28) });
            f.Controls.Add(new Label { Text = action, Font = Face(15), Bounds = new Rectangle(190, y, 284, 28) }); y += 36;
        }
        f.Controls.Add(new Label { Text = "¹ Use the shortcut shown under Stop sharing. If F10 is busy, Fawntastiq tries Ctrl + Alt + F9.", Font = Face(13), ForeColor = Muted, Bounds = new Rectangle(18, 420, 446, 52) });
        f.PrepareDialog(); f.ShowDialog(owner);
    }
}
