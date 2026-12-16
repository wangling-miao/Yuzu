using Yuzu.Core;

namespace Yuzu.Tests;

internal static class HeadTests
{
    static void Check(bool ok,string message)
    {
        if(!ok) throw new InvalidOperationException(message);
    }

    static Observation Head(float yaw,float roll,float pitch=0)=>new()
    {
        Present=1, Confidence=.99f, Nose=new(320,150,1),
        Yaw=yaw,Roll=roll,Pitch=pitch,Geometry=new(new(320,214,.97f),136,default,default)
    };

    public static void Controlled()
    {
        foreach(bool preview in new[]{false,true})
        foreach(bool mirror in new[]{false,true})
        foreach(int kind in new[]{1,2,3})
        foreach(int sign in new[]{-1,1})
        {
            var options=new Preferences { PreviewMirror=preview,Mirror=mirror,Mode=TrackingMode.Wrist,
                Zero=new(Pitch:kind==3?21:0) };
            int t=0;
            var smoother=new Smoother();
            var result=Rig.Neutral;
            float jump=0;
            int recover=-1,release=-1;
            void Tick(Observation f)
            {
                var before=result;
                result=smoother.At(t,new(f,t,0,640,342),null,options.Zero,options.Mirror,options.Mode);
                float diff=Math.Max(Math.Max(Math.Abs(result.Yaw-before.Yaw),Math.Abs(result.Roll-before.Roll)),
                    Math.Abs(result.Pitch-before.Pitch));
                Check(float.IsFinite(diff) && diff<=5.13f,"angle discontinuity "+diff);
                jump=Math.Max(jump,diff);
                t+=16;
            }
            Observation Tilt(float degrees)=>Head(kind==2?0:sign*degrees,kind==1?0:sign*degrees,
                kind==3?21+degrees*.36f:0);
            float Value()=>sign*(mirror?-1:1)*(kind==2?result.Roll:result.Yaw);
            for(int i=0;i<51;i++) Tick(Tilt(i*1.94f));
            Check(Value()>(kind==2?39:45),"turn lost before comfort limit");
            if(kind==3) Check(result.Pitch>25 && Math.Abs(result.Roll)>39,"calibrated high-angle combination");
            var held=result;
            // The old 85 degree threshold, non-finite mesh, wrap, erroneous
            // one-frame frontal estimate, then a 144 ms detector dropout.
            Tick(Tilt(86)); Tick(Tilt(88)); Tick(Tilt(0)); Tick(Tilt(89));
            Tick(Tilt(float.NaN)); Tick(Tilt(179)); Tick(Tilt(-179));
            for(int i=0;i<6;i++) Tick(default);
            Check(Math.Abs(result.Yaw-held.Yaw)<.7f && Math.Abs(result.Roll-held.Roll)<.7f,"momentary loss reset the head");
            for(int i=0;i<15;i++) Tick(Tilt(90));
            for(int i=0;i<70;i++)
            {
                Tick(default);
                if(Value()<2 && release<0) release=16*(i+1);
            }
            Check(Math.Abs(result.Yaw)+Math.Abs(result.Pitch)+Math.Abs(result.Roll)<.5f && release<=760 && release>190,
                "sustained loss neutral "+release);
            for(int i=0;i<30;i++)
            {
                Tick(Tilt(78));
                if(Value()>(kind==2?36:41.4f) && recover<0) recover=16*(i+1);
            }
            Check(recover is >0 and <300,"slow reacquisition "+recover);
            // A plausible new person appearing elsewhere must not inherit the
            // hold, even with another blank sample immediately afterwards.
            var different=Tilt(0);
            different.Nose=new(65,115,1);
            Tick(different);
            for(int i=0;i<9;i++) Tick(default);
            Check(Value()<20,"identity discontinuity retained previous head");
            for(int i=0;i<28;i++) Tick(Tilt(-78));
            Check(Value()<(kind==2?-36:-41),"opposite turn never recovered");
            if(sign==1 && preview==mirror)
                Console.WriteLine($"Head axes={kind} preview={preview} mirror={mirror} max step/16ms={jump:F2}deg release<2deg={release}ms reset->90%={recover}ms");
        }
        var input=Head(0,0,44);
        var cal=new Calibration(TrackingMode.Wrist);
        Check(cal.Add(new(input,5),null,5)==null && cal.Hint.Contains("眼睛的高度"),"framing hint on high pitch");
        var current=new Smoother();
        var step=current.At(0,new(Head(7,0),0),null,new(),false);
        Check(step.Yaw>1,"no artificial start latency on an ordinary turn");
        Console.WriteLine("PASS yaw, roll, combined high view, wrap/outlier, short/long loss, changed subject, preview independent of action mirror");
    }

    public static void Generated(NativeProcessor face)
    {
        // Project the shaded facial features with a horizontal/vertical camera
        // offset. These synthetic views are not an accuracy measurement on skin.
        foreach(float tilt in new[]{0f,.40f})
        foreach(int axis in new[]{0,1,2})
        {
            var smoother=new Smoother();
            int seen=0,missed=0,t=0;
            float peak=0,largest=0;
            var pose=Rig.Neutral;
            foreach(int step in Enumerable.Range(0,21).Concat(Enumerable.Range(0,21).Reverse()))
            {
                float angle=step*.074f;
                using var frame=Synthetic.Draw(height:342,turn:axis==1?0:angle,
                    roll:axis==0?0:angle*(axis==2?.75f:1),nod:tilt);
                var input=face.Infer(frame);
                if(input.Seen) seen++; else missed++;
                var previous=pose;
                pose=smoother.At(t,new(input,t,0,640,342),null,new(),false,TrackingMode.Face);
                largest=Math.Max(largest,Math.Max(Math.Abs(pose.Roll-previous.Roll),Math.Abs(pose.Yaw-previous.Yaw)));
                peak=Math.Max(peak,Math.Max(Math.Abs(pose.Roll),Math.Abs(pose.Yaw)));
                t+=34;
            }
            Console.WriteLine($"CPU projected view pitch={tilt:F2} axis={axis} seen={seen} absent={missed} peak={peak:F1} maxStep/34ms={largest:F2}");
            Check(seen>=5 && peak>5 && largest<=10.01f && Math.Abs(pose.Roll)<23 && Math.Abs(pose.Yaw)<23,
                $"projected head recovery tilt={tilt} axis={axis}");
        }
    }
}
