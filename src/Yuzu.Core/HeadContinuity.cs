namespace Yuzu.Core;

// A new observation may be an empty result, an outlier or an actual turn.
// Keep the last *angles* briefly, never hold eyes, lips or camera frames.
internal sealed class HeadContinuity
{
    long last=-1,received=-1,query=-1,spikeAt=-1;
    Joint nose;
    float width;
    (float Yaw,float Pitch,float Roll) pose;
    bool accepted;
    public bool ChangedSubject { get; private set; }
    public long MissingFor(long now)=>accepted?0:received<0?long.MaxValue:Math.Max(0,now-received);

    public bool Inspect(Sample? sample,long now,bool covering)
    {
        ChangedSubject=false;
        if(sample==null || sample.Time<query)
            return accepted=false;
        if(sample.Time==query) return accepted;
        query=sample.Time;
        var f=sample.Data;
        accepted=false;
        if(!f.Seen || !sample.Contains(f.Nose,.48f) ||
           !(Math.Abs(f.Yaw)<=105 && Math.Abs(f.Pitch)<=84 && Math.Abs(f.Roll)<=115))
            return false;

        var size=f.Geometry.FaceWidth;
        if(!(size>=8 && float.IsFinite(size))) size=sample.Width>0?sample.Width*.22f:140;
        if(last>=0 && covering && (nose.Distance(f.Nose)>.16f*width ||
            Math.Abs(f.Yaw-pose.Yaw)>19 || Math.Abs(f.Roll-pose.Roll)>19 || Math.Abs(f.Pitch-pose.Pitch)>19))
            return false;
        if(last>=0 && (!covering && now-received>690 || nose.Distance(f.Nose)>1.08f*Math.Max(width,size) ||
                      Math.Max(width,size)>Math.Min(width,size)*2.25f))
        {
            // A spatial discontinuity breaks the association with both arms.
            // Fade the previous output while the new face settles.
            ChangedSubject=true;
            last=received=spikeAt=-1;
            pose=default;
            return false;
        }
        // A single anomalous mesh or wrap must not unwind a large turn.
        // Gate only discontinuities, never impose a fixed delay on normal motion.
        bool Spike(float a,float b)=>Math.Abs(a)>32 && Math.Abs(a-b)>33 &&
            (Math.Sign(a)!=Math.Sign(b) || Math.Abs(b)<12);
        if(last>=0 && sample.Time-last<245 && (Spike(pose.Yaw,f.Yaw) || Spike(pose.Pitch,f.Pitch) ||
           Spike(pose.Roll,f.Roll)) && (spikeAt<0 || sample.Time-spikeAt>215))
        {
            spikeAt=sample.Time;
            return false;
        }
        spikeAt=-1;
        last=sample.Time;
        received=Math.Min(now,sample.Time+(long)Math.Clamp(sample.Milliseconds,0,600)+35);
        nose=f.Nose;
        width=size;
        pose=(f.Yaw,f.Pitch,f.Roll);
        return accepted=true;
    }

    public Rig Resolve(Rig goal,Rig previous,long now)
    {
        if(accepted || MissingFor(now)>190) return goal;
        return goal with { Yaw=previous.Yaw, Pitch=previous.Pitch, Roll=previous.Roll };
    }

    public float Move(float from,float to,float dt)
    {
        float d=to-from;
        if(accepted && Math.Abs(d)<.45f && Math.Abs(to)>.45f) return from;
        float tau=accepted?Math.Clamp(107-Math.Abs(d)*6,48,105):158;
        // Bound genuine reacquisition, opposite extremes and UI stalls.
        float step=Math.Min(10,dt*(accepted?.32f:.215f));
        return from+Math.Clamp(d*(1-MathF.Exp(-dt/tau)),-step,step);
    }
}
