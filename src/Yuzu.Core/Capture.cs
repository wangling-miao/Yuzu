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
        UnauthorizedAccessException => "摄像头权限被拒绝。请允许桌面应用访问摄像头。",
        TimeoutException => "摄像头启动超时。请检查连接或驱动后重试。",
        OperationCanceledException => "已停止打开摄像头。",
        _ when (uint)ex.HResult is 0xC00D3704 or 0x80070020 or 0x800700AA or 0xC00D4E85 =>
            $"摄像头可能被占用，或驱动无法启动。请关闭其他相机应用后重试。0x{ex.HResult:X8}",
        _ => $"摄像头不可用 · {ex.Message} (0x{ex.HResult:X8})"
    };
}

// Each camera occupies its own session. Old callbacks cannot publish into a
// new session after hot unplug, a camera switch, or cancellation at startup.
public sealed class CaptureSession(ICamera camera) : IAsyncDisposable
{
    readonly object gate = new();
    readonly CancellationTokenSource stop = new();
    readonly TaskCompletionSource first = new(TaskCreationOptions.RunContinuationsAsynchronously);
    InferenceLane? face, pose;
    DeviceState faceInit = new(""), poseInit = new("");
    VideoFrame? preview;
    bool showPreview, disposed;
    string? fault;
    long lastFrame = -1;
    public Sample? Face => face?.Latest;
    public Sample? Pose => pose?.Latest;
    public DeviceState FaceState => face?.State ?? faceInit;
    public DeviceState PoseState => pose?.State ?? poseInit;
    public bool BothReady => FaceState.Ready && PoseState.Ready;
    public long LastFrame => Interlocked.Read(ref lastFrame);
    public string? Problem(long now) => Volatile.Read(ref fault) ??
        (LastFrame >= 0 && now-LastFrame > 3200 ? "摄像头超过 3 秒没有提供新画面，请检查连接。" : null);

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
            face?.Offer(frame);
            pose?.Offer(frame);
            first.TrySetResult();
        }
    }
    void Failed(Exception ex)
    {
        lock (gate)
        {
            if (disposed) return;
            fault=CameraErrors.Describe(ex);
            first.TrySetException(ex);
        }
    }

    public async Task OpenAsync(string id, CancellationToken cancellation=default)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new InvalidOperationException("没有选中摄像头。");
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(stop.Token,cancellation);
        await camera.OpenAsync(id,Receive,Failed,linked.Token).WaitAsync(TimeSpan.FromSeconds(12),linked.Token);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(6),linked.Token);
    }

    public async Task EnableAsync(Preferences prefs, Func<Pipeline,Backend,IProcessor> factory)
    {
        await DisableAsync();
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
                    var lane=new InferenceLane(processor,fps);
                    processor=null; // ownership transferred to worker
                    if (kind==Pipeline.Face) face=lane;
                    else pose=lane;
                }
            }
            catch (Exception ex)
            {
                lock (gate)
                {
                    var state=new DeviceState("",$"{device} 启动失败 · {ex.Message}");
                    if (kind==Pipeline.Face) faceInit=state;
                    else poseInit=state;
                }
            }
            finally { processor?.Dispose(); }
        }
        await Task.WhenAll(Start(Pipeline.Face,prefs.Face,prefs.FaceRate),Start(Pipeline.Pose,prefs.Pose,prefs.PoseRate));
    }

    public async Task DisableAsync()
    {
        InferenceLane? a,b;
        lock (gate)
        {
            a=face; b=pose; face=pose=null;
            faceInit=poseInit=new("");
        }
        await Task.WhenAll(a?.DisposeAsync().AsTask()??Task.CompletedTask,b?.DisposeAsync().AsTask()??Task.CompletedTask)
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
