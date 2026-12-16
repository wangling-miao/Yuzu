using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Yuzu;

public partial class Setup : Window
{
    readonly Runtime runtime;
    // Input-priority timers can remain queued behind a continuously dirty
    // software-rendered scene. Sample the latest exposure at normal priority;
    // never enqueue one dispatcher action per camera frame.
    readonly DispatcherTimer tick=new(DispatcherPriority.Normal) { Interval=TimeSpan.FromMilliseconds(33) };
    readonly CancellationTokenSource cancel=new();
    readonly List<string> characters=[Runtime.DefaultModel,Runtime.Bundled("Orbit")];
    readonly string[] names=["欢迎使用 Yuzu","检查摄像头","准备动作跟踪","校准姿势","试试跟随效果"];
    readonly string[] actions=["打开摄像头","继续","开始跟踪","开始校准","进入桌面"];
    readonly FrameworkElement[] pages;
    Preferences choice;
    Installed installed=new(null,null);
    Calibration? calibration;
    ClosedEyes? closedEyes;
    long closedSince;
    WriteableBitmap? previewBitmap;
    bool preparing, updating, environmentOk, verified, modelOk, disposed;
    bool hasNpu;
    int step;
    long calibrationStarted;
    string cameraId="";
    public bool Entered {get;private set;}
    public bool OfflineMode {get;private set;}
    internal Func<string,string?>? SelectPackage {get;set;}
    internal Func<string?>? PickAvatar {get;set;}
    internal Rig LastPose {get;private set;}
    internal long BridgeSteps {get;private set;}
    internal bool Busy=>preparing;
    internal long DisplayTicks {get;private set;}
    internal string CalibrationState=>$"page={step} running={Running} tick={tick.IsEnabled} ticks={DisplayTicks} collecting={calibration!=null}";
    internal int CurrentStep=>step;
    internal bool Calibrated=>verified;
    internal string CurrentError=>Status.Text;

    internal Setup(Runtime host)
    {
        runtime=host;
        choice=host.Prefs.Usable?host.Prefs:host.Prefs with { Mode=TrackingMode.Wrist };
        InitializeComponent();
        pages=[Welcome,Devices,Install,Calibrate,Finish];
        PreviewMirror.IsChecked=choice.PreviewMirror;
        MotionMirror.IsChecked=FinalMirror.IsChecked=choice.Mirror;
        TrackingChoice.ItemsSource=LiveChoice.ItemsSource=new[]{"完整手臂 · 双肘和手腕入镜","举手模式 · 抬手和放下","只跟踪脸","手腕跟随 · 近景移动双手"};
        TrackingChoice.SelectedIndex=LiveChoice.SelectedIndex=(int)choice.Mode;
        RefreshGuide();
        AutoStart.IsChecked=choice.StartTracking;
        StayOnTop.IsChecked=choice.Topmost;
        SpeechLevel.ItemsSource=DeviceUi.SpeechChoices;
        SpeechLevel.SelectedIndex=(int)choice.Sensitivity;
        SpeechLevel.SelectionChanged+=(_,_)=>{
            if(SpeechLevel.SelectedIndex>=0)
                choice=choice with { Sensitivity=(MouthSensitivity)SpeechLevel.SelectedIndex };
        };
        InitTrackingOptions();
        cameraId=choice.CameraId;
        SelectCharacter(Runtime.ModelPath(choice));
        ShowPage(0);
        tick.Tick+=OnTick;
        BlinkDetails.Expanded+=(_,_)=>Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
            if(!disposed && BlinkDetails.IsExpanded) BlinkDetails.BringIntoView();
        }));
        Loaded+=(_,_)=>tick.Start();
        Closed+=(_,_)=>{
            disposed=true; tick.Stop(); cancel.Cancel(); DropPreview();
        };
        var work=SystemParameters.WorkArea;
        MaxWidth=Math.Max(600,work.Width-12);
        MinWidth=Math.Min(MinWidth,MaxWidth);
        Width=Math.Min(Width,MaxWidth);
        MaxHeight=Math.Max(420,work.Height-12);
        MinHeight=Math.Min(MinHeight,MaxHeight);
        Height=Math.Min(Height,MaxHeight);
        SizeChanged+=(_,_)=>Preview.Height=Math.Clamp((ActualHeight-355)*.52,76,137);
    }

    internal void SelectCharacter(string path)
    {
        try
        {
            var model=Glb.Load(path);
            Stage.Replace(new ModelView(model));
            choice=choice with { AvatarPath=path==Runtime.DefaultModel?"":path };
            modelOk=true;
            if(!characters.Contains(path)) characters.Add(path);
            CharacterDetail.Text=$"{(model.IndependentBlink?"独立眨眼":"双眼同步")}   ·   {model.MouthSummary}";
            StageCaption.Text=model.Title;
            UpdateMessage("");
        }
        catch(Exception ex)
        {
            if (!modelOk && path!=Runtime.DefaultModel) SelectCharacter(Runtime.DefaultModel);
            UpdateMessage(Runtime.AvatarIssue(ex)+(modelOk?"已保留原角色。":"请重新安装或完整解压应用。"),Runtime.Detail(ex));
        }
        updating=true;
        CharacterBox.ItemsSource=characters.Select(Path.GetFileNameWithoutExtension).ToArray();
        CharacterBox.SelectedIndex=characters.IndexOf(Runtime.ModelPath(choice));
        updating=false;
    }
    void CharacterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updating || CharacterBox.SelectedIndex<0) return;
        SelectCharacter(characters[CharacterBox.SelectedIndex]);
    }
    void ImportAvatar(object sender,RoutedEventArgs e)
    {
        string? path;
        if (PickAvatar!=null) path=PickAvatar();
        else
        {
            var open=new OpenFileDialog {Title="选择你有权使用的角色",Filter="3D 角色 (*.glb;*.vrm)|*.glb;*.vrm"};
            path=open.ShowDialog(this)==true?open.FileName:null;
        }
        if(path!=null) SelectCharacter(path);
        RefreshButtons();
    }

    void UpdateMessage(string message,string detail="")
    {
        Feedback.Visibility=string.IsNullOrWhiteSpace(message)?Visibility.Collapsed:Visibility.Visible;
        if (Feedback.Visibility==Visibility.Collapsed || step!=2) UseCpu.Visibility=Visibility.Collapsed;
        if(ErrorDetail.Text!=detail) ErrorPanel.IsExpanded=false;
        ErrorDetail.Text=detail;
        ErrorPanel.Visibility=detail.Length>0?Visibility.Visible:Visibility.Collapsed;
        Status.Text=message;
    }
    void ShowPage(int page)
    {
        step=page;
        for(int i=0;i<pages.Length;i++) pages[i].Visibility=page==i?Visibility.Visible:Visibility.Collapsed;
        Counter.Text=$"{page+1} / 5";
        Heading.Text=names[page];
        Steps.Value=page+1;
        if (page is not (1 or 3 or 4)) DropPreview();
        PreviewPanel.Visibility=page is 1 or 3 or 4 ? Visibility.Visible:Visibility.Collapsed;
        Previous.Visibility=page==0?Visibility.Collapsed:Visibility.Visible;
        Next.Content=actions[page];
        Scroller.ScrollToTop();
        RefreshButtons();
    }
    void RefreshButtons()
    {
        Previous.IsEnabled=!preparing;
        Next.IsEnabled=!preparing && modelOk && step switch {
            1=>environmentOk && runtime.Session is { LastFrame:>=0 } session && session.Problem(Environment.TickCount64)==null,
            2=>Available && Confirmed,
            3=>calibration==null && Running,
            4=>verified && Running && closedEyes==null,
            _=>true
        };
        TryDemo.IsEnabled=!preparing && modelOk;
        UseCpu.IsEnabled=step==2 && Next.IsEnabled;
        foreach (var panel in pages) panel.IsEnabled=!preparing;
        PackageButtons();
    }

    async Task Work(Func<Task> operation)
    {
        if (preparing || disposed) return;
        preparing=true;
        UpdateMessage("");
        RefreshButtons();
        try { await operation(); }
        catch(Exception e) { if (!disposed) UpdateMessage(Runtime.Friendly(e),Runtime.Detail(e)); }
        finally
        {
            preparing=false;
            if (!disposed) RefreshButtons();
        }
    }
    async Task DevicesAsync()
    {
        verified=false;
        ShowPage(1);
        CameraResult.Text="正在查找摄像头…";
        PlatformInfo.Text=$"Windows {Environment.OSVersion.Version} · {RuntimeInformation.OSArchitecture}"+
            $" · {RuntimeInformation.FrameworkDescription}\n显示适配器   {Runtime.Graphics()}";
        DriverHint.Text="正在检查这台电脑…";
        RuntimeInfo.Text="";
        environmentOk=false;
        try
        {
            await runtime.DetectAsync(cancel.Token);
            string probe=runtime.IntelReport;
            var lines=probe.Split('\n',StringSplitOptions.TrimEntries);
            RuntimeInfo.Text=string.Join("\n",lines.Select((line,i)=>i==0?line.Split('-')[0]:line));
            hasNpu=runtime.Available.Intel;
            RefreshDeviceChoices();
            if(runtime.Amd?.Hardware.Found==true) RuntimeInfo.Text+="\n"+runtime.Amd.Hardware.Message;
            environmentOk=RuntimeInformation.ProcessArchitecture==Architecture.X64 &&
                RuntimeInformation.OSArchitecture==Architecture.X64 && OperatingSystem.IsWindowsVersionAtLeast(10,0,19041) &&
                lines.Any(l=>l.StartsWith("CPU",StringComparison.Ordinal));
            DriverHint.Text=environmentOk
                ? (hasNpu?"CPU 可用，已检测到 Intel NPU":runtime.Amd?.Hardware.Found==true?"CPU 可用，AMD 组件可在下一步检查":"CPU 可用　·　找不到 Intel NPU")
                : "请使用 Windows 10 版本 2004 或更高版本的 x64 电脑，并检查 CPU 驱动。";
        }
        catch(Exception e)
        {
            DriverHint.Text="无法加载跟踪组件。请重新安装或完整解压应用。";
            RuntimeInfo.Text=Runtime.Detail(e);
        }
        await runtime.StopAsync();
        DropPreview();
        CameraInfo[] devices;
        try { devices=await runtime.Cameras().WaitAsync(TimeSpan.FromSeconds(8),cancel.Token); }
        catch(Exception e)
        {
            updating=true; CameraBox.ItemsSource=null; updating=false;
            CameraResult.Text=CameraErrors.Describe(e);
            RuntimeInfo.Text+="\n"+Runtime.Detail(e);
            return;
        }
        updating=true;
        CameraBox.ItemsSource=devices;
        var saved=Array.FindIndex(devices,d=>d.Id==cameraId);
        CameraBox.SelectedIndex=saved>=0?saved:(devices.Length>0 && cameraId==""?0:-1);
        updating=false;
        if(devices.Length==0) { CameraResult.Text="找不到摄像头。连接后点“重新检测”，也可以先看离线演示。"; return; }
        if(CameraBox.SelectedIndex<0) { CameraResult.Text="找不到上次的摄像头。请选择另一台。";return; }
        await OpenCamera();
    }
    async Task OpenCamera()
    {
        if(CameraBox.SelectedItem is not CameraInfo info) return;
        cameraId=info.Id;
        DropPreview();
        CameraResult.Text="正在打开摄像头…";
        try
        {
            await runtime.OpenAsync(info.Id,true,cancel.Token);
            CameraResult.Text="预览已开启";
        }
        catch(Exception e) { CameraResult.Text=CameraErrors.Describe(e); RuntimeInfo.Text+="\n"+Runtime.Detail(e); }
    }
    async Task StartModelsAsync()
    {
        choice=choice with {
            Face=DeviceUi.Selected(FaceDevice),Pose=DeviceUi.Selected(BodyDevice),Hand=DeviceUi.Selected(HandDevice),
            TongueDevice=DeviceUi.Override(TongueDevice),FingerDevice=DeviceUi.Override(FingerDevice),
            PoseModel=(PoseVariant)PoseSize.SelectedItem,
            FaceRate=(int)(FaceRate.SelectedItem??30),PoseRate=(int)(BodyRate.SelectedItem??15),
            CameraId=cameraId, PreviewMirror=PreviewMirror.IsChecked==true, Mirror=MotionMirror.IsChecked==true,
            Zero=new()
        };
        BackendInfo.Text="正在启动跟踪…";
        UseCpu.Visibility=Visibility.Collapsed;
        string? cameraFailure=null;
        try
        {
            try { await runtime.OpenAsync(cameraId,true,cancel.Token); }
            catch(Exception e) { cameraFailure=CameraErrors.Describe(e); throw; }
            await runtime.TrackAsync(choice,cancel.Token);
            var session=runtime.Session!;
            long start=Environment.TickCount64;
            while (session.Face==null || (!FaceOnly && session.Pose==null) || (choice.NeedsPalm && session.Palm==null))
            {
                if (!Running) throw new InvalidOperationException(session.FaceState.Error??session.PoseState.Error??session.PalmState.Error);
                if (session.Problem(Environment.TickCount64) is { } failure) throw new InvalidOperationException(failure);
                if (Environment.TickCount64-start>12000) throw new TimeoutException("未能在 12 秒内获得首帧结果。");
                await Task.Delay(50,cancel.Token);
            }
            ShowDecisions(session);
            calibration=null; verified=false;
            Samples.Value=0;
            CalibrationInfo.Text="准备好后点“开始校准”";
            ShowPage(3);
        }
        catch(Exception ex) { await StartupFailed(ex,cameraFailure); }
    }
    bool FaceOnly=>choice.Mode==TrackingMode.Face;
    bool Wrist=>choice.Mode==TrackingMode.Wrist;
    bool Near=>choice.Mode.UsesPalm();
    bool Confirmed=>FaceOnly || Accept.IsChecked==true;
    bool Available=>installed.ReadyFor(choice);
    bool Running=>runtime.Session?.ReadyFor(choice)==true;
    void RefreshGuide()
    {
        Framing.Text=choice.Mode switch {
            TrackingMode.Full=>"把脸、双肘和手腕放进画面。正视镜头，睁眼闭嘴，双臂自然下垂。",
            TrackingMode.Raise=>"正视镜头，双手放下。校准后在脸旁举手，角色会跟着抬手。",
            TrackingMode.Wrist=>"正视镜头，放松双肩。手肘可以在画面外。",
            _=>"请面向镜头，睁眼并轻轻闭嘴。手臂会保持放松。"
        };
        LiveGuide.Text=FaceOnly?
            (choice.Mirror?"向左歪头，角色会朝画面左侧歪头":"向左歪头，角色会朝画面右侧歪头"):
            (choice.Mirror?"举起左手，角色会抬起画面左侧的手":"举起左手，角色会抬起画面右侧的手");
        if(Near) LiveGuide.Text=LiveGuide.Text.Replace("举起左手","在脸旁举起左手");
        if(Wrist) LiveGuide.Text=choice.Mirror?
            "从脸旁举起左手，画面左手会跟着动。试着慢慢移到下巴。":
            "从脸旁举起左手，画面右手会跟着动。试着慢慢移到下巴。";
        LeftGuide.Text="校准后，"+LiveGuide.Text;
    }
    async void ModeChanged(object sender,SelectionChangedEventArgs e)
    {
        if(updating || preparing || step is not (2 or 3)) return;
        int index=((System.Windows.Controls.ComboBox)sender).SelectedIndex;
        if(index<0 || index==(int)choice.Mode) return;
        updating=true;
        TrackingChoice.SelectedIndex=LiveChoice.SelectedIndex=index;
        updating=false;
        choice=choice with { Mode=(TrackingMode)index,Zero=new() };
        calibration=null; verified=false;
        Samples.Value=0;
        RefreshGuide();
        await Work(async ()=>
        {
            if(step==2) { ShowPackages();return; }
            if(!Available || !Confirmed)
            {
                await runtime.StopAsync();
                ShowPage(2);
                await InspectAsync();
                return;
            }
            CalibrationInfo.Text="正在切换跟踪方式…";
            try
            {
                await runtime.TrackAsync(choice,cancel.Token);
                ShowDecisions(runtime.Session!);
                CalibrationInfo.Text="准备好后点“开始校准”";
            }
            catch(Exception ex)
            {
                await runtime.StopAsync();
                ShowPage(2);
                await InspectAsync();
                UpdateMessage("切换失败。请检查跟踪设备后重试。",Runtime.Detail(ex));
            }
        });
    }
    void ResetBlink(string text="眨眼太浅时试试")
    {
        closedEyes=null;
        CalibrateBlink.Content="校准闭眼";
        BlinkInfo.Text=text;
        RefreshButtons();
    }
    void BeginBlink(object sender,RoutedEventArgs e)
    {
        if(closedEyes!=null) { ResetBlink();return; }
        closedEyes=new(choice.Zero);
        closedSince=Environment.TickCount64;
        CalibrateBlink.Content="取消校准";
        BlinkInfo.Text="请轻轻闭上双眼，保持一秒";
        RefreshButtons();
    }

    void StartCalibration()
    {
        calibration=new Calibration(choice.Mode);
        calibrationStarted=Environment.TickCount64;
        verified=false;
        Samples.Value=0;
        CalibrationInfo.Text=calibration.Hint;
    }

    async void GoNext(object sender,RoutedEventArgs e) => await Work(async ()=>
    {
        switch(step)
        {
            case 0: await DevicesAsync(); break;
            case 1:
                await runtime.StopAsync();
                ShowPage(2);
                await InspectAsync();
                break;
            case 2: await StartModelsAsync(); break;
            case 3: StartCalibration(); break;
            case 4:
                if (!verified || !Running || closedEyes!=null || runtime.Session is not {} live || live.Problem(Environment.TickCount64)!=null)
                    throw new InvalidOperationException("跟踪已中断。请返回检查摄像头。");
                choice=choice with { Complete=true,StartTracking=AutoStart.IsChecked==true,Topmost=StayOnTop.IsChecked==true };
                if (!choice.Usable) throw new InvalidOperationException("请重新校准");
                runtime.Save(choice);
                live.ShowPreview=false;
                Entered=true;
                Close();
                break;
        }
    });
    async void Back(object sender,RoutedEventArgs e) => await Work(async ()=>
    {
        calibration=null;
        if(step==4) ResetBlink();
        if (step==4 && Running && runtime.Session is {} current && current.Problem(Environment.TickCount64)==null)
        {
            Samples.Value=0; CalibrationInfo.Text="准备好后点“开始校准”";
            ShowPage(3);
            return;
        }
        await runtime.StopAsync();
        if (step>=3) { ShowPage(2); await InspectAsync(); }
        else if(step==2) await DevicesAsync();
        else ShowPage(0);
    });
    async void Demo(object sender,RoutedEventArgs e)=>await Work(async ()=>
    {
        await runtime.StopAsync();
        runtime.Prefs=runtime.Prefs with {AvatarPath=choice.AvatarPath};
        Entered=OfflineMode=true;
        Close();
    });
    async void RefreshCameras(object sender,RoutedEventArgs e)=>await Work(DevicesAsync);
    async void CameraChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!updating && step==1) await Work(OpenCamera);
    }
    async void Download(object sender,RoutedEventArgs e)=>await Work(()=>InstallAsync(true));
    async void OfflineImport(object sender,RoutedEventArgs e)=>await Work(()=>InstallAsync(false));
    void ConsentChanged(object sender,RoutedEventArgs e)=>RefreshButtons();
    void MirrorChanged(object sender,RoutedEventArgs e)
    {
        if(sender==FinalMirror) MotionMirror.IsChecked=FinalMirror.IsChecked;
        else FinalMirror.IsChecked=MotionMirror.IsChecked;
        choice=choice with {Mirror=MotionMirror.IsChecked==true,PreviewMirror=PreviewMirror.IsChecked==true};
        RefreshGuide();
    }
    void Link(string url)
    {
        try { Process.Start(new ProcessStartInfo(url){UseShellExecute=true}); }
        catch(Exception e) { UpdateMessage("无法打开链接。请检查默认浏览器或系统设置。",url+"\n"+Runtime.Detail(e)); }
    }
    void Examples(object sender,RoutedEventArgs e)=>ExampleInfo.Open(this);
    void PrivacySettings(object sender,RoutedEventArgs e)=>Link("ms-settings:privacy-webcam");
    void Drivers(object sender,RoutedEventArgs e)=>Link("https://www.intel.com/content/www/us/en/download/794734/intel-npu-driver-windows.html");
    void License(object sender,RoutedEventArgs e)=>Link("https://www.ultralytics.com/license");
    void DropPreview()
    {
        previewBitmap=null;
        Preview.Source=null;
    }
    void OnTick(object? sender,EventArgs e)
    {
        DisplayTicks++;
        // Hold one snapshot of the independent result queues through a UI tick.
        // A newly completed exposure after drawing could otherwise be in the
        // future relative to 'now' or disagree with the pose shown on screen.
        var s=runtime.Session;
        var live=runtime.ReadMotion(choice);
        var f=live.Face; var p=live.Body; var palm=live.Palm;
        long now=live.Time;
        BridgeSteps=live.BridgeSteps;
        bool active=(step is 3 or 4) && Running;
        var pose=LastPose=live.Pose;
        Stage.Set(pose,now*.001,!active);
        if(s==null || step is not (1 or 3 or 4)) return;
        using var frame=s.TakePreview();
        if (frame!=null)
        {
            if (previewBitmap==null || previewBitmap.PixelWidth!=frame.Width || previewBitmap.PixelHeight!=frame.Height)
            {
                previewBitmap=new(frame.Width,frame.Height,96,96,PixelFormats.Bgr32,null);
                Preview.Source=previewBitmap;
            }
            previewBitmap.WritePixels(new(0,0,frame.Width,frame.Height),frame.Bytes,frame.Stride,0);
        }
        Flip.ScaleX=choice.PreviewMirror?-1:1;
        var fault=s.Problem(now)??s.FaceState.Error??s.PoseState.Error??s.PalmState.Error;
        if(fault!=null)
        {
            string? cameraProblem=s.Problem(now);
            if(cameraProblem!=null) UpdateMessage(cameraProblem);
            else UpdateMessage("跟踪已暂停。请返回检查跟踪设备。",fault);
            if(step==1) CameraResult.Text="预览已停止";
            if(step==3) Tracking.Text="跟踪已暂停";
            if(step==4) { FinalState.Text="跟踪已暂停"; MouthState.Text=BlinkSignals.Text=JawSignals.Text=LaneRates.Text=DetailSignals.Text=""; }
            Next.IsEnabled=false; calibration=null; verified=false;
            DropPreview();
            return;
        }
        if (!active) return;
        bool face=f!=null && f.Data.Seen && f.Current(now,240);
        bool body=p!=null && p.Data.Seen && p.Current(now,360) &&
            (!face || Motion.Paired(f!.Data,p.Data));
        var bones=body?p!.Data:default;
        bool Supported(Joint j)=>p!=null && p.Contains(j);
        int elbows=(Supported(bones.ElbowL)?1:0)+(Supported(bones.ElbowR)?1:0);
        int wrists=(Supported(bones.WristL)?1:0)+(Supported(bones.WristR)?1:0);
        bool complete=body && bones.ShoulderL.Visible && bones.ShoulderR.Visible && elbows==2 && wrists==2;
        var left=live.LeftActive;
        var right=live.RightActive;
        string hands=(left,right) switch {
            (true,true)=>"双手已抬起",(true,false)=>"左手已抬起",(false,true)=>"右手已抬起",_=>"把手抬到镜头里"
        };
        if(Wrist) hands=(left,right) switch {
            (true,true)=>"双手跟随中",(true,false)=>"左手跟随中",(false,true)=>"右手跟随中",_=>"把手抬到镜头里"
        };
        var missing=live.Missing;
        bool handOcclusion=step==4 && Wrist && live.Covering && (!face || missing>0);
        string faceState=handOcclusion?"手掌挡住了脸":face && missing==0?"跟踪中":
            missing is >0 and <=190?"正在找回面部":"请面向镜头";
        string info=$"{DeviceUi.Lane(Pipeline.Face,s.FaceState)}　·　{faceState}";
        if(FaceOnly) info+="　·　只跟踪脸";
        else
        {
            string status=Near?(Wrist?"手腕跟随":"举手模式"):
                complete?(step==4 && choice.Zero.ElbowsCalibrated?"手臂已校准":"双臂已入镜"):
                "请让双肘和手腕入镜";
            info+=$"\n上半身　{s.PoseState.Short}　·　{status}";
            if(choice.NeedsPalm) info+="　·　"+DeviceUi.Lane(Pipeline.Palm,s.PalmState);
            if(Near) info+="\n"+(step==3?"校准时请放下手":(face && missing==0 || left || right)?hands:"");
            else info+=$"\n手肘 {elbows} / 2    手腕 {wrists} / 2"+(!complete?"    近景可选手腕跟随":"");
        }
        string timings=$"面部 {f?.Milliseconds:0.0} ms"+(FaceOnly?"":$"　上半身 {p?.Milliseconds:0.0} ms")+
            (choice.NeedsPalm?$"　手掌 {palm?.Milliseconds:0.0} ms":"");
        if(Near) timings+=$"\n上半身模型　手肘 {elbows} / 2　手腕 {wrists} / 2";
        Tracking.ToolTip=FinalState.ToolTip=timings;
        if(step==3) Tracking.Text=info;
        else FinalState.Text=info;
        if (step==4 && closedEyes!=null)
        {
            if(closedEyes.Add(f,now) is { Valid:true } calibrated)
            {
                choice=choice with { Zero=calibrated };
                ResetBlink("闭眼已校准");
            }
            else if(now-closedSince>6000) ResetBlink("没看清双眼。请正对镜头重试。");
        }
        if (step==4)
        {
            bool expressions=face && missing==0;
            if(BlinkDetails.IsExpanded) BlinkSignals.Text=expressions?
                $"本人　左眼 {f!.Data.BlinkLeft:P0}　右眼 {f.Data.BlinkRight:P0}（原始值）\n"+
                $"角色　左眼 {pose.RightEye:P0}　右眼 {pose.LeftEye:P0}（闭合幅度）":"暂时看不清双眼";
            if(BlinkDetails.IsExpanded)
            {
                JawSignals.Text=expressions?
                    $"张嘴原始值 {f!.Data.Metrics.RawJaw:P1}　唇距 {f.Data.Lips.Gap:P1}（相对眼距）\n"+
                    $"校准后 {Motion.Map(f.Data,default,choice.Zero,false,choice.Sensitivity).Jaw:P1}　角色张嘴 {pose.Jaw:P1}":"";
                string Timing(string name,Sample? sample,DeviceState state)
                {
                    var rate=sample is { RateHz:>0 } && sample.Current(now,400)?$"{sample.RateHz:0.0} 帧/秒":"测量中";
                    return $"{name}　{state.Short}　{rate}　{sample?.Milliseconds:0.0} ms";
                }
                LaneRates.Text=Timing("面部",f,s.FaceState);
                if(!FaceOnly) LaneRates.Text+="\n"+Timing("上半身",p,s.PoseState);
                if(choice.NeedsPalm) LaneRates.Text+="\n"+Timing("手掌",palm,s.PalmState);
                var details=new List<string>();
                if(choice.TrackTongue && s.FaceState.Detail is {} t)
                    details.Add($"舌部 {t.Short} "+(expressions && f!.Data.Metrics.DetailCount>0?
                        $"{f.Data.Metrics.DetailMilliseconds:0.0} ms · 伸出 {pose.Tongue.Out:P0}":"等待嘴部入镜"));
                if(choice.UsesFingers && s.PalmState.Detail is {} h)
                    details.Add($"手指 {h.Short} "+(palm!=null && palm.Current(now,400) && palm.Data.Metrics.DetailCount>0?
                        $"{palm.Data.Metrics.DetailMilliseconds:0.0} ms · 检查 {palm.Data.Metrics.DetailCount} 只手":"等待手掌入镜"));
                DetailSignals.Text=string.Join("　",details);
            }
            var lips=pose.Lips;
            MouthState.Text=handOcclusion?"移开手掌后，表情会继续跟随":expressions?$"口型    张嘴 {pose.Jaw:P0}    圆唇 {lips.Funnel:P0}    噘嘴 {lips.Pucker:P0}\n"+
                $"拉伸嘴角 {lips.Stretch:P0}    闭唇 {lips.Close:P0}    微笑 {pose.Smile:P0}":"";
        }
        if (calibration==null || step!=3) return;
        var result=calibration.Add(f,p,now);
        Samples.Value=calibration.Count;
        CalibrationInfo.Text=calibration.Hint;
        if (result!=null)
        {
            choice=choice with {Zero=result};
            verified=true; calibration=null;
            ShowPage(4);
        }
        else if(now-calibrationStarted>12000)
        {
            calibration=null;
            CalibrationInfo.Text=!face || Math.Abs(f!.Data.Pitch)>28?
                "可把摄像头放到接近眼睛的高度，再试一次。":
                choice.Mode==TrackingMode.Full?"请让双肘和手腕入镜，或切换到手腕跟随。":"请面向镜头，睁眼闭嘴后重试。";
            RefreshButtons();
        }
    }
}
