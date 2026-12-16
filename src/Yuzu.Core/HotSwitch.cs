namespace Yuzu.Core;

public sealed partial class CaptureSession
{
    readonly SemaphoreSlim switching=new(1,1);
    TaskCompletionSource<VideoFrame>? trial;
    Action? palmObserver;

    InferenceLane? Lane(Pipeline group)=>group switch {
        Pipeline.Face=>face,Pipeline.Pose=>pose,Pipeline.Palm=>palm,
        _=>throw new ArgumentException("请选择面部、上半身或手部")
    };
    public DeviceState State(Pipeline group)=>group switch {
        Pipeline.Face=>FaceState,Pipeline.Pose=>PoseState,Pipeline.Palm=>PalmState,
        _=>throw new ArgumentException("请选择面部、上半身或手部")
    };

    void EnsureCurrent(Pipeline group,InferenceLane original,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(disposed || Lane(group)!=original) throw new OperationCanceledException("摄像头会话已切换");
        if(fault!=null) throw new InvalidOperationException(fault);
    }

    async Task TrialAsync(Pipeline group,InferenceLane original,IProcessor candidate,CancellationToken token)
    {
        var next=new TaskCompletionSource<VideoFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock(gate)
        {
            EnsureCurrent(group,original,token);
            trial=next;
        }
        VideoFrame? frame=null;
        try
        {
            frame=await next.Task.WaitAsync(TimeSpan.FromSeconds(5),token);
            var observation=await Task.Run(()=>candidate.Infer(frame),token);
            if(observation.Present>1 || !float.IsFinite(observation.Confidence))
                throw new InvalidDataException("新设备没有返回有效结果");
        }
        finally
        {
            // Cancellation can race the camera handing off its retained
            // reference. Reclaim it even if WaitAsync resolved by timeout.
            lock(gate)
            {
                if(trial==next) trial=null;
                if(frame==null && next.Task.IsCompletedSuccessfully) frame=next.Task.Result;
            }
            frame?.Dispose();
        }
    }

    // Compile away from the dispatcher, try one new exposure alongside the
    // active lane, then publish at the receive lock boundary. Saving is part of
    // the transaction. A failed save leaves all three old lanes intact.
    public async Task<DeviceState> SwitchAsync(Pipeline group,Preferences desired,Func<IProcessor> create,
        Action<DeviceState>? commit=null,CancellationToken cancellation=default)
    {
        if(!desired.Enabled(group)) throw new InvalidOperationException("这项跟踪已关闭");
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(stop.Token,cancellation);
        var token=linked.Token;
        await switching.WaitAsync(token);
        IProcessor? candidate=null;
        InferenceLane? uncommitted=null;
        try
        {
            InferenceLane old;
            lock(gate)
            {
                old=Lane(group)??throw new InvalidOperationException("请先开启这项跟踪");
                EnsureCurrent(group,old,token);
            }
            candidate=await Task.Run(create,token);
            var state=candidate.Status;
            static bool Matches(DeviceState s,Backend requested)=>
                s.Ready && s.Device!=null && (requested==Backend.Auto || s.Device==requested);
            if(!Matches(state,desired.For(group)) ||
               (desired.Detail(group) is { } extra ?
                    state.Detail==null || !Matches(state.Detail,desired.For(extra)) : state.Detail!=null))
                throw new InvalidOperationException("设备与所选跟踪方式不匹配");
            await TrialAsync(group,old,candidate,token);
            lock(gate)
            {
                EnsureCurrent(group,old,token);
                // Interleaving with Receive is impossible. Any result that
                // arrives on the old worker after this point is unreachable.
                uncommitted=new InferenceLane(candidate,desired.Rate(group),
                    group==Pipeline.Palm?palmObserver:null,old.Latest,lastFrame);
                candidate=null;
                commit?.Invoke(state);
                switch(group)
                {
                    case Pipeline.Face: face=uncommitted; break;
                    case Pipeline.Pose: pose=uncommitted; break;
                    case Pipeline.Palm: palm=uncommitted; break;
                }
                uncommitted=null;
            }
            await old.DisposeAsync();
            return state;
        }
        finally
        {
            try
            {
                candidate?.Dispose();
                if(uncommitted!=null) await uncommitted.DisposeAsync();
            }
            finally { switching.Release(); }
        }
    }
}
