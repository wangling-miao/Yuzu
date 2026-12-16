namespace Yuzu.Core;

// Work in the original, unreflected camera frame. The detector's two palm
// slots are ranked by confidence, not by handedness. Do not use the slot
// number as a side or count a second display tick as new evidence.
internal sealed class RaiseTracker
{
    sealed class Side(int sign)
    {
        long lastEvidence=-1, seenAt=-1;
        int hits;
        Arm pose=Arm.Rest(sign);
        public bool Active { get; private set; }

        public Arm Update(long now, long stamp, float height, float lateral, bool blocked)
        {
            if(blocked)
            {
                hits=0;
                Active=false;
                lastEvidence=Math.Max(lastEvidence,stamp);
                return Arm.Rest(sign);
            }
            if(stamp>lastEvidence)
            {
                if(lastEvidence<0 || stamp-lastEvidence>340 || now-seenAt>370) hits=0;
                lastEvidence=stamp;
                seenAt=now;
                if(++hits>=2)
                {
                    Active=true;
                    // A bounded wave with a bent elbow, never a reconstructed
                    // elbow. Keep the hand on its side of the face.
                    float high=Math.Clamp((height+.33f)*1.4f,0,1);
                    float wide=Math.Clamp((lateral-.36f)*1.55f,0,1);
                    pose=new(.035f+.05f*high,sign*(51+high*23+wide*13),
                        sign*(184-high*5-wide*24),.12f);
                }
            }
            if(now-seenAt>210) Active=false;
            return Active?pose:Arm.Rest(sign);
        }
    }

    readonly Side left=new(1),right=new(-1);
    long centerUntil=-1,lastHand=-1;
    int owner;
    public bool LeftRaised=>left.Active;
    public bool RightRaised=>right.Active;

    public Rig Update(Rig goal,long now, Sample? face, Sample? pose, Sample? palms)
    {
        var f=face?.Data??default;
        var p=pose?.Data??default;
        var h=palms?.Data??default;
        bool shoulders=p.Seen && p.ShoulderL.Visible && p.ShoulderR.Visible;
        bool wrong=shoulders && !Motion.Paired(f,p);
        bool blocked=!f.Seen || !f.Nose.Visible || wrong;
        float span=shoulders?p.ShoulderL.Distance(p.ShoulderR):(face?.Width??0)*.36f;
        if(span<18 || !float.IsFinite(span)) blocked=true;
        float center=shoulders?(p.ShoulderL.X+p.ShoulderR.X)*.3f+f.Nose.X*.4f:f.Nose.X;
        float shoulderY=shoulders?(p.ShoulderL.Y+p.ShoulderR.Y)*.5f:f.Nose.Y+span*.55f;
        bool Timely(Sample? s)=>s!=null && face!=null && Math.Abs(s.Time-face.Time)<=275;
        bool wristOk=shoulders && Timely(pose);
        bool palmOk=h.Seen && Timely(palms);
        // Reject contradictory identity cues. A palm crossing the midline
        // alone is ambiguous. Wait for it to clear before assigning a side.
        bool Cross(Joint joint,int sign) => joint.Visible && joint.Score>=.53f &&
            sign*(joint.X-center)<-.12f*span && joint.Y<shoulderY;
        bool NearCenter(Joint j)=>j.Visible && j.Score>=.72f && Math.Abs(j.X-center)<.20f*span;
        if(wristOk && (Cross(p.WristL,1) || Cross(p.WristR,-1))) blocked=true;
        if(palmOk && (NearCenter(h.WristL) || NearCenter(h.WristR))) centerUntil=now+230;

        // Ownership outlives the short animation hold. One palm moving
        // across the nose must not become the other hand after a timeout.
        // Unlock on a real gap, return to the same side, or two separate
        // palms. Confidence ranks may swap independently every frame.
        bool Palm(Joint j)=>palmOk && j.Visible && j.Score>=.73f;
        bool High(Joint j)=>j.Y<shoulderY-.06f*span;
        bool distinct=Palm(h.WristL) && Palm(h.WristR) &&
            (h.WristL.X-center)*(h.WristR.X-center)<0 &&
            Math.Min(Math.Abs(h.WristL.X-center),Math.Abs(h.WristR.X-center))>.24f*span;
        // A hand covering the eyes can temporarily remove the face entirely,
        // and the palm score may dip at the nose. These weaker observations
        // can only preserve ownership. They can never initiate a gesture.
        bool Trace(Joint j)=>j.Visible && j.Score>=.55f && (!f.Seen || High(j));
        bool stillHere=h.Seen && (Trace(h.WristL) || Trace(h.WristR)) ||
            shoulders && (Trace(p.WristL) || Trace(p.WristR));
        bool pair=distinct || wristOk && p.WristL.Score>.68f && p.WristR.Score>.68f &&
            p.WristL.X>center+.24f*span && p.WristR.X<center-.24f*span && High(p.WristL) && High(p.WristR);
        if(now-lastHand>375 || pair && !blocked) owner=0;
        if(stillHere) lastHand=now;
        Arm ArmFor(int sign,Side side,Joint wrist)
        {
            float height=0,lateral=0;
            long time=-1;
            void Consider(Joint j,long stamp,float confidence)
            {
                if(!j.Visible || j.Score<confidence || stamp<=time || blocked ||
                    owner!=0 && owner!=sign) return;
                if(face is { Width:>0,Height:>0 } && (j.X<0 || j.X>=face.Width || j.Y<0 || j.Y>=face.Height)) return;
                float x=sign*(j.X-center)/span;
                float y=(f.Nose.Y-j.Y)/span;
                if(x is <.24f or >1.33f || y is < -.41f or >1.08f ||
                    j.Y>shoulderY-span*(side.Active?.065f:.13f)) return;
                time=stamp;
                height=y;
                lateral=x;
            }
            if(wristOk) Consider(wrist,pose!.Time,.63f);
            if(palmOk && now>centerUntil)
            {
                Consider(h.WristL,palms!.Time,.73f);
                Consider(h.WristR,palms.Time,.73f);
            }
            return side.Update(now,time,height,lateral,blocked);
        }
        var result=goal with { Right=ArmFor(1,left,p.WristL),Left=ArmFor(-1,right,p.WristR) };
        if(!pair && !blocked && owner==0 && LeftRaised!=RightRaised) owner=LeftRaised?1:-1;
        return result;
    }
}

// Keep one valid arm through a short occlusion. A false joint at the edge
// of the image must not rotate a relaxed limb across the user's body.
internal sealed class ArmHistory
{
    Arm prior;
    long upperAt=-1,lowerAt=-1,last=-1;
    public Arm Stabilize(Arm target, Joint shoulder, Joint elbow, Joint wrist,float span,long stamp,long now)
    {
        if(stamp>last)
        {
            last=stamp;
            bool upper=shoulder.Visible && elbow.Score>=.55f && elbow.Visible &&
                shoulder.Distance(elbow)/span is >=.12f and <=1.32f;
            bool lower=upper && wrist.Score>=.55f && wrist.Visible &&
                elbow.Distance(wrist)/span is >=.09f and <=1.28f;
            if(upper)
            {
                prior=target with { Lower=lower?target.Lower:prior.Lower };
                upperAt=now;
                if(lower) lowerAt=now;
            }
        }
        if(upperAt<0 || now-upperAt>170) return target;
        return prior with { Lower=lowerAt>=0 && now-lowerAt<=170?prior.Lower:target.Lower };
    }
}

public sealed class ClosedEyes(Neutral zero)
{
    public const int Needed=4;
    readonly List<(float Left,float Right)> samples=[];
    long last=-1;
    public int Count=>samples.Count;
    public Neutral? Add(Sample? face,long now)
    {
        if(face==null || !face.Current(now,250) || face.Time<=last) return null;
        var f=face.Data;
        if(last>=0 && face.Time-last>450) samples.Clear();
        last=face.Time;
        if(!f.Seen || Math.Abs(f.Yaw-zero.Yaw)>18 || Math.Abs(f.Pitch-zero.Pitch)>18 ||
           f.BlinkLeft-zero.BlinkL<.13f || f.BlinkRight-zero.BlinkR<.13f)
        {
            samples.Clear();
            return null;
        }
        samples.Add((f.BlinkLeft,f.BlinkRight));
        if(samples.Count<Needed) return null;
        return zero with {
            ClosedL=Math.Clamp(samples.Select(s=>s.Left).Order().ElementAt(Needed/2),zero.BlinkL+.13f,1),
            ClosedR=Math.Clamp(samples.Select(s=>s.Right).Order().ElementAt(Needed/2),zero.BlinkR+.13f,1)
        };
    }
}
