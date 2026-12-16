using Microsoft.Win32;

namespace Yuzu;

public partial class Setup
{
    readonly HashSet<Pipeline> failedDevices=[];
    void InitTrackingOptions()
    {
        DeviceUi.BackendBox(FaceDevice,choice.Face);
        DeviceUi.BackendBox(BodyDevice,choice.Pose);
        DeviceUi.BackendBox(HandDevice,choice.Hand);
        DeviceUi.BackendBox(FingerDevice,choice.FingerDevice,"跟随手部");
        DeviceUi.BackendBox(TongueDevice,choice.TongueDevice,"跟随面部");
        DeviceUi.ModelBox(PoseSize,choice.PoseModel);
        FaceRate.ItemsSource=BodyRate.ItemsSource=new int[]{10,15,20,24,30};
        FaceRate.SelectedItem=choice.FaceRate; BodyRate.SelectedItem=choice.PoseRate;
        Fingers.IsChecked=choice.TrackFingers;
        Tongue.IsChecked=choice.TrackTongue;
        void Details()
        {
            choice=choice with { TrackTongue=Tongue.IsChecked==true, TrackFingers=Fingers.IsChecked==true };
            ShowPackages();
        }
        Fingers.Click+=(_,_)=>Details();
        Tongue.Click+=(_,_)=>Details();
        HandDevice.SelectionChanged+=(_,_)=>FingerDevice.SelectedIndex=0;
        FaceDevice.SelectionChanged+=(_,_)=>TongueDevice.SelectedIndex=0;
        PoseSize.SelectionChanged+=async (_,_)=>{
            if(step!=2 || updating || preparing || PoseSize.SelectedItem is not PoseVariant selected) return;
            choice=choice with { PoseModel=selected };
            Accept.IsChecked=false;
            installed=installed with { PoseFile=null,Variant=selected };
            await Work(InspectAsync);
        };
        AmdOptions.Requested=async ()=>await Work(async ()=>{
            await AmdOptions.AcquireAsync(runtime,cancel.Token);
            if(!disposed) { RefreshDeviceChoices();ShowPackages(); }
        });
    }

    void RefreshDeviceChoices()
    {
        var face=DeviceUi.Selected(FaceDevice);
        var pose=DeviceUi.Selected(BodyDevice);
        var hand=DeviceUi.Selected(HandDevice);
        var fingers=DeviceUi.Override(FingerDevice);
        var tongue=DeviceUi.Override(TongueDevice);
        DeviceUi.BackendBox(FaceDevice,face,available:runtime.Available);
        DeviceUi.BackendBox(BodyDevice,pose,available:runtime.Available);
        DeviceUi.BackendBox(HandDevice,hand,available:runtime.Available);
        DeviceUi.BackendBox(FingerDevice,fingers,"跟随手部",runtime.Available);
        DeviceUi.BackendBox(TongueDevice,tongue,"跟随面部",runtime.Available);
    }

    IEnumerable<(Package Package,string Name)> Missing()
    {
        if(installed.FaceDirectory==null) yield return (ModelStore.Face,"面部模型");
        if(choice.NeedsPalm && installed.PalmFile==null) yield return (ModelStore.Palm,"掌检测模型");
        if(choice.UsesFingers && installed.HandFile==null) yield return (ModelStore.Hand,"手指模型");
        if(!FaceOnly && (installed.PoseFile==null || installed.Variant!=choice.PoseModel))
            yield return (ModelStore.PoseFor(choice.PoseModel),"上半身模型");
        if(choice.TrackTongue && installed.TongueFile==null) yield return (ModelStore.Tongue,"舌部模型");
    }

    void PackageButtons()
    {
        bool downloading=Missing().Any(m=>m.Package!=ModelStore.Tongue);
        Fetch.IsEnabled=Offline.IsEnabled=!preparing && !Available && Confirmed;
        Fetch.Visibility=!Available && downloading?Visibility.Visible:Visibility.Collapsed;
        Offline.Visibility=Available?Visibility.Collapsed:Visibility.Visible;
    }
    async Task InspectAsync()
    {
        installed=await Task.Run(()=>runtime.Models.Inspect(choice.PoseModel),cancel.Token);
        ShowPackages();
    }

    void ShowPackages()
    {
        PosePicker.Visibility=BodyLabel.Visibility=PosePackage.Visibility=BodyDevice.Visibility=BodyRate.Visibility=
            FingerOptions.Visibility=Terms.Visibility=Accept.Visibility=FaceOnly?Visibility.Collapsed:Visibility.Visible;
        PalmPackage.Visibility=HandDevice.Visibility=HandLabel.Visibility=
            choice.NeedsPalm?Visibility.Visible:Visibility.Collapsed;
        FingerDevice.IsEnabled=choice.TrackFingers;
        TongueDevice.IsEnabled=choice.TrackTongue;
        string Ready(bool yes)=>yes?"已就绪":"待补齐";
        FacePackage.Text="面部　"+Ready(installed.FaceDirectory!=null)+
            (choice.TrackTongue?"　　 舌部　"+Ready(installed.TongueFile!=null):"");
        PalmPackage.Text="手掌　"+Ready(installed.PalmFile!=null)+
            (choice.UsesFingers?"　　 手指　"+Ready(installed.HandFile!=null):"");
        PosePackage.Text="上半身　"+Ready(installed.PoseFile!=null);
        Source.Text=Available?"已通过文件校验，可以离线使用":
            string.Join("\n",Missing().Select(m=>m.Package==ModelStore.Tongue?
                "从完整安装包导入舌部模型，或先关闭舌部跟踪。":
                (m.Package==ModelStore.PoseFor(choice.PoseModel)?"Ultralytics · GitHub 官方仓库":"Google · storage.googleapis.com")+
                " · "+m.Package.Size));
        AmdOptions.Refresh(runtime.Amd);
        BackendInfo.Text=hasNpu || runtime.Available.Amd?
            "自动模式会分别测试每项跟踪，优先使用可用的 NPU。":"自动模式将使用 CPU";
        UseCpu.Visibility=Visibility.Collapsed;
        if(installed.PoseFile!=null && runtime.Prefs.Usable && runtime.Prefs.Mode!=TrackingMode.Face &&
           choice.PoseModel==runtime.Prefs.PoseModel) Accept.IsChecked=true;
        RefreshButtons();
    }

    async Task InstallAsync(bool online)
    {
        if(!Confirmed) throw new InvalidOperationException("请先阅读并确认模型许可");
        DownloadBar.Visibility=Visibility.Visible;
        try
        {
            foreach(var (package,label) in Missing().ToArray())
            {
                if(online && package==ModelStore.Tongue) continue;
                string name=package==ModelStore.Tongue?package.Files.Keys.Single():package.Filename;
                DownloadBar.Value=0;
                var progress=new Progress<double>(amount=>{ if(!disposed) DownloadBar.Value=amount; });
                UpdateMessage((online?"正在下载并校验":"正在校验")+label+"…");
                if(online) await runtime.Models.DownloadAsync(package,progress,cancel.Token);
                else
                {
                    string? path;
                    if(SelectPackage!=null) path=SelectPackage(name);
                    else
                    {
                        string pattern="*"+Path.GetExtension(name);
                        var dialog=new OpenFileDialog {Title="选择 "+name,Filter="跟踪模型|"+pattern};
                        path=dialog.ShowDialog(this)==true?dialog.FileName:null;
                    }
                    if(path==null) { UpdateMessage("已取消导入");break; }
                    await using var file=File.OpenRead(path);
                    await runtime.Models.ImportAsync(package,file,progress,cancel.Token);
                }
                UpdateMessage("");
            }
        }
        finally
        {
            DownloadBar.Visibility=Visibility.Collapsed;
            if(!disposed) { await InspectAsync(); Fetch.Content="重新下载"; }
        }
    }

    void ShowDecisions(CaptureSession session)
    {
        string hint=DeviceUi.FallbackHint(session);
        AutoHint.Visibility=hint.Length>0?Visibility.Visible:Visibility.Collapsed;
        AutoHint.Text=hint;
        AutoReasons.Text=DeviceUi.Note(session);
        ChoiceNotes.Visibility=AutoReasons.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
    }

    async Task StartupFailed(Exception ex,string? cameraFailure)
    {
        var session=runtime.Session;
        string? issue=cameraFailure??session?.Problem(Environment.TickCount64);
        var keys=new[]{Pipeline.Face,Pipeline.Pose,Pipeline.Palm};
        failedDevices.Clear();
        if(session!=null && issue==null)
            foreach(var k in keys.Where(k=>session.State(k).Error!=null)) failedDevices.Add(k);
        string? names=string.Join("、",failedDevices.Select(k=>k==Pipeline.Palm?"手部":k.Label()));
        string detail=session==null?"":string.Join("\n",keys.Where(k=>choice.Enabled(k)).Select(k=>$"{k.Label()}　{session.State(k)}"))+"\n";
        bool ManualNpu(Backend value)=>value is Backend.NPU or Backend.AMD;
        bool Has(Pipeline group,Backend d)=>choice.For(group)==d ||
            choice.Detail(group) is {} child && choice.For(child)==d;
        bool intel=failedDevices.Any(k=>Has(k,Backend.NPU));
        bool amd=failedDevices.Any(k=>Has(k,Backend.AMD));
        bool offer=failedDevices.Any(k=>ManualNpu(choice.For(k)) ||
            choice.Detail(k) is {} child && ManualNpu(choice.For(child)));
        await runtime.StopAsync();
        if(disposed) return;
        BackendInfo.Text=issue!=null?"请返回上一步检查摄像头":
            intel && !runtime.Available.Intel?"找不到 Intel NPU":
            amd && !runtime.Available.Amd?"找不到可用的 AMD NPU":names+"跟踪启动失败";
        UseCpu.Visibility=issue==null && offer?Visibility.Visible:Visibility.Collapsed;
        string hint=ex is TimeoutException?"等待跟踪结果超时。请重试或降低帧率。":
            offer?BackendInfo.Text+"。可将未启动的跟踪改用 CPU。":
            "请检查设备和模型文件后重试。";
        UpdateMessage(issue??hint,detail+Runtime.Detail(ex));
    }

    async void RetryCpu(object sender,RoutedEventArgs e)=>await Work(async ()=>{
        if(failedDevices.Contains(Pipeline.Face))
        {
            FaceDevice.SelectedItem=Backend.CPU;
            TongueDevice.SelectedIndex=0;
        }
        if(failedDevices.Contains(Pipeline.Pose)) BodyDevice.SelectedItem=Backend.CPU;
        if(failedDevices.Contains(Pipeline.Palm))
        {
            HandDevice.SelectedItem=Backend.CPU;
            FingerDevice.SelectedIndex=0;
        }
        await StartModelsAsync();
    });
}
