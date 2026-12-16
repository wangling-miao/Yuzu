using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Yuzu;

public partial class Recalibrate:Window,IAsyncDisposable
{
    readonly Runtime runtime;
    readonly Recalibration edit;
    readonly CalibrationPreview lease;
    readonly CancellationTokenSource cancel;
    readonly DispatcherTimer timer=new(DispatcherPriority.Normal){Interval=TimeSpan.FromMilliseconds(33)};
    WriteableBitmap? bitmap;
    bool live;
    internal bool Saved { get; private set; }

    internal Recalibrate(Runtime host,CancellationToken exit)
    {
        runtime=host;
        cancel=CancellationTokenSource.CreateLinkedTokenSource(exit);
        var prefs=runtime.Prefs;
        edit=new(prefs);
        lease=new(runtime.Session,runtime.StartSavedAsync,
            session=>session==runtime.Session?runtime.StopAsync():Task.CompletedTask);
        InitializeComponent();
        DeviceUi.Fit(this);
        bool paused=runtime.Session==null;
        Privacy.Text=paused?"点击后开启摄像头，画面只在本机处理。":"摄像头正在使用，预览只在本机显示。";
        SavedHint.Text=paused?"关闭后继续暂停":"关闭后继续跟随";
        Mode.Text=prefs.Mode switch {
            TrackingMode.Full=>"面部和双臂",
            TrackingMode.Face=>"面部",
            TrackingMode.Wrist=>"面部和近景手腕",
            _=>"面部和举手姿势"
        };
        Hint.Text=edit.Instruction;
        Flip.ScaleX=prefs.PreviewMirror?-1:1;
        timer.Tick+=Tick;
        Closed+=(_,_)=>{
            cancel.Cancel();
            timer.Stop();
            Preview.Source=null;
            bitmap=null;
        };
    }

    async void OpenCamera(object sender,RoutedEventArgs e)
    {
        Open.IsEnabled=false;
        Hint.Text="正在准备预览…";
        try
        {
            await lease.OpenAsync(cancel.Token);
            if(cancel.IsCancellationRequested) return;
            Invitation.Visibility=Visibility.Collapsed;
            live=Actions.IsEnabled=true;
            Hint.Text=edit.Instruction;
            timer.Start();
        }
        catch(Exception ex)
        {
            if(cancel.IsCancellationRequested) return;
            Open.IsEnabled=true;
            Hint.Text=Runtime.Friendly(ex);
            Hint.ToolTip=Runtime.Detail(ex);
        }
    }
    void Take(object sender,RoutedEventArgs e)
    {
        if(!live) return;
        if(edit.Busy) edit.Stop("已取消本次采集");
        else edit.Start(Environment.TickCount64,sender==Blink);
        Refresh();
    }
    void Refresh()
    {
        Progress.Maximum=edit.Needed;
        Progress.Value=edit.Ready?edit.Needed:edit.Count;
        Hint.Text=edit.Hint;
        Neutral.Content=edit.Busy && !edit.Eyes?"停止采集":"校准姿势";
        Blink.Content=edit.Eyes?"停止采集":"校准闭眼";
        Neutral.IsEnabled=!edit.Eyes;
        Blink.IsEnabled=!edit.Busy || edit.Eyes;
        Apply.IsEnabled=live && edit.Ready;
    }
    bool CheckSession()
    {
        var s=lease.Active;
        if(!live || s==null) return false;
        string? problem=s.Problem(Environment.TickCount64);
        if(runtime.Session==s && s.ReadyFor(runtime.Prefs) && problem==null) return true;
        live=Actions.IsEnabled=Apply.IsEnabled=false;
        Hint.Text=problem??"跟踪已中断。请检查设备后重试。";
        Preview.Source=null;
        bitmap=null;
        timer.Stop();
        s.ShowPreview=false;
        return false;
    }
    void Tick(object? sender,EventArgs e)
    {
        if(!CheckSession()) return;
        var session=lease.Active!;
        using var frame=session.TakePreview();
        if(frame!=null)
        {
            if(bitmap==null || bitmap.PixelWidth!=frame.Width || bitmap.PixelHeight!=frame.Height)
            {
                bitmap=new(frame.Width,frame.Height,96,96,PixelFormats.Bgr32,null);
                Preview.Source=bitmap;
            }
            bitmap.WritePixels(new(0,0,frame.Width,frame.Height),frame.Bytes,frame.Stride,0);
        }
        if(!edit.Busy) return;
        edit.Observe(session.Face,session.Pose,Environment.TickCount64);
        Refresh();
    }
    void Accept(object sender,RoutedEventArgs e)
    {
        if(!CheckSession() || !edit.Ready) return;
        try
        {
            edit.Commit(runtime.Prefs,runtime.Save);
            Saved=true;
            Close();
        }
        catch(Exception ex) { Hint.Text=Runtime.Friendly(ex); }
    }
    void Dismiss(object sender,RoutedEventArgs e)=>Close();
    public async ValueTask DisposeAsync()
    {
        cancel.Cancel();
        timer.Stop();
        await lease.DisposeAsync();
        cancel.Dispose();
    }
}
