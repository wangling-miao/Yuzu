using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Yuzu;

public partial class Setup : Window
{
    readonly Runtime runtime;
    readonly DispatcherTimer tick=new(DispatcherPriority.Input) { Interval=TimeSpan.FromMilliseconds(33) };
    readonly CancellationTokenSource cancel=new();
    readonly List<string> characters=[Runtime.DefaultModel,Runtime.Bundled("Orbit")];
    readonly string[] names=["欢迎使用 Yuzu","检查这台电脑","准备本地模型","校准自然姿势","看看角色的反应"];
    readonly string[] actions=["同意并检测","继续","启动本地推理","开始校准","进入桌宠"];
    readonly FrameworkElement[] pages;
    Preferences choice;
    Installed installed=new(null,null);
    Calibration? calibration;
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
    internal bool Busy=>preparing;
    internal int CurrentStep=>step;
    internal bool Calibrated=>verified;
    internal string CurrentError=>Status.Text;

    internal Setup(Runtime host)
    {
        runtime=host; choice=host.Prefs;
        InitializeComponent();
        pages=[Welcome,Devices,Install,Calibrate,Finish];
        PreviewMirror.IsChecked=choice.PreviewMirror;
        MotionMirror.IsChecked=choice.Mirror;
        AutoStart.IsChecked=choice.StartTracking;
        StayOnTop.IsChecked=choice.Topmost;
        FaceDevice.ItemsSource=BodyDevice.ItemsSource=Enum.GetValues<Backend>();
        FaceRate.ItemsSource=BodyRate.ItemsSource=new int[]{10,15,20,24,30};
        FaceDevice.SelectedItem=choice.Face; BodyDevice.SelectedItem=choice.Pose;
        FaceRate.SelectedItem=choice.FaceRate; BodyRate.SelectedItem=choice.PoseRate;
        cameraId=choice.CameraId;
        SelectCharacter(Runtime.ModelPath(choice));
        ShowPage(0);
        tick.Tick+=OnTick;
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
            UpdateMessage("无法打开这个角色，已保留原角色。"+Runtime.Friendly(ex));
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
            var open=new OpenFileDialog {Title="选择有权使用的本地角色",Filter="3D 角色 (*.glb;*.vrm)|*.glb;*.vrm"};
            path=open.ShowDialog(this)==true?open.FileName:null;
        }
        if(path!=null) SelectCharacter(path);
        RefreshButtons();
    }

    void UpdateMessage(string message)
    {
        Status.Text=message;
        Feedback.Visibility=string.IsNullOrWhiteSpace(message)?Visibility.Collapsed:Visibility.Visible;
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
            2=>installed.Ready && Accept.IsChecked==true,
            3=>calibration==null && runtime.Session?.BothReady==true,
            4=>verified && runtime.Session?.BothReady==true,
            _=>true
        };
        TryDemo.IsEnabled=!preparing && modelOk;
        foreach (var panel in pages) panel.IsEnabled=!preparing;
        Fetch.IsEnabled=Offline.IsEnabled=!preparing && !installed.Ready &&
            (installed.PoseFile!=null || Accept.IsChecked==true);
        Fetch.Visibility=Offline.Visibility=installed.Ready?Visibility.Collapsed:Visibility.Visible;
    }

    async Task Work(Func<Task> operation)
    {
        if (preparing || disposed) return;
        preparing=true;
        UpdateMessage("");
        RefreshButtons();
        try { await operation(); }
        catch(Exception e) { if (!disposed) UpdateMessage(Runtime.Friendly(e)); }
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
        CameraResult.Text="正在枚举摄像头…";
        PlatformInfo.Text=$"Windows {Environment.OSVersion.Version} · {RuntimeInformation.OSArchitecture}"+
            $" · {RuntimeInformation.FrameworkDescription}\n显示适配器   {Runtime.Graphics()}";
        RuntimeInfo.Text="正在加载推理运行库并检测设备…";
        environmentOk=false;
        try
        {
            string probe=await Task.Run(NativeProcessor.Probe,cancel.Token);
            var lines=probe.Split('\n',StringSplitOptions.TrimEntries);
            RuntimeInfo.Text=string.Join("\n",lines.Select((line,i)=>i==0?line.Split('-')[0]:line));
            hasNpu=lines.Any(l=>l.StartsWith("NPU",StringComparison.Ordinal));
            environmentOk=RuntimeInformation.ProcessArchitecture==Architecture.X64 &&
                RuntimeInformation.OSArchitecture==Architecture.X64 && OperatingSystem.IsWindowsVersionAtLeast(10,0,19041) &&
                lines.Any(l=>l.StartsWith("CPU",StringComparison.Ordinal));
            DriverHint.Text=(hasNpu?"检测到 NPU，能否运行由模型编译及首帧推理决定。":
                "没有检测到可用的 Intel NPU，可直接选 CPU。")+" 更新系统驱动可能需要管理员权限和重启。";
            if (!environmentOk) RuntimeInfo.Text+="\n需要 Windows 10 2004 或更高版本、x64 和可用的 CPU 推理设备。";
        }
        catch(Exception e) { RuntimeInfo.Text=Runtime.Friendly(e); }
        await runtime.StopAsync();
        DropPreview();
        CameraInfo[] devices;
        try { devices=await runtime.Cameras().WaitAsync(TimeSpan.FromSeconds(8),cancel.Token); }
        catch(Exception e) { CameraResult.Text=CameraErrors.Describe(e); return; }
        updating=true;
        CameraBox.ItemsSource=devices;
        var saved=Array.FindIndex(devices,d=>d.Id==cameraId);
        CameraBox.SelectedIndex=saved>=0?saved:(devices.Length>0 && cameraId==""?0:-1);
        updating=false;
        if(devices.Length==0) { CameraResult.Text="未找到摄像头。连接后点“重新检测”，也可先离线体验。"; return; }
        if(CameraBox.SelectedIndex<0) { CameraResult.Text="上次的摄像头不在列表中。请选择要使用的设备。";return; }
        await OpenCamera();
    }
    async Task OpenCamera()
    {
        if(CameraBox.SelectedItem is not CameraInfo info) return;
        cameraId=info.Id;
        DropPreview();
        CameraResult.Text="正在等待第一帧…";
        try
        {
            await runtime.OpenAsync(info.Id,true,cancel.Token);
            CameraResult.Text="已收到本机画面。";
        }
        catch(Exception e) { CameraResult.Text=CameraErrors.Describe(e); }
    }
    async Task InspectAsync()
    {
        installed=await Task.Run(runtime.Models.Inspect,cancel.Token);
        FacePackage.Text=installed.FaceDirectory!=null?"✓  面部模型   ·   3 个文件校验通过":"面部模型   ·   缺失或 SHA-256 校验失败";
        PosePackage.Text=installed.PoseFile!=null?"✓  YOLO11n-Pose   ·   校验通过":"YOLO11n-Pose   ·   未安装或文件损坏";
        Source.Text=(installed.FaceDirectory==null?"Google  ·  storage.googleapis.com  ·  3.8 MB\n":"")+
            (installed.PoseFile==null?"官方源  ·  github.com/ultralytics/assets  ·  11.9 MB":"全部文件已就绪，无需联网。");
        BackendInfo.Text=hasNpu?"默认使用 CPU。NPU 编译或推理失败时会停止对应管线。":
            "未检测到 NPU。请使用 CPU 继续，程序不会自动替换你选择的设备。";
        if (installed.Ready && runtime.Prefs.Usable) Accept.IsChecked=true;
        RefreshButtons();
    }
    async Task InstallAsync(bool online)
    {
        if(installed.PoseFile==null && Accept.IsChecked!=true) throw new InvalidOperationException("请先阅读并确认模型许可。");
        DownloadBar.Visibility=Visibility.Visible;
        try
        {
            foreach(var package in new[]{ModelStore.Face,ModelStore.Pose})
            {
                bool face=package==ModelStore.Face;
                if (face ? installed.FaceDirectory!=null : installed.PoseFile!=null) continue;
                var name=face?"face_landmarker.task":ModelStore.PoseName;
                DownloadBar.Value=0;
                var progress=new Progress<double>(amount=>{ if(!disposed) DownloadBar.Value=amount; });
                UpdateMessage((online?"正在下载并校验 ":"正在验证 ")+name+"  ·  "+package.Url);
                if(online) await runtime.Models.DownloadAsync(package,progress,cancel.Token);
                else
                {
                    string? path;
                    if (SelectPackage!=null) path=SelectPackage(name);
                    else
                    {
                        var dialog=new OpenFileDialog {Title="选择官方文件 "+name,Filter=face?"官方模型|*.task":"官方模型|*.onnx"};
                        path=dialog.ShowDialog(this)==true?dialog.FileName:null;
                    }
                    if(path==null) { UpdateMessage("已取消。");break; }
                    await using var file=File.OpenRead(path);
                    await runtime.Models.ImportAsync(package,file,progress,cancel.Token);
                }
                UpdateMessage("");
            }
        }
        finally
        {
            DownloadBar.Visibility=Visibility.Collapsed;
            if (!disposed) { await InspectAsync(); Fetch.Content="重新下载"; }
        }
    }

    async Task StartModelsAsync()
    {
        choice=choice with {
            Face=(Backend)(FaceDevice.SelectedItem??Backend.CPU), Pose=(Backend)(BodyDevice.SelectedItem??Backend.CPU),
            FaceRate=(int)(FaceRate.SelectedItem??30),PoseRate=(int)(BodyRate.SelectedItem??15),
            CameraId=cameraId, PreviewMirror=PreviewMirror.IsChecked==true, Mirror=MotionMirror.IsChecked==true,
            Zero=new()
        };
        BackendInfo.Text="正在打开摄像头并编译模型…";
        try
        {
            try { await runtime.OpenAsync(cameraId,true,cancel.Token); }
            catch(Exception e) { throw new InvalidOperationException(CameraErrors.Describe(e)+" 请返回上一步重新选择。",e); }
            await runtime.TrackAsync(choice,cancel.Token);
            var session=runtime.Session!;
            long start=Environment.TickCount64;
            while (session.Face==null || session.Pose==null)
            {
                if (!session.BothReady) throw new InvalidOperationException(session.FaceState.Error??session.PoseState.Error);
                if (session.Problem(Environment.TickCount64) is { } failure) throw new InvalidOperationException(failure);
                if (Environment.TickCount64-start>12000) throw new TimeoutException("未能在 12 秒内获得两条管线的首帧结果。");
                await Task.Delay(50,cancel.Token);
            }
            calibration=null; verified=false;
            Samples.Value=0;
            CalibrationInfo.Text="准备好后点“开始校准”。";
            ShowPage(3);
        }
        catch
        {
            var session=runtime.Session;
            BackendInfo.Text=session==null?"启动失败。请检查设备。":
                $"面部  {session.FaceState}\n上半身  {session.PoseState}\n已停止。可手动选择 CPU 后重试。";
            await runtime.StopAsync();
            throw;
        }
    }
    void StartCalibration()
    {
        calibration=new Calibration();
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
                if (!verified || runtime.Session is not { BothReady:true } live || live.Problem(Environment.TickCount64)!=null)
                    throw new InvalidOperationException("跟踪中断，请先返回设备页。");
                choice=choice with { Complete=true,StartTracking=AutoStart.IsChecked==true,Topmost=StayOnTop.IsChecked==true };
                if (!choice.Usable) throw new InvalidOperationException("校准无效，请重试。");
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
        if (step==4 && runtime.Session is { BothReady:true } current && current.Problem(Environment.TickCount64)==null)
        {
            Samples.Value=0; CalibrationInfo.Text="点“开始校准”重新采样。";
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
        choice=choice with {Mirror=MotionMirror.IsChecked==true,PreviewMirror=PreviewMirror.IsChecked==true};
    }
    void Link(string url)
    {
        try { Process.Start(new ProcessStartInfo(url){UseShellExecute=true}); }
        catch(Exception e) { UpdateMessage(url+"  ·  "+e.Message); }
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
        long now=Environment.TickCount64;
        var s=runtime.Session;
        bool active=(step is 3 or 4) && s?.BothReady==true;
        var pose=LastPose=runtime.Pose(now,choice);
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
        var fault=s.Problem(now)??s.FaceState.Error??s.PoseState.Error;
        if(fault!=null)
        {
            UpdateMessage(fault+" 请返回重新检测设备。");
            Next.IsEnabled=false; calibration=null; verified=false;
            DropPreview();
            return;
        }
        if (!active) return;
        var f=s.Face; var p=s.Pose;
        bool face=f!=null && f.Data.Seen && f.Current(now,240);
        bool body=p!=null && p.Data.Seen && p.Current(now,360) &&
            (!face || Motion.Paired(f!.Data,p.Data));
        string info=$"面部   {s.FaceState.Actual}  ·  {f?.Milliseconds:0.0} ms  ·  {(face?"已跟踪":"等待正脸")}\n"+
                    $"上半身   {s.PoseState.Actual}  ·  {p?.Milliseconds:0.0} ms  ·  {(body?"已跟踪":"等待双肩")}";
        if (body)
        {
            var bones=p!.Data;
            info+="\n手肘 "+((bones.ElbowL.Visible?1:0)+(bones.ElbowR.Visible?1:0))+" / 2    手腕 "+
                ((bones.WristL.Visible?1:0)+(bones.WristR.Visible?1:0))+" / 2";
        }
        if(step==3) Tracking.Text=info;
        else FinalState.Text=info+"\n"+(choice.Zero.ElbowsCalibrated?"手臂已校准":"手肘未同时入镜，手臂使用默认中立角度。");
        if (step==4)
        {
            var lips=pose.Lips;
            MouthState.Text=face?$"口型信号    张开 {pose.Jaw:P0}    圆唇 {lips.Funnel:P0}    噘嘴 {lips.Pucker:P0}\n"+
                $"横拉 {lips.Stretch:P0}    压唇 {lips.Close:P0}    微笑 {pose.Smile:P0}":"等待面部重新入镜";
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
            CalibrationInfo.Text="未获得足够的清晰样本。请调整位置后重试。";
            RefreshButtons();
        }
    }
}
