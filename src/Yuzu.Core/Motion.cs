namespace Yuzu.Core;

// The rig lives in screen space: arms are named by the viewer's side. Upper
// and lower angles are absolute degrees from down, with positive angles right.
// The renderer turns these into local elbow and shoulder rotations.
public readonly record struct Arm(float Lift, float Upper, float Lower, float Reach)
{
    public static Arm Rest(int side) => new(0, side*12, side*6, 0);
    public Arm Reflect() => this with { Upper = -Upper, Lower = -Lower };
}

public readonly record struct Rig(float Yaw, float Pitch, float Roll, float LeftEye, float RightEye,
                                  float Jaw, float Smile, Arm Left, Arm Right)
{
    public static Rig Neutral => new(0,0,0,0,0,0,0,Arm.Rest(-1),Arm.Rest(1));
    public Rig Reflect() => new(-Yaw,Pitch,-Roll,RightEye,LeftEye,Jaw,Smile,Right.Reflect(),Left.Reflect());
}

public sealed record Neutral(
    float Yaw = 0, float Pitch = 0, float Roll = 0, float BlinkL = 0, float BlinkR = 0,
    float Jaw = 0, float Smile = 0, float ShoulderL = .66f, float ShoulderR = .66f,
    float ArmL = 12, float ArmR = -12, bool ElbowsCalibrated = false)
{
    public bool Valid => Math.Abs(Yaw) <= 85 && Math.Abs(Pitch) <= 85 && Math.Abs(Roll) <= 85 &&
        BlinkL is >= 0 and < .6f && BlinkR is >= 0 and < .6f && Jaw is >= 0 and <= 1 &&
        Smile is >= 0 and <= 1 && ShoulderL is > 0 and < 2 && ShoulderR is > 0 and < 2 &&
        Math.Abs(ArmL) <= 60 && Math.Abs(ArmR) <= 60;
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

    static Arm Solve(Joint shoulder, Joint elbow, Joint wrist, float span, Joint nose,
                     float neutralHeight, float neutralAngle, int side)
    {
        var rest=Arm.Rest(side);
        // Subtracting a per-side neutral offset keeps a naturally uneven pose level.
        var lift = nose.Visible ? Clamp(neutralHeight-(shoulder.Y-nose.Y)/span,.23f) : 0f;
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

    public static Rig Map(Observation face, Observation pose, Neutral zero, bool mirror)
    {
        var rig=Rig.Neutral;
        if (face.Seen)
        {
            rig=rig with {
                Yaw=Clamp(face.Yaw-zero.Yaw,46),
                Pitch=Clamp(face.Pitch-zero.Pitch,30),
                Roll=Clamp(face.Roll-zero.Roll,40),
                LeftEye=Signal(face.BlinkRight,zero.BlinkR,.055f,.54f),
                RightEye=Signal(face.BlinkLeft,zero.BlinkL,.055f,.54f),
                Jaw=Signal(face.Jaw,zero.Jaw,.035f,.68f),
                Smile=Signal(face.Smile,zero.Smile,.04f,.63f)
            };
        }
        if (pose.Seen && pose.ShoulderL.Visible && pose.ShoulderR.Visible &&
            (!face.Seen || Paired(face,pose)))
        {
            float span=pose.ShoulderL.Distance(pose.ShoulderR);
            if (span>12)
            {
                var nose=pose.Nose.Visible ? pose.Nose : face.Nose;
                var left=Solve(pose.ShoulderR,pose.ElbowR,pose.WristR,span,nose,zero.ShoulderR,zero.ArmR,-1);
                var right=Solve(pose.ShoulderL,pose.ElbowL,pose.WristL,span,nose,zero.ShoulderL,zero.ArmL,1);
                rig=rig with { Left=left, Right=right };
            }
        }
        return mirror ? rig.Reflect() : rig;
    }
}

public sealed class Smoother
{
    Rig current=Rig.Neutral;
    long last=-1;
    public Rig At(long now, Sample? face, Sample? body, Neutral zero, bool mirror)
    {
        float dt=last < 0 ? 16 : Math.Clamp(now-last,0,120);
        last=now;
        var f=face != null && face.Current(now,240) ? face.Data : default;
        var p=body != null && body.Current(now,360) ? body.Data : default;
        var goal=Motion.Map(f,p,zero,mirror);
        float F(float a,float b,float tau) => a+(b-a)*(1-MathF.Exp(-dt/tau));
        float eye(float a,float b) => F(a,b,b>a ? 18 : 46);
        float angle(float a,float b)
        {
            float delta=MathF.IEEERemainder(b-a,360);
            return MathF.IEEERemainder(F(a,a+delta,p.Seen?78:150),360);
        }
        Arm A(Arm a,Arm b) => new(F(a.Lift,b.Lift,110),angle(a.Upper,b.Upper),
                                   angle(a.Lower,b.Lower),F(a.Reach,b.Reach,110));
        float head=f.Seen?62:145;
        return current=new(F(current.Yaw,goal.Yaw,head), F(current.Pitch,goal.Pitch,head),
            F(current.Roll,goal.Roll,head),eye(current.LeftEye,goal.LeftEye),eye(current.RightEye,goal.RightEye),
            F(current.Jaw,goal.Jaw,46),F(current.Smile,goal.Smile,98),A(current.Left,goal.Left),A(current.Right,goal.Right));
    }
}

// Capture distinct, simultaneous observations. A timer checking the same last
// frame repeatedly cannot complete calibration. No raw positions are persisted.
public sealed class Calibration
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
        if(history.Count>32) history.RemoveAt(0);
    }
    public int Count => samples.Count;
    public string Hint { get; private set; }="正视镜头，睁眼闭嘴，双肩放松，手肘自然下垂。";
    public Neutral? Add(Sample? face, Sample? pose, long now)
    {
        if (face==null || pose==null || !face.Current(now,250) || !pose.Current(now,350) ||
            !face.Data.Seen || !pose.Data.Seen)
        {
            faces.Clear(); poses.Clear();
            Hint="请让脸和双肩同时出现在画面里。";
            return null;
        }
        Collect(faces,face,now); Collect(poses,pose,now);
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
            Hint="请让脸和双肩同时出现在画面里，等待两路结果同步。";
            return null;
        }
        var f=face.Data; var p=pose.Data;
        if (Math.Abs(f.Yaw)>28 || Math.Abs(f.Roll)>22 || Math.Abs(f.Pitch)>28 ||
            Math.Max(f.BlinkLeft,f.BlinkRight)>.42f || f.Jaw>.34f)
        {
            Hint="请正视镜头，睁眼并轻轻闭嘴。";
            return null;
        }
        var nose=p.Nose.Visible ? p.Nose : f.Nose;
        float span=p.ShoulderL.Distance(p.ShoulderR);
        var al=Motion.Angle(p.ShoulderL,p.ElbowL); var ar=Motion.Angle(p.ShoulderR,p.ElbowR);
        bool elbows=p.ElbowL.Visible && p.ElbowR.Visible && Math.Abs(al)<60 && Math.Abs(ar)<60;
        var entry=new Neutral(f.Yaw,f.Pitch,f.Roll,f.BlinkLeft,f.BlinkRight,f.Jaw,f.Smile,
            (p.ShoulderL.Y-nose.Y)/span,(p.ShoulderR.Y-nose.Y)/span,elbows?al:12,elbows?ar:-12,elbows);
        if (!entry.Valid) { Hint="请稍微后退，让肩膀和脸清晰可见。"; return null; }
        if (lastPose>=0 && pose.Time-lastPose>1000) samples.Clear();
        lastFace=face.Time; lastPose=pose.Time;
        samples.Add(entry);
        Hint=$"请保持放松  {Count} / {Needed}";
        if (Count<Needed) return null;
        float Median(Func<Neutral,float> select) => samples.Select(select).Order().ElementAt(samples.Count/2);
        bool arm=samples.Count(s=>s.ElbowsCalibrated)>Needed/2;
        return new(Median(s=>s.Yaw),Median(s=>s.Pitch),Median(s=>s.Roll),Median(s=>s.BlinkL),Median(s=>s.BlinkR),
            Median(s=>s.Jaw),Median(s=>s.Smile),Median(s=>s.ShoulderL),Median(s=>s.ShoulderR),
            arm?Median(s=>s.ArmL):12,arm?Median(s=>s.ArmR):-12,arm);
    }
}
