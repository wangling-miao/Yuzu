using System.Diagnostics;
using System.Windows.Threading;
using Forms=System.Windows.Forms;
using Drawing=System.Drawing;

namespace Yuzu;

public partial class App : Application
{
    readonly DispatcherTimer render=new(DispatcherPriority.Render) {Interval=TimeSpan.FromMilliseconds(33)};
    readonly CancellationTokenSource exit=new();
    readonly Forms.ContextMenuStrip menu=new();
    readonly Forms.ToolStripMenuItem status=new("摄像头已关闭") { Enabled=false };
    readonly Forms.ToolStripMenuItem capture=new("打开摄像头");
    readonly Forms.ToolStripMenuItem demoItem=new("播放离线演示");
    long demoStart=-1;
    readonly Forms.ToolStripMenuItem pass=new("鼠标穿透");
    readonly Forms.ToolStripMenuItem mirrorMotion=new("像镜子一样跟随");
    readonly Forms.ToolStripMenuItem wristMode=new("改用手腕跟随");
    readonly Forms.ToolStripMenuItem pin=new("桌宠置顶");
    readonly Forms.ToolStripMenuItem leave=new("退出 Yuzu");
    Forms.NotifyIcon? tray;
    Drawing.Icon? icon;
    Runtime runtime=null!;
    Setup? wizard;
    Pet? pet;
    bool exiting,switching,testing;
    string? reports;
    string? testData;
    bool trayRemoved;
    long lastMenu;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            if(e.Args is ["--check-avatar",var path])
            {
                bool shown=AvatarCheck.Show(path);
                await QuitAsync(shown?0:1);
                return;
            }
            testing=e.Args is ["--self-test",_,_];
            if (testing)
            {
                reports=Path.GetFullPath(e.Args[1]);
                Directory.CreateDirectory(reports);
                testData=Directory.CreateTempSubdirectory("Yuzu-smoke-").FullName;
            }
            runtime=new Runtime(testData,testing?new SmokeNetwork():null);
            BuildMenu();
            render.Tick+=OnTick;
            if (testing)
            {
                await RunSmokeAsync(reports!,Path.GetFullPath(e.Args[2]));
                return;
            }
            await StartForUserAsync(e.Args.Contains("--demo"),allowAutoStart:!e.Args.Contains("--after-install"));
        }
        catch(Exception ex)
        {
            if (testing && reports!=null) File.WriteAllText(Path.Combine(reports,"failure.txt"),ex.ToString());
            else MessageBox.Show(Runtime.Friendly(ex),"Yuzu · 无法启动",MessageBoxButton.OK,MessageBoxImage.Error);
            await QuitAsync(1);
        }
    }
    async Task StartForUserAsync(bool demo,bool allowAutoStart=true)
    {
        if(demo) { await ShowPetAsync(false); PlayDemo(); }
        else if (runtime.Prefs.Usable)
        {
            await ShowPetAsync(false);
            if (allowAutoStart && runtime.Prefs.StartTracking) await ToggleAsync();
        }
        else await ConfigureAsync();
    }

    void PlayDemo()
    {
        if (runtime.Session!=null || wizard!=null || pet?.IsVisible!=true || switching || exiting) return;
        demoStart=demoStart<0?Environment.TickCount64:-1;
        UpdateMenu();
    }
    void BuildMenu()
    {
        menu.Items.Add(status);
        menu.Items.Add(capture);
        capture.Click+=async (_,_)=>await ToggleAsync();
        menu.Items.Add(wristMode);
        wristMode.Click+=(_,_)=>{
            var prefs=runtime.Prefs;
            if(switching || exiting || wizard!=null || !prefs.Usable || !prefs.Mode.UsesPalm()) return;
            var selected=prefs.Mode==TrackingMode.Wrist?TrackingMode.Raise:TrackingMode.Wrist;
            var updated=prefs with { Mode=selected };
            runtime.Session?.AdjustPalmRate(updated);
            Remember(updated);
            UpdateMenu();
            Notify(selected==TrackingMode.Wrist?"已切换到手腕跟随。从脸旁举起手，再慢慢移到下巴。":"已切换到举手模式。举起手或放下试试。");
        };
        BuildTrackingMenu();
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("导入角色…",null,(_,_)=>Import());
        menu.Items.Add("检查角色…",null,(_,_)=>{
            var dialog=new Microsoft.Win32.OpenFileDialog {Title="选择角色进行对比",Filter="3D 角色 (*.glb;*.vrm)|*.glb;*.vrm"};
            if(dialog.ShowDialog()==true) AvatarCheck.Show(dialog.FileName);
        });
        var examples=new Forms.ToolStripMenuItem("内置角色");
        foreach(string name in new[]{"Mint","Orbit"})
            examples.DropDownItems.Add(name,null,(_,_)=>ChangeModel(Runtime.Bundled(name)));
        examples.DropDownItems.Add(new Forms.ToolStripSeparator());
        examples.DropDownItems.Add("示例与许可",null,(_,_)=>ExampleInfo.Open((Window?)wizard??pet));
        menu.Items.Add(examples);
        demoItem.Click+=(_,_)=>PlayDemo();
        menu.Items.Add(demoItem);
        menu.Items.Add(mirrorMotion);
        mirrorMotion.Click+=(_,_)=>{
            if(pet==null)return;
            runtime.Prefs=runtime.Prefs with {Mirror=!runtime.Prefs.Mirror};
            SaveWindow();
            UpdateMenu();
        };
        menu.Items.Add(pin);
        pin.Click+=(_,_)=>{ if(pet==null)return; pet.Topmost=!pet.Topmost; SaveWindow(); };
        menu.Items.Add(pass);
        pass.Click+=(_,_)=>SetPass(pet?.ClickThrough!=true);
        menu.Items.Add("找回桌宠并解除穿透",null,(_,_)=>Restore());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(checkUpdates);
        checkUpdates.Click+=async (_,_)=>await CheckUpdatesAsync();
        menu.Items.Add(leave);
        leave.Click+=async (_,_)=>await QuitAsync();
        menu.Opening+=(_,_)=>UpdateMenu();
        using(var source=typeof(App).Assembly.GetManifestResourceStream("Yuzu.Tray.ico"))
        {
            if(source==null) throw new InvalidDataException("找不到 Yuzu 托盘图标");
            using var small=new Drawing.Icon(source,Forms.SystemInformation.SmallIconSize);
            icon=(Drawing.Icon)small.Clone();
        }
        tray=new Forms.NotifyIcon { Icon=icon,Text="Yuzu · 桌宠",ContextMenuStrip=menu,Visible=true };
        tray.DoubleClick+=(_,_)=>Restore();
        UpdateMenu();
    }
    void UpdateMenu()
    {
        var s=runtime.Session;
        bool active=pet?.IsVisible==true && !switching && !exiting;
        var mode=runtime.Prefs.Mode;
        status.Text=s==null?"摄像头已关闭":!s.ReadyFor(runtime.Prefs)?"准备跟踪…":
            string.Join(" · ",new[]{Pipeline.Face,Pipeline.Pose,Pipeline.Palm}
                .Where(runtime.Prefs.Enabled).Select(key=>GroupName(key)+" "+
                    (s.State(key).Mixed?"混合":s.State(key).Short)));
        RefreshTrackingMenu(active);
        wristMode.Available=runtime.Prefs.Usable && mode.UsesPalm();
        wristMode.Enabled=active;
        wristMode.Text=mode==TrackingMode.Wrist?"改用举手模式":"改用手腕跟随";
        mirrorMotion.Checked=runtime.Prefs.Mirror;
        mirrorMotion.Enabled=active;
        capture.Text=s!=null?"暂停并关闭摄像头":"打开摄像头";
        demoItem.Enabled=active && s==null;
        demoItem.Text=demoStart<0?"播放离线演示":"停止离线演示";
        if(demoStart>=0 && s==null) status.Text="离线演示 · 摄像头未启动";
        capture.Enabled=pin.Enabled=pass.Enabled=active;
        pin.Checked=pet?.Topmost==true;
        pass.Checked=pet?.ClickThrough==true;
        if(tray!=null) tray.Text=("Yuzu · "+status.Text)[..Math.Min(63,7+status.Text.Length)];
    }
    void Notify(string message)
    {
        if(testing || exiting) return;
        tray?.ShowBalloonTip(4000,"Yuzu",message,Forms.ToolTipIcon.Info);
    }
    void SetPass(bool enabled)
    {
        if(pet?.IsVisible!=true) return;
        try
        {
            pet.SetPassthrough(enabled);
            if(enabled) Notify("已开启穿透。双击托盘图标即可解除。");
        }
        catch(Exception e) { Notify(Runtime.Friendly(e)); }
        UpdateMenu();
    }
    void Restore()
    {
        if(tool?.IsVisible==true) { tool.WindowState=WindowState.Normal;tool.Activate();return; }
        if(wizard!=null) { wizard.WindowState=WindowState.Normal;wizard.Activate();return; }
        if(pet==null) return;
        SetPass(false); pet.Dock(); pet.Show();
    }
    void SaveWindow()
    {
        if(pet==null) return;
        var prefs=runtime.Prefs with { Size=pet.Zoom,Left=pet.Left,Top=pet.Top,Topmost=pet.Topmost };
        Remember(prefs);
    }
    void Remember(Preferences p)
    {
        runtime.Prefs=p;
        if(!p.Usable) return;
        try { runtime.Save(p); } catch(Exception) { Notify("设置保存失败。请检查磁盘空间和文件夹权限。"); }
    }
    void Import()
    {
        if(wizard!=null) { Restore(); return; }
        var open=new Microsoft.Win32.OpenFileDialog {Title="选择你有权使用的角色",Filter="3D 角色 (*.glb;*.vrm)|*.glb;*.vrm"};
        if(open.ShowDialog()==true) ChangeModel(open.FileName);
    }
    void ChangeModel(string path)
    {
        if(pet?.IsVisible!=true) return;
        try
        {
            var avatar=Glb.Load(path);
            pet.LoadCharacter(avatar);
            Remember(runtime.Prefs with { AvatarPath=path==Runtime.DefaultModel?"":path });
        }
        catch(Exception ex)
        {
            if(testing) throw;
            MessageBox.Show(Runtime.AvatarIssue(ex)+"已保留原角色。","Yuzu · 导入失败");
        }
    }

    async Task ConfigureAsync()
    {
        if (wizard!=null) { Restore(); return; }
        if (switching || exiting) return;
        bool resume=runtime.Session!=null;
        bool demo=demoStart>=0;
        switching=true;
        try
        {
            render.Stop();
            demoStart=-1;
            if (pet!=null) { SetPass(false); pet.Hide(); }
            await runtime.StopAsync();
            if(exiting) return;
            var w=wizard=new Setup(runtime);
            w.Closed+=async (_,_)=>{
                wizard=null;
                if(exiting) return;
                if(!w.Entered && pet==null) { await QuitAsync();return; }
                try
                {
                    await ShowPetAsync(w.Entered && !w.OfflineMode);
                    if(!w.Entered && resume) await ToggleAsync();
                    if(w.OfflineMode || !w.Entered && demo) PlayDemo();
                }
                catch(Exception error) { ReportFatal(error); }
            };
            w.Show();
        }
        catch(Exception ex) { ReportFatal(ex); }
        finally { switching=false;UpdateMenu(); }
    }
    void ReportFatal(Exception error)
    {
        if(testing && reports!=null) File.WriteAllText(Path.Combine(reports,"failure.txt"),error.ToString());
        else MessageBox.Show(Runtime.Friendly(error),"Yuzu");
        _=QuitAsync(1);
    }
    async Task ShowPetAsync(bool retainCamera)
    {
        if(!retainCamera) await runtime.StopAsync();
        if(exiting) return;
        var prefs=runtime.Prefs;
        if(pet==null)
        {
            pet=new Pet(prefs);
            pet.Menu=()=>menu.Show(Forms.Cursor.Position);
            pet.Settings=OpenSettings;
            pet.RequestExit=async ()=>await QuitAsync();
            pet.Moved=SaveWindow;
        }
        pet.Topmost=prefs.Topmost;
        try { pet.LoadCharacter(Glb.Load(Runtime.ModelPath(prefs))); }
        catch(Exception) when(!string.IsNullOrEmpty(prefs.AvatarPath))
        {
            pet.LoadCharacter(Glb.Load(Runtime.DefaultModel));
            Notify("上次的角色打不开，已切换到 Mint。请从菜单重新导入。");
        }
        pet.Show();
        render.Start();
        UpdateMenu();
        if(!retainCamera && prefs.Usable && runtime.IntelReport.Length==0) _=DiscoverAsync(runtime);
    }
    async Task ToggleAsync()
    {
        if(switching || exiting || wizard!=null) return;
        demoStart=-1;
        if(runtime.Session==null && !runtime.Prefs.Usable) { await ConfigureAsync();return; }
        switching=true;
        try
        {
            if(runtime.Session!=null) { await runtime.StopAsync(); return; }
            var prefs=runtime.Prefs;
            var started=await runtime.StartSavedAsync(exit.Token);
            var hint=DeviceUi.FallbackHint(started);
            if(hint.Length>0) Notify(hint);
            if(prefs.Mode==TrackingMode.Full && !prefs.Zero.ElbowsCalibrated)
                Notify("双臂还没有校准。请在托盘菜单中选择重新校准。");
        }
        catch(Exception ex)
        {
            try { await runtime.StopAsync(); } catch { }
            if(!exiting && !testing) MessageBox.Show(Runtime.Friendly(ex),"Yuzu · 启动失败");
        }
        finally { switching=false;UpdateMenu(); }
    }
    async void OnTick(object? sender,EventArgs e)
    {
        if(pet==null || exiting) return;
        long now=Environment.TickCount64;
        var s=runtime.Session;
        if (s!=null || (demoStart>=0 && now-demoStart>=DemoMotion.Duration*1000)) demoStart=-1;
        bool showcasing=demoStart>=0;
        var rig=showcasing?DemoMotion.At((now-demoStart)*.001f):runtime.ReadMotion(runtime.Prefs).Pose;
        pet.Frame(rig,now*.001,s==null && !showcasing,showcasing);
        if(now-lastMenu<600 || switching) return;
        lastMenu=now;
        UpdateMenu();
        string? error=s?.Problem(now)??s?.FaceState.Error??s?.PoseState.Error??s?.PalmState.Error;
        if(error==null) return;
        switching=true;
        try { await runtime.StopAsync(); }
        catch(Exception) { Notify("关闭摄像头时遇到问题。请退出后重试。"); return; }
        finally { switching=false; }
        Notify(s?.Problem(now)??"跟踪已暂停。请在托盘中重新打开摄像头，或用设置向导检查设备。");
    }
    async Task QuitAsync(int code=0)
    {
        if(exiting) return;
        exiting=true;
        exit.Cancel();
        render.Stop();
        wizard?.Close();
        tool?.Close();
        try { await pending.WaitAsync(TimeSpan.FromSeconds(8)); }
        catch(Exception) { if(testing) code=1; }
        try { if(runtime!=null) await runtime.StopAsync().WaitAsync(TimeSpan.FromSeconds(6)); }
        catch(Exception e)
        {
            if(testing && reports!=null) File.WriteAllText(Path.Combine(reports,"shutdown-error.txt"),e.ToString());
            code=1;
        }
        if(pet!=null) {pet.ClosingForExit=true;pet.Close();}
        if(tray!=null) {tray.Visible=false;tray.Dispose();trayRemoved=true;}
        icon?.Dispose(); menu.Dispose(); runtime?.Dispose();
        if(testing && testData!=null)
        {
            if(!trayRemoved) code=1;
            try { Directory.Delete(testData,true); } catch { code=1; }
            if(code==0 && reports!=null) File.AppendAllText(Path.Combine(reports,"smoke.txt"),"PASS tray quit, release and cleanup\n");
        }
        Shutdown(code);
    }
}
