using Yuzu.Core;
using System.Numerics;

namespace Yuzu.Tests;

internal static class WristTests
{
    static void Require(bool ok,string detail)
    {
        if(!ok) throw new InvalidOperationException(detail);
    }

    static Observation Face()=>new() { Present=1,Confidence=.98f,Nose=new(320,170,1),
        Geometry=new(new(320,236,1),136,default,default) };
    static Observation Body()=>new() { Present=1,Confidence=.95f,Nose=new(320,166,1),
        ShoulderL=new(431,296,1),ShoulderR=new(209,296,1) };
    static Observation Palms(float x,float y,float size=59,float? other=null,bool swap=false,float score=.9f)
    {
        var one=new Joint(320+x,y,score);
        Joint two=other is {} dx?new(320+dx,210,score):default;
        var a=new PalmShape(one with { Y=y-size*.9f },size);
        var b=two.Visible?new PalmShape(two with { Y=164 },52):default;
        return new() { Present=1,Confidence=score,WristL=swap?two:one,WristR=swap?one:two,
            Geometry=new(default,0,swap?b:a,swap?a:b) };
    }

    static IEnumerable<Vector3> HandPoints(Avatar a,string hand)
    {
        var side=hand=="leftHand"?"left":"right";
        var nodes=a.Bones.Where(kv=>kv.Key==hand || kv.Key.StartsWith(side,StringComparison.Ordinal) &&
            new[]{"Thumb","Index","Middle","Ring","Little"}.Any(d=>kv.Key.Contains(d,StringComparison.Ordinal)))
            .Select(kv=>kv.Value).ToHashSet();
        foreach(var part in a.Parts)
        {
            if(part.Skin==null && !nodes.Contains(part.Node)) continue;
            var v=a.Vertices(part);
            for(int i=0;i<v.Length;i++)
            {
                if(part.Skin is {} s && !nodes.Contains(s.Joints[s.Indices[i*4]])) continue;
                yield return v[i];
            }
        }
    }

    static void Mesh(string path)
    {
        var a=Glb.Load(path);
        var span=a.Span;
        Vector3 Joint(string part)=>a.JointPosition("left"+part);
        Vector3 Wrist()=>Joint("Hand");
        var neutral=Wrist();
        float u=Vector3.Distance(Joint("UpperArm"),Joint("LowerArm"));
        float v=Vector3.Distance(Joint("LowerArm"),Wrist());
        float min=180,max=0,worst=0;
        var prior=neutral;
        void Test(Rig r)
        {
            a.Apply(r);
            var x=Joint("LowerArm")-Joint("UpperArm");
            var y=Wrist()-Joint("LowerArm");
            Require(Math.Abs(x.Length()-u)<1e-4 && Math.Abs(y.Length()-v)<1e-4,"arm length");
            var angle=MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(x),Vector3.Normalize(y)),-1,1))*180/MathF.PI;
            Require(float.IsFinite(angle) && angle<148.2f,"elbow limit "+angle);
            min=Math.Min(min,angle); max=Math.Max(max,angle);
        }
        for(int i=0;i<=250;i++)
        {
            Test(DemoMotion.At(8+i*.02f));
            worst=Math.Max(worst,Vector3.Distance(prior,Wrist())/span);
            prior=Wrist();
        }
        Require(worst<.135f,"jerky 20 ms wrist step "+worst);
        float lo=float.PositiveInfinity,hi=float.NegativeInfinity;
        foreach(float x in new[]{1.08f,.9f,.72f,.56f,.4f,.2f,.0f,-.2f,-.4f,-.55f,-.7f})
        {
            Test(DemoMotion.Hand(x,.38f,.72f));
            lo=Math.Min(lo,Wrist().X);hi=Math.Max(hi,Wrist().X);
        }
        Require(lo<-.2f*span && hi>.80f*span,"signed horizontal range");
        Test(DemoMotion.Hand(.85f,-.42f,.44f));
        var down=Wrist();
        Test(DemoMotion.Hand(.85f,.63f,.44f));
        Require(Wrist().Y-down.Y>span*.58f,"vertical range");
        Test(DemoMotion.Hand(.94f,.06f,.11f));
        float back=Wrist().Z;
        Test(DemoMotion.Hand(.94f,.06f,.96f));
        float reach=Wrist().Z-back;
        Require(reach>.31f*span,"near / far forward motion");
        Test(DemoMotion.Hand(.025f,.46f,1));
        var cover=Wrist();
        Require(Math.Abs(cover.X-a.FaceFront.X)<span*.085f,"centered wrist slid off nose");
        Test(DemoMotion.Hand(-.23f,.36f,1));
        Require(Wrist().X<a.FaceFront.X-.025f*span,$"hand cannot cross the nose while extended {a.Title}, relative x={(Wrist().X-a.FaceFront.X)/span:F4}");
        Test(DemoMotion.Hand(.025f,.46f,1));
        var palm=HandPoints(a,"leftHand").ToArray();
        var front=a.FaceFront;
        float clear=palm.Min(p=>p.Z)-front.Z;
        bool eye=palm.Any(p=>p.Y>front.Y-.10f*span && Math.Abs(p.X-front.X)<.2f*span);
        Require(eye && clear>0,"palm must overlap eyes and be in front of face "+a.Title+" "+clear);
        Test(DemoMotion.Hand(.06f,-.37f,.48f,1));
        var chin=a.ChinPosition;
        var hand=HandPoints(a,"leftHand").ToArray();
        float gap=chin.Y-hand.Max(p=>p.Y);
        float chinY=240-(chin.Y-a.Centre.Y)*(3.86f/a.Height)*480/4.55f;
        Require(chinY is >=313 and <335,"chin hidden under collar "+chinY);
        var support=hand.Min(p=>Vector3.Distance(p,chin))/span;
        Console.WriteLine($"{a.Title} IK lateral/shoulder={lo/span:F2}..{hi/span:F2} near/distant Z={reach/span:F2} eye clearance={clear/span:F3}, chin gap={gap/span:F3} closest={support:F3} elbow={min:F1}..{max:F1} max20ms={worst:F3}");
        Require(gap>=-.005f*span && gap<.065f*span && support<.135f,"chin contact without intrusion "+support);
        Require(Math.Abs(Wrist().X-chin.X)<.29f*span && Wrist().Y<chin.Y && Vector3.Distance(cover,Wrist())>span*.45f,"chin and face not distinct");
        var held=Wrist();
        Test(DemoMotion.Hand(.06f,-.37f,.48f,1).Reflect());
        var flipped=a.JointPosition("rightHand");
        Require(Math.Abs(flipped.X+held.X)<.045f*span && Math.Abs(flipped.Y-held.Y)<.02f*span &&
            Vector3.Distance(Wrist(),neutral)<1e-5f,"reflection of actual mesh");
        foreach(int i in Enumerable.Range(0,1000))
        {
            var angle=i*.01f;
            Test(DemoMotion.Hand(2.1f*MathF.Sin(angle),1.6f*MathF.Cos(1.7f*angle)-.27f,
                .5f+.5f*MathF.Cos(.73f*angle)) with { Yaw=45*MathF.Sin(angle),Pitch=29*MathF.Cos(angle) });
        }
    }

    public static void Generated(NativeProcessor face,NativeProcessor body,NativeProcessor palms,Neutral zero)
    {
        var filter=new Smoother();
        Rig result=Rig.Neutral;
        int t=0,frames=0,actual=0,middle=0;
        float previous=0,peakStep=0;
        WristTarget Phase(int x,int y,int count=6,float scale=1,int hands=1,float roll=0,float curl=0)
        {
            for(int i=0;i<count;i++)
            {
                using var image=Synthetic.Draw(height:342,nearHands:hands,palmOffset:x,wristY:y,handScale:scale,foreground:true,handRoll:roll,curl:curl);
                var f=new Sample(face.Infer(image),t,0,640,342);
                var p=new Sample(body.Infer(image),t,0,640,342);
                var h=new Sample(palms.Infer(image),t,0,640,342);
                if(hands!=0)
                {
                    frames++;
                    if(h.Data.WristL.Visible) actual++;
                    if(h.Data.Geometry.First.Middle.Visible && h.Data.Geometry.First.Size>10) middle++;
                }
                for(int j=0;j<4;j++)
                {
                    result=filter.At(t,f,p,zero,false,TrackingMode.Wrist,h);
                    float current=result.Right.Target.Position.X*result.Right.Target.Weight;
                    peakStep=Math.Max(peakStep,Math.Abs(current-previous));
                    previous=current;
                    t+=17;
                }
                if(hands==1) Require(!filter.RightFollowing,"secondary phantom wrist in single-hand replay");
            }
            return result.Right.Target;
        }
        Phase(0,170,2,hands:0);
        var outside=Phase(146,180);
        var high=Phase(135,130);
        Phase(125,195,2);
        var low=Phase(120,256);
        var far=Phase(138,226,6,.84f);
        var close=Phase(138,226,7,1.34f);
        Console.WriteLine($"CPU wrist vertical={high.Position.Y:F2}/{low.Position.Y:F2}, forward={far.Forward:F2}/{close.Forward:F2}, weight={far.Weight:F2}/{close.Weight:F2}");
        Require(outside.Weight>.92f && high.Position.Y-low.Position.Y>.66f,"moving up and down");
        Require(close.Forward>far.Forward+.21f && close.Weight>.84f && far.Weight>.8f,"palm size changed at fixed XY");
        foreach(int dx in new[]{105,77,50,21}) Phase(dx,265,2);
        var chin=Phase(10,275,9);
        Require(chin.Cup>.88f && chin.Weight>.94f && Math.Abs(chin.Position.X)<.2f,"chin tracking from real palm pixels");
        Phase(36,247,2);
        Phase(38,216,2);
        var cover=Phase(22,171,7);
        Console.WriteLine($"CPU wrist landmarks={actual}/{frames} MCP={middle} cup={chin.Cup:F2} cover={cover.Position} forward={cover.Forward:F2} peakStep={peakStep:F3}");
        Require(cover.Cup<.04f && cover.Forward>.83f && cover.Position.Y>.22f && cover.Weight>.87f && peakStep<.245f,
            "move from chin to face and use foreground estimate");
        Phase(0,170,16,hands:0);
        Require(result.Right.Target.Weight<.005f && !filter.LeftFollowing,"return to neutral");
        Phase(132,174,5);
        Phase(113,211,3,roll:-.28f,curl:.15f);
        Phase(75,253,3,roll:-.58f,curl:.2f);
        Phase(51,264,3,roll:-.84f,curl:.29f);
        var turned=Phase(42,270,9,roll:-1.25f,curl:.35f);
        Console.WriteLine($"CPU rotated partially flexed palm: axis={turned.Axis} cup={turned.Cup:F2} weight={turned.Weight:F2}");
        Require(turned.Axis.X<-.73f && turned.Cup>.63f && turned.Weight>.88f,"rotated palm near chin");
        Phase(0,170,14,hands:0);
        Phase(116,175,9,hands:3);
        Require(filter.LeftFollowing && filter.RightFollowing && result.Left.Target.Weight>.90f &&
            result.Right.Target.Weight>.90f,"dual palm CPU tracking");
        Console.WriteLine("PASS same cropped pixels -> face, YOLO, palm CPU -> continuous near/far, chin, cover, release and both");
        BlockedRenderer(face,body,palms,zero);
    }

    static void BlockedRenderer(NativeProcessor face,NativeProcessor body,NativeProcessor palms,Neutral zero)
    {
        // Infer each distinct crop once and replay its numeric observations at
        // controlled timestamps. The nose crop cannot assign a new hand.
        int[] path=[146,120,97,75,53,38,22];
        var frames=path.ToDictionary(x=>x,x=>{
            using var image=Synthetic.Draw(height:342,nearHands:1,palmOffset:x,wristY:171,foreground:true);
            return (f:face.Infer(image),p:body.Infer(image),h:palms.Infer(image));
        });
        long now=0;
        Sample? f=null,p=null,h=null;
        var prefs=new Preferences { Zero=zero,Mode=TrackingMode.Wrist,Mirror=false };
        var live=new LiveMotion(()=>(f,p,h),()=>now);
        LiveFrame view=default;
        void Step(int x,bool display=true)
        {
            now+=65;
            var data=frames.GetValueOrDefault(x);
            f=new(data.f,now,0,640,342);
            p=new(data.p,now,0,640,342);
            h=new(data.h,now,0,640,342);
            live.PalmCompleted();
            if(display) view=live.Read(prefs);
        }
        void Approach()
        {
            foreach(int x in path) for(int i=0;i<5;i++) Step(x);
            Require(view.Pose.Right.Target.Weight>.94f && view.LeftActive && !view.RightActive,"prime at nose");
        }
        Approach();
        Require(view.BridgeSteps==0,"healthy dispatcher did duplicate work");
        for(int i=0;i<20;i++) Step(22,false);
        view=live.Read(prefs with { Mirror=true });
        Require(view.BridgeSteps==19 && view.LeftActive && !view.RightActive &&
            view.Pose.Left.Target.Weight>.93f && view.Pose.Right.Target.Weight==0,"lost ownership while renderer blocked");
        for(int i=0;i<20;i++) Step(-1,false);
        view=live.Read(prefs);
        Require(!view.LeftActive && !view.RightActive && view.Pose.Right.Target.Weight<.01f,
            "blank frames renewed a ghost hand during UI pause");
        Approach();
        now+=1100; // Camera also stopped. There was no worker callback.
        view=live.Read(prefs);
        Require(!view.LeftActive && !view.RightActive,"stale hand survived a camera interruption");
        for(int i=0;i<24;i++) Step(22);
        Require(!view.LeftActive && !view.RightActive && view.Pose.Right.Target.Weight<.01f &&
            view.Pose.Left.Target.Weight<.01f,"ambiguous hand reclaimed an expired identity");
        var count=view.BridgeSteps;
        live.Read(prefs with { Mode=TrackingMode.Raise });
        for(int i=0;i<15;i++) Step(146,false);
        Require(live.Read(prefs with { Mode=TrackingMode.Raise }).BridgeSteps==count,"bridge activated outside wrist mode");
        Console.WriteLine("PASS 1300 ms display pause with 19 fresh worker updates and reflection, blank frames, capture interruption, ambiguous recovery");
    }

    // Sensor cadence is independent of the WPF compositor. The trace adds
    // two pixels of deterministic landmark noise and has no elbow samples.
    static void NoisyCrossing(string characters)
    {
        var avatar=Glb.Load(Path.Combine(characters,"Mint.glb"));
        foreach(int hz in new[]{10,15,24,30})
        foreach(int tick in new[]{16,33})
        {
            var filter=new Smoother();
            var seed=new Random(61935);
            var zero=new Neutral(ShouldersCalibrated:true);
            var face=Face();
            var body=Body();
            Sample? palms=null;
            int next=0;
            float max=0,z=0,elbow=0,idle=0,lo=0,hi=0;
            Vector3 last=default,prior=default;
            for(int ms=0;ms<12000;ms+=tick)
            {
                if(ms>=next)
                {
                    float Noise()=>(float)seed.NextDouble()*4-2;
                    float offset=(float)Math.Cos(Math.Max(0,ms-1750)*Math.PI/1350);
                    var w=new Joint(320+offset*136+Noise(),236-.39f*136+Noise(),.89f);
                    var middle=new Joint(w.X+Noise(),w.Y-.45f*110+Noise(),.89f);
                    var h=new Observation { Present=1,Confidence=.90f,WristL=w,
                        Geometry=new(default,0,new(middle,.45f*136+Noise()),default) };
                    palms=new(h,ms,8,640,342);
                    next+=1000/hz;
                }
                var rig=filter.At(ms,new(face,ms/34*34,20,640,342),new(body,ms/108*108,86,640,342),
                    zero,false,TrackingMode.Wrist,palms);
                avatar.Apply(rig);
                var pos=avatar.JointPosition("leftHand");
                var joint=avatar.JointPosition("leftLowerArm");
                if(ms>=850)
                {
                    Require(!filter.RightFollowing && filter.LeftFollowing,"noisy crossing switched side");
                    float distance=Vector3.Distance(pos,last)/avatar.Span;
                    if(ms<1750) idle=Math.Max(idle,distance);
                    max=Math.Max(max,distance);
                    z=Math.Max(z,Math.Abs(pos.Z-last.Z)/avatar.Span);
                    elbow=Math.Max(elbow,Vector3.Distance(joint,prior)/avatar.Span);
                    lo=Math.Min(lo,rig.Right.Target.Position.X);
                    hi=Math.Max(hi,rig.Right.Target.Position.X);
                }
                last=pos;
                prior=joint;
            }
            Console.WriteLine($"noisy wrist {hz}Hz display={tick}ms peak/span wrist={max:F3} Z={z:F3} elbow={elbow:F3} idle={idle:F3}");
            Require(lo<-.85f && hi>.85f,"smoothed wrist lost range");
            Require(max<.193f && z<.158f && elbow<.175f && idle<.022f,"noisy low-rate discontinuity");
        }
    }

    public static void Controlled(string characters)
    {
        Mesh(Path.Combine(characters,"Mint.glb"));
        Mesh(Path.Combine(characters,"Orbit.glb"));
        NoisyCrossing(characters);
        var zero=new Neutral();
        var f=Face();
        var p=Body();
        var sm=new Smoother();
        int t=0;
        Rig Step(Observation hands,bool absent=false,bool mirror=false,Observation? body=null)
        {
            var r=sm.At(t,new(absent?default:f,t,0,640,342),new(body??p,t,0,640,342),zero,mirror,
                TrackingMode.Wrist,new(hands,t,0,640,342));
            t+=34;return r;
        }
        var current=Rig.Neutral;
        for(int i=0;i<10;i++) current=Step(Palms(4,180));
        Require(current==Rig.Neutral,"lone ambiguous palm cannot establish identity");
        for(int i=0;i<9;i++) current=Step(Palms(145,183,score:.59f));
        Require(!sm.LeftFollowing && !sm.RightFollowing,"weak palm");
        var first=new Sample(Palms(140,178),t,0,640,342);
        for(int i=0;i<3;i++)
        {
            sm.At(t,new(f,t),new(p,t),zero,false,TrackingMode.Wrist,first);
            t+=30;
        }
        Require(!sm.LeftFollowing,"one exposure replayed by compositor");
        for(int i=0;i<17;i++) current=Step(Palms(146,186));
        Require(sm.LeftFollowing && !sm.RightFollowing && current.Right.Target.Weight>.95,"acquire own left");
        for(int x=145;x>=-136;x-=7)
        {
            current=Step(Palms(x,182,swap:t%3==0),Math.Abs(x)<36);
            Require(sm.LeftFollowing && !sm.RightFollowing && current.Left.Target.Weight==0,"midline jump at "+x);
        }
        Require(current.Right.Target.Position.X<-.78f,"same palm must cross midline");
        for(int i=0;i<4;i++) current=Step(default);
        Require(sm.LeftFollowing && current.Right.Target.Weight>.92f,"short occlusion");
        for(int i=0;i<7;i++) current=Step(Palms(-129,185));
        Require(sm.LeftFollowing && !sm.RightFollowing,"reacquire same hand");
        for(int i=0;i<40;i++) current=Step(default);
        Require(current.Right.Target==default && !sm.LeftFollowing && !sm.RightFollowing,"loss to neutral");
        for(int i=0;i<20;i++) current=Step(Palms(-112,191),mirror:true);
        Require(sm.RightFollowing && current.Right.Target.Weight>.9f && current.Right.Target.Position.X>.67f &&
            current.Left.Target.Weight==0,"mirror only at rig output");
        for(int i=0;i<40;i++) current=Step(Palms(-112,191),absent:true);
        Require(!sm.RightFollowing && current.Left.Target.Weight<.02,"orphaned palm");
        sm=new();
        for(int x=135;x>=0;x-=9) current=Step(Palms(x,180));
        var masked=p;
        masked.Nose=default;
        for(int i=0;i<64;i++) current=Step(Palms(3,180),absent:true,body:masked);
        Require(sm.LeftFollowing && !sm.RightFollowing && sm.HandOverFace && current.Right.Target.Forward>.88f,"hold across sustained verified face cover");
        for(int i=0;i<40;i++) current=Step(Palms(3,180),absent:true,body:new Observation());
        Require(current.Right.Target.Weight<.01f && !sm.HandOverFace,"cannot continue a cover after torso leaves");
        sm=new();
        for(int x=142;x>=-142;x-=6)
        {
            current=Step(Palms(x,167,other:-x,swap:t%3==0));
            if(x<85) Require(sm.LeftFollowing && sm.RightFollowing,"dual crossing "+x);
        }
        Require(current.Left.Target.Position.X>.65f && current.Right.Target.Position.X<-.65f,"rank swap or crossing loss");
        // A visible wrist on the same shoulder chain works without a palm
        // result. Full tracking retains a measured elbow and shoulder.
        sm=new();
        p.WristL=new(460,189,.93f);
        for(int i=0;i<20;i++) current=Step(default);
        Require(sm.LeftFollowing && current.Right.Target.Weight>.9 && current.Right.Target.ElbowWeight==0,
            "YOLO-only wrist without elbow");
        p.ShoulderL=new(431,252,1);
        p.ElbowL=new(529,270,.94f); p.WristL=new(437,191,.93f);
        for(int i=0;i<25;i++)
        {
            current=sm.At(t,new(f,t),new(p,t),zero,false,TrackingMode.Full);
            t+=33;
        }
        Require(current.Right.Target.ElbowWeight>.9 && current.Right.Target.Elbow.X>.35f && current.Right.Upper>70 &&
            current.Right.Lift>.2f && current.Right.Target.Weight>.3f,"full arm measured path");
        sm=new();
        var shoulderZero=new Neutral(ShouldersCalibrated:true);
        for(int i=0;i<25;i++)
        {
            current=sm.At(t,new(f,t),new(p,t),shoulderZero,false,TrackingMode.Wrist);
            t+=33;
        }
        Require(current.Right.Lift>.2f && current.Left.Lift<.11f,"calibrated shoulder in wrist mode");
        var otherPerson=p;
        otherPerson.Nose=new(26,101,1);
        for(int i=0;i<26;i++) current=Step(Palms(120,178),body:otherPerson);
        Require(!sm.LeftFollowing && !sm.RightFollowing && current.Right.Target.Weight<.02f,"mismatched body");
        Console.WriteLine("PASS wrist signed axes and IK, high-confidence wrist-only, measured elbow, occlusion, identity, mirrored and dual crossing");
    }
}
