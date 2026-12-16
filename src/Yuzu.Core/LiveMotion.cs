namespace Yuzu.Core;

// The preview, diagnostics and avatar all describe the same observation set.
// This object owns only numeric results and never keeps a camera image.
public readonly record struct LiveFrame(long Time,Rig Pose,Sample? Face,Sample? Body,Sample? Palm,
    bool LeftActive,bool RightActive,bool Covering,long Missing,long BridgeSteps);

public sealed class LiveMotion(Func<(Sample? Face,Sample? Body,Sample? Palm)> latest,Func<long>? clock=null)
{
    readonly Smoother filter=new();
    readonly object gate=new();
    Preferences? active;
    long lastDisplay=-1,bridges;
    long Now()=>clock?.Invoke()??Environment.TickCount64;

    LiveFrame Step(Preferences prefs)
    {
        var (face,body,palm)=latest();
        long now=Now();
        var rig=filter.At(now,face,body,prefs.Zero,prefs.Mirror,prefs.Mode,palm,prefs.Sensitivity);
        // The first frame at a device boundary may retain an older sample.
        if(!prefs.TrackTongue) rig=rig with { Tongue=default };
        bool wrist=prefs.Mode==TrackingMode.Wrist;
        return new(now,rig,face,body,palm,wrist?filter.LeftFollowing:filter.LeftRaised,
            wrist?filter.RightFollowing:filter.RightRaised,filter.HandOverFace,
            filter.HeadMissingMilliseconds(now),bridges);
    }

    public LiveFrame Read(Preferences prefs)
    {
        lock(gate)
        {
            active=prefs;
            var result=Step(prefs);
            lastDisplay=result.Time;
            return result;
        }
    }

    // A slow WPF draw must not turn a continuous path into an unidentified
    // hand at the nose. If the dispatcher falls behind, let incoming palm
    // observations advance the same filter. All freshness and subject checks
    // still apply. No callback is made when capture itself is stalled.
    public void PalmCompleted()
    {
        lock(gate)
        {
            if(active is { Mode:TrackingMode.Wrist } prefs && lastDisplay>=0 && Now()-lastDisplay>=90)
            {
                bridges++;
                Step(prefs);
            }
        }
    }
}
