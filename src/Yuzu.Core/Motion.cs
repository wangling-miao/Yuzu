namespace Yuzu.Core;

// The rig lives in screen space: arms are named by the viewer's side. Upper
// and lower angles are absolute degrees from down, with positive angles right.
// The renderer turns these into local elbow and shoulder rotations.
public readonly record struct Arm(float Lift, float Upper, float Lower, float Reach, WristTarget Target=default, HandPose Hand=default)
{
    public static Arm Rest(int side) => new(0, side*12, side*6, 0);
    public Arm Reflect() => this with { Upper = -Upper, Lower = -Lower, Target=Target.Reflect(), Hand=Hand.Reflect() };
}

// Unlike the screen-space arms, the asymmetric shapes here use the avatar's
// anatomical side, the same side indicated by the glTF morph name.
public readonly record struct LipPose(float Funnel, float Pucker, float StretchLeft, float StretchRight, float Close)
{
    public LipPose Reflect() => this with { StretchLeft=StretchRight, StretchRight=StretchLeft };
    public float Stretch => (StretchLeft+StretchRight)*.5f;
    public float Max => Math.Max(Math.Max(Funnel,Pucker),Math.Max(Math.Max(StretchLeft,StretchRight),Close));
}

public readonly record struct Rig(float Yaw, float Pitch, float Roll, float LeftEye, float RightEye,
                                  float Jaw, float Smile, Arm Left, Arm Right, LipPose Lips=default, TonguePose Tongue=default)
{
    public static Rig Neutral => new(0,0,0,0,0,0,0,Arm.Rest(-1),Arm.Rest(1));
    public Rig Reflect() => new(-Yaw,Pitch,-Roll,RightEye,LeftEye,Jaw,Smile,Right.Reflect(),Left.Reflect(),Lips.Reflect(),Tongue.Reflect());
}

public sealed record Neutral(
    float Yaw = 0, float Pitch = 0, float Roll = 0, float BlinkL = 0, float BlinkR = 0,
    float Jaw = 0, float Smile = 0, float ShoulderL = .66f, float ShoulderR = .66f,
    float ArmL = 12, float ArmR = -12, bool ElbowsCalibrated = false, LipInput Lips = default,
    float ClosedL = 0, float ClosedR = 0, float FaceScale=.6f, float ChinDrop=.49f, bool ShouldersCalibrated=false,
    MouthRest Mouth=default)
{
    public bool Valid => Mouth.Valid && Math.Abs(Yaw) <= 85 && Math.Abs(Pitch) <= 85 && Math.Abs(Roll) <= 85 &&
        BlinkL is >= 0 and < .6f && BlinkR is >= 0 and < .6f && Jaw is >= 0 and <= 1 &&
        (ClosedL==0 || ClosedL>=BlinkL+.12f && ClosedL<=1) &&
        (ClosedR==0 || ClosedR>=BlinkR+.12f && ClosedR<=1) &&
        Smile is >= 0 and <= 1 && ShoulderL is > 0 and < 2 && ShoulderR is > 0 and < 2 &&
        FaceScale is >=.2f and <=1.35f && ChinDrop is >=.16f and <=.89f &&
        Math.Abs(ArmL) <= 60 && Math.Abs(ArmR) <= 60 &&
        Lips.Funnel is >=0 and <=1 && Lips.Pucker is >=0 and <=1 &&
        Lips.StretchLeft is >=0 and <=1 && Lips.StretchRight is >=0 and <=1 &&
        Lips.Close is >=0 and <=1 && Lips.Press is >=0 and <=1 &&
        Lips.Width is >=0 and <=1 && Lips.Gap is >=0 and <=1;
}

public static class Motion
{
    public static bool Paired(Observation face, Observation pose)
    {
        if (!face.Seen || !pose.Seen || !face.Nose.Visible || !pose.ShoulderL.Visible ||
            !pose.ShoulderR.Visible) return false;
        var span = pose.ShoulderL.Distance(pose.ShoulderR);
        if (span < 12) return false;
        if (pose.Nose.Visible) return pose.Nose.Distance(face.Nose) < span*.48f;
        var cx = (pose.ShoulderL.X+pose.ShoulderR.X)*.5f;
        var cy = (pose.ShoulderL.Y+pose.ShoulderR.Y)*.5f;
        return Math.Abs(face.Nose.X-cx) < span*.68f && face.Nose.Y < cy && cy-face.Nose.Y < span*1.5f;
    }

    public static float Angle(Joint a, Joint b) => MathF.Atan2(b.X-a.X, b.Y-a.Y)*(180f/MathF.PI);
    static float Clamp(float x, float magnitude) => Math.Clamp(x,-magnitude,magnitude);
    static float Signal(float value, float rest, float margin, float scale) =>
        Math.Clamp((value-rest-margin)/Math.Max(.13f,scale-rest*.5f),0,1);

    static float Blink(float score,float rest,float closed)
    {
        float range=closed>rest+.12f ? Math.Clamp((closed-rest)*.80f,.13f,.265f) : .25f;
        float margin=Math.Min(.055f,range*.25f);
        float x=Math.Clamp((score-rest-margin)/(range-margin),0,1);
        return x*x*(3-2*x);
    }

    // Continuous visual articulation, not an audio phoneme classifier. Center
    // every independent input on the user's neutral pose. A jaw-open score on
    // its own cannot distinguish a narrow O from an open A or a closed pout.
    static (float jaw,float smile,LipPose lips) Articulate(Observation face, Neutral zero,MouthSensitivity sensitivity)
    {
        var m=face.Lips;
        var n=zero.Lips;
        float U(float value)=>Math.Clamp(value,0,1);
        float jaw=Signal(face.Jaw,zero.Jaw,.032f,.70f);
        float smile=Signal(face.Smile,zero.Smile,.055f,.74f);
        bool measured=m.Width>.12f && n.Width>.12f;
        float width=measured?m.Width/n.Width:1;
        float opening=measured?U((m.Gap-n.Gap-.009f)/.26f):jaw;
        float frontal=U(1-(Math.Abs(face.Yaw-zero.Yaw)-17)/25);
        float narrow=U((.92f-width)/.29f)*frontal;
        float wide=U((width-1.055f)/.30f)*frontal;
        // At a steep head angle a projected mouth width is ambiguous.
        // When the lip corners have not actually moved inwards, attenuate
        // isolated pucker scores as the angle increases.
        float oblique=U((Math.Max(Math.Abs(face.Pitch-zero.Pitch),Math.Abs(face.Yaw-zero.Yaw))-12)/15);
        float support=measured?U((.98f-width)/.13f):1;
        float round=Math.Max(Signal(m.Pucker,n.Pucker,.06f,.79f)*(1-oblique*(1-support)*.90f),
            .82f*narrow*(1-.65f*oblique));
        float funnel=Math.Max(Signal(m.Funnel,n.Funnel,.04f,.53f),round*U(1.64f*opening));
        float pucker=round*(1-funnel);
        float stretch(float x,float rest) => Math.Max(Signal(x,rest,.03f,.57f),wide*.72f)*
            (1-.87f*Math.Max(round,funnel));
        float close=Math.Max(Signal(m.Close,n.Close,.035f,.56f),Signal(m.Press,n.Press,.045f,.48f));
        // A brief bilabial press can coincide with a residual jaw score. Use
        // the measured aperture to suppress implausible open+closed mixtures.
        close*=1-U(opening*2.6f);
        smile*=1-.8f*Math.Max(round,funnel);
        var lips=new LipPose(funnel,pucker,stretch(m.StretchLeft,n.StretchLeft),
            stretch(m.StretchRight,n.StretchRight),close);
        var reading=JawResponse.Read(face,zero,lips,sensitivity);
        return (reading.Enter?reading.Weight:0,smile,lips);
    }

    // The diagonal distance grows on a unilateral shrug. Use horizontal
    // shoulder width for vertical offsets so the quiet side stays level.
    // Cap foreshortening when the subject turns close to a side profile.
    internal static float LiftReference(Observation p) => Math.Max(
        Math.Abs(p.ShoulderL.X-p.ShoulderR.X),.85f*p.ShoulderL.Distance(p.ShoulderR));

    static Arm Solve(Joint shoulder, Joint elbow, Joint wrist, float span, float liftReference, Joint nose,
                     float neutralHeight, float neutralAngle, int side)
    {
        var rest=Arm.Rest(side);
        // Subtracting a per-side neutral offset keeps a naturally uneven pose level.
        var lift = nose.Visible ? Clamp(neutralHeight-(shoulder.Y-nose.Y)/liftReference,.23f) : 0f;
        // Small changes in the nose estimate otherwise move the quiet shoulder
        // during a one-sided shrug. Smooth the transition out of this dead zone.
        float gate=Math.Clamp((Math.Abs(lift)-.028f)/.038f,0f,1f);
        lift*=gate*gate*(3-2*gate);
        float upperLength = shoulder.Distance(elbow)/span;
        if (!elbow.Visible || upperLength is < .12f or > 1.32f)
            return rest with { Lift=lift };
        var arm=Angle(shoulder,elbow);
        float offset=Clamp(neutralAngle-rest.Upper,24);
        float upper=Clamp(arm-offset,168);
        float lower=upper-side*8;
        float foreLength=elbow.Distance(wrist)/span;
        // A nearly end-on limb can point in either depth direction. Limit the
        // visual hint to a small forward move. Never infer a backwards elbow.
        float reach=Math.Clamp((.42f-upperLength)*1.55f,0,.38f);
        if (wrist.Visible && foreLength is >= .09f and <= 1.28f)
        {
            float bend=MathF.IEEERemainder(Angle(elbow,wrist)-arm,360);
            lower=upper+Clamp(bend,145);
            reach+=Math.Clamp((.38f-foreLength)*.95f,0,.22f);
        }
        return new(lift,upper,lower,reach);
    }

    public static Rig Map(Observation face, Observation pose, Neutral zero, bool mirror,
                          MouthSensitivity sensitivity=MouthSensitivity.Standard)
    {
        var rig=Rig.Neutral;
        if (face.Seen)
        {
            var mouth=Articulate(face,zero,sensitivity);
            rig=rig with {
                Yaw=Clamp(face.Yaw-zero.Yaw,46),
                Pitch=Clamp(face.Pitch-zero.Pitch,30),
                Roll=Clamp(face.Roll-zero.Roll,40),
                LeftEye=Blink(face.BlinkRight,zero.BlinkR,zero.ClosedR),
                RightEye=Blink(face.BlinkLeft,zero.BlinkL,zero.ClosedL),
                Jaw=mouth.jaw, Smile=mouth.smile, Lips=mouth.lips, Tongue=TongueTracker.Decode(face.Tongue)
            };
        }
        if (pose.Seen && pose.ShoulderL.Visible && pose.ShoulderR.Visible &&
            (!face.Seen || Paired(face,pose)))
        {
            float span=pose.ShoulderL.Distance(pose.ShoulderR);
            if (span>12)
            {
                var nose=pose.Nose.Visible ? pose.Nose : face.Nose;
                var reference=LiftReference(pose);
                var left=Solve(pose.ShoulderR,pose.ElbowR,pose.WristR,span,reference,nose,zero.ShoulderR,zero.ArmR,-1);
                var right=Solve(pose.ShoulderL,pose.ElbowL,pose.WristL,span,reference,nose,zero.ShoulderL,zero.ArmL,1);
                rig=rig with { Left=left, Right=right };
            }
        }
        return mirror ? rig.Reflect() : rig;
    }
}

public sealed class Smoother
{
    Rig current=Rig.Neutral;
    readonly HeadContinuity head=new();
    readonly TongueTracker tongue=new();
    readonly JawResponse jaw=new();
    public long HeadMissingMilliseconds(long now)=>head.MissingFor(now);
    RaiseTracker raises=new();
    WristTracker wrists=new();
    public bool HandOverFace { get; private set; }
    public bool LeftFollowing=>wrists.LeftActive;
    public bool RightFollowing=>wrists.RightActive;
    ArmHistory left=new(),right=new();
    long last=-1,closeL=-1,closeR=-1;
    long acceptedBody=-1,acceptedAt=-1;
    Arm acceptedLeft,acceptedRight;
    TrackingMode? prior;
    public bool LeftRaised=>raises.LeftRaised;
    public bool RightRaised=>raises.RightRaised;

    public Rig At(long now, Sample? face, Sample? body, Neutral zero, bool mirror,
                  TrackingMode mode=TrackingMode.Full, Sample? palms=null,
                  MouthSensitivity sensitivity=MouthSensitivity.Standard)
    {
        if(prior!=mode)
        {
            raises=new(); wrists=new();
            left=new(); right=new();
            acceptedBody=acceptedAt=-1;
            prior=mode;
        }
        float dt=last < 0 ? 16 : Math.Clamp(now-last,0,120);
        last=now;
        if(face!=null && !face.Current(now,240)) face=null;
        if(body!=null && !body.Current(now,360)) body=null;
        if(palms!=null && !palms.Current(now,260)) palms=null;
        bool covering=mode==TrackingMode.Wrist && wrists.Covering(now,body,palms);
        if(!head.Inspect(face,now,covering)) face=null;
        if(head.ChangedSubject)
        {
            raises=new(); wrists=new();
            left=new(); right=new();
            closeL=closeR=acceptedBody=acceptedAt=-1;
            body=palms=null;
            current=current with {Left=current.Left with {Hand=default},Right=current.Right with {Hand=default}};
        }
        var f=face?.Data??default;
        var p=body?.Data??default;
        if(mode==TrackingMode.Full)
        {
            Joint Guard(Joint x)=>body!=null && body.Contains(x)?x:default;
            p.ElbowL=Guard(p.ElbowL); p.ElbowR=Guard(p.ElbowR);
            p.WristL=Guard(p.WristL); p.WristR=Guard(p.WristR);
        }
        // A delayed result must not attach to a different person. Allow
        // per-lane inference time, but bound the exposure skew.
        bool late=f.Seen && body!=null &&
            Math.Abs(face!.Time-body.Time)>Math.Min(650,180+body.Milliseconds+face.Milliseconds);
        bool aligned=mode==TrackingMode.Full && body!=null && p.Seen && (!f.Seen || Motion.Paired(f,p));
        bool hold=late && aligned && body!.Time==acceptedBody && now-acceptedAt<=185;
        if(late) p=default;
        var goal=Motion.Map(f,mode==TrackingMode.Full?p:default,zero,false);
        if(mode==TrackingMode.Wrist && zero.ShouldersCalibrated && Motion.Paired(f,p))
        {
            // Follow an observed shrug even with both elbows out of frame.
            var measured=Motion.Map(f,p,zero,false);
            goal=goal with { Left=goal.Left with { Lift=measured.Left.Lift },
                Right=goal.Right with { Lift=measured.Right.Lift } };
        }
        goal=head.Resolve(goal,current,now);
        if(mode==TrackingMode.Raise)
        {
            goal=raises.Update(goal,now,face,body,palms);
            var follow=wrists.Update(goal,now,face,body,palms,zero,false,false);
            // This mode deliberately keeps its simple arm lift. A measured
            // palm can still drive the wrist and fingers on the raised side.
            goal=goal with {
                Left=goal.Left with { Hand=RightRaised?follow.Left.Hand:default },
                Right=goal.Right with { Hand=LeftRaised?follow.Right.Hand:default }
            };
        }
        // A faster face stream can overtake a slow but still current pose.
        // Hold only a previously accepted exposure while its nose still
        // matches. Never pair an unseen late packet or bridge an explicit loss.
        if(hold)
        {
            goal=goal with { Left=acceptedLeft,Right=acceptedRight };
        }
        else if(aligned && !late && body!=null)
        {
            var span=Math.Max(1,p.ShoulderL.Distance(p.ShoulderR));
            goal=goal with {
                Right=left.Stabilize(goal.Right,p.ShoulderL,p.ElbowL,p.WristL,span,body.Time,now),
                Left=right.Stabilize(goal.Left,p.ShoulderR,p.ElbowR,p.WristR,span,body.Time,now)
            };
            acceptedBody=body.Time;
            acceptedAt=now;
            acceptedLeft=goal.Left;
            acceptedRight=goal.Right;
        }
        else acceptedBody=acceptedAt=-1;
        if(mode is TrackingMode.Wrist or TrackingMode.Full)
            goal=wrists.Update(goal,now,face,body,palms,zero,mode==TrackingMode.Full,covering);
        HandOverFace=covering && (LeftFollowing || RightFollowing);
        float F(float a,float b,float tau) => a+(b-a)*(1-MathF.Exp(-dt/tau));
        float Eye(float a,float b,ref long hold)
        {
            if(b>=.88f && face!=null) hold=Math.Max(hold,face.Time+(long)Math.Min(400,face.Milliseconds)+62);
            if(b>=.88f || (f.Seen && now<hold)) return 1;
            return F(a,b,b>a?17:43);
        }
        bool moving=mode==TrackingMode.Full?p.Seen||hold:LeftRaised||RightRaised;
        float Angle(float a,float b)
        {
            float delta=MathF.IEEERemainder(b-a,360);
            if(moving && Math.Abs(delta)<1.3f && Math.Abs(b)>12) return a;
            float speed=moving?Math.Clamp(127-Math.Abs(delta)*1.5f,68,124):145;
            return MathF.IEEERemainder(F(a,a+delta,speed),360);
        }
        Arm A(Arm a,Arm b) => new(F(a.Lift,b.Lift,110),Angle(a.Upper,b.Upper),
                                   Angle(a.Lower,b.Lower),F(a.Reach,b.Reach,110),a.Target.Approach(b.Target,dt),
                                   a.Hand.Approach(b.Hand,dt));
        float Head(float a,float b)=>head.Move(a,b,dt);
        float tau=f.Seen?44:86;
        var p0=current.Lips; var p1=goal.Lips;
        var lips=new LipPose(F(p0.Funnel,p1.Funnel,tau),F(p0.Pucker,p1.Pucker,tau),
            F(p0.StretchLeft,p1.StretchLeft,tau),F(p0.StretchRight,p1.StretchRight,tau),
            F(p0.Close,p1.Close,tau));
        current=new(Head(current.Yaw,goal.Yaw),Head(current.Pitch,goal.Pitch),Head(current.Roll,goal.Roll),
            Eye(current.LeftEye,goal.LeftEye,ref closeL),Eye(current.RightEye,goal.RightEye,ref closeR),
            jaw.Step(current.Jaw,dt,face,zero,p1,sensitivity,head.ChangedSubject),F(current.Smile,goal.Smile,82),A(current.Left,goal.Left),A(current.Right,goal.Right),lips,
            tongue.Step(dt,now,face,palms,head.ChangedSubject));
        return mirror?current.Reflect():current;
    }
}

// Capture distinct, simultaneous observations. A timer checking the same last
// frame repeatedly cannot complete calibration. No raw positions are persisted.
public sealed class Calibration(TrackingMode mode=TrackingMode.Full)
{
    public const int Needed=10;
    readonly List<Neutral> samples=[];
    // Match by exposure time. On slower CPUs the face result closest to a
    // newly completed pose is often several face updates behind the latest.
    // Keep observations only, never a camera buffer.
    readonly List<Sample> faces=[],poses=[];
    long lastFace=-1,lastPose=-1;
    static void Collect(List<Sample> history,Sample sample,long now)
    {
        history.RemoveAll(s=>now-s.Time>900);
        if(history.Count==0 || history[^1].Time<sample.Time) history.Add(sample);
        if(history.Count>64) history.RemoveAt(0);
    }
    public int Count => samples.Count;
    // Store only ratios. Moving the camera does not leave a fixed pixel anchor.
    static Neutral Scale(Neutral entry,Observation f,Observation p)
    {
        entry=entry with { Mouth=MouthRest.From(f) };
        float width=f.Geometry.FaceWidth;
        if(!(width>8 && float.IsFinite(width))) return entry;
        float span=Motion.Paired(f,p)?Motion.LiftReference(p):0;
        float scale=span>12?width/span:0;
        float chin=f.Geometry.Chin.Visible?(f.Geometry.Chin.Y-f.Nose.Y)/width:0;
        if(span>12)
        {
            var nose=p.Nose.Visible?p.Nose:f.Nose;
            float l=(p.ShoulderL.Y-nose.Y)/span,r=(p.ShoulderR.Y-nose.Y)/span;
            if(l is >0 and <2 && r is >0 and <2)
                entry=entry with { ShoulderL=l,ShoulderR=r,ShouldersCalibrated=true };
        }
        return entry with { FaceScale=scale is >=.2f and <=1.35f?scale:entry.FaceScale,
            ChinDrop=chin is >=.16f and <=.89f?chin:entry.ChinDrop };
    }
    public string Hint { get; private set; }="请保持放松，目视镜头";
    public Neutral? Add(Sample? face, Sample? pose, long now)
    {
        if(mode!=TrackingMode.Full)
        {
            if(face==null || !face.Current(now,250) || !face.Data.Seen)
            {
                Hint="请面向镜头";
                return null;
            }
            if(face.Time<=lastFace || !Relaxed(face.Data)) return null;
            var x=face.Data;
            var body=pose!=null && pose.Current(now,350) && Math.Abs(face.Time-pose.Time)<205?pose.Data:default;
            return AddEntry(Scale(new(x.Yaw,x.Pitch,x.Roll,x.BlinkLeft,x.BlinkRight,x.Jaw,x.Smile,Lips:x.Lips),x,body),face.Time,face.Time);
        }
        // A slow lane may briefly expire just before its next result. Keep
        // collecting the other lane so that we can match by exposure time.
        // An explicit observation of an empty scene breaks the history.
        if (face is { Data.Seen:false } || pose is { Data.Seen:false })
        {
            faces.Clear(); poses.Clear();
            Hint="请让脸和双肩入镜";
            return null;
        }
        bool faceFresh=face!=null && face.Current(now,250);
        bool poseFresh=pose!=null && pose.Current(now,350);
        if (faceFresh) Collect(faces,face!,now);
        if (poseFresh) Collect(poses,pose!,now);
        if (face==null || pose==null || !faceFresh || !poseFresh)
        {
            Hint="正在识别，请保持放松";
            return null;
        }
        if (face.Time<=lastFace || pose.Time<=lastPose) return null;
        if(face.Time>pose.Time)
        {
            var t=pose.Time;
            face=faces.Where(s=>s.Time>lastFace).MinBy(s=>Math.Abs(s.Time-t))!;
        }
        else
        {
            var t=face.Time;
            pose=poses.Where(s=>s.Time>lastPose).MinBy(s=>Math.Abs(s.Time-t))!;
        }
        if (Math.Abs(face.Time-pose.Time)>180 || !Motion.Paired(face.Data,pose.Data))
        {
            Hint="请面向镜头，保持双肩入镜";
            return null;
        }
        var f=face.Data; var p=pose.Data;
        if(!Relaxed(f)) return null;
        var nose=p.Nose.Visible ? p.Nose : f.Nose;
        float span=Motion.LiftReference(p);
        var al=Motion.Angle(p.ShoulderL,p.ElbowL); var ar=Motion.Angle(p.ShoulderR,p.ElbowR);
        bool Ready(Joint point)=>pose.Contains(point);
        if(!Ready(p.ElbowL) || !Ready(p.ElbowR) || !Ready(p.WristL) || !Ready(p.WristR))
        {
            Hint="让双肘和手腕入镜，或切换到手腕跟随";
            return null;
        }
        if(Math.Abs(al)>55 || Math.Abs(ar)>55)
        {
            Hint="请放松双肩，双手自然垂放";
            return null;
        }
        var entry=new Neutral(f.Yaw,f.Pitch,f.Roll,f.BlinkLeft,f.BlinkRight,f.Jaw,f.Smile,
            (p.ShoulderL.Y-nose.Y)/span,(p.ShoulderR.Y-nose.Y)/span,al,ar,true,f.Lips);
        return AddEntry(Scale(entry,f,p),face.Time,pose.Time);
    }
    bool Relaxed(Observation f)
    {
        if (Math.Abs(f.Yaw)>28 || Math.Abs(f.Roll)>22 || Math.Abs(f.Pitch)>28 ||
            Math.Max(f.BlinkLeft,f.BlinkRight)>.42f || f.Jaw>.34f)
        {
            Hint=Math.Abs(f.Pitch)>28?"可把摄像头放到接近眼睛的高度，再试一次。":"请正视镜头，睁眼并轻轻闭嘴";
            return false;
        }
        return true;
    }
    Neutral? AddEntry(Neutral entry,long faceTime,long poseTime)
    {
        if (!entry.Valid) { Hint="请稍微后退，让脸和双肩入镜"; return null; }
        if (lastPose>=0 && poseTime-lastPose>1000) samples.Clear();
        lastFace=faceTime; lastPose=poseTime;
        samples.Add(entry);
        Hint=$"请保持放松  {Count} / {Needed}";
        if (Count<Needed) return null;
        float Median(Func<Neutral,float> select) => samples.Select(select).Order().ElementAt(samples.Count/2);
        float Noise(Func<Neutral,float> select)
        {
            // Median absolute deviation resists a blink or a single bad mesh.
            float centre=Median(select);
            return Math.Clamp(1.4826f*Median(s=>Math.Abs(select(s)-centre)),0,1);
        }
        bool arm=samples.Count(s=>s.ElbowsCalibrated)>Needed/2;
        bool measured=samples.Count(s=>s.Mouth.Measured)>Needed/2;
        var rest=new MouthRest(Median(s=>s.Mouth.RawJaw),Median(s=>s.Mouth.SideGap),
            Noise(s=>s.Lips.Gap),Noise(s=>measured?s.Mouth.RawJaw:s.Jaw),measured,
            Median(s=>s.Mouth.Band),Noise(s=>s.Mouth.Band),Median(s=>s.Mouth.BandQuality));
        return new(Median(s=>s.Yaw),Median(s=>s.Pitch),Median(s=>s.Roll),Median(s=>s.BlinkL),Median(s=>s.BlinkR),
            Median(s=>s.Jaw),Median(s=>s.Smile),Median(s=>s.ShoulderL),Median(s=>s.ShoulderR),
            arm?Median(s=>s.ArmL):12,arm?Median(s=>s.ArmR):-12,arm,
            new(Median(s=>s.Lips.Funnel),Median(s=>s.Lips.Pucker),Median(s=>s.Lips.StretchLeft),
                Median(s=>s.Lips.StretchRight),Median(s=>s.Lips.Close),Median(s=>s.Lips.Press),
                Median(s=>s.Lips.Width),Median(s=>s.Lips.Gap)),FaceScale:Median(s=>s.FaceScale),ChinDrop:Median(s=>s.ChinDrop),
            ShouldersCalibrated:samples.Count(s=>s.ShouldersCalibrated)>Needed/2,Mouth:rest);
    }
}
