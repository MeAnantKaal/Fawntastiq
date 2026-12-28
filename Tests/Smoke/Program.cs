using System.Net;
using System.Net.Sockets;
using System.Drawing.Imaging;

class Desktop:IDisposable
{
    public static int Presses,Clicks,Captures;
    public static bool AdaptiveTest;
    static int tick;
    public static Size Source=new(2560,1440);
    Rectangle? secondary;
    public bool LocalPriority => false;
    public static volatile bool Blocked;
    public bool Unavailable=>Blocked;
    public Rectangle Bounds=>secondary??new Rectangle(Point.Empty,AdaptiveTest?Source:new Size(320,200));
    public static volatile bool LocalCursor;
    public int CursorShape=>1;
    public bool SwitchDisplay(Rectangle? selection){if(secondary==selection)return false;secondary=selection;return true;}
    public void ReleaseInput(){}
    public void ResetCapture(){}
    public bool DrawTo(Bitmap b,nint pixels,bool force,bool local)
    {
        if(Blocked)return false;
        Interlocked.Increment(ref Captures);
        LocalCursor=local;
        using var g=Graphics.FromImage(b);
        g.Clear(AdaptiveTest?Color.FromArgb((tick++%255),90,128):Color.Blue);
        using var pen=new Pen(Color.White);
        var random=new Random(17);
        for(int i=0;i<400;i++)g.DrawLine(pen,random.Next(320),random.Next(200),random.Next(320),random.Next(200));
        return true;
    }
    public void Move(int a,int b) { if(a is <0 or >65535 || b is <0 or >65535) throw new Exception("Invalid pointer coordinates"); }
    public void Press(int key,bool down) { if(key==65 && down)Presses++;if(key==-1&&down)Clicks++; }
    public void Scroll(int delta) => throw new Exception();
    public void Dispose() {}
}
sealed class TestSound:SessionAudio {
    public Action<byte[]>? Write;
    public byte[]? Received;
    public override void Start(bool host,Action<byte[]> send,Action failed){if(host)Write=send;}
    public override void Play(byte[] data)=>Received=data;
    public override void PlayStereo(byte[] data)=>Received=data;
    public override void Dispose(){Write=null;}
}
class Smoke
{
    static void TestThemes(Home app)
    {
        var panel = app.Controls.OfType<CanvasPanel>().Single();
        var field = panel.Controls.OfType<TextBox>().Single();
        field.Text = "12345";
        var button = panel.Controls.OfType<KeyButton>().Single(x => x.Glyph is "moon" or "sun");
        var pause = panel.Controls.OfType<KeyButton>().Single(x => x.Glyph == "pause");
        if (button.Left < pause.Right || button.Top != pause.Top) throw new Exception("Theme toggle position");
        foreach (string theme in new[]{"Dark","Light"})
        {
            if (button.AccessibleName != $"Switch to {theme.ToLowerInvariant()} mode") throw new Exception("Theme action");
            button.PerformClick();
            if (button.Glyph != (theme == "Light" ? "moon" : "sun") || Style.Light != (theme == "Light") || field.IsDisposed ||
                field.Text != "12345" || field.BackColor != Style.BG || field.ForeColor != Style.Ink)
                throw new Exception("Live theme switch");
            void Capture(Form form, string name)
            {
                using var shot = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(shot, new Rectangle(Point.Empty, form.Size));
                shot.Save("obj/" + name + theme + ".png", ImageFormat.Png);
            }
            Capture(app, "home");
            app.BeginInvoke(() => {
                var dialog = Application.OpenForms.Cast<Form>().Single(f => f.Text.EndsWith("/   Settings"));
                var boxes = dialog.Controls.OfType<FawnCheck>().ToList();
                if (boxes.Count != 8 || boxes.Any(x => x.BackColor != Style.BG) ||
                    dialog.Controls.Cast<Control>().Any(x => x.Text is "Appearance" or "Light" or "Dark"))
                    throw new Exception("Settings theme");
                Capture(dialog, "options");
                dialog.Controls.OfType<Button>().Single(x => x.Text == "Cancel").PerformClick();
            });
            panel.Controls.OfType<Button>().Single(x => x.AccessibleName == "Settings").PerformClick();
        }
        field.Clear();
        var fawn = panel.Controls.OfType<FawnView>().Single();
        // Every state has its frames, to the last one, in both themes.
        foreach (bool light in new[] { true, false })
        {
            bool was = Style.Light; Style.Light = light;
            foreach (var state in new[] { "ready", "offline", "paused", "copied", "launch", "connecting", "waiting", "incoming", "connected", "declined", "blocked",
                "sharing", "searching", "locked", "chat", "moving", "received", "ended", "update", "installing", "failed" })
            {
                using var film = FawnFilm.Load(FawnFilm.Name(state)); film.Seek(film.Count - 1); film.Seek(film.Count / 2);
                if (light) film.Picture.Save("obj/fawn-" + state + ".png", ImageFormat.Png);
            }
            Style.Light = was;
        }
        foreach (var (moment, name) in new[] { ("copied", "fawn-home"), ("blocked", "fawn-home-later") })
        {
            fawn.Once(moment);
            var until = Environment.TickCount64 + 1400;
            while (Environment.TickCount64 < until) { Application.DoEvents(); Thread.Sleep(5); }
            using var shot = new Bitmap(app.Width, app.Height);
            app.DrawToBitmap(shot, new Rectangle(Point.Empty, app.Size));
            shot.Save("obj/" + name + ".png", ImageFormat.Png);
        }
        fawn.Rest("ready"); fawn.Poke();
        if (SystemInformation.IsMenuAnimationEnabled)
        {
            if (fawn.Playing == "ready") throw new Exception("Fawn ignored a click");
            var first = fawn.Playing; Thread.Sleep(750); fawn.Poke();
            if (fawn.Playing == first) throw new Exception("Fawn answers every click alike");
            for (int i = 0; i < 4; i++) fawn.Poke();
            if (fawn.Playing is "ready" or "") throw new Exception("Fawn flurry");
        }
    }
    [STAThread]
    static void Main(string[] args)
    {
        if(args.Contains("--icon")){IconBuild.Write();return;}
        if(UpdateTests.Run(args))return; ApplicationConfiguration.Initialize();
        // A failed check ends the run with a message here, without an error window on screen.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        if(args.Contains("--fonts"))
        {
            using var self = new Device(false);
            using var window = new Home(self,new LocalMail()) { ComputerName="Studio PC" };
            window.Shown += (_,_) => window.BeginInvoke(() =>
            {
                using var comparison = new Bitmap(960,590,PixelFormat.Format24bppRgb);
                using var g = Graphics.FromImage(comparison);
                string[] fonts = ["Poppins","Bahnschrift","Trebuchet MS","Candara","Segoe UI"];
                var body = window.Controls.OfType<CanvasPanel>().Single();
                int index = 0;
                foreach(var font in fonts)
                {
                    Style.Typeface = font;
                    foreach(bool light in new[]{true,false})
                    {
                        if (Style.Light!=light) body.Controls.OfType<KeyButton>().Single(b=>b.Glyph is "moon" or "sun").PerformClick();
                        body.Controls.OfType<KeyButton>().Single(b=>b.Glyph=="pause").PerformClick();
                        body.Controls.OfType<KeyButton>().Single(b=>b.Glyph=="play").PerformClick();
                        using var shot = new Bitmap(window.Width,window.Height);
                        window.DrawToBitmap(shot,window.ClientRectangle);
                        shot.Save($"bin/Fonts/{index}-{light}.png",ImageFormat.Png);
                        int x=light?0:480,y=index*118;
                        using var bg = new SolidBrush(Style.BG);
                        g.FillRectangle(bg,x,y,480,118);
                        void Line(string text,int offset,int size,bool bold,Color color)
                        {
                            using var face=Style.Face(size,bold);
                            using var brush = new SolidBrush(color);
                            g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                            g.DrawString(text,face,brush,x+22,y+offset);
                        }
                        Line($"{(char)('A'+index)}    {font}"+(index==4?"   ·   Current":""),9,15,true,Style.Apricot);
                        Line("Connect to a PC     58209",34,25,true,Style.Ink);
                        Line("View only    ·    Remote control    ·    Chat",78,16,false,Style.Muted);
                    }
                    index++;
                }
                comparison.Save("bin/Fonts/Compare.png",ImageFormat.Png);
                window.Close();
            });
            Application.Run(window);
            return;
        }
        if(args.Contains("--windows"))
        {
            using var self = new Device(false);
            using var window = new Home(self, new LocalMail());
            window.Shown += (_,_) => window.BeginInvoke(() =>
            {
                void Snap(Control surface,string name)
                {
                    using var shot = new Bitmap(surface.Width,surface.Height);
                    surface.DrawToBitmap(shot,surface.ClientRectangle);
                    shot.Save("obj/ui-"+name+(Style.Light ? "-light" : "-dark")+".png",ImageFormat.Png);
                }
                Button Find(Control form,string name) => form.Controls.OfType<Button>().Single(b => b.Text == name || b.AccessibleName == name);
                void Dialog(string name, Action<Form>? next=null)
                {
                    var form = Application.OpenForms.OfType<FawnWindow>().Last();
                    if (form == window || form.FormBorderStyle != FormBorderStyle.None) throw new Exception(name);
                    Snap(form,name); next?.Invoke(form); form.Close();
                }
                var body=window.Controls.OfType<CanvasPanel>().Single();
                foreach (bool light in new[]{true,false})
                {
                    if (!light) Find(body,"Switch to dark mode").PerformClick();
                    window.book.Block("12345",false);
                    if (!window.book.All.Any())
                        foreach (var name in new[]{"Kitchen laptop","Home desktop"})
                        {
                            using var fake = new Device(false);
                            window.book.Connected(fake.Make("view",self.Id,""),DateTimeOffset.Now).Name = name;
                        }
                    var checking = window.CheckingWindow(() => {});
                    Snap(checking,"checking"); checking.Dispose();
                    window.BeginInvoke(()=>Dialog("privacy", f=>{
                        var field=f.Controls.OfType<TextBox>().Single();
                        var saved = window.book.All.First();
                        Find(f,"Block "+saved.Title+" "+saved.Id).PerformClick();
                        if (!window.book.IsBlocked(saved.Id)) throw new Exception("Block from recent");
                        Snap(f,"recent");
                        Find(f,"Unblock "+saved.Title+" "+saved.Id).PerformClick();
                        if (window.book.IsBlocked(saved.Id)) throw new Exception("Unblock from recent");
                        field.Text="12345"; Find(f,"Block ID").PerformClick(); Snap(f,"blocked");
                        var blocked=f.Controls.OfType<FawnList>().Single();
                        for(int n=0;n<20;n++) blocked.Items.Add((20000+n).ToString());
                        var thumb=f.Controls.OfType<FawnScroll>().Single();
                        thumb.ScrollTo(4);
                        if (blocked.TopIndex!=4) throw new Exception("Blocked scroll");
                        Snap(f,"list");
                        field.ContextMenuStrip!.Show(field,new Point(0,field.Height)); Snap(field.ContextMenuStrip,"edit");field.ContextMenuStrip.Close();
                        window.BeginInvoke(()=>Dialog("sessionPrivacy", p=>{
                            window.BeginInvoke(()=>Dialog("diagnostics"));
                            Find(p,"View log").PerformClick();
                        }));
                        Find(f,"Session privacy").PerformClick();
                    }));
                    Find(body,"Privacy").PerformClick();
                    window.BeginInvoke(()=>Dialog("shortcuts")); ShortcutGuide.Show(window);
                    using var viewer = new Viewer(false);
                    viewer.Show();
                    Snap(viewer,"viewer");
                    Find(viewer,"Maximize").PerformClick();
                    Find(viewer,"Restore").PerformClick();
                    var toolbar=viewer.Controls.OfType<FlowLayoutPanel>().Single();
                    var tools=Find(toolbar,"Zoom").ContextMenuStrip!;
                    var quality=Find(toolbar,"Stream quality").ContextMenuStrip!;
                    foreach (var menu in new[]{tools,quality})
                    {
                        menu.Show(viewer,new Point(40,80));
                        Snap(menu,menu==tools?"tools":"quality");
                        foreach(var item in menu.Items.OfType<ToolStripMenuItem>().Where(x=>x.HasDropDownItems))
                        {
                            item.ShowDropDown();Snap(item.DropDown,item.Text!.Split(':')[0]);item.HideDropDown();
                        }
                        menu.Close();
                    }
                    window.BeginInvoke(()=>Dialog("custom"));
                    tools.Items.OfType<ToolStripMenuItem>().Single(x=>x.Text=="Custom zoom…").PerformClick();
                    viewer.Close();
                    using var host = new SessionTools(window,true);
                    host.Open(); Snap(host,"host");
                    var chat=host.Controls.OfType<ChatView>().Single();
                    if (chat.Position.Max!=0) throw new Exception("Empty chat should not scroll");
                    for(int n=1;n<=25;n++)chat.Add(n%2==0?ChatView.Who.Mine:ChatView.Who.Theirs,$"Message {n}   Please check the shared screen.","10:15 AM");
                    if (chat.Position.Top!=chat.Position.Max || chat.Position.Max==0) throw new Exception("New messages should be in view");
                    void Wheel(int delta)=>typeof(Control).GetMethod("OnMouseWheel",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(chat,[new MouseEventArgs(MouseButtons.None,0,20,20,delta)]);
                    chat.ScrollTo(0); Wheel(-120);
                    if (chat.Position.Top==0) throw new Exception("Wheel did not move");
                    chat.ScrollTo(8); Snap(host,"chat");
                    chat.Add(ChatView.Who.Theirs,"A reply while reading older messages","10:16 AM");
                    if (chat.Position.Top!=8) throw new Exception("Reading place lost");
                    chat.ScrollTo(int.MaxValue);
                    if (chat.Position.Top!=chat.Position.Max) throw new Exception("End of transcript");
                    host.Hide();
                    window.BeginInvoke(()=>Dialog("confirm"));
                    if(FawnPrompt.Show(window,"Clear session history? Saved PCs and favorites will stay.","Fawntastiq",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)throw new Exception("Dismissed prompt accepted");
                    typeof(Home).GetMethod("OfferUpdate",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(window,[new Feed("",""),new Release("","1.2","Test release notes",12000,"")]);
                    Dialog("update");
                }
                Console.WriteLine("Window audit passed");
                window.Close();
            });
            Application.Run(window);
            return;
        }
        if(args.Contains("--drawer"))
        {
            using var self = new Device(false);
            using var peer = new Device(false);
            using var window = new Home(self, new LocalMail());
            window.Shown += (_, _) => window.BeginInvoke(() => {
                var now = DateTimeOffset.Now.AddHours(-2);
                var pc = window.book.Connected(peer.Make("view", self.Id, ""), now);
                pc.Name = "Studio PC"; pc.Group = "Work"; pc.Favorite = true;
                var usage = new Usage();
                foreach (bool mode in new[]{false,false,true,true,false}) usage.RecordMode(mode);
                if (usage.InitialControl != false || usage.ModeChanges != 2) throw new Exception("Mode changes");
                var old = new Visit(pc.Id, now, 54, false, true, "Private relay");
                if (!old.AccessSummary().StartsWith("Requested")) throw new Exception("Legacy history");
                for (int i=10;i>=1;i--) window.book.Finish(old with { Started=now.AddDays(-i) });
                window.book.Finish(old);
                window.book.Finish(old with { InitialControl = false, ModeChanges = 2 });
                window.book.Finish(old with { Incoming = true, InitialControl = true, ModeChanges = 1, Seconds = 117 });
                IEnumerable<Control> All(Control root) => root.Controls.Cast<Control>().SelectMany(c => All(c).Prepend(c));
                Button Button(string text) => All(window).OfType<Button>().Single(b => b.Text == text || b.AccessibleName == text);
                void Snap(Control target, string name)
                {
                    using var shot = new Bitmap(target.Width, target.Height);
                    target.DrawToBitmap(shot, target.ClientRectangle);
                    shot.Save("obj/" + name + ".png", ImageFormat.Png);
                }
                Button("Show devices and history").PerformClick();
                Button("Hide devices and history").PerformClick();
                Button("Show devices and history").PerformClick();
                Snap(window,"drawerLight");
                Button("Switch to dark mode").PerformClick();
                Snap(window,"drawerDark");
                var menu = window.DeviceMenu(Button("Groups and favorites"));
                Snap(menu,"drawerGroups");
                menu.Items.OfType<ToolStripMenuItem>().Single(item => item.Text == "Work").PerformClick();
                menu.Close();
                if (Button("Groups and favorites").Text != "Work") throw new Exception("Group filter");
                Button("History").PerformClick();
                var bar=All(window).OfType<FawnScroll>().Single();
                if (bar.Range().Max<100) throw new Exception("No drawer range");
                bar.ScrollTo(100);
                if (bar.Range().Top!=100) throw new Exception("Drawer drag");
                bar.ScrollTo(0);
                Snap(window,"drawerHistory");
                window.BeginInvoke(() => {
                    var summary=Application.OpenForms.OfType<FawnWindow>().Last();
                    if(summary.Controls.OfType<Button>().Any(b=>b.Text=="Close")) throw new Exception("Duplicate close");
                    Snap(summary,"summaryDark"); summary.CancelButton!.PerformClick();
                });
                All(window).OfType<DeviceRow>().First().PerformClick();
                window.Close();
                Console.WriteLine("Drawer and history passed");
            });
            Application.Run(window);
            return;
        }
        if(args.Contains("--themes"))
        {
            using var device = new Device(false);
            using var window = new Home(device, new LocalMail());
            window.Shown += (_, _) => window.BeginInvoke(() => {
                TestThemes(window);
                window.Controls.OfType<Button>().Single(x => x.AccessibleName == "Minimize").PerformClick();
                if (window.Visible) throw new Exception("Minimize to tray");
                Console.WriteLine("Live themes, settings and minimize to tray passed");
                window.Close();
            });
            Application.Run(window);
            return;
        }
        if(args.Contains("--video")){
            var budget=new VideoBudget();
            budget.Observe(40,1000);
            for(int i=0;i<3;i++)budget.Observe(180,1100+i*50);
            if(budget.Percent!=70)throw new Exception("No bitrate reduction");
            for(int i=0;i<200;i++)budget.Observe(45,1500+i*50);
            if(budget.Percent!=100)throw new Exception("No bitrate recovery");
            using var desktop=new Desktop();
            Desktop.AdaptiveTest=true;
            var qtest=new AdaptiveQuality();
            qtest.SetMode(1);if(qtest.Rate!=20||qtest.Current.Quality!=100)throw new Exception("Text mode");
            qtest.SetMode(2);if(qtest.Rate!=60)throw new Exception("Motion mode");
            qtest.SetRate(30);if(qtest.Rate!=30)throw new Exception("FPS override");
            foreach(string hw in new[]{"intel","auto","amd","cpu"}){
                bool cpu=hw=="cpu";
                Environment.SetEnvironmentVariable("DESKPAIR_ENCODER",hw);
                Console.WriteLine("Trying "+hw);
                Environment.SetEnvironmentVariable("DESKPAIR_SOFTWARE",cpu?"1":null);
                using var encoder=new ScreenEncoder();
                using var decoder=new ScreenDecoder();
                foreach(int w in new[]{1920,2560}){
                    Desktop.Source=new Size(w,w*9/16);
                    for(int j=0;j<45;j++){
                        var frame=encoder.Capture(desktop,new(2560,85,33),60,true,false,j<15?100:j<30?40:80)??throw new Exception("Missing video");
                        if(j==0||BitConverter.ToInt32(frame.Header,16)<0)Console.WriteLine($"Frame {j} engine {encoder.Engine}");
                        if(BitConverter.ToInt32(frame.Header)!=-6)throw new Exception("Expected H.264");
                        using var picture=decoder.Decode(Desktop.Source,BitConverter.ToInt32(frame.Header,16),frame.Body.ToArray());
                        if(picture==null||Math.Abs(picture.GetPixel(500,500).G-90)>12)throw new Exception("Bad decoded color");
                    }
                    Console.WriteLine($"{w} { (encoder.Hardware?encoder.Engine.ToString():"CPU") } H.264 decode GPU={decoder.Hardware} and rate changes passed");
                    if(cpu&&encoder.Hardware)throw new Exception("Software override ignored");
                }
            }
            return;
        }
        if(args.Contains("--quality")){StreamTest().GetAwaiter().GetResult();return;}
        var q=new AdaptiveQuality();
        if(q.Current.Width!=2560 || q.Rate!=60 || q.CaptureRate(4999)!=12 || q.CaptureRate(5000)!=1 || q.CaptureRate(0)!=60)
            throw new Exception("Native-first idle cadence");
        q.Select(5); q.Select(0);
        if(q.Current.Width!=2560)throw new Exception("Auto should reset to native");
        q = new AdaptiveQuality();
        long sample=1000;
        q.Observe(320,sample);
        if(q.Current.Width!=2560)throw new Exception("Single spike changed quality");
        for(int i=0;i<12;i++)q.Observe(330,sample+=400);
        Console.WriteLine($"Sustained delay: {q.Current}");
        if(q.Current.Width!=1024)throw new Exception("Quality cooldown");
        for(int i=0;i<8;i++)q.Observe(330,sample+=400);
        if(q.Current.Width!=640 || q.Current.Quality>=70 || q.Current.Delay<=48)throw new Exception("Slow link adaptation");
        Console.WriteLine($"Slow link: {q.Current}");
        if(!q.ReduceColor(60))throw new Exception("Color adaptation");
        var pixels=Enumerable.Repeat((byte)70,4*5*5).ToArray();
        pixels[49]=112;
        var output=new byte[pixels.Length];
        ScreenEncoder.Filter(pixels,output,5,true,false);
        if(output[49]<=112||pixels[49]!=112)throw new Exception("Sharpening");
        ScreenEncoder.Filter(pixels,output,5,false,true);
        if(output[0]!=68||output[1]!=70||output[2]!=68)throw new Exception("Color precision");
        var health=new LinkHealth();
        health.Sample(25);if(health.Grade(false)!="Good")throw new Exception("Good");
        health.Sample(160);if(health.Grade(false)!="Fair"||health.Grade(true)!="Poor")throw new Exception("Health");
        var wheel=new WheelBuffer();
        wheel.Add(-120);int sum=0,steps=0;
        while(wheel.Pending!=0){sum+=wheel.Take();steps++;}
        if(steps<2||sum!=-120)throw new Exception("Wheel delta lost");
        using(var desktop=new Desktop())
        using(var encoder=new ScreenEncoder()){
            var profile=new AdaptiveQuality.Profile(320,50,33);
            var initial=encoder.Capture(desktop,profile,30,false,true)!.Value;
            if(encoder.Capture(desktop,profile,30,false,false)!=null||encoder.Refine(50)!=null||encoder.Refine(100) is not {} detail||detail.Body.Length<=initial.Body.Length)throw new Exception("Still detail");
            encoder.Restart();if(encoder.Refine(100)!=null)throw new Exception("Stale refinement");
        }
        if(!Home.Diagnosis(new SocketException((int)SocketError.HostNotFound),false,false,false,false,false,false,false).Contains("DNS"))throw new Exception("DNS diagnosis");
        var routing=new SavedPc{RouteScore=-2,RouteSeen=DateTimeOffset.UtcNow};
        if(routing.RecentRoute!=-2)throw new Exception("Route history");
        routing.RouteSeen=routing.RouteSeen.AddDays(-16);if(routing.RecentRoute!=0)throw new Exception("Route expiry");
        Console.WriteLine("Color, sharpening, idle detail, link health, wheel, DNS diagnosis and route expiry passed");
        for(int i=0;i<160;i++)q.Observe(80,sample+=120);
        if(q.Current.Width!=2560||q.ReduceColor(60))throw new Exception("No quality recovery");
        Console.WriteLine($"Recovered: {q.Current}");
        using var signer=System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var old=new Signal("view","11111",Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow.ToUnixTimeSeconds(),Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo()),"");
        old=old with {Signature=Convert.ToBase64String(signer.SignData(old.Data(10),System.Security.Cryptography.HashAlgorithmName.SHA256))};
        if(!old.Valid("11111")||!old.Mismatch)throw new Exception("Version check");
        var scratch=Path.GetFullPath("obj/maintenance-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(scratch);
        var stale=Path.Combine(scratch,"settings.json.tmp");
        var keep=Path.Combine(scratch,"other.tmp");
        foreach(var f in new[]{stale,keep}){File.WriteAllText(f,"demo");File.SetLastWriteTimeUtc(f,DateTime.UtcNow.AddHours(-3));}
        Maintenance.Clean(scratch);
        if(File.Exists(stale)||!File.Exists(keep))throw new Exception("Cleanup scope");
        Diagnostics.Configure(stale,true);Diagnostics.Add(EventCode.Connected);
        if(!Diagnostics.Tail().Contains("Connected"))throw new Exception("Log");
        Diagnostics.Configure(stale,false);if(File.Exists(Path.Combine(scratch,"diagnostics.log")))throw new Exception("Log deletion");
        Console.WriteLine("Protocol mismatch, scoped cleanup and diagnostic controls passed");
        using var a=new Device(false);
        using var b=new Device(false);
        bool internet=args.Contains("--internet");
        Mailbox mail=args.Contains("--lan")?new Lan():internet?new Mailbox("dp-test-"+Guid.NewGuid().ToString("N")[..14]+"-"):new LocalMail();
        if(a.Id.Length!=5 || b.Id.Length!=5)throw new Exception("ID length");
        using var app=new Home(a,mail);
        app.Shown+=async (_,_)=>{
            try
            {
                using var limit=new CancellationTokenSource(200000);
                foreach (bool control in new[]{false,true})
                {
                    using var listener=new TcpListener(IPAddress.Loopback,0);
                    listener.Start();
                    using var viewer=new TcpClient();
                    await viewer.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
                    using var host=await listener.AcceptTcpClientAsync();
                    var access=new Access(control);
                    var send=Sharing.Run(host.GetStream(),control,limit.Token,access);
                    var s=viewer.GetStream();
                    var size=new byte[4];
                    await s.ReadExactlyAsync(size,limit.Token);
                    var bytes=new byte[BitConverter.ToInt32(size)];
                    await s.ReadExactlyAsync(bytes,limit.Token);
                    using var img=Image.FromStream(new MemoryStream(bytes));
                    if(img.Width!=320)throw new Exception();
                    await s.WriteAsync(new byte[]{2,65,0,0,0,0,0,0,0});
                    if(!control)
                    {
                        try{await send;throw new Exception();}
                        catch(IOException ex)when(ex.Message.Contains("View-only")){}
                        if(Desktop.Presses!=0)throw new Exception();
                    }
                    else
                    {
                        await Task.Delay(200);
                        if(Desktop.Presses!=1)throw new Exception();
                        if(args.Contains("--privacy")){
                            async Task TryInput(){
                                await s.WriteAsync(new byte[]{2,65,0,0,0,0,0,0,0});
                                await s.WriteAsync(new byte[]{2,255,255,255,255,0,0,0,0});
                                await Task.Delay(180);
                            }
                            access.Inputs(false,true);await TryInput();
                            if(Desktop.Presses!=1||Desktop.Clicks!=1)throw new Exception("Mouse policy");
                            access.Inputs(true,false);await TryInput();
                            if(Desktop.Presses!=2||Desktop.Clicks!=1)throw new Exception("Keyboard policy");
                            access.Privacy(true);await TryInput();
                            if(Desktop.Presses!=2||Desktop.Clicks!=1)throw new Exception("Paused input");
                            Console.WriteLine("Host enforced independent mouse and keyboard limits");
                        }
                        viewer.Close();
                        try{await send;}catch(IOException){}
                    }
                    Console.WriteLine($"Synthetic JPEG and control={control} passed");
                }
                if(args.Contains("--trust")){await CheckTrust(app,a,b,mail,limit.Token);Environment.ExitCode=0;app.Close();return;}
                await CheckWindows(app,b,mail,internet,false,limit.Token);
                if(!internet){
                    await Task.Delay(2600);
                    await CheckWindows(app,b,mail,false,true,limit.Token);
                }
                Environment.ExitCode=0;
            }
            catch(Exception e){Console.WriteLine(e);Environment.ExitCode=1;}
            app.Close();
        };
        Application.Run(app);
    }

    static async Task StreamTest()
    {
        using var timeout=new CancellationTokenSource(25000);
        var ct=timeout.Token;
        Desktop.AdaptiveTest=true;
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        using var receiver=new TcpClient();
        await receiver.ConnectAsync((IPEndPoint)listener.LocalEndpoint,ct);
        using var host=await listener.AcceptTcpClientAsync(ct);
        var task=Sharing.Run(host.GetStream(),false,ct);
        var stream=receiver.GetStream();
        bool impaired=true;
        int previous=0;
        while(true)
        {
            var size=new byte[4];
            await stream.ReadExactlyAsync(size,ct);
            byte[] frame=new byte[BitConverter.ToInt32(size)];
            await stream.ReadExactlyAsync(frame,ct);
            using var image=Image.FromStream(new MemoryStream(frame));
            if(image.Width!=previous)Console.WriteLine($"Decoded frame: {image.Width} x {image.Height}");
            if(previous==0 && image.Width!=2560)throw new Exception("initial size");
            previous=image.Width;
            if(image.Width==1024)impaired=false;
            if(!impaired && image.Width==2560)break;
            if(impaired)await Task.Delay(220,ct);
            await stream.WriteAsync(new byte[9],ct);
        }
        timeout.Cancel();
        try{await task;}catch(OperationCanceledException){}
        Console.WriteLine("Delayed ACK stream test passed");
    }
    static async Task CheckTrust(Home app,Device a,Device b,Mailbox mail,CancellationToken ct)
    {
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        Environment.SetEnvironmentVariable("DESKPAIR_RELAY",listener.LocalEndpoint.ToString());
        using var other=new Home(b,mail);
        // Started the way sign-in starts it: in the tray, with no window.
        typeof(Home).GetField("startHidden",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.SetValue(other,true);
        other.Opacity=0;
        other.Show();
        // The window hides itself from its Shown event, which Windows Forms raises on the next turn.
        for(int i=0;i<100&&other.Visible;i++)await Task.Delay(20,ct);
        if(other.Visible)throw new Exception("Quiet start showed the window");
        using var shortcut=new EventWaitHandle(false,EventResetMode.AutoReset);
        other.ShowWhenSignalled(shortcut);
        var woken=new List<string>();
        app.SendWake=other.SendWake=adapters=>woken.AddRange(adapters);
        app.WakeRetry=other.WakeRetry=TimeSpan.FromMilliseconds(300);
        string? startup=null;
        other.ReadStartup=()=>startup;other.WriteStartup=value=>startup=value;
        var links=new List<TcpClient>();
        _=Relay();
        async Task Relay()
        {
            var header=new byte[17];
            while(true)
            {
                var first=await listener.AcceptTcpClientAsync(ct);
                await first.GetStream().ReadExactlyAsync(header,ct);
                await first.GetStream().WriteAsync(new byte[]{1},ct);
                var second=await listener.AcceptTcpClientAsync(ct);
                await second.GetStream().ReadExactlyAsync(header,ct);
                await first.GetStream().WriteAsync(new byte[]{2},ct);
                links.Add(first);links.Add(second);
                _=Task.WhenAny(first.GetStream().CopyToAsync(second.GetStream(),ct),second.GetStream().CopyToAsync(first.GetStream(),ct))
                    .ContinueWith(_=>{first.Dispose();second.Dispose();});
            }
        }
        static Control[] Body(Home f)=>f.Controls[0].Controls.Cast<Control>().ToArray();
        static bool Has(Home f,string text)=>Body(f).Any(x=>x.Text==text||x.AccessibleName==text);
        static void Click(Home f,string label)=>Body(f).OfType<Button>().Single(x=>x.Text==label||x.AccessibleName==label).PerformClick();
        async Task Until(Func<bool> condition,string what)
        {
            for(int i=0;i<400;i++){ if(condition())return; await Task.Delay(25,ct); }
            throw new Exception(what+" "+string.Join("|",Body(app).Concat(Body(other)).OfType<Label>().Select(x=>x.Text)));
        }
        static Viewer? Watching()=>Application.OpenForms.OfType<Viewer>().SingleOrDefault();
        static Form? Question()=>Application.OpenForms.Cast<Form>().SingleOrDefault(f=>f.Text.EndsWith("Trust")&&f.Visible);
        static T Field<T>(object owner,string name)=>(T)owner.GetType().GetField(name,System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(owner)!;
        Button? Tool(string text)=>Watching()?.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>().SingleOrDefault(x=>x.AccessibleName==text&&x.Enabled);
        async Task Use(string button){await Until(()=>Tool(button)!=null,button);Tool(button)!.PerformClick();}
        async Task Connect(Home from,Home to)
        {
            await Task.Delay(2700,ct);
            await Until(()=>Has(from,"Connect"),"home page");
            Body(from).OfType<TextBox>().Single().Text=to.Id;
            Click(from,"Connect");
        }
        async Task Stop(Home host)
        {
            Click(host,"Stop sharing");
            await Until(()=>Watching()==null&&Has(app,"Connect")&&Has(other,"Connect"),"stopped");
        }
        await Until(()=>Has(app,"Online")&&Has(other,"Online"),"online");
        shortcut.Set();
        await Until(()=>other.Visible&&other.Opacity==1,"shortcut shows the running app");
        Console.WriteLine("Quiet start stayed in the tray until the app was opened again");

        // A first, ordinary session.
        await Connect(other,app);
        await Until(()=>Has(app,"Allow viewing"),"approval");
        Click(app,"Allow viewing");
        await Until(()=>Watching()?.Controls.OfType<PictureBox>().Single().Image!=null,"viewer");
        if(Question()!=null)throw new Exception("Trust offered without trust");
        var hostTools=Field<SessionTools>(app,"hostTools");
        var viewerTools=Field<SessionTools>(Watching()!,"tools");
        var source=new TestSound();var sink=new TestSound();
        hostTools.CreateAudio=()=>source;viewerTools.CreateAudio=()=>sink;

        if(hostTools.Visible)throw new Exception("Chat open before any message");
        viewerTools.Controls.OfType<TextBox>().Single().Text="Hello";
        viewerTools.Chat();
        await Until(()=>hostTools.Visible,"chat opens on a message");
        if(hostTools.ContainsFocus)throw new Exception("Chat took the keyboard");
        hostTools.Hide();
        Console.WriteLine("Incoming chat opened without taking focus");

        viewerTools.Choice(SessionTools.Share.Audio).Checked=true;
        await Until(()=>Has(app,"Share sound"),"audio request");
        if(source.Write!=null)throw new Exception("Audio before consent");
        Click(app,"Share sound");
        await Until(()=>source.Write!=null&&!Has(app,"Share sound"),"audio shared");
        source.Write!([1,2,3,4]);
        await Until(()=>sink.Received!=null,"audio heard");
        viewerTools.Choice(SessionTools.Share.Audio).Checked=false;
        await Until(()=>source.Write==null,"audio off");
        viewerTools.Choice(SessionTools.Share.Audio).Checked=true;
        await Until(()=>source.Write!=null,"audio back without asking");
        if(Has(app,"Share sound"))throw new Exception("Asked again for audio");
        if(!source.Stereo)throw new Exception("Expected stereo between two current builds");
        Console.WriteLine("System audio request, consent and re-enable passed");

        await Use("Request control");
        await Until(()=>Has(app,"Allow control"),"first control request");
        Click(app,"Allow control");
        await Use("Switch to view only");
        await Use("Request control");
        await Until(()=>Tool("Switch to view only")!=null,"control without asking");
        if(Has(app,"Allow control"))throw new Exception("Asked twice");
        Console.WriteLine("One approval covered later switches");

        viewerTools.Choice(SessionTools.Share.Text).Checked=true;hostTools.Choice(SessionTools.Share.Text).Checked=true;
        source.Write=null;sink.Received=null;
        var window=Watching();
        foreach(var link in links)link.Dispose();
        await Until(()=>source.Write!=null&&Tool("Switch to view only")!=null||source.Write!=null&&Tool("Request control")!=null,"sharing resumes after a drop");
        source.Write!([5,6]);
        await Until(()=>sink.Received!=null,"audio heard again");
        if(Watching()!=window||Has(app,"Share sound")||!hostTools.Choice(SessionTools.Share.Text).Checked||!viewerTools.Choice(SessionTools.Share.Text).Checked)
            throw new Exception("Sharing was not restored");
        Console.WriteLine("A dropped connection came back with audio and clipboard still on");
        if(other.book.Find(app.Id)!.Adapters.SingleOrDefault()!="020000000001"||app.book.Find(other.Id)!.Adapters.Count!=1)throw new Exception("Adapter address not saved");
        await Stop(app);

        // The first request is lost, as it would be while the other PC sleeps.
        woken.Clear();((LocalMail)mail).DropRequests=1;
        await Connect(other,app);
        await Until(()=>Has(app,"Decline"),"request repeated after waking");
        if(!woken.Contains("020000000001"))throw new Exception("No wake packet");
        Click(app,"Decline");
        await Until(()=>Has(other,"Connect"),"declined after wake");
        var magic=Wake.Packet("020000000001");
        if(magic.Length!=102||magic[5]!=0xFF||magic[6]!=2||magic[101]!=1)throw new Exception("Magic packet");
        Console.WriteLine("A sleeping PC was sent a wake packet and asked again");

        // Only this side trusts: the other PC gets in, but not the other way round.
        app.book.Find(other.Id)!.UnattendedPair=a.Public+"."+b.Public;
        other.book.Find(app.Id)!.NoTrustPrompt=true;
        await Connect(app,other);
        await Until(()=>Has(other,"Decline"),"one-way trust must still ask the other way");
        Click(other,"Decline");
        await Until(()=>Has(app,"Connect"),"declined");
        other.book.Find(app.Id)!.NoTrustPrompt=false;
        Console.WriteLine("Trust stayed one-way");

        await Connect(other,app);
        await Until(()=>Watching()!=null,"trusted viewer");
        if(Has(app,"Decline"))throw new Exception("Trusted PC was asked to wait");
        await Until(()=>Question()!=null,"trust-back question");
        hostTools=Field<SessionTools>(app,"hostTools");
        source=new TestSound();hostTools.CreateAudio=()=>source;
        Field<SessionTools>(Watching()!,"tools").CreateAudio=()=>new TestSound();
        Field<SessionTools>(Watching()!,"tools").Choice(SessionTools.Share.Audio).Checked=true;
        await Until(()=>source.Write!=null,"trusted audio");
        await Use("Request control");
        await Until(()=>Tool("Switch to view only")!=null,"trusted control");
        using(var shot=new Bitmap(Question()!.Width,Question()!.Height)){Question()!.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));shot.Save("obj/trust.png",ImageFormat.Png);}
        var yes=new System.Windows.Forms.Timer{Interval=300};
        yes.Tick+=(_,_)=>{
            var prompt=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text=="Start with Windows?");
            if(prompt==null)return;
            yes.Stop();prompt.Controls.OfType<Button>().Single(x=>x.Text=="Yes").PerformClick();
        };
        yes.Start();
        Question()!.Controls.OfType<Button>().Single(x=>x.Text=="Trust back").PerformClick();
        if(startup==null||!startup.EndsWith(" --tray"))throw new Exception("Start with Windows not offered");
        if(other.book.Find(app.Id)!.UnattendedPair!=b.Public+"."+a.Public)throw new Exception("Trust back not saved");
        Console.WriteLine("Trusted PC connected unattended and was offered trust back");
        await Stop(app);

        await Connect(app,other);
        await Until(()=>Watching()!=null,"reverse direction");
        if(Has(other,"Decline")||Question()!=null)throw new Exception("Mutual trust still prompted");
        await Stop(other);
        Console.WriteLine("Mutual trust connects both ways");

        SendMessage(app.Handle,0x112,0xF060,0);
        await Until(()=>!app.Visible,"close to tray");
        if(app.IsDisposed)throw new Exception("Close exited the app");
        await Connect(other,app);
        await Until(()=>Watching()!=null&&app.Visible,"connect to a PC in the tray");
        SendMessage(app.Handle,0x112,0xF060,0);
        if(app.Visible||Watching()==null)throw new Exception("Closing ended the session");
        other.Invoke(()=>Watching()!.Close());
        await Until(()=>Watching()==null&&Has(other,"Connect"),"viewer closed");
        Console.WriteLine("Close kept the app running in the tray");
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern nint SendMessage(nint window,int message,nint wParam,nint lParam);
    static async Task CheckWindows(Home app,Device bDevice,Mailbox mail,bool internet,bool control,CancellationToken ct)
    {
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        Environment.SetEnvironmentVariable("DESKPAIR_RELAY",internet?null:listener.LocalEndpoint.ToString());
        using var other=new Home(bDevice,mail is Lan ? new Lan():mail);
        bool cycle=Environment.GetCommandLineArgs().Contains("--cycle");
        bool failTunnel=cycle||Environment.GetCommandLineArgs().Contains("--fallback")||Environment.GetCommandLineArgs().Contains("--stall");
        app.FailFirstTunnel=failTunnel;
        if(Environment.GetCommandLineArgs().Contains("--tools")){
            var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
            ((AppOptions)typeof(Home).GetField("options",flags)!.GetValue(other)!).RememberFiles=true;
        }
        other.Show();
        bool privacy=Environment.GetCommandLineArgs().Contains("--privacy")&&mail is LocalMail;
        bool management=Environment.GetCommandLineArgs().Contains("--devices")&&mail is LocalMail&&!control;
        TcpClient? cable=null;
        var relay=internet||mail is Lan?Task.CompletedTask:Relay();
        async Task Relay()
        {
            using var a=await listener.AcceptTcpClientAsync(ct);
            cable=a;
            var x=a.GetStream();
            var header=new byte[17];
            await x.ReadExactlyAsync(header,ct);
            await x.WriteAsync(new byte[]{1},ct);
            using var b=await listener.AcceptTcpClientAsync(ct);
            var y=b.GetStream();
            await y.ReadExactlyAsync(header,ct);
            await x.WriteAsync(new byte[]{2},ct);
            await Task.WhenAny(x.CopyToAsync(y,ct),y.CopyToAsync(x,ct));
        }
        static Control[] Body(Home f)=>f.Controls[0].Controls.Cast<Control>().ToArray();
        async Task Until(Func<bool> condition,string description)
        {
            for(int i=0;i<(internet?4800:400);i++){
                if(condition())return;
                await Task.Delay(25,ct);
            }
            throw new Exception(description+" "+string.Join("|",Body(app).Concat(Body(other)).OfType<Label>().Select(x=>x.Text)));
        }
        static void Click(Home f,string label)=>Body(f).OfType<Button>().Single(x=>x.Text==label||x.AccessibleName==label).PerformClick();

        await Until(()=>Body(app).Any(x=>x.Text is "Online" or "Local") && Body(other).Any(x=>x.Text is "Online" or "Local"),"online");
        Console.WriteLine("Both IDs online");
        bool convenience=management&&Environment.GetCommandLineArgs().Contains("--convenience");
        bool Holding(Home home)=>(bool)typeof(Home).GetField("holding",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(home)!;
        if(convenience){
            TestThemes(app);
            app.WindowState=FormWindowState.Minimized;
            await Until(()=>!app.Visible,"tray minimize");
            Console.WriteLine("Settings, theme switch and tray passed");
        }
        if(management){
            var field=Body(other).OfType<TextBox>().Single();field.Text="99999";
            if(other.PasteId("bad")||!other.PasteId(" "+app.Id[..2]+"-"+app.Id[2..]+" ")||field.Text!=app.Id)throw new Exception("Paste");
            Console.WriteLine("Formatted ID paste passed");
        }else Body(other).OfType<TextBox>().Single().Text=app.Id;
        if(control) Click(other,"Remote control");
        if(management){
            var input=Body(other).OfType<TextBox>().Single();
            typeof(Control).GetMethod("OnKeyDown",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(input,[new KeyEventArgs(Keys.Enter)]);
        }else Click(other,"Connect");
        await Until(()=>Body(app).Any(c=>c.Text=="Decline") && Body(other).Any(c=>c.Text=="Waiting for approval"),"approval");
        if(!Body(other).Any(x=>x.Text==Body(app).Single(t=>t.Text.StartsWith("Caller key")).Text))throw new Exception("Caller mismatch");
        Console.WriteLine("Request arrived");
        if(convenience&&(!app.Visible||app.WindowState!=FormWindowState.Normal||Holding(app)))throw new Exception("Tray restore");
        if(Application.OpenForms.OfType<Viewer>().Any())throw new Exception("Early sharing");
        void Preview(Form f,string name){
            var panel=f.Controls[0];
            using var shot=new Bitmap(panel.Width,panel.Height);
            panel.DrawToBitmap(shot,panel.ClientRectangle);
            shot.Save("obj/"+name+".png",ImageFormat.Png);
        }
        if(privacy){
            Preview(app,control?"known":"unknown");
            if(!Body(app).Any(x=>x.Text==(control?"Key matched":"First contact")))throw new Exception("Identity state");
            if(control){
                Body(app).OfType<CheckBox>().Single(x=>x.Text=="Keyboard").Checked=false;
                Body(app).OfType<CheckBox>().Single(x=>x.Text=="File transfers").Checked=false;
            }
        }
        if(!internet && !control){
            Click(app,"Decline");
            await Until(()=>Body(other).Any(x=>x.Text=="Request declined"),"declined");
            if(Application.OpenForms.OfType<Viewer>().Any())throw new Exception("Sharing after rejection");
            if(other.book.History.Count!=0||other.book.Recent.Any())throw new Exception("Decline recorded");
            Console.WriteLine("Decline passed");
            await Task.Delay(2600,ct);
            Click(other,"Connect");
            await Until(()=>Body(app).Any(x=>x.Text=="Decline"),"second request");
        }
        Click(app,control?"Allow control":"Allow viewing");
        await Until(()=>Application.OpenForms.OfType<Viewer>().Any(f=>f.Controls.OfType<PictureBox>().Any(p=>p.Image?.Width==320)),"viewer");
        var viewer=Application.OpenForms.OfType<Viewer>().Single();
        Console.WriteLine($"Connected via {app.Route} / {other.Route}");
        if(internet && (app.Route!=other.Route || app.Route!=(failTunnel?"Direct WebRTC":"Cloudflare"))) throw new Exception("Unexpected transport");
        Button? Tool(string text)=>viewer.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>().SingleOrDefault(x=>(x.Text==text||x.AccessibleName==text)&&x.Enabled);
        async Task Switch(string button)
        {
            await Until(()=>Tool(button)!=null,button);
            Tool(button)!.PerformClick();
        }
        var bar=viewer.Controls.OfType<FlowLayoutPanel>().Single();
        var labels=bar.Controls.OfType<Panel>().Concat(viewer.Controls.OfType<Panel>()).SelectMany(panel=>panel.Controls.OfType<Label>());
        static ToolStripMenuItem Option(ContextMenuStrip menu, string group, int choice) =>
            (ToolStripMenuItem)((ToolStripMenuItem)menu.Items[group]!).DropDownItems[choice];
        var menu=Tool("Stream quality")!.ContextMenuStrip!;
        if(convenience){
            app.NetworkRefresh(false);
            app.NetworkRefresh(true);
            other.NetworkRefresh(true);
            await Until(()=>labels.Any(l=>l.AccessibleDescription?.Contains("Good")==true||l.AccessibleDescription?.Contains("Fair")==true),"Health reading");
            if(!viewer.Visible)throw new Exception("Window lost");
            Console.WriteLine("Network refresh preserved session and health samples");
        }
        if(convenience&&(!Holding(app)||!Holding(other)))throw new Exception("Sleep hold");
        {
            var picture=viewer.Controls.OfType<RemoteScreen>().Single();
            Desktop.Blocked=true;
            await Until(()=>picture.Blocked,"locked screen notice");
            using(var shot=new Bitmap(picture.Width,picture.Height)){picture.DrawToBitmap(shot,picture.ClientRectangle);shot.Save("obj/locked.png",ImageFormat.Png);}
            await Task.Delay(1500,ct);
            if(!viewer.Visible||!picture.Blocked)throw new Exception("Locked session lost");
            Desktop.Blocked=false;
            await Until(()=>!picture.Blocked,"picture after unlock");
            Console.WriteLine("Locked host screen showed a notice and recovered");
        }
        bool ui=Environment.GetCommandLineArgs().Contains("--toolbar")&&!control;
        if(!control){
            // Auto-hide is on by default and a hidden toolbar ignores clicks, so pin it for these checks.
            Tool("Customize toolbar")!.ContextMenuStrip!.Items[0].PerformClick();
            await Until(()=>labels.Any(l=>l.Text.Contains("320 × 200")&&l.Text.Contains("FPS")&&l.Text.Contains("ms")&&!l.Text.Contains("—")),"initial metrics");
            Console.WriteLine(string.Join(" | ",labels.Select(l=>l.Text)));
            void Snapshot(Control surface,string name)
            {
                using var bitmap=new Bitmap(surface.Width,surface.Height);
                surface.DrawToBitmap(bitmap,surface.ClientRectangle);
                bitmap.Save("obj/"+name+".png",ImageFormat.Png);
            }
            if(Environment.GetCommandLineArgs().Contains("--tools")){
                var actions=Tool("Displays")!.ContextMenuStrip!;
                Tool("Displays")!.PerformClick();await Task.Delay(200,ct);
                Snapshot(actions,"actions");actions.Close();
                Tool("Chat")!.PerformClick();
                Click(app,"Chat");
                var a=app.OwnedForms.OfType<SessionTools>().Single();
                var b=viewer.OwnedForms.OfType<SessionTools>().Single();
                ChatView History(SessionTools f)=>f.Controls.OfType<ChatView>().Single();
                void Say(SessionTools f,string text){
                    f.Controls.OfType<TextBox>().Single().Text=text;
                    f.Chat();
                }
                Say(a,"Ready when you are.");
                await Until(()=>History(b).Text.Contains("Ready when"),"Chat from host");
                Say(b,"I can see the screen.");
                await Until(()=>History(a).Text.Contains("see the screen"),"Chat reply");
                Snapshot(b,"session");
                Say(a,"Can you open the report from yesterday?");
                Say(a,"It should be in your Downloads folder, the one with a very long name_without_any_spaces_at_all_2026.");
                await Until(()=>History(b).Text.Contains("report from yesterday")&&History(b).Text.Contains("without_any"),"More chat");
                Say(b,"Found it.");
                await Until(()=>History(a).Text.Contains("Found it."),"Reply");
                if(History(b).Bottom>b.Controls.OfType<Button>().Single(x=>x.Text=="Send").Top)throw new Exception("Chat covers its message box");
                Snapshot(b,"chat");
                bool wasLight=Style.Light;Style.Light=!wasLight;
                b.BackColor=Style.BG;History(b).Invalidate();Snapshot(History(b),"chat-other");
                Style.Light=wasLight;b.BackColor=Style.BG;
                if(a.Controls.OfType<CheckBox>().Any() || b.Controls.OfType<CheckBox>().Any()) throw new Exception("Chat must stand alone");
                if(app.TopMost || Body(app).Any(c=>c.AccessibleName=="Collapse toolbar"))throw new Exception("Floating host controls");
                {
                    var view=bar.Controls.OfType<KeyButton>().Single(k=>k.Segment==1);var steer=bar.Controls.OfType<KeyButton>().Single(k=>k.Segment==2);
                    if(view.Right!=steer.Left||view.Selected==steer.Selected)throw new Exception("View and control switch");
                    if(view.Caption!=""&&(view.Caption,steer.Caption)!=(view.Selected?("Viewing","Control"):("View","Controlling")))throw new Exception($"Switch wording {view.Caption} {steer.Caption}");
                    if(bar.Controls.OfType<KeyButton>().Single(k=>k.AccessibleName=="Connection details").Mark.IsEmpty)throw new Exception("Connection light");
                    Snapshot(bar,"toolbar");
                    foreach(var turn in new[]{1,2})
                    {
                        bool was=Style.Light;
                        bar.Controls.OfType<KeyButton>().Single(k=>k.AccessibleName=="Dark or light mode").PerformClick();
                        var timer=bar.Controls.OfType<Panel>().First().Controls.OfType<Label>().Single(x=>x.AccessibleName=="Session duration");
                        if(Style.Light==was || bar.BackColor!=Style.BG || timer.ForeColor!=Style.Muted)throw new Exception("Toolbar theme switch");
                        if(turn==1)Snapshot(bar,"toolbar-other");
                    }
                }
                Tool("Collapse toolbar")!.PerformClick();
                if(bar.Controls.Cast<Control>().Count(c=>c.Visible)!=1 || bar.Dock!=DockStyle.None)throw new Exception("Viewer collapse");
                using(var shot=new Bitmap(bar.Width,bar.Height))
                {
                    bar.DrawToBitmap(shot,bar.ClientRectangle);
                    if(bar.Region!=null || shot.GetPixel(0,shot.Height-1)==shot.GetPixel(shot.Width/4,shot.Height/2))throw new Exception("Folded toolbar shape");
                    shot.Save("obj/folded.png",ImageFormat.Png);
                }
                Tool("Expand toolbar")!.PerformClick();
                if(bar.Controls.OfType<KeyButton>().Any(k=>k.TabUnder!=null))throw new Exception("Toolbar still a tab after expanding");
                Console.WriteLine("Two-way chat passed");
                uint ra=0,rb=0;
                string first="unshared",second="private";
                a.Revision=()=>ra;a.ReadText=()=>first;a.WriteText=t=>{first=t;ra++;};
                b.Revision=()=>rb;b.ReadText=()=>second;b.WriteText=t=>{second=t;rb++;};
                CheckBox Sync(SessionTools t)=>t.Choice(SessionTools.Share.Text);
                Sync(a).Checked=true;ra++;await Task.Delay(500,ct);if(!b.ShareState(SessionTools.Share.Text).Asked)throw new Exception("Share request not shown");
                if(second!="private")throw new Exception("Clipboard leaked before agreement");
                Sync(b).Checked=true;await Task.Delay(500,ct);
                if(second!="private")throw new Exception("Clipboard transmitted prior content");
                first=new string('x',65537);ra++;
                await Until(()=>History(a).Text.Contains("65,536"),"text warning");
                if(second!="private")throw new Exception("Oversize text sent");
                first="Fresh copy";ra++;
                await Until(()=>second==first,"Copy from host");
                second="Reply";rb++;
                await Until(()=>first==second,"Copy from viewer");
                Sync(a).Checked=false;await Task.Delay(300,ct);second="Stopped";rb++;await Task.Delay(500,ct);
                int cleared=0;
                a.ClearShared=b.ClearShared=true;a.ClearClipboard=b.ClearClipboard=()=>cleared++;
                b.ClearReceived();if(cleared!=0)throw new Exception("Local copy lost");
                a.ClearReceived();if(cleared!=1)throw new Exception("Received copy retained");
                if(first=="Stopped")throw new Exception("Clipboard revocation");
                Sync(b).Checked=false;
                Console.WriteLine("Clipboard agreement, two directions and revocation passed");
                CheckBox Images(SessionTools t)=>t.Choice(SessionTools.Share.Images);
                int images=0;
                a.ReadPicture=()=>{
                    var image=new Bitmap(360,200);using var canvas=Graphics.FromImage(image);canvas.Clear(Color.Magenta);
                    var rnd=new Random(14);
                    for(int k=0;k<30000;k++)image.SetPixel(rnd.Next(1,360),rnd.Next(200),Color.FromArgb(rnd.Next(0xffffff)));
                    return image;
                };
                b.ReadPicture=()=>null;
                b.WritePicture=image=>{if(((Bitmap)image).GetPixel(0,0).ToArgb()==Color.Magenta.ToArgb())images++;rb++;};
                Images(a).Checked=true;ra++;await Task.Delay(320,ct);
                Images(b).Checked=true;await Task.Delay(450,ct);
                if(images!=0)throw new Exception("Image before consent");
                ra++;await Until(()=>images==1,"Image sync");
                Images(b).Checked=false;ra++;await Task.Delay(500,ct);Images(a).Checked=false;
                if(images!=1)throw new Exception("Image after revocation");
                Console.WriteLine("Image consent, multi-packet sync, revocation and oversized text passed");
                string folder=Path.Combine("obj","test-"+Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                string original=Path.Combine(folder,"sample.bin");
                var bytes=new byte[190345];new Random(25).NextBytes(bytes);File.WriteAllBytes(original,bytes);
                Button FileButton(SessionTools f,string label)=>f.Tray.Controls.OfType<Button>().Single(x=>x.Text==label);
                foreach(bool reverse in new[]{false,true}){
                    var sender=reverse?a:b;var receiver=reverse?b:a;
                    string copy=Path.Combine(folder,reverse?"reverse.bin":"forward.bin");
                    sender.Offer(original);
                    await Until(()=>FileButton(receiver,"Accept").Enabled,"File offer");
                    if(File.Exists(copy))throw new Exception("Unapproved save");
                    receiver.Accept(copy);
                    await Until(()=>!FileButton(sender,"Cancel").Enabled,"Transfer complete");
                    if(!bytes.SequenceEqual(File.ReadAllBytes(copy)))throw new Exception("Wrong contents");
                }
                a.Offer(original);await Until(()=>FileButton(b,"Accept").Enabled,"Decline offer");
                b.Open();await Task.Delay(100,ct);
                Button InChat(SessionTools f,string label)=>f.Controls.OfType<Button>().Single(x=>x.Text==label);
                if(!InChat(b,"Accept").Visible||!InChat(b,"Decline").Visible||!History(b).Text.Contains("sample.bin"))throw new Exception("Offer in chat");
                using(var shot=new Bitmap(b.Width,b.Height)){b.DrawToBitmap(shot,new Rectangle(Point.Empty,b.Size));shot.Save("obj/chat-offer.png",ImageFormat.Png);}
                FileButton(b,"Decline").PerformClick();
                await Until(()=>!FileButton(a,"Cancel").Enabled,"Cancel propagated");
                a.Offer(original);await Until(()=>FileButton(b,"Accept").Enabled,"Collision offer");
                b.Accept(original);await Until(()=>!FileButton(a,"Cancel").Enabled,"Overwrite refused");
                if(!bytes.SequenceEqual(File.ReadAllBytes(original)))throw new Exception("Overwrite");
                string empty=Path.Combine(folder,"empty.bin"),emptyCopy=Path.Combine(folder,"empty-copy.bin");
                File.WriteAllBytes(empty,[]);
                a.Offer(empty);await Until(()=>FileButton(b,"Accept").Enabled,"Empty offer");
                b.Accept(emptyCopy);await Until(()=>!FileButton(a,"Cancel").Enabled,"Empty file");
                if(new FileInfo(emptyCopy).Length!=0)throw new Exception("Empty file contents");
                await Until(()=>History(a).Text.Contains("empty.bin   Sent"),"Sent in chat");
                if(InChat(b,"Accept").Visible||!History(b).Text.Contains("Saved"))throw new Exception("Saved in chat "+History(b).Text);
                using(var shot=new Bitmap(b.Width,b.Height)){b.DrawToBitmap(shot,new Rectangle(Point.Empty,b.Size));shot.Save("obj/chat-files.png",ImageFormat.Png);}
                // Their clicks must not reach this app's own buttons, apart from minimizing.
                var chatButtons=b.Controls.OfType<Button>().ToArray();
                if(!b.Guards(b.Handle)||!b.Guards(chatButtons.First(x=>x.Visible).Handle)||b.Guards(0))throw new Exception("Own window guard");
                b.Hide();
                string? shown=null;b.ShowFolder=path=>shown=path;
                b.Reveal(SessionTools.Section.Files);FileButton(b,"Open folder").PerformClick();
                if(shown==null||Path.GetFileName(shown)!="Fawntastiq")throw new Exception("Open folder");
                b.Reveal(SessionTools.Section.None);
                Console.WriteLine("Bidirectional files, cancellation and overwrite protection passed");
                string root=Path.GetFullPath(Path.Combine(folder,"package")),dest=root+"-received";
                Directory.CreateDirectory(Path.Combine(root,"nested","empty"));
                File.Copy(original,Path.Combine(root,"nested","contents"));
                a.Offer(root);
                await Until(()=>FileButton(b,"Accept").Enabled,"Folder offer");
                b.Accept(dest);
                await Until(()=>!FileButton(a,"Cancel").Enabled,"Folder saved");
                if(!Directory.Exists(Path.Combine(dest,"nested","empty"))||!bytes.SequenceEqual(File.ReadAllBytes(Path.Combine(dest,"nested","contents"))))throw new Exception("Folder data");
                var badZip=root+".zip";
                using(var archive=System.IO.Compression.ZipFile.Open(badZip,System.IO.Compression.ZipArchiveMode.Create))archive.CreateEntry("../escape");
                try{FolderPackage.Unpack(badZip,root+"-bad",ct);throw new Exception("Unsafe archive accepted");}catch(InvalidDataException){}
                Console.WriteLine("Nested and empty folders, archive traversal protection passed");
                using(var sender=new SessionTools(app,true))
                using(var receiver=new SessionTools(other,false)){
                    var queue=new Queue<(SessionTools Target,byte[] Payload)>();
                    void AttachPair(){
                        sender.Attach(p=>{queue.Enqueue((receiver,p[8..]));return true;});
                        receiver.Attach(p=>{queue.Enqueue((sender,p[9..]));return true;});
                    }
                    int transmitted=0;
                    async Task Pump(int maximum=100){
                        while(maximum-->0&&queue.TryDequeue(out var item)){
                            if(item.Payload[0]==6)transmitted+=item.Payload.Length-1;
                            await item.Target.Receive(new MemoryStream(item.Payload),item.Payload.Length,ct);
                        }
                    }
                    AttachPair();await Pump();
                    sender.Offer(original);await Pump();
                    string resumed=Path.GetFullPath(Path.Combine(folder,"resumed.bin"));
                    receiver.Accept(resumed);await Pump(3);
                    if(transmitted!=2*49152)throw new Exception("Transfer interruption timing "+transmitted);
                    sender.Detach();receiver.Detach();queue.Clear();AttachPair();await Pump();
                    if(transmitted!=bytes.Length||!File.ReadAllBytes(resumed).SequenceEqual(bytes))throw new Exception("Resume repeated or lost bytes");
                    Console.WriteLine("Reattached transfer resumed from the exact saved offset");
                    // A link with 100 ms each way, so that waiting for every reply would be slow.
                    sender.Detach();receiver.Detach();
                    var late=new Queue<(long Due,SessionTools Target,byte[] Payload)>();
                    sender.Attach(p=>{late.Enqueue((Environment.TickCount64+100,receiver,p[8..]));return true;});
                    receiver.Attach(p=>{late.Enqueue((Environment.TickCount64+100,sender,p[9..]));return true;});
                    string large=Path.Combine(folder,"large.bin"),largeCopy=Path.GetFullPath(Path.Combine(folder,"large-copy.bin"));
                    var content=new byte[4*1048576];new Random(3).NextBytes(content);File.WriteAllBytes(large,content);
                    async Task Deliver(Func<bool> done){
                        var limit=System.Diagnostics.Stopwatch.StartNew();
                        while(!done()){
                            if(limit.ElapsedMilliseconds>30000)throw new Exception("Delayed link stalled");
                            while(late.TryPeek(out var item)&&item.Due<=Environment.TickCount64){late.Dequeue();await item.Target.Receive(new MemoryStream(item.Payload),item.Payload.Length,ct);}
                            await Task.Delay(5,ct);
                        }
                    }
                    Button Accept()=>receiver.Tray.Controls.OfType<Button>().Single(x=>x.Text=="Accept");
                    sender.Offer(large);await Deliver(()=>Accept().Enabled);
                    var timer=System.Diagnostics.Stopwatch.StartNew();
                    receiver.Accept(largeCopy);await Deliver(()=>File.Exists(largeCopy));
                    Console.WriteLine($"4 MB over a 200 ms round trip took {timer.Elapsed.TotalSeconds:0.0} s");
                    if(timer.Elapsed.TotalSeconds>8||!File.ReadAllBytes(largeCopy).SequenceEqual(content))throw new Exception("Slow or wrong transfer");
                }
                int phase=0;
                var raw=new float[960];Array.Fill(raw,0.5f);
                byte[] pcm=new byte[raw.Length*4];Buffer.BlockCopy(raw,0,pcm,0,pcm.Length);
                var mono=SessionAudio.Mono(pcm,pcm.Length,NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000,2),ref phase);
                if(mono.Length!=320||BitConverter.ToInt16(mono)!=16383)throw new Exception("Audio conversion");
                var source=new TestSound();var sink=new TestSound();
                a.CreateAudio=()=>source;b.CreateAudio=()=>sink;
                CheckBox Sound(SessionTools t)=>t.Choice(SessionTools.Share.Audio);
                Sound(b).Checked=true;await Task.Delay(200,ct);
                if(source.Write!=null)throw new Exception("Audio started before approval");
                Sound(a).Checked=true;
                await Until(()=>source.Write!=null,"Start audio");source.Write!(mono);
                await Until(()=>sink.Received!=null&&sink.Received.SequenceEqual(mono),"Audio transport");
                Sound(b).Checked=false;
                await Until(()=>source.Write==null,"Audio revocation");
                Sound(a).Checked=false;
                Console.WriteLine("Audio downmix, consent, delivery and revocation passed");
                a.Displays=()=>[new Rectangle(0,0,320,200),new Rectangle(-480,0,480,270)];
                var displays=a.Tray.Controls.OfType<CheckBox>().Single(x=>x.Text.Contains("switching"));
                displays.Enabled=true;displays.Checked=true;
                await Until(()=>b.DisplayCount==2,"Display list");
                b.ChooseDisplay(1);
                await Until(()=>viewer.Controls.OfType<PictureBox>().Single().Image?.Width==480,"Second display");
                displays.Checked=false;
                await Until(()=>b.DisplayCount==1&&viewer.Controls.OfType<PictureBox>().Single().Image?.Width==320,"Primary display");
                Console.WriteLine("Simulated monitor switch and revocation passed");
                a.Hide();b.Hide();
                a.Reveal(SessionTools.Section.None); b.Reveal(SessionTools.Section.None);
                var surface=viewer.Controls.OfType<RemoteScreen>().Single();
                var zoom=Tool("Zoom")!.ContextMenuStrip!;zoom.Items[3].PerformClick();
                if(surface.Content.Width!=320||!surface.Map(new Point(surface.Width/2,surface.Height/2),out var center)||Math.Abs(center.X-32768)>150)throw new Exception("1:1 zoom mapping");
                zoom.Items[0].PerformClick();
                var pens=Tool("Annotate")!.ContextMenuStrip!;pens.Items[2].PerformClick();
                void Mouse(string method,int dx){
                    var ev=new MouseEventArgs(MouseButtons.Left,1,surface.Width/2+dx,surface.Height/2,0);
                    typeof(Control).GetMethod(method,System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(surface,[ev]);
                }
                Mouse("OnMouseDown",0);Mouse("OnMouseMove",20);Mouse("OnMouseUp",60);
                await Until(()=>Application.OpenForms.OfType<Annotation>().Any(x=>x.Visible),"Host overlay");
                a.Open();
                Click(app,"Permissions");
                FileButton(a,"Clear marks").PerformClick();
                a.Hide();
                await Until(()=>!Application.OpenForms.OfType<Annotation>().Any(x=>x.Visible),"Overlay clear");
                pens.Items[0].PerformClick();
                Console.WriteLine("Zoom and view-only drawing passed");
                // An unread chat message keeps the toolbar on screen, so read it first.
                Tool("Chat")!.PerformClick();await Task.Delay(200,ct);b.Hide();
                var expand=bar.Controls.OfType<Button>().Single(x=>x.AccessibleName=="Full screen");
                expand.PerformClick();
                await Task.Delay(3600,ct);
                if(!viewer.PointsAtToolbar(viewer.PointToClient(Cursor.Position),bar)&&bar.Visible)throw new Exception("Toolbar did not hide chat="+b.ChatUnread+" file="+b.FileUnread+" tray="+b.Expanded+" mouse="+viewer.PointToClient(Cursor.Position)+" bar="+bar.Height);
                var toggle=typeof(Viewer).GetMethod("Toggle",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
                toggle.Invoke(viewer,null);
                if(!bar.Visible||bar.Dock!=DockStyle.Top)throw new Exception("Toolbar restore");
                {
                    // Windowed: the title bar sits above the toolbar, and the reveal strip must be below it.
                    if(viewer.DisplayRectangle.Top<20)throw new Exception("Expected a window with a title bar");
                    var wasShown=bar.Visible;bar.Visible=false;
                    var top=viewer.DisplayRectangle.Top;
                    if(!viewer.PointsAtToolbar(new Point(100,top+2),bar)||viewer.PointsAtToolbar(new Point(100,top+60),bar))throw new Exception("Toolbar reveal strip");
                    bar.Visible=wasShown;
                }
                Console.WriteLine("Full screen toolbar passed");
            }
            if(ui){
                Desktop.AdaptiveTest=true;
                await Until(()=>labels.Any(l=>l.Text.Contains("2560 × 1440")),"Auto quality");
                await Task.Delay(1400,ct);
                Snapshot(bar,"viewer");
                {
                    // A press that has just dismissed a button's menu must not open it again.
                    const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
                    foreach(var name in new[]{"Zoom","Stream quality","Annotate","Customize toolbar"}){
                        var key=Tool(name)!;
                        var drop=name=="Customize toolbar"?bar.ContextMenuStrip!:key.ContextMenuStrip!;
                        void Press(){
                            var at=new MouseEventArgs(MouseButtons.Left,1,5,5,0);
                            typeof(Control).GetMethod("OnMouseDown",hidden)!.Invoke(key,[at]);
                            typeof(Control).GetMethod("OnClick",hidden)!.Invoke(key,[EventArgs.Empty]);
                        }
                        Press();if(!drop.Visible)throw new Exception("Menu did not open "+name);
                        drop.Close();Press();if(drop.Visible)throw new Exception("Second click reopened "+name);
                        await Task.Delay(250,ct);Press();if(!drop.Visible)throw new Exception("Menu stayed shut "+name);
                        drop.Close();await Task.Delay(250,ct);
                    }
                }
                {
                    // Every session icon at rest and under the pointer, in both themes.
                    string[] glyphs=["eye","mouse","signal","hd","chat","files","clipboard","image","speaker","speaker-off","display","camera","zoom","pen","keyboard","sliders","shield","expand","shrink","exit","collapse","unfold","sidebar","sidebar-close","maximize","restore","minimize","close","settings","arrow","cursor","copy","check","refresh","trash","sun","moon","pause","play","waiting","search","star","star-filled"];
                    bool light=Style.Light;
                    using var sheet=new Bitmap(glyphs.Length*44,4*44);
                    using(var canvas=Graphics.FromImage(sheet))
                        for(int row=0;row<4;row++){
                            Style.Light=row<2?light:!light;
                            for(int i=0;i<glyphs.Length;i++){
                                using var key=new KeyButton{Lively=true,Glyph=glyphs[i],Size=new Size(44,44),Flat=true,Primary=glyphs[i]=="exit",BackColor=Style.BG};
                                key.Pose(row%2);if(!Icons.Draw(Graphics.FromImage(sheet),glyphs[i],Color.Transparent))throw new Exception("Missing icon "+glyphs[i]);
                                using var one=new Bitmap(44,44);key.DrawToBitmap(one,new Rectangle(0,0,44,44));canvas.DrawImage(one,i*44,row*44);
                            }
                        }
                    Style.Light=light;
                    sheet.Save("obj/icons.png");
                }
                void Card(string name){
                    var card=viewer.Controls.OfType<Panel>().Single(c=>c!=bar&&c.Visible&&c.Controls.Cast<Control>().Any(x=>x is CheckBox||x is Button||x is Label));
                    if(card.Top<bar.Bottom||card.Left<0||card.Right>viewer.ClientSize.Width||card.Controls.Cast<Control>().Any(c=>c.Visible&&(c.Right>card.Width||c.Bottom>card.Height)))throw new Exception("Card layout "+name);
                    Snapshot(card,"card-"+name);
                }
                Tool("Connection details")!.PerformClick();
                if(!labels.Any(l=>l.Visible && l.Text.Contains("FPS")))throw new Exception("Missing connection details");
                Card("details");
                Tool("Files")!.PerformClick();Card("files");
                Tool("Stream quality")!.PerformClick();
                if(viewer.Controls.OfType<Panel>().Any(c=>c!=bar&&c.Visible&&c.Controls.OfType<CheckBox>().Any()))throw new Exception("Card stayed open");
                Tool("Stream quality")!.ContextMenuStrip!.Close();
                foreach(var kind in new[]{SessionTools.Share.Images,SessionTools.Share.Text}){
                    var key=Tool(SessionTools.NameOf(kind))!;var before=key.AccessibleDescription;
                    key.PerformClick();if(key.AccessibleDescription==before)throw new Exception("Share button "+kind);
                    key.PerformClick();if(key.AccessibleDescription!=before)throw new Exception("Share button off "+kind);
                }
                Tool("Files")!.PerformClick();Tool("Zoom")!.PerformClick();Tool("Zoom")!.ContextMenuStrip!.Close();
                if(viewer.Controls.OfType<Panel>().Any(c=>c!=bar&&c.Visible&&c.Controls.OfType<CheckBox>().Any()))throw new Exception("Card stayed open beside a menu");
                {
                    var choices=bar.ContextMenuStrip!;choices.Show(viewer,new Point(40,60));await Task.Delay(200,ct);Snapshot(choices,"customize");
                    var zoomItem=choices.Items.OfType<ToolStripMenuItem>().Single(x=>x.Text=="Zoom");
                    zoomItem.PerformClick();if(zoomItem.Checked||Tool("Zoom")!.Visible)throw new Exception("Untick tool");
                    zoomItem.PerformClick();if(!zoomItem.Checked||!Tool("Zoom")!.Visible)throw new Exception("Tick tool");
                    choices.Close();
                }
                Tool("Stream quality")!.PerformClick();
                await Task.Delay(200,ct);
                Snapshot(menu,"quality");
                menu.Close();
                Option(menu,"Optimize for",1).PerformClick();
                await Task.Delay(500,ct);
                Option(menu,"Optimize for",2).PerformClick();
                await Task.Delay(500,ct);
                Option(menu,"Optimize for",0).PerformClick();
                Option(menu,"Frame rate",4).PerformClick();
                foreach(var index in new[]{6,5,4,3,2,1}){
                    menu.Items[index==6?1:index+1].PerformClick();
                    var width=index==6?2560:AdaptiveQuality.WidthAt(index-1);
                    await Until(()=>labels.Any(l=>l.Text.StartsWith(width+" × ")),"manual width "+width);
                    if(!labels.Any(l=>l.Text=="View only"))throw new Exception("Permission change");
                    if(index==6){
                        foreach(var target in new[]{new Size(2560,1440),new Size(1920,1080)}){
                            Desktop.Source=target;
                            await Task.Delay(3200,ct);
                            Console.WriteLine(viewer.Codec+" "+string.Join(" | ",labels.Select(l=>l.Text)));
                            if(viewer.Codec!="H.264"||!labels.Any(l=>l.Text.StartsWith(target.Width+" × ")))throw new Exception("Native video failed");
                        }
                        Option(menu,"Frame rate",0).PerformClick();
                    }
                    Console.WriteLine("Manual preset "+width);
                }
                menu.Items[0].PerformClick();
                if(Tool("Stream quality")?.AccessibleDescription!="Auto")throw new Exception("Restore auto");
                var original=viewer.Width;
                viewer.Width=viewer.MinimumSize.Width;
                await Task.Delay(200,ct);
                Snapshot(bar,"narrow");
                if (bar.Controls.OfType<Button>().Where(b=>b.Visible).Select(b=>b.Top).Distinct().Count()!=1 ||
                    labels.Any(l=>l.Visible && l.Text.Contains("FPS"))) throw new Exception("Viewer toolbar should be one row");
                if(bar.Controls.Cast<Control>().Any(c=>c.Visible && (c.Right>bar.Width||c.Bottom>bar.Height)))throw new Exception("Toolbar clipping");
                viewer.Width=original;
                var expand=bar.Controls.OfType<Button>().Single(b=>b.AccessibleName=="Full screen");
                expand.PerformClick();await Task.Delay(200,ct);
                if(!bar.Visible||bar.Controls.Cast<Control>().Any(c=>c.Visible && (c.Right>bar.Width||c.Bottom>bar.Height)))throw new Exception("Full screen");
                expand.PerformClick();
                Desktop.AdaptiveTest=false;
            }
            if(cycle)Option(menu,"Frame rate",4).PerformClick();
            menu.Items[4].PerformClick();
            if(Tool("Stream quality")?.AccessibleDescription!="Balanced")throw new Exception("Preset missing");
        }
        if(privacy&&control){
            await Until(()=>labels.Any(l=>l.Text=="Mouse only"),"Approval policy");
            Click(app,"Chat");
            var hostPanel=app.OwnedForms.OfType<SessionTools>().Single();
                foreach(var section in new[]{SessionTools.Section.Permissions,SessionTools.Section.Files}){
                    hostPanel.Reveal(section);await Task.Delay(200,ct);
                    var card=hostPanel.Tray;
                    if(!card.Visible||card.Controls.Cast<Control>().Any(c=>c.Visible&&(c.Right>card.Width||c.Bottom>card.Height)))throw new Exception("Host card "+section);
                    var form=card.FindForm()!;using var picture=new Bitmap(form.Width,form.Height);form.DrawToBitmap(picture,new Rectangle(Point.Empty,form.Size));picture.Save("obj/host-"+section+".png");
                }
                hostPanel.Reveal(SessionTools.Section.None);
            var boxes=hostPanel.Tray.Controls.OfType<CheckBox>();
            if(boxes.Single(x=>x.Text=="File transfers").Checked)throw new Exception("File policy");
            boxes.Single(x=>x.Text=="Keyboard").Checked=true;
            boxes.Single(x=>x.Text=="Mouse").Checked=false;
            await Until(()=>labels.Any(l=>l.Text=="Keyboard only"),"Live input policy");
            boxes.Single(x=>x.Text=="Mouse").Checked=true;
            hostPanel.Hide();
            Console.WriteLine("Approved mouse only, changed to keyboard only, file transfers disabled");
        }
        if(control){
            // Allowed once, so switching back and forth does not ask again until the host revokes it.
            await Switch("Switch to view only");
            await Until(()=>Tool("Request control")!=null,"released");
            await Switch("Request control");
            await Until(()=>Tool("Switch to view only")!=null,"regained");
            if(Body(app).Any(x=>x.Text=="Decline"))throw new Exception("Asked again for control");
            Click(app,"Revoke control");
            await Until(()=>Tool("Request control")!=null,"revoked");
        }
        await Switch("Request control");
        await Until(()=>Body(app).Any(x=>x.Text=="Decline"),"upgrade request");
        Click(app,"Decline");
        await Switch("Request control");
        await Until(()=>Body(app).Any(x=>x.Text=="Allow control"),"upgrade retry");
        Click(app,"Allow control");
        await Until(()=>Tool("Switch to view only")!=null,"granted");
        var display=viewer.Controls.OfType<PictureBox>().Single();
        {
            if((nint)typeof(Viewer).GetField("hookHandle",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(viewer)! ==0)throw new Exception("Keyboard hook not installed");
            var insideFlag=typeof(Viewer).GetField("inside",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
            insideFlag.SetValue(viewer,false);
            if(viewer.TakeSystemKey(Keys.LWin,true,false,false))throw new Exception("Windows key taken away from the remote picture");
            insideFlag.SetValue(viewer,true);
            if(!viewer.TakeSystemKey(Keys.LWin,true,false,false)||!viewer.TakeSystemKey(Keys.LWin,false,false,false)||
               !viewer.TakeSystemKey(Keys.Tab,true,true,false)||!viewer.TakeSystemKey(Keys.Tab,false,true,false)||
               viewer.TakeSystemKey(Keys.Tab,true,false,false)||viewer.TakeSystemKey(Keys.A,true,true,false))throw new Exception("System key forwarding");
            insideFlag.SetValue(viewer,false);
            Console.WriteLine("Alt+Tab and Windows key go to the remote PC only while pointing at it");
        }
        if(ui){
            typeof(Control).GetMethod("OnMouseEnter",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(display,[EventArgs.Empty]);
            await Until(()=>Desktop.LocalCursor&&display.Cursor==Cursors.IBeam,"local pointer and host shape");
        }
        if(cycle)
        {
            await Until(()=>app.StandbyReady && other.StandbyReady,"backup unavailable");
            Console.WriteLine("Cloudflare standby confirmed");
            await Task.Delay(3000,ct);
            if(app.Route!="Direct WebRTC")throw new Exception("premature takeover");
            var before=viewer.Controls.OfType<PictureBox>().Single().Image;
            other.BlockDirectForTest=true;
            Console.WriteLine("Breaking active WebRTC");
            long start=Environment.TickCount64;
            if(Environment.GetCommandLineArgs().Contains("--silent-cycle"))other.CurrentDirect!.Stalled=true;
            else app.CurrentDirect!.Dispose();
            await Until(()=>app.Route=="Cloudflare" && other.Route=="Cloudflare" && Tool("Switch to view only")!=null && viewer.Controls.OfType<PictureBox>().Single().Image!=before,"resume on Cloudflare");
            if(!Option(menu,"Frame rate",4).Checked||Tool("Stream quality")?.AccessibleDescription!="Balanced"||!labels.Any(l=>l.Text=="Cloudflare"))throw new Exception("Fallback metrics or quality");
            Console.WriteLine($"First new frame on warm backup after {Environment.TickCount64-start} ms");
            await Task.Delay(5000,ct);
            if(app.Route!="Cloudflare")throw new Exception("Cloudflare unexpectedly disconnected");
            Click(app,"Revoke control");
            await Until(()=>Tool("Request control")!=null,"revoke while relayed");
            other.BlockDirectForTest=false;
            await Task.Delay(17000,ct);
            if(app.Route!="Cloudflare" || other.Route!="Cloudflare" || Tool("Request control")==null)
                throw new Exception("Working tunnel was replaced or revoked access changed");
            Console.WriteLine("Stable Cloudflare path retained with control revoked");
            await Switch("Request control");
            await Until(()=>Body(app).Any(x=>x.Text=="Allow control"),"control on tunnel");
            Click(app,"Allow control");
            await Until(()=>Tool("Switch to view only")!=null,"grant on tunnel");
        }
        if(privacy&&!control){
            Preview(app,"hostbar");
            Click(app,"Pause");
            await Until(()=>display.Image==null&&labels.Any(l=>l.Text=="Sharing paused"),"Blank screen");
            Preview(app,"pausebar");
            int before=Desktop.Captures;
            await Task.Delay(2200,ct);
            if(Desktop.Captures!=before||display.Image!=null||!viewer.Visible)throw new Exception("Capture continued while private");
            if(management){
                cable!.Dispose();await relay;relay=Relay();
                await Until(()=>labels.Any(l=>l.Text=="Reconnecting"),"Disconnect while paused");
                await Until(()=>labels.Any(l=>l.Text=="Sharing paused"),"Reconnect while paused");
                if(Desktop.Captures!=before||display.Image!=null)throw new Exception("Private reconnect leaked a frame");
                Console.WriteLine("Pause survived relay loss");
            }
            Click(app,"Resume");
            await Until(()=>display.Image!=null&&Tool("Request control")!=null,"Resume in view only");
            if(!labels.Any(l=>l.AccessibleName=="Session duration"&&l.Text!="00:00:00"))throw new Exception("Viewer timer");
            Console.WriteLine("Privacy pause blanked viewer and stopped capture, view-only resume passed");
        }else         Click(app,"Revoke control");
        await Until(()=>Tool("Request control")!=null,"revoked");
        if(!viewer.Visible)throw new Exception("Session lost");
        if(ui){
            await Until(()=>!Desktop.LocalCursor&&display.Cursor==Cursors.Default,"view only cursor restoration");
            Console.WriteLine("Cursor handoff and revocation passed");
        }
        Console.WriteLine("In-session permission transitions passed");
        if(management){
            cable!.Dispose();await relay;
            relay=Relay();
            await Until(()=>Tool("Request control")==null,"Pause input after lost path");
            await Until(()=>Tool("Request control")!=null&&app.Route=="Private relay","Resume with revoked control");
            if(!viewer.Visible||viewer.IsDisposed||Application.OpenForms.OfType<Viewer>().Single()!=viewer)throw new Exception("Replaced viewer");
            Console.WriteLine("Lost relay recovered in same viewer, control remained revoked");
        }
        if(Environment.GetCommandLineArgs().Contains("--stall"))
        {
            Console.WriteLine("Simulating a silent data stall");
            other.CurrentDirect!.Stalled=true;
            await Until(()=>other.Route=="Reconnecting…","stall not detected");
            if(!viewer.Visible || Tool("Request control")!=null)throw new Exception("Input not paused");
            Tool("Disconnect")!.PerformClick();
            Console.WriteLine("Viewer disconnected during recovery");
        }
        else if(privacy&&control){
            if(!Body(app).Any(x=>x.Text.StartsWith("Stop sharing with Ctrl + Alt")))throw new Exception("No global shortcut available");
            var m=Message.Create(app.Handle,0x0312,71,0);
            typeof(Home).GetMethod("WndProc",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(app,[m]);
            Console.WriteLine("Emergency shortcut notification handled");
        }else {
            if(convenience){
                menu.Items[4].PerformClick(); Option(menu,"Frame rate",2).PerformClick(); Option(menu,"Optimize for",1).PerformClick();
                if(other.book.Find(app.Id) is not {Quality:3,Fps:30,Content:1})throw new Exception("Quality changes");
            }
            Click(app,"Stop sharing");
        }
        await Until(()=>Body(app).Any(x=>x.Text=="Your ID") && other.Visible && !Application.OpenForms.OfType<Viewer>().Any(),"disconnect");
        await relay;
        if(management){
            await Until(()=>other.book.History.Count==1&&app.book.History.Count==1,"Single history entry");
            var report=other.book.History.Single();
            if (report.InitialControl != false || report.ModeChanges < 2 || app.book.History.Single().ModeChanges != report.ModeChanges)
                throw new Exception("Host and viewer mode history");
            if(report.Sent<=0||report.Received<=0||report.Frames<=0||report.Route!="Private relay")throw new Exception("Report counters");
            if(Environment.GetCommandLineArgs().Contains("--tools")){
                if(report.Files?.Count!=4||!report.Files.Any(f=>f.Folder)||app.book.History.Single().Files!=null)throw new Exception("Transfer privacy");
                other.book.ClearNames();if(other.book.History.Single().Files!=null)throw new Exception("Transfer purge");
            }
            Console.WriteLine("Session report, bandwidth and file history controls passed");
            if(other.book.Recent.Single().Name!="Studio PC"||app.book.Recent.Single().Name!="Work laptop")throw new Exception("PC names not exchanged");
            IEnumerable<Control> Children(Control root)=>root.Controls.Cast<Control>().SelectMany(x=>Children(x).Prepend(x));
            var peer=other.book.Recent.Single();
            other.CheckStatus();
            await Until(()=>Children(other).OfType<DeviceRow>().Any(r=>r.Availability=="Online"),"Device availability");
            Children(other).OfType<Button>().Single(x=>x.AccessibleName=="Favorite "+peer.Title).PerformClick();
            if(!peer.Favorite)throw new Exception("Favorite");
            other.BeginInvoke(()=>{
                var dialog=Application.OpenForms.Cast<Form>().Single(f=>f.Text.EndsWith("/   Device"));
                using var editorShot = new Bitmap(dialog.Width, dialog.Height);
                dialog.DrawToBitmap(editorShot, dialog.ClientRectangle);
                editorShot.Save("obj/drawerEditor.png",ImageFormat.Png);
                dialog.Controls.OfType<TextBox>().Single(t=>!t.Multiline && t.AccessibleName != "Device group").Text="Office PC";
                dialog.Controls.OfType<TextBox>().Single(t=>t.Multiline).Text="private note";
                dialog.Controls.OfType<TextBox>().Single(t=>t.AccessibleName=="Device group").Text="Work";
                dialog.Controls.OfType<Button>().Single(x=>x.Text=="Save").PerformClick();
            });
            Children(other).OfType<Button>().Single(x=>x.AccessibleName=="Edit "+peer.Title).PerformClick();
            if(peer.Title!="Office PC"||peer.Group!="Work"||peer.Notes!="private note"||peer.Seen==default)throw new Exception("Device details");
            var transferBook=new ConnectionBook(null);
            var json=other.book.Export();
            if(System.Text.Encoding.UTF8.GetString(json).Contains("private note"))throw new Exception("Notes exported");
            if(transferBook.Import(json,bDevice).Added!=1||transferBook.Import(json,bDevice).Skipped!=1||!transferBook.Filter("office","Work").Single().Imported)throw new Exception("Favorite import");
            transferBook.Block(peer.Id,true);
            if(transferBook.Import(json,bDevice).Added!=0)throw new Exception("Block bypass");
            TextBox Search()=>Children(other).OfType<TextBox>().Single(x=>x.AccessibleName=="Search devices");
            Search().Text="no results here";if(Children(other).OfType<DeviceRow>().Any())throw new Exception("Search filter");
            Search().Text=peer.Id;if(!Children(other).OfType<DeviceRow>().Any())throw new Exception("ID filter");
            Search().Text="";
            Console.WriteLine("Search, groups, notes, last seen and favorite import/export passed");
            string path=Path.GetFullPath("obj/book-"+Guid.NewGuid().ToString("N")+".json");
            string legacy=path+"-legacy";Directory.CreateDirectory(legacy);
            File.WriteAllText(Path.Combine(legacy,peer.Id),peer.PublicKey);
            var saved=new ConnectionBook(path,legacy);
            if(saved.Recent.Single().Id!=peer.Id||saved.History.Count!=0)throw new Exception("Legacy import");
            var copy=saved.Connected(new Signal("view",other.Id,"",0,peer.PublicKey,""),peer.Last);
            if(convenience){
                if(Holding(app)||Holding(other))throw new Exception("Sleep release");
                other.NetworkRefresh(false);
                if(!Body(other).Any(c=>c.Text=="Offline")||Body(other).Single(c=>c.Text=="Connect").Enabled)throw new Exception("Offline state");
                other.NetworkRefresh(true);
                Click(other,"Reconnect "+app.Id);
                await Until(()=>Body(app).Any(c=>c.Text=="Decline"),"Reconnect approval");
                if(Application.OpenForms.OfType<Viewer>().Any())throw new Exception("Silent reconnect");
                Click(app,"Decline");
                await Until(()=>Body(other).Any(c=>c.Text=="Request declined"),"Reconnect decline");
                await Task.Delay(2600,ct);
                Console.WriteLine("Offline, reconnect request and fresh approval passed");
                copy.Quality=peer.Quality;copy.Content=peer.Content;copy.Fps=peer.Fps;saved.Save();
                var opts=new AppOptions{Light=true,Chime=false,Viewer=new Placement(42,47,820,510)};
                if(!opts.Save(path+".settings"))throw new Exception("Settings save");
                var read=AppOptions.Load(path+".settings");
                if(!read.Light||read.Chime)throw new Exception("Settings load");
                using var fresh=new Viewer(false);
                fresh.Configure(read,new ConnectionBook(path).Find(peer.Id),()=>{});
                fresh.Show();
                var button=fresh.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>().Single(b=>b.AccessibleName=="Stream quality");
                if(button.AccessibleDescription!="Balanced"||!((ToolStripMenuItem)button.ContextMenuStrip!.Items[4]).Checked||!Option(button.ContextMenuStrip,"Frame rate",2).Checked||!Option(button.ContextMenuStrip,"Optimize for",1).Checked||fresh.Width!=820)throw new Exception("Quality restore "+button.Text+" "+fresh.Bounds);
                fresh.Close();
                Console.WriteLine("Per-PC quality, FPS and content, window placement, saved settings and sleep release passed");
            }
            copy.Nickname=peer.Nickname;copy.Favorite=true;saved.Finish(other.book.History.Single());
            var loaded=new ConnectionBook(path);
            if(loaded.Favorites.Single().Title!="Office PC"||loaded.History.Single().Incoming || loaded.History.Single().ModeChanges != report.ModeChanges)throw new Exception("Persisted data");
            loaded.Remove(loaded.Favorites.Single());
            if(new ConnectionBook(path,legacy).Recent.Any()||new ConnectionBook(path).History.Any())throw new Exception("Remove failed");
            Console.WriteLine("Legacy import and removal passed");
            foreach(var name in new[]{"Kitchen laptop","Home desktop","Workshop","Media PC","Travel laptop","Older PC"}){
                using var fake=new Device(false);
                other.book.Connected(fake.Make("view",other.Id,""),DateTimeOffset.Now.AddHours(-other.book.Recent.Count()-1)).Name=name;
            }
            if(other.book.Recent.Count()!=5)throw new Exception("Recent cap");
            void Snap(string file){
                var panel=other.Controls[0];if(panel.Width<=0||panel.Height<=0)throw new Exception($"No picture of {file}: {panel.GetType().Name} {panel.Size} {other.WindowState} {other.Visible} {other.ClientSize} "+string.Join(",",other.Controls.Cast<Control>().Select(c=>c.GetType().Name)));
                using var bitmap=new Bitmap(panel.Width,panel.Height);
                panel.DrawToBitmap(bitmap,panel.ClientRectangle);
                bitmap.Save("obj/"+file+".png",ImageFormat.Png);
            }
            Children(other).OfType<Button>().Single(x=>x.Text=="History").PerformClick();Snap("history");
            other.BeginInvoke(()=>{
                var dialog=Application.OpenForms.Cast<Form>().Single(f=>f.Text.EndsWith("/   Session summary"));
                using var shot=new Bitmap(dialog.Width,dialog.Height);
                dialog.DrawToBitmap(shot,new Rectangle(Point.Empty,dialog.Size));
                shot.Save("obj/report.png",ImageFormat.Png);
                dialog.Close();
            });
            Children(other).OfType<DeviceRow>().First().PerformClick();
            Children(other).OfType<Button>().Single(x=>x.Text=="Devices").PerformClick();Snap("devices");
            Console.WriteLine("Names, favorite, status, nickname, recent limit, history and persistence passed");
            await Task.Delay(2600,ct);
            Children(other).OfType<DeviceRow>().Single(x=>x.Pc==peer).PerformClick();
            await Until(()=>Body(app).Any(x=>x.Text=="Decline"),"One click approval");
            Click(app,"Decline");await Until(()=>Body(other).Any(x=>x.Text=="Request declined"),"Declined favorite");
            if(other.book.History.Count!=1)throw new Exception("Duplicate history");
            Console.WriteLine("Favorite requested fresh approval");
        }
        if(privacy){
            var savedPc=app.book.Find(other.Id)!;
            var key=savedPc.PublicKey;savedPc.PublicKey=other.Id;
            var signal=bDevice.Make("view",app.Id,Guid.NewGuid().ToString("N"));
            if(app.Recognized(signal))throw new Exception("Unexpected identity accepted");
            await mail.Send(signal,ct);
            await Until(()=>Body(app).Any(x=>x.Text.Contains("key check")),"Identity alert");
            savedPc.PublicKey=key;
            app.SetBlocked(other.Id,true);
            await mail.Send(bDevice.Make("view",app.Id,Guid.NewGuid().ToString("N")),ct);
            if(Body(app).Any(x=>x.Text=="Decline"))throw new Exception("Blocked request");
            app.SetBlocked(other.Id,false);
            var path=Path.GetFullPath("obj/blocks-"+Guid.NewGuid().ToString("N")+".json");
            new ConnectionBook(path).Block(other.Id,true);
            var db=new ConnectionBook(path);if(!db.IsBlocked(other.Id))throw new Exception("Lost block");
            db.Block(other.Id,false);if(new ConnectionBook(path).IsBlocked(other.Id))throw new Exception("Lost unblock");
            Console.WriteLine("Mismatched identity refused and persistent block list passed");
        }
        Console.WriteLine($"Full UI ID, approval, synthetic frame, stop control={control} passed");
    }
}
class LocalMail:Mailbox
{
    public int DropRequests;
    readonly Dictionary<string,Action<Signal>> receivers=new();
    public override Task Listen(string id,Action<bool> status,Action<Signal> receive,CancellationToken ct)
    {
        receivers[id]=receive;status(true);return Task.CompletedTask;
    }
    public override async Task Send(Signal s,CancellationToken ct)
    {
        await Task.Delay(20,ct);
        if(!s.Valid(s.To))throw new Exception();
        if(DropRequests>0&&s.Kind is "view" or "control"){DropRequests--;return;}
        receivers[s.To](s);
    }
}

















