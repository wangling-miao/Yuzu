using Yuzu.Core;

namespace Yuzu.Tests;

internal static class Gestures
{
    static void Assert(bool ok,string message)
    {
        if(!ok) throw new InvalidOperationException(message);
    }

    public static void Controlled()
    {
        var zero=new Neutral(BlinkL:.15f,BlinkR:.08f,Lips:new(0,0,0,0,0,0,.51f,.02f));
        var f=new Observation { Present=1,Confidence=.9f,Nose=new(320,150,1),
            BlinkLeft=zero.BlinkL,BlinkRight=zero.BlinkR,Lips=zero.Lips };
        var p=new Observation {Present=1,Confidence=.9f,Nose=f.Nose,
            ShoulderL=new(420,275,1),ShoulderR=new(220,275,1)};
        var c=new Calibration();
        var raised=new Calibration(TrackingMode.Raise);
        var face=new Calibration(TrackingMode.Face);
        var follow=new Calibration(TrackingMode.Wrist);
        Neutral? r=null,b=null,wristZero=null;
        for(int i=0;i<Calibration.Needed;i++)
        {
            var t=i*66;
            Assert(c.Add(new(f,t),new(p,t),t)==null,"missing wrists cannot silently complete");
            r=raised.Add(new(f,t),new(p,t),t);
            var withGeometry=f; withGeometry.Geometry=new(new(320,210,1),120,default,default);
            wristZero=follow.Add(new(withGeometry,t),new(p,t),t);
            b=face.Add(new(f,t),null,t);
        }
        Assert(c.Count==0 && c.Hint.Contains("手腕跟随") && r is {ElbowsCalibrated:false} &&
            b is {ElbowsCalibrated:false} && wristZero is {ElbowsCalibrated:false, ShouldersCalibrated:true,
                FaceScale:.6f,ChinDrop:.5f},"partial calibrations must be explicit");
        p.ElbowL=new(440,381,1); p.ElbowR=new(200,381,1);
        for(int i=0;i<12;i++) Assert(c.Add(new(f,i),new(p,i),i)==null,"wrists required");
        p.WristL=new(455,505,.96f); p.WristR=new(187,505,.96f);
        for(int i=0;i<12;i++) Assert(c.Add(new(f,i),new(p,i,0,640,480),i)==null,"outside the image");
        var calibrate=new ClosedEyes(zero);
        Neutral? tuned=null;
        var shut=f; shut.BlinkLeft=.36f; shut.BlinkRight=.31f;
        for(int i=0;i<12;i++) Assert(calibrate.Add(new(shut,0),i)==null,"reused closed frame");
        for(int i=1;i<ClosedEyes.Needed;i++) tuned=calibrate.Add(new(shut,i*50),i*50);
        Assert(tuned is { Valid:true, ClosedL:.36f, ClosedR:.31f },"distinct closed frames");
        var wink=f; wink.BlinkLeft=.34f;
        var smooth=new Smoother();
        var initial=smooth.At(0,new(wink,0),null,tuned!,false);
        Assert(initial.RightEye==1 && initial.LeftEye==0,"complete short blink on the correct side");
        Assert(smooth.At(40,new(f,40),null,tuned!,true).LeftEye==1,"one reflection during hold");
        for(int i=60;i<600;i+=20) initial=smooth.At(i,new(f,i),null,tuned!,true);
        Assert(initial.LeftEye<.002f && initial.RightEye==0,"reopen after blink");
        var dip=f; dip.Pitch=29; dip.Lips=zero.Lips with { Pucker=.59f };
        Assert(Motion.Map(dip,default,zero,false).Lips.Pucker<.09f,"oblique head with neutral lip width");
        var blink=f; blink.BlinkLeft=.48f;
        Assert(Motion.Map(blink,default,zero,false).RightEye==1,"conservative default independent blink");
        Console.WriteLine("PASS explicit partial modes, both wrists required, per-eye closed range and blink hold, oblique pose guard");
        ExposureSkew(f,p);
        var right=p;
        right.ElbowL=right.ElbowR=right.WristR=default;
        right.WristL=new(438,176,.85f);
        var s=new Smoother();
        Rig Raised(long now,Observation pose,Observation palms=default,long stamp=-1)=>s.At(now,
            new(f,now,0,640,342),new(pose,stamp<0?now:stamp,0,640,342),zero,false,TrackingMode.Raise,
            new(palms,now,0,640,342));
        for(int i=0;i<180;i+=15) Assert(Raised(i,right,stamp:0).Right==Arm.Rest(1),"frozen wrist");
        for(int i=180;i<680;i+=35) Raised(i,right);
        Assert(s.LeftRaised && !s.RightRaised,"wrist signal without palms or elbows");
        var lower=right; lower.WristL=new(441,285,.95f);
        var during=Raised(720,lower);
        Assert(s.LeftRaised && during.Right.Upper>45,"brief occlusion must hold");
        for(int i=750;i<2100;i+=35) during=Raised(i,lower);
        Assert(!s.LeftRaised && Math.Abs(during.Right.Upper-12)<.1,"smooth release below shoulder");
        var foreign=right; foreign.Nose=new(68,70,1);
        var palm=new Observation {Present=1,Confidence=.95f,WristL=new(420,160,.95f)};
        for(int i=2100;i<3000;i+=45) Raised(i,foreign,palm);
        Assert(!s.LeftRaised && !s.RightRaised,"reject another subject");
        var cross=right; cross.WristL=new(170,160,.89f); cross.WristR=new(460,155,.9f);
        for(int i=3000;i<3800;i+=40) Raised(i,cross,palm);
        Assert(!s.LeftRaised && !s.RightRaised,"crossed evidence must not switch sides");
        var middle=palm; middle.WristL=new(324,144,.95f);
        for(int i=3800;i<4200;i+=40) Raised(i,default,middle);
        Assert(!s.LeftRaised && !s.RightRaised,"palm at the nose");
        for(int i=4200;i<4320;i+=40) Raised(i,default,palm);
        Assert(!s.LeftRaised && !s.RightRaised,"no side snap as the hand crosses");
        for(int i=4320;i<5080;i+=40) Raised(i,default,palm);
        Assert(s.LeftRaised && !s.RightRaised,"frame-relative palm fallback when both shoulders cropped");
        var across=palm; across.WristL=new(193,170,.9f);
        for(int i=5100;i<5400;i+=40) Raised(i,default,middle);
        for(int i=5400;i<7200;i+=40)
        {
            Raised(i,default,across);
            Assert(!s.RightRaised,"same palm must not become opposite hand after crossing");
        }
        for(int i=7200;i<7850;i+=40) Raised(i,default);
        for(int i=7850;i<8400;i+=40) Raised(i,default,across);
        Assert(s.RightRaised && !s.LeftRaised,"opposite side after hand exits and enters");
        for(int i=8400;i<9900;i+=30)
            during=s.At(i,null,new(right,i),zero,false,TrackingMode.Raise,new(palm,i));
        Assert(!s.LeftRaised && !s.RightRaised && Math.Abs(during.Right.Upper-12)<.1,"no orphaned hand when face lost");
        var jitter=new Smoother();
        float angle=0;
        var high=p;
        high.ElbowL=new(525,275,1); high.WristL=new(525,166,1);
        for(int t=0;t<=1600;t+=16)
        {
            f.Yaw=t%32==0?.48f:-.48f;
            var action=jitter.At(t,new(f,t),new(high,t),zero,false);
            if(t>300) Assert(Math.Abs(action.Yaw)<.15f,"high-frequency head jitter");
            angle=action.Right.Upper;
        }
        high.ElbowL=default;
        var held=jitter.At(1700,new(f,1700),new(high,1700),zero,false);
        Assert(Math.Abs(held.Right.Upper-angle)<1.4f && angle>86,"elbow dropout hold");
        Console.WriteLine("PASS two fresh exposures, hand loss, same person, crossed wrists, center, no shoulders, jitter, elbow hold");
    }

    static void ExposureSkew(Observation f,Observation p)
    {
        p.ShoulderL=new(420,248,1);
        p.ElbowL=new(525,248,1);
        p.WristL=new(525,166,1);
        var zero=new Neutral();
        foreach(int gap in new[]{70,150,220,270,300,332})
        {
            var filter=new Smoother();
            float lo=200,hi=-200,minLift=2;
            for(int t=0;t<5000;t+=16)
            {
                var result=filter.At(t,new(f,t),new(p,t/gap*gap,0,640,480),zero,false);
                if(t>1000)
                {
                    lo=Math.Min(lo,result.Right.Upper);
                    hi=Math.Max(hi,result.Right.Upper);
                    minLift=Math.Min(minLift,result.Right.Lift);
                }
            }
            Assert(hi-lo<1 && lo>85 && minLift>.15f,"repeated descent between samples "+gap);
        }
        var firstLate=new Smoother();
        var late=firstLate.At(290,new(f,290),new(p,0),zero,false);
        Assert(late.Right==Arm.Rest(1),"a previously unseen late pose cannot attach");
        var foreign=f; foreign.Nose=new(29,49,1);
        var seen=new Smoother();
        Rig rig=Rig.Neutral;
        for(int t=0;t<=800;t+=40) rig=seen.At(t,new(f,t),new(p,t),zero,false);
        float peak=rig.Right.Upper;
        rig=seen.At(1070,new(foreign,1070),new(p,800),zero,false);
        Assert(rig.Right.Upper<peak-20,"wrong person cancels hold even during skew");
        var outOfFrame=p;
        outOfFrame.ElbowL=new(680,280,.99f);
        outOfFrame.WristL=new(681,166,.99f);
        for(int t=1100;t<2500;t+=40)
            rig=seen.At(t,new(f,t),new(outOfFrame,t,0,640,480),zero,false);
        Assert(Math.Abs(rig.Right.Upper-12)<.15,"ignore extrapolated elbows outside the visible video");
        Console.WriteLine("PASS stationary 70..332 ms pose intervals, reject unpaired late samples and off-frame joints");
    }

    static void Crossings(NativeProcessor face,NativeProcessor pose,NativeProcessor palm,Neutral zero)
    {
        // All three models see the same generated pixels. The palm passes
        // in front of the face, so the face detector can actually lose it.
        int[] path=[151,140,130,120,110,103,98,92,85,72,62,48,40,32,22,11,3,-8,-22,-34,-47,
                    -58,-69,-80,-90,-101,-110,-116,-120,-130,-141,-150,-150,-150,-150,-150,-150,
                    -150,-150,-150,-150,-150,-150];
        foreach(int height in new[]{170,207,240,130})
        foreach(int hand in new[]{1,2})
        {
            int t=0,active=0,faces=0,palms=0;
            var filter=new Smoother();
            var reflected=new Smoother();
            var wrist=new Smoother();
            var reversed=new Smoother();
            int following=0;
            float opposite=0,range=0;
            var wristRig=Rig.Neutral;
            Rig rig=Rig.Neutral;
            void Step(int side,int x)
            {
                using var frame=Synthetic.Draw(height:342,nearHands:side,palmOffset:x,wristY:height,foreground:true);
                var f=new Sample(face.Infer(frame),t,0,640,342);
                var p=new Sample(pose.Infer(frame),t,0,640,342);
                var h=new Sample(palm.Infer(frame),t,0,640,342);
                rig=filter.At(t,f,p,zero,false,TrackingMode.Raise,h);
                var flipped=reflected.At(t,f,p,zero,true,TrackingMode.Raise,h);
                Assert(flipped==rig.Reflect(),"single reflection during crossing");
                wristRig=wrist.At(t,f,p,zero,false,TrackingMode.Wrist,h);
                var reflectedWrist=reversed.At(t,f,p,zero,true,TrackingMode.Wrist,h);
                Assert(wristRig.Reflect()==reflectedWrist,"wrist reflected only once");
                if(side==hand)
                {
                    if(hand==1?wrist.LeftFollowing:wrist.RightFollowing) following++;
                    var expected=hand==1?wristRig.Right.Target:wristRig.Left.Target;
                    var other=hand==1?wristRig.Left.Target:wristRig.Right.Target;
                    opposite=Math.Max(opposite,other.Weight);
                    range=Math.Max(range,(hand==1?-1:1)*expected.Position.X*expected.Weight);
                }
                if(f.Data.Seen) faces++;
                if(h.Data.Seen) palms++;
                t+=70;
            }
            foreach(int x in path)
            {
                Step(hand,x);
                if(hand==1?filter.LeftRaised:filter.RightRaised) active++;
                bool switched=hand==1?filter.RightRaised:filter.LeftRaised;
                Assert(!switched && (hand==1?rig.Left.Upper>=-13:rig.Right.Upper<=13),
                    $"same hand switched sides at y={height} hand={hand} x={x}");
            }
            Assert(active>=4 && !filter.LeftRaised && !filter.RightRaised,"crossing must start and then stop");
            Console.WriteLine($"CPU crossing {height} side={hand} frames={path.Length} active={active} wrong=0 face={faces} palm={palms}");
            Console.WriteLine($"CPU wrist path {height} side={hand} followed={following}/{path.Length} beyond nose={range:F2} opposite={opposite:F2}");
            Assert(following>=path.Length-8 && opposite<.05f && range>.67f,"wrist must continue across midline "+height+"/"+hand);
            for(int i=0;i<10;i++) Step(0,0);
            Assert(wristRig.Left.Target.Weight<.05f && wristRig.Right.Target.Weight<.05f,"CPU crossed palm release");
            // Palm confidence varies over the path. Keep the low-confidence
            // positions and allow acquisition as the new hand nears the face.
            foreach(int x in new[]{135,135,135,135,135,130,125,120,116,110})
            {
                Step(3-hand,x);
                Assert(!(hand==1?filter.LeftRaised:filter.RightRaised),"old hand after a visible exit");
            }
            Assert(hand==1?wrist.RightFollowing && !wrist.LeftFollowing:wrist.LeftFollowing && !wrist.RightFollowing,
                "opposite wrist must be able to enter after exit");
            Assert(hand==1?filter.RightRaised:filter.LeftRaised,
                $"other hand after a visible exit y={height} side={hand}");
        }
    }

    public static void Pixels(string models,NativeProcessor face,NativeProcessor pose,Neutral zero)
    {
        using var palm=new NativeProcessor(Pipeline.Palm,Backend.CPU,Path.Combine(models,ModelStore.Palm.Files.Keys.Single()));
        Assert(palm.Actual.StartsWith("CPU"),"actual palm device");
        WristTests.Generated(face,pose,palm,zero);
        Crossings(face,pose,palm,zero);
        bool recovered=false;
        foreach(int offset in new[]{95,116,167})
        foreach(int hands in new[]{0,1,2,3})
        {
            using var frame=Synthetic.Draw(height:342,nearHands:hands,palmOffset:offset);
            var f=face.Infer(frame); var p=pose.Infer(frame); var h=palm.Infer(frame);
            Assert(f.Seen && p.Seen && Motion.Paired(f,p),"close-up subject");
            bool left=(hands&1)!=0,right=(hands&2)!=0;
            if(hands==1 && !p.WristL.Visible && h.Seen) recovered=true;
            if(hands==0) Assert(!h.Seen,"empty hands");
            var filter=new Smoother();
            Rig result=Rig.Neutral;
            for(int t=0;t<=720;t+=60)
                result=filter.At(t,new(f,t,0,640,342),new(p,t,0,640,342),zero,false,TrackingMode.Raise,new(h,t,0,640,342));
            Console.WriteLine($"CPU crop 640x342 x={offset} hands={hands} elbow={p.ElbowL.Score:F2}/{p.ElbowR.Score:F2} wrist={p.WristL.Score:F2}/{p.WristR.Score:F2} palm={h.WristL.Score:F2}/{h.WristR.Score:F2} raised={filter.LeftRaised}/{filter.RightRaised}");
            Assert(left==filter.LeftRaised && right==filter.RightRaised,"side on generated close-up");
            Assert((result.Right.Upper>48)==left && (result.Left.Upper< -48)==right,"raised rig");
            var flipped=filter.At(720,new(f,720,0,640,342),new(p,720,0,640,342),zero,true,TrackingMode.Raise,new(h,720,0,640,342));
            Assert(flipped==result.Reflect(),"single live reflection");
        }
        Assert(recovered,"at least one near-face wrist lost by YOLO and recovered by palm detector");
        using var closeWink=Synthetic.Draw(height:342,nearHands:1,palmOffset:116,leftBlink:1);
        var nearFace=face.Infer(closeWink);
        var wink=new Smoother().At(0,new(nearFace,0),null,zero,false);
        Assert(wink.RightEye==1 && wink.LeftEye<.06,"close-up wink saturation and quiet opposite side");
        Console.WriteLine($"PASS real CPU near-face wink raw={nearFace.BlinkLeft:F3}/{nearFace.BlinkRight:F3} rig={wink.RightEye:F2}/{wink.LeftEye:F2}");
        using var low=Synthetic.Draw(height:342,nearHands:3,palmOffset:127,wristY:291);
        var lowFilter=new Smoother();
        for(int t=0;t<=240;t+=80)
            lowFilter.At(t,new(face.Infer(low),t,0,640,342),new(pose.Infer(low),t,0,640,342),zero,false,TrackingMode.Raise,
                new(palm.Infer(low),t,0,640,342));
        Assert(!lowFilter.LeftRaised && !lowFilter.RightRaised,"lowered palms should not raise hands");
        float minPitch=0,maxPitch=0;
        foreach(float nod in new[]{-.5f,-.32f,.20f,.32f,.46f,.54f,.62f})
        {
            using var image=Synthetic.Draw(nod:nod);
            var data=face.Infer(image);
            var rig=Motion.Map(data,default,zero,false);
            minPitch=Math.Min(minPitch,data.Pitch);
            maxPitch=Math.Max(maxPitch,data.Pitch);
            Console.WriteLine($"CPU projected nod={nod:F2} estimatedPitch={data.Pitch:F2} neutralPucker={rig.Lips.Pucker:F3}");
            Assert(data.Seen && rig.Lips.Pucker<.12f,"pucker on synthetic neutral mouth");
        }
        Assert(minPitch< -9 && maxPitch>17,"projection must exercise actual pitch changes");
        Console.WriteLine("PASS real CPU close crops without elbows, one/two/zero hands, lowered hands, mirrors and projected pitch");
    }
}
