using System.Diagnostics;
using Microsoft.Win32;

namespace Yuzu;

public partial class DeviceSettings:Window
{
    readonly Runtime runtime;
    readonly CancellationTokenSource cancel;
    readonly TaskCompletionSource finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
    bool closed,editing;
    string operationDetails="";
    internal bool RequestCalibration { get; private set; }
    internal bool Busy { get; private set; }
    internal Task Finished=>finished.Task;
    internal Func<string,string?>? PickModel { get;set; }
    internal DeviceSettings(Runtime host,CancellationToken exit)
    {
        runtime=host;
        cancel=CancellationTokenSource.CreateLinkedTokenSource(exit);
        InitializeComponent();
        DeviceUi.Fit(this);
        var p=host.Prefs;
        HandCard.Visibility=p.NeedsPalm?Visibility.Visible:Visibility.Collapsed;
        PoseCard.Visibility=p.Mode==TrackingMode.Face?Visibility.Collapsed:Visibility.Visible;
        TongueRow.Visibility=p.TrackTongue?Visibility.Visible:Visibility.Collapsed;
        FingerRow.Visibility=p.UsesFingers?Visibility.Visible:Visibility.Collapsed;
        SetChoices(p);
        SpeechLevel.ItemsSource=DeviceUi.SpeechChoices;
        SpeechLevel.SelectedIndex=(int)p.Sensitivity;
        DeviceUi.ModelBox(PoseSize,p.PoseModel);
        Face.SelectionChanged+=(_,_)=>{ if(!editing) Tongue.SelectedIndex=0; };
        Hand.SelectionChanged+=(_,_)=>{ if(!editing) Finger.SelectedIndex=0; };
        PoseSize.SelectionChanged+=async (_,_)=>{
            if(editing || Busy || closed) return;
            Consent.IsChecked=false;
            await Work("正在检查模型文件…",async ()=>{
                await InspectPose();
                Status.Text="点击应用后切换上半身模型";
            });
        };
        AmdOptions.Requested=async ()=>await Work("正在获取 AMD 支持…",async ()=>{
            var draft=Selected();
            await AmdOptions.AcquireAsync(host,cancel.Token);
            SetChoices(draft,host.Available);
            Status.Text=host.Available.Amd?"已连接 AMD 组件。应用后会逐项试跑。":"请查看 AMD 组件状态";
        });
        var timer=new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Normal) {Interval=TimeSpan.FromMilliseconds(750)};
        timer.Tick+=(_,_)=>{ if(!Busy && !closed) RefreshSpeeds(); };
        Loaded+=async (_,_)=>await Work("正在检查设备…",async ()=>{
            timer.Start();
            await InspectPose();
            await host.DetectAsync(cancel.Token);
            SetChoices(p,host.Available);
            Status.Text=host.Session==null?"摄像头已暂停，应用设置时会离线试跑模型。":"跟踪中，切换设备时动作可能短暂停顿。";
        });
        Closed+=(_,_)=>{
            closed=true;
            timer.Stop();
            cancel.Cancel();
            if(!Busy) Finish();
        };
    }

    void Finish()
    {
        cancel.Dispose();
        finished.TrySetResult();
    }
    void SetChoices(Preferences prefs,DeviceAvailability? available=null)
    {
        editing=true;
        DeviceUi.BackendBox(Face,prefs.Face,available:available);
        DeviceUi.BackendBox(Hand,prefs.Hand,available:available);
        DeviceUi.BackendBox(Pose,prefs.Pose,available:available);
        DeviceUi.BackendBox(Tongue,prefs.TongueDevice,"跟随面部",available);
        DeviceUi.BackendBox(Finger,prefs.FingerDevice,"跟随手部",available);
        editing=false;
    }
    Preferences Selected()=>runtime.Prefs with {
        Face=DeviceUi.Selected(Face),Pose=DeviceUi.Selected(Pose),Hand=DeviceUi.Selected(Hand),
        TongueDevice=DeviceUi.Override(Tongue),FingerDevice=DeviceUi.Override(Finger),
        PoseModel=(PoseVariant)PoseSize.SelectedItem
    };

    async Task Work(string pending,Func<Task> task)
    {
        if(Busy || closed) return;
        Busy=true;
        Fields.IsEnabled=Recalibrate.IsEnabled=false;
        Status.Text=pending;
        Done.Content="取消并关闭";
        operationDetails="";
        try { await task(); }
        catch(Exception ex)
        {
            if(closed) return;
            Status.Text=DeviceUi.Failed(ex);
            operationDetails=Runtime.Detail(ex);
        }
        finally
        {
            Busy=false;
            if(closed) Finish();
            else
            {
                Refresh();
                Fields.IsEnabled=Recalibrate.IsEnabled=true;
                Done.Content="关闭";
            }
        }
    }

    void RefreshSpeeds()
    {
        var s=runtime.Session;
        var p=runtime.Prefs;
        long now=Environment.TickCount64;
        var lines=new List<string>();
        string Text(Pipeline k,Sample? sample)
        {
            if(s==null) return $"暂停中 · 已选{p.For(k).Label()}";
            var state=s.State(k);
            if(!state.Ready) return DeviceUi.Lane(k,state);
            string line=DeviceUi.Lane(k,state);
            if(sample==null) return line+" · 等待画面";
            if(!sample.Current(now,900)) return line+" · 等待新画面";
            if(sample.RateHz>0) line+=$" · {sample.RateHz:0.0} 帧/秒";
            if(More.IsExpanded)
            {
                string lane=k==Pipeline.Palm?"手部":k.Label();
                string detail=$"{lane}　{state.Actual}　{sample.Milliseconds:0.0} ms";
                if(state.Detail is {} extra)
                {
                    string name=k==Pipeline.Palm?"手指":"舌部";
                    string measured=sample.Data.Metrics.DetailCount>0?
                        $"{sample.Data.Metrics.DetailMilliseconds:0.0} ms":"等待入镜";
                    detail+=$"\n　{name}　{extra.Actual}　{measured}";
                }
                lines.Add(detail);
            }
            return line;
        }
        FaceState.Text=Text(Pipeline.Face,s?.Face);
        PoseState.Text=Text(Pipeline.Pose,s?.Pose)+" · "+p.PoseModel.Label();
        HandState.Text=Text(Pipeline.Palm,s?.Palm);
        bool slow=p.Mode!=TrackingMode.Face && p.PoseModel!=PoseVariant.Nano &&
            s?.Pose is { RateHz:>0 and <8 } body && body.Current(now,2000);
        RateHelp.Text=slow?"上半身更新较慢。想让动作更流畅，可以试试轻量档。":"";
        RateHelp.Visibility=slow?Visibility.Visible:Visibility.Collapsed;
        Timing.Text=string.Join("\n",lines);
    }
    void Refresh()
    {
        var s=runtime.Session;
        var p=runtime.Prefs;
        RefreshSpeeds();
        AmdOptions.Refresh(runtime.Amd);
        Availability.Text=runtime.Available.Intel || runtime.Available.Amd?
            "已检测到 NPU。应用前会逐项检查模型能否运行。":"当前可用设备为 CPU";
        if(!p.NeedsPalm || p.Mode==TrackingMode.Face)
            Availability.Text+="  可在设置向导中更换跟踪方式。";
        Report.Text=string.Join("\n",new[]{operationDetails,s==null?"":DeviceUi.Note(s),runtime.IntelReport}
            .Where(t=>t.Length>0));
        More.Visibility=Report.Text.Length>0 || s!=null?Visibility.Visible:Visibility.Collapsed;
    }

    async Task InspectPose()
    {
        if(runtime.Prefs.Mode==TrackingMode.Face) return;
        var selected=(PoseVariant)PoseSize.SelectedItem;
        bool cached=await Task.Run(()=>runtime.Models.PosePath(selected)!=null,cancel.Token);
        var package=ModelStore.PoseFor(selected);
        Cache.Text=cached?"所选模型已通过校验":$"待准备　{package.Filename} · {package.Size}";
        ApplyPose.IsEnabled=cached;
        Acquire.Visibility=cached?Visibility.Collapsed:Visibility.Visible;
        Fetch.IsEnabled=Offline.IsEnabled=!cached && Consent.IsChecked==true;
    }
    void ChangeConsent(object sender,RoutedEventArgs e)=>Fetch.IsEnabled=Offline.IsEnabled=Consent.IsChecked==true;

    async void Install(object sender,RoutedEventArgs e)
    {
        if(Consent.IsChecked!=true || Busy) return;
        var model=ModelStore.PoseFor((PoseVariant)PoseSize.SelectedItem);
        bool online=sender==Fetch;
        await Work(online?"正在下载并校验模型…":"正在校验模型文件…",async ()=>{
            var progress=new Progress<double>(amount=>{ if(!closed) Bar.Value=amount; });
            Bar.Value=0;
            Bar.Visibility=Visibility.Visible;
            try
            {
                if(online) await runtime.Models.DownloadAsync(model,progress,cancel.Token);
                else
                {
                    string? path;
                    if(PickModel!=null) path=PickModel(model.Filename);
                    else
                    {
                        var dialog=new OpenFileDialog {Title="选择 "+model.Filename,Filter="ONNX 模型|*.onnx"};
                        path=dialog.ShowDialog(this)==true?dialog.FileName:null;
                    }
                    if(path==null) { Status.Text="已取消导入";return; }
                    await using var input=File.OpenRead(path);
                    await runtime.Models.ImportAsync(model,input,progress,cancel.Token);
                }
                await InspectPose();
                Status.Text="模型已就绪，点击应用后试跑并切换。";
            }
            finally { Bar.Visibility=Visibility.Collapsed; }
        });
    }

    async void ApplyGroup(object sender,RoutedEventArgs e)
    {
        var k=sender==ApplyFace?Pipeline.Face:sender==ApplyHand?Pipeline.Palm:Pipeline.Pose;
        await Work("正在试跑所选设备，原设置继续生效…",async ()=>{
            var state=await runtime.ChangeAsync(k,Selected(),cancel.Token);
            operationDetails=string.Join("\n",state.Notes(k));
            Status.Text=DeviceUi.Changed(k,state,runtime.Session!=null);
        });
    }
    void ChangeSpeech(object sender,RoutedEventArgs e)
    {
        if(Busy || closed || SpeechLevel.SelectedIndex<0) return;
        var sensitivity=(MouthSensitivity)SpeechLevel.SelectedIndex;
        // The display filter reads the preference on its next frame. Keep
        // the current device sessions, calibration, and all unsaved choices.
        try
        {
            runtime.Save(runtime.Prefs with { Sensitivity=sensitivity });
            Status.Text="口型灵敏度已更新";
            operationDetails="";
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            SpeechLevel.SelectedIndex=(int)runtime.Prefs.Sensitivity;
            Status.Text="未能保存口型设置。请检查磁盘空间和文件夹权限。";
            operationDetails=Runtime.Detail(ex);
        }
        Refresh();
    }
    void Calibrate(object sender,RoutedEventArgs e)
    {
        if(Busy) return;
        RequestCalibration=true;
        Close();
    }
    void License(object sender,RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://www.ultralytics.com/license"){UseShellExecute=true}); }
        catch(Exception) { Status.Text="无法打开许可页面。请检查默认浏览器。"; }
    }
    void Dismiss(object sender,RoutedEventArgs e)=>Close();
}
