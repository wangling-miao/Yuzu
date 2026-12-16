namespace Yuzu.Core;

public sealed record CameraInfo(string Id, string Name)
{
    public override string ToString() => Name;
}

public interface ICamera : IAsyncDisposable
{
    // Frames are borrowed for the duration of the callback.
    Task OpenAsync(string id, Action<VideoFrame> frame, Action<Exception> fault, CancellationToken cancellation);
}

public static class CameraErrors
{
    public static string Describe(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "请在摄像头权限中允许桌面应用访问摄像头。",
        TimeoutException => "摄像头连接超时。检查连接后重试。",
        OperationCanceledException => "已取消连接",
        _ when (uint)ex.HResult is 0x80070020 or 0x800700AA or 0xC00D4E85 =>
            "摄像头被占用。关闭正在使用它的应用后重试。",
        _ when (uint)ex.HResult==0xC00D3704 => "摄像头无法启动。请关闭其他相机应用，再检查驱动。",
        _ => "摄像头不可用。请检查连接和驱动，或换一台摄像头。"
    };
}

// Each camera occupies its own session. Old callbacks cannot publish into a
// new session after hot unplug, a camera switch, or cancellation at startup.
public sealed partial class CaptureSession(ICamera camera) : IAsyncDisposable
{
    readonly object gate = new();
    readonly CancellationTokenSource stop = new();
    readonly TaskCompletionSource first = new(TaskCreationOptions.RunContinuationsAsynchronously);
    volatile InferenceLane? face, pose, palm;
    DeviceState faceInit = new(""), poseInit = new(""), palmInit = new("");
    VideoFrame? preview;
    bool showPreview, disposed;
    string? fault;
    long lastFrame = -1;
    public Sample? Face => face?.Latest;
    public Sample? Pose => pose?.Latest;
    public Sample? Palm => palm?.Latest;
    public DeviceState PalmState => palm?.State ?? palmInit;
    public DeviceState FaceState => face?.State ?? faceInit;
    public DeviceState PoseState => pose?.State ?? poseInit;
    public bool BothReady => FaceState.Ready && PoseState.Ready;
    public bool ReadyFor(Preferences prefs)=>ReadyFor(prefs.Mode) &&
        (!prefs.NeedsPalm || PalmState.Ready) && (!prefs.TrackTongue || FaceState.Detail?.Ready==true) &&
        (!prefs.UsesFingers || PalmState.Detail?.Ready==true);
    public bool ReadyFor(TrackingMode mode) => FaceState.Ready && (mode==TrackingMode.Face ||
        PoseState.Ready && (!mode.UsesPalm() || PalmState.Ready));
    public long LastFrame => Interlocked.Read(ref lastFrame);
    public string? Problem(long now) => Volatile.Read(ref fault) ??
        (LastFrame >= 0 && now-LastFrame > 3200 ? "摄像头画面已中断。请检查连接后重试。" : null);

    public bool ShowPreview
    {
        set
        {
            lock (gate)
            {
                showPreview=value;
                if (!value) { preview?.Dispose(); preview=null; }
            }
        }
    }
    public VideoFrame? TakePreview()
    {
        lock (gate) { var result=preview; preview=null; return result; }
    }
    void Receive(VideoFrame frame)
    {
        lock (gate)
        {
            if (disposed || fault!=null) return;
            Interlocked.Exchange(ref lastFrame,frame.Time);
            if (showPreview) { preview?.Dispose(); preview=frame.Retain(); }
            if(trial is { } request)
            {
                trial=null;
                if(!request.TrySetResult(frame.Retain())) frame.Dispose();
            }
            face?.Offer(frame);
            pose?.Offer(frame);
            palm?.Offer(frame);
            first.TrySetResult();
        }
    }
    void Failed(Exception ex)
    {
        lock (gate)
        {
            if (disposed) return;
            fault=CameraErrors.Describe(ex);
            trial?.TrySetException(ex); trial=null;
            first.TrySetException(ex);
        }
    }

    public async Task OpenAsync(string id, CancellationToken cancellation=default)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new InvalidOperationException("请选择摄像头");
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(stop.Token,cancellation);
        await camera.OpenAsync(id,Receive,Failed,linked.Token).WaitAsync(TimeSpan.FromSeconds(12),linked.Token);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(6),linked.Token);
    }

    public static int PalmRate(Preferences prefs)=>prefs.Mode==TrackingMode.Wrist
        ? Math.Clamp(prefs.FaceRate,10,30) : Math.Min(15,prefs.PoseRate);

    public void AdjustPalmRate(Preferences prefs)
    {
        if(prefs.NeedsPalm) palm?.SetRate(PalmRate(prefs));
    }
    public async Task EnableAsync(Preferences prefs, Func<Pipeline,Backend,IProcessor> factory, Action? palmCompleted=null)
    {
        await DisableAsync();
        palmObserver=palmCompleted;
        var token=stop.Token;
        async Task Start(Pipeline kind, Backend device, int fps)
        {
            IProcessor? processor=null;
            try
            {
                processor=await Task.Run(()=>factory(kind,device), token).ConfigureAwait(false);
                lock (gate)
                {
                    if (disposed) return;
                    var lane=new InferenceLane(processor,fps,kind==Pipeline.Palm?palmCompleted:null);
                    processor=null; // ownership transferred to worker
                    if (kind==Pipeline.Face) face=lane;
                    else if(kind==Pipeline.Pose) pose=lane;
                    else palm=lane;
                }
            }
            catch (Exception ex)
            {
                lock (gate)
                {
                    var state=new DeviceState("",$"{kind.Label()} · {device.Label()} · {ex.Message}");
                    if (kind==Pipeline.Face) faceInit=state;
                    else if(kind==Pipeline.Pose) poseInit=state;
                    else palmInit=state;
                }
            }
            finally { processor?.Dispose(); }
        }
        await Task.WhenAll(Start(Pipeline.Face,prefs.Face,prefs.FaceRate),
            prefs.Mode!=TrackingMode.Face?Start(Pipeline.Pose,prefs.Pose,prefs.PoseRate):Task.CompletedTask,
            prefs.NeedsPalm?Start(Pipeline.Palm,prefs.Hand,PalmRate(prefs)):Task.CompletedTask);
    }

    public async Task DisableAsync()
    {
        InferenceLane? a,b,c;
        lock (gate)
        {
            trial?.TrySetCanceled(); trial=null;
            palmObserver=null;
            a=face; b=pose; c=palm; face=pose=palm=null;
            faceInit=poseInit=palmInit=new("");
        }
        await Task.WhenAll(a?.DisposeAsync().AsTask()??Task.CompletedTask,b?.DisposeAsync().AsTask()??Task.CompletedTask,
            c?.DisposeAsync().AsTask()??Task.CompletedTask)
            .ConfigureAwait(false);
    }
    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed=true;
            preview?.Dispose();
            preview=null;
        }
        stop.Cancel();
        first.TrySetCanceled();
        try { await camera.DisposeAsync(); }
        finally { await DisableAsync(); stop.Dispose(); }
    }
}
