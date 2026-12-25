using System.Drawing.Drawing2D;
using System.Globalization;

// Every icon in the app, drawn as 2-unit rounded lines on the 24 x 24 Tabler grid.
static partial class Icons
{
    static readonly Dictionary<string, GraphicsPath> Paths = [];

    // Names the app uses where Tabler calls the shape something else.
    static string Shape(string glyph) => glyph switch
    {
        "cursor" => "pointer", "signal" => "antenna-bars-5", "hd" => "badge-hd", "chat" => "message", "files" => "folder",
        "clipboard" => "clipboard-text", "image" => "photo", "speaker" => "volume", "speaker-off" => "volume-off",
        "display" => "device-desktop", "zoom" => "zoom-in", "pen" => "pencil", "sliders" => "adjustments-horizontal",
        "shield" => "shield-check", "expand" => "maximize", "shrink" => "minimize", "exit" => "power",
        "collapse" => "chevron-up", "unfold" or "down" => "chevron-down", "sidebar" => "layout-sidebar-right-expand",
        "sidebar-close" => "layout-sidebar-right-collapse", "maximize" => "square", "restore" => "squares", "minimize" => "minus",
        "close" => "x", "arrow" => "arrow-right", "pause" => "player-pause", "play" => "player-play", "waiting" => "dots",
        _ => glyph
    };

    // The disconnect button: a ring open at the top and a stem, drawn for this app.
    const string Power = "M7.00 6.00C4.51 8.10 3.60 11.53 4.72 14.58C5.84 17.64 8.75 19.67 12.00 19.67C15.25 19.67 18.16 17.64 19.28 14.58C20.40 11.53 19.49 8.10 17.00 6.00M12 4L12 12";

    // A PC not trusted yet. The ticked shield above means it is.
    const string PlainShield = "M12 3C14.336 5.067 17.384 6.143 20.5 6C22.35 12.29 18.8 18.9 12 21C5.2 18.9 1.65 12.29 3.5 6C6.616 6.143 9.664 5.067 12 3";

    // Attach, in the chat window.
    const string Paperclip = "M15 7L8.5 13.5C7.67 14.33 7.67 15.67 8.5 16.5C9.33 17.33 10.67 17.33 11.5 16.5L18 10C19.66 8.34 19.66 5.66 18 4C16.34 2.34 13.66 2.34 12 4L5.5 10.5C3.01 12.99 3.01 17.01 5.5 19.5C7.99 21.99 12.01 21.99 14.5 19.5L21 13";

    static GraphicsPath Build(string data)
    {
        var path = new GraphicsPath { FillMode = FillMode.Winding };
        PointF at = default;
        for (int i = 0; i < data.Length;)
        {
            char command = data[i++];
            int end = i;
            while (end < data.Length && data[end] is not ('M' or 'L' or 'C' or 'Z')) end++;
            float[] n = data[i..end].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            i = end;
            switch (command)
            {
                case 'M': path.StartFigure(); at = new(n[0], n[1]); break;
                case 'L': path.AddLine(at, at = new(n[0], n[1])); break;
                case 'C': path.AddBezier(at, new(n[0], n[1]), new(n[2], n[3]), at = new(n[4], n[5])); break;
                case 'Z': path.CloseFigure(); break;
            }
        }
        return path;
    }

    // Draws the icon centred on the origin, 20 units wide, so it keeps the size the app lays out for.
    public static bool Draw(Graphics g, string glyph, Color ink)
    {
        string name = Shape(glyph);
        string? data = name == "power" ? Power : name == "shield-plain" ? PlainShield : name == "paperclip" ? Paperclip : null;
        if (data == null && !Shapes.TryGetValue(name, out data)) return false;
        if (!Paths.TryGetValue(name, out var path)) Paths[name] = path = Build(data);
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(20 / 22f, 20 / 22f); g.TranslateTransform(-12, -12);
        if (name == "star-filled") { using var fill = new SolidBrush(ink); g.FillPath(fill, path); }
        else
        {
            using var line = new Pen(ink, 1.85f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawPath(line, path);
        }
        g.Restore(state);
        return true;
    }
}
