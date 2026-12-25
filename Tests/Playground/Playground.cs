using static Style;

sealed partial class Home
{
    internal bool Available => onHome && life == null && !IsDisposed;
    internal bool CanReceive(string id) => Available && !paused && !book.IsBlocked(id);
    internal void Practice(string name,string id)
    {
        ComputerName = name;
        target = id;
        options.Light = Light;
        options.Chime = options.Awake = options.Tray = options.AutoUpdate = false;
        Playground.LabelWindow(this,name);
    }
    internal void MatchTheme(bool light)
    {
        options.Light = light;
        if (onHome) StartPage();
        else ApplyTheme();
    }
    internal void Ready(string id,bool remoteControl)
    {
        showBook = false;
        lastRequest = 0;
        target = id;
        control = remoteControl;
        StartPage();
        WindowState = FormWindowState.Normal;
        Show();
    }
    internal void Request() => connect?.PerformClick();
    internal void EndPractice() => StopSession();
}

// A single process owns both test identities. Access still goes through the real approval UI.
sealed class Playground : FawnWindow
{
    readonly Device local = new(false), remote = new(false);
    readonly LocalPost mail = new();
    readonly Label help;
    readonly KeyButton view, control;
    Home? left, right;
    bool remoteControl;
    static Playground? instance;
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Environment.SetEnvironmentVariable("DESKPAIR_RELAY","playground");
        Light = true;
        using var lab = instance = new Playground();
        if (args.Contains("--verify")) lab.Shown += async (_,_) => await lab.Verify();
        Application.Run(lab);
    }
    internal static void LabelWindow(Form window,string name)
    {
        string title = "Practice   /   " + name;
        window.Text = title;
        window.TextChanged += (_,_) => { if (window.Text != title) window.Text=title; };
    }
    public static void SyncTheme(Home source)
    {
        if (instance is not {} lab) return;
        var other = lab.left == source ? lab.right : lab.left;
        if (other is { IsDisposed:false }) other.MatchTheme(Light);
        lab.BackColor = BG; lab.ForeColor = Ink;
        foreach(Control c in lab.Controls)
        {
            c.BackColor = BG;
            c.ForeColor = c.Tag is true ? Ink : Muted;
        }
        lab.ThemeFrame(); lab.Invalidate(true);
    }
    Playground()
    {
        while (remote.Id == local.Id) { remote.Dispose(); remote = new Device(false); }
        Text = "Fawntastiq   /   Playground";
        StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new Size(526,508);
        Label Note(string text,int y,int height,int size,bool heading=false)
        {
            var label=new Label { Text=text,UseMnemonic=false,Tag=heading,Font=Face(size,heading),
                ForeColor=heading?Ink:Muted,Bounds=new Rectangle(26,y,474,height),TextAlign=ContentAlignment.MiddleLeft };
            Controls.Add(label); return label;
        }
        KeyButton Key(string text,int x,int y,int width,Action action,bool primary=false)
        {
            var button=(KeyButton)Home.ActionButton(text,action,primary,width,44);
            button.Location=new Point(x,y);Controls.Add(button);return button;
        }
        Note("Practice a remote session",14,42,25,true);
        Note("Two simulated PCs run on this computer. Choose a mode, then approve or decline on the receiving PC.",59,56,15);
        Note("Starting mode",126,24,15,true);
        view=Key("View only",26,156,232,()=>Mode(false)); view.Glyph="eye";
        control=Key("Remote control",268,156,232,()=>Mode(true)); control.Glyph="cursor";
        Mode(false);
        Note("Choose a direction",216,26,15,true);
        Key("Connect to Studio PC",26,248,232,()=>Start(false),true);
        Key("Receive a request",268,248,232,()=>Start(true),true);
        Key("Open both PCs",26,302,232,()=>Start(null));
        Key("End session",268,302,232,End);
        help=Note($"Your PC   {local.Id}      ·      Studio PC   {remote.Id}",356,48,14,true);
        Note("Screen and input are simulated. Audio and clipboard sync are off. Files you choose to send or save are real local files. History resets when you exit.",410,80,14);
        PrepareDialog();
        FormClosing += (_,_) => End();
        FormClosed += (_,_) =>
        {
            left?.Dispose();right?.Dispose();
            local.Dispose();remote.Dispose();
        };
    }
    void Mode(bool value)
    {
        remoteControl=value;
        view.Selected=!value; control.Selected=value;
        view.Invalidate(); control.Invalidate();
    }
    Home Create(Device device,string name,string target)
    {
        var home=new Home(device,mail);
        home.Practice(name,target);
        home.Show();
        home.FormClosed += (_,_) =>
        {
            if (IsDisposed || Disposing) return;
            WindowState=FormWindowState.Normal;
            Activate();
        };
        return home;
    }
    void Start(bool? incoming)
    {
        if (left is not {IsDisposed:false} || right is not {IsDisposed:false})
        {
            if (left is not {IsDisposed:false}) left=Create(local,"Your PC",remote.Id);
            if (right is not {IsDisposed:false}) right=Create(remote,"Studio PC",local.Id);
            // Home initializes its mailbox in Shown, after Show has returned.
            BeginInvoke(() => Start(incoming));
            return;
        }
        if (!left.Available || !right.Available)
        {
            help.Text="End the current session before starting another one.";
            return;
        }
        var caller=incoming==true ? right : left;
        var receiver=incoming==true ? left : right;
        if (incoming!=null && (!receiver.CanReceive(caller.Id) || caller.book.IsBlocked(receiver.Id)))
        {
            help.Text="Resume incoming requests or unblock the other ID in Privacy first.";
            receiver.Activate(); return;
        }
        left.Ready(remote.Id,remoteControl); right.Ready(local.Id,remoteControl);
        var area=Screen.FromControl(this).WorkingArea;
        int y=area.Top + Math.Max(0,(area.Height-left.Height)/2);
        int margin=Math.Max(0,(area.Width-left.Width-right.Width-16)/2);
        left.Location=new Point(area.Left+margin,y);
        right.Location=new Point(area.Right-margin-right.Width,y);
        help.Text=$"Your PC   {local.Id}      ·      Studio PC   {remote.Id}";
        WindowState=FormWindowState.Minimized;
        if (incoming!=null) { caller.Activate(); caller.Request(); }
        else left.Activate();
    }
    void End()
    {
        if (left is { IsDisposed:false }) left.EndPractice();
        if (right is { IsDisposed:false }) right.EndPractice();
    }
    async Task Verify()
    {
        void Shot(Control target,string name)
        {
            using var image=new Bitmap(target.Width,target.Height);
            target.DrawToBitmap(image,target.ClientRectangle);
            image.Save("obj/practice-"+name+".png");
        }
        static Button? Find(Control root,string name) => root.Controls.Cast<Control>().SelectMany(c=>c.Controls.OfType<Button>()).FirstOrDefault(b=>(b.Text==name || b.AccessibleName==name) && b.Enabled);
        static async Task Until(Func<bool> condition,string what)
        {
            for(int i=0;i<250;i++) { if(condition())return; await Task.Delay(40); }
            throw new Exception(what);
        }
        try
        {
            await Task.Delay(250);Shot(this,"start");
            foreach(bool incoming in new[]{false,true})
            {
                Mode(incoming);Start(incoming);
                var receiver=incoming?left!:right!;
                string allow=incoming?"Allow control":"Allow viewing";
                await Until(()=>Find(receiver,allow)!=null,"approval");
                Shot(incoming?right!:left!,incoming?"waiting-control":"waiting-view");
                Shot(receiver,incoming?"incoming":"outgoing");
                Find(receiver,allow)!.PerformClick();
                await Until(()=>Application.OpenForms.OfType<Viewer>().Any(v=>v.Controls.OfType<PictureBox>().Any(p=>p.Image!=null)),"frame");
                var viewer=Application.OpenForms.OfType<Viewer>().Single();
                Shot(viewer,"desktop");
                if (!incoming)
                {
                    await Until(()=>Find(viewer,"Request control")!=null,"request");
                    Find(viewer,"Request control")!.PerformClick();
                    await Until(()=>Find(receiver,"Allow control")!=null,"upgrade");
                    Find(receiver,"Allow control")!.PerformClick();
                }
                await Until(()=>Find(viewer,"Switch to view only")!=null,"grant");
                viewer.Activate();
                await Task.Delay(150);
                viewer.CheckPracticeInput();
                await Until(()=>Desktop.Current?.VerifiedInput == true,"practice mouse, keys and scrolling");
                await Until(() =>
                {
                    if (viewer.Controls.OfType<PictureBox>().Single().Image is not Bitmap board) return false;
                    // Interior of the checked first task turns apricot after input crosses the link.
                    return board.GetPixel(129*board.Width/1280,298*board.Height/720).R > 160;
                },"rendered response to input");
                await Task.Delay(300);
                Shot(viewer,"desktop");
                Find(viewer,"Switch to view only")!.PerformClick();
                await Until(()=>Find(viewer,"Request control")!=null,"release");
                Find(receiver,"Stop sharing")!.PerformClick();
                await Until(()=>left!.Available && right!.Available,"return");
                Shot(receiver,"ended");
                var notice = receiver.Controls.Cast<Control>().SelectMany(c => c.Controls.OfType<Label>()).Single(c => c.Text == "Session ended");
                if (notice.Top >= Find(receiver,"Connect")!.Top) throw new Exception("Session notice position");
                if (incoming)
                {
                    var size = receiver.ClientSize;
                    await Until(() => notice.IsDisposed, "Notice did not time out");
                    if (receiver.ClientSize != size) throw new Exception("Notice resized home");
                }
                if (receiver.book.History.First().ModeChanges < 1) throw new Exception("mode history");
                await Task.Delay(300);
            }
            File.WriteAllText("obj/practice-result.txt","Passed both directions, viewer frames, approval, mouse, keyboard, scrolling, upgrade, release, disconnect and history.");
        }
        catch (Exception e) { if(left is {IsDisposed:false}) Shot(left,"left"); if(right is {IsDisposed:false}) Shot(right,"right"); File.WriteAllText("obj/practice-result.txt",e.ToString()); Environment.ExitCode=1; }
        Close();
    }
}
