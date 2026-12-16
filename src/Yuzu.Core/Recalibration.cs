namespace Yuzu.Core;

// A draft owns numeric samples only. No settings are written while collecting.
// If the user retries a take and it times out, retain the last valid draft.
public sealed class Recalibration
{
    readonly Preferences original;
    Calibration? neutral;
    ClosedEyes? eyes;
    long since;
    bool committed;
    public Neutral? Draft { get; private set; }
    public bool Busy=>neutral!=null || eyes!=null;
    public bool Eyes=>eyes!=null;
    public int Count=>neutral?.Count??eyes?.Count??0;
    public int Needed=>Eyes?ClosedEyes.Needed:Calibration.Needed;
    public bool Ready=>!committed && !Busy && Draft is { Valid:true } &&
        (original.Mode!=TrackingMode.Full || Draft.ElbowsCalibrated);
    public string Instruction=>original.Mode switch {
        TrackingMode.Full=>"正视镜头，睁眼闭嘴。双手自然下垂，让双肘和手腕入镜。",
        TrackingMode.Raise or TrackingMode.Wrist=>"正视镜头，睁眼闭嘴。放松双肩，先放下手。",
        _=>"正视镜头，睁眼并轻轻闭嘴。"
    };
    public string Hint { get; private set; }="";
    public Recalibration(Preferences saved)
    {
        if(!saved.Usable) throw new InvalidOperationException("请先完成首次设置");
        original=saved;
    }

    public void Start(long now,bool blinkOnly=false)
    {
        if(committed || Busy) throw new InvalidOperationException("请先结束当前校准");
        since=now;
        if(blinkOnly)
        {
            eyes=new(Draft??original.Zero);
            Hint="轻轻闭上双眼，保持一秒";
        }
        else
        {
            neutral=new(original.Mode);
            Hint=Instruction;
        }
    }

    public void Stop(string reason)
    {
        neutral=null;
        eyes=null;
        Hint=reason;
    }

    public void Observe(Sample? face,Sample? pose,long now)
    {
        if(!Busy || now<since) return;
        if(now-since>(Eyes?6000:12000))
        {
            Stop(Eyes?"没看清双眼。请正对镜头重试。":original.Mode==TrackingMode.Full?
                "请让双肘和手腕入镜，再试一次。":"把摄像头放到接近眼睛的高度，再试一次。");
            return;
        }
        // Ignore observations queued before the explicit start action.
        if(face?.Time<since) face=null;
        if(pose?.Time<since) pose=null;
        var candidate=Eyes?eyes!.Add(face,now):neutral!.Add(face,pose,now);
        if(neutral!=null) Hint=neutral.Hint;
        if(candidate==null) return;
        if(!Eyes)
        {
            // A new open-eye reading may invalidate an old closed-eye value.
            // Reuse it only when it still spans a useful range.
            var last=Draft??original.Zero;
            candidate=candidate with {
                ClosedL=last.ClosedL>=candidate.BlinkL+.13f?last.ClosedL:0,
                ClosedR=last.ClosedR>=candidate.BlinkR+.13f?last.ClosedR:0
            };
        }
        if(!candidate.Valid) { Stop("动作幅度不稳定。请放松后重试。");return; }
        Draft=candidate;
        Stop(original.Mode==TrackingMode.Full && !candidate.ElbowsCalibrated?
            "请继续校准双臂":Eyes?"已记下闭眼幅度，可以保存":"已记下自然姿势，可以保存或继续校准闭眼");
    }

    public void Commit(Preferences current,Action<Preferences> save)
    {
        if(!Ready || !current.Usable || current.CameraId!=original.CameraId ||
            current.Mode!=original.Mode || current.Zero!=original.Zero)
            throw new InvalidOperationException("设置已更改。请重新校准。");
        save(current with {Zero=Draft!});
        committed=true;
    }
}

// Borrow an active camera without resetting its workers. When a paused user
// explicitly starts preview, release that session on every exit path.
public sealed class CalibrationPreview(CaptureSession? existing,Func<CancellationToken,Task<CaptureSession>> start,
    Func<CaptureSession,Task> stop):IAsyncDisposable
{
    readonly SemaphoreSlim gate=new(1);
    bool disposed;
    public CaptureSession? Active { get; private set; }

    public async Task OpenAsync(CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            if(Active!=null) return;
            var session=existing??await start(token);
            try
            {
                token.ThrowIfCancellationRequested();
                if(session.Problem(Environment.TickCount64) is { } message)
                    throw new InvalidOperationException(message);
                session.ShowPreview=true;
                Active=session;
            }
            catch
            {
                if(existing==null) await stop(session);
                throw;
            }
        }
        finally { gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync();
        try
        {
            if(disposed) return;
            disposed=true;
            if(Active is {} session)
            {
                Active=null;
                session.ShowPreview=false;
                if(existing==null) await stop(session);
            }
        }
        finally { gate.Release(); }
    }
}
