using Yuzu.Core;
using System.Diagnostics;

namespace Yuzu.Tests;

// Generated pixels only. No predicted fields are filled in by this runner.
// Each frame crosses the normal face, mesh, expression and tongue graphs.
internal static class TonguePath
{
    public static void Run(string dir,string file,Backend backend,bool trace=true)
    {
        var options=new Preferences { Mode=TrackingMode.Face,Face=backend,TongueDevice=backend };
        using var model=DevicePlan.Open(Pipeline.Face,options,new(dir,null,TongueFile:file),
            DeviceAvailability.FromProbe(NativeProcessor.Probe()));
        var elapsed=new List<double>();
        var calibration=new Calibration(TrackingMode.Face);
        Neutral? rest=null;
        using(var idle=Synthetic.Draw())
            for(int n=0;n<Calibration.Needed;n++)
                rest=calibration.Add(new(model.Infer(idle),33*n),null,33*n);
        var neutral=rest??throw new Exception("generated baseline not established");
        var smooth=new Smoother();
        long at=0;
        Observation last=default;
        int images=0,processed=0;
        List<string> failures=[];
        void Check(bool ok,string why) { if(!ok) failures.Add(why); }
        float peakStep=0,carry=0;
        int onset=0,release=0;
        Console.WriteLine("Full-frame procedural test "+model.Status.Describe(Pipeline.Face));
        (TongueInput Raw,Rig Rig) RunFrame(VideoFrame image)
        {
            var t=Stopwatch.GetTimestamp();
            var result=last=model.Infer(image);
            elapsed.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
            images++;
            if(result.Metrics.DetailCount>0) processed++;
            at+=33;
            var rig=smooth.At(at,new(result,at),null,neutral,false,TrackingMode.Face);
            if(!float.IsFinite(rig.Tongue.Out+rig.Tongue.Horizontal+rig.Tongue.Vertical))
                throw new InvalidDataException("non-finite tongue");
            return (result.Tongue,rig);
        }
        foreach(var (name,x,y) in new[]{("centre",0,0),("left",-1,0),("right",1,0),("up",0,1),("down",0,-1)})
        {
            smooth=new();
            List<Rig> sequence=[];
            float previous=0;
            foreach(float level in new[]{0,.2f,.4f,.6f,.8f,1f,.7f,.4f,0})
            {
                using var frame=Synthetic.Draw(jaw:.44f,tongue:level,tongueX:x,tongueUp:y);
                var r=RunFrame(frame);
                for(int i=0;i<5;i++)
                {
                    if(i>0) r=RunFrame(frame);
                    float amount=r.Rig.Tongue.Out;
                    peakStep=Math.Max(peakStep,Math.Abs(previous-amount));
                    if(name=="down" && onset==0 && amount>.1f) onset=33*(sequence.Count*5+i-5);
                    if(name=="down" && release==0 && amount<.1f && sequence.Count==8) release=33*i;
                    previous=amount;
                }
                sequence.Add(r.Rig);
                var m=r.Rig.Tongue;
                if(trace) Console.WriteLine($"{name} {level:0.00} P={r.Raw.Score:0.000} raw {r.Raw.Extension:0.000} {r.Raw.Horizontal:0.000} {r.Raw.Vertical:0.000} "+
                    $"applied {m.Out:0.000} {m.Horizontal:0.000} {m.Vertical:0.000} jaw={r.Rig.Jaw:0.000} "+
                    $"mesh={last.Metrics.RawJaw:F3}/{last.Lips.Gap:F3}/{last.Metrics.LeftGap:F3}/{last.Metrics.RightGap:F3} band={last.Metrics.InnerBand:F3} width={last.Lips.Width:F3} "+
                    $"root={r.Raw.RootX:F1},{r.Raw.RootY:F1} tip={r.Raw.TipX:F1},{r.Raw.TipY:F1} face={last.Geometry.FaceWidth:F2} chin={last.Geometry.Chin.Y-last.Nose.Y:F2}");
            }
            float leakage=sequence.Max(v=>Math.Abs(v.Jaw-sequence[0].Jaw));
            carry=Math.Max(leakage,carry);
            var tip=sequence[5].Tongue;
            Check(tip.Out>.28f && sequence[0].Tongue.Out==0 && sequence[^1].Tongue.Out<.1f,name+" visible and released");
            if(x!=0 || y!=0) Check(x*tip.Horizontal+y*tip.Vertical>.18f,name+" projected direction");
            if(name=="down")
            {
                var steps=sequence.Select(v=>v.Tongue.Out).ToArray();
                Check(steps[5]>steps[1]+.21f && steps[5]>steps[7]+.1f &&
                    Enumerable.Range(1,5).Count(k=>steps[k]>steps[k-1]+.023f)>=3,"length steps and return");
            }
            Console.WriteLine($"  {name} full {tip.Out:F2} ({tip.Horizontal:F2}, {tip.Vertical:F2}) jaw drift {leakage:F3}");
        }
        Check(carry<.18f,"tongue shifted a fixed opening by "+carry);
        Check(peakStep is >.02f and <.65f && onset is >0 and <=165 && release is >0 and <=165,
            $"temporal response {peakStep:F2} onset={onset}, release={release}");
        foreach(var (name,image) in new (string,VideoFrame)[] {
            ("still",Synthetic.Draw(jaw:.25f,tongue:.8f,tongueUp:-1)),
            ("bite",Synthetic.Draw(jaw:.10f,tongue:.8f)),
            ("wideOpen",Synthetic.Draw(jaw:.97f,tongue:.8f)),
            ("blink",Synthetic.Draw(jaw:.6f,shut:1,tongue:.96f,tongueX:.92f)),
            ("turn",Synthetic.Draw(jaw:.5f,turn:.34f,tongue:.96f,tongueX:.92f)),
            ("dim",Synthetic.Draw(jaw:.5f,exposure:.39f,tongue:.96f,tongueX:.92f)),
            ("black",Synthetic.Draw(jaw:.5f,exposure:.035f,tongue:.96f,tongueX:.92f)),
            ("obstruct",Synthetic.Draw(jaw:.5f,obstruct:true,tongue:.96f,tongueX:.92f)),
            ("teeth",Synthetic.Draw(jaw:.72f,mouthWidth:1.21f)),
            ("smile",Synthetic.Draw(jaw:.12f,mouthWidth:1.4f,smile:1)),
            ("closed",Synthetic.Draw(compression:1)),
            ("round",Synthetic.Draw(jaw:.46f,mouthWidth:.63f)),
            ("rest",Synthetic.Draw())
        })
        using(image)
        {
            smooth=new();
            var r=RunFrame(image);
            for(int i=1;i<6;i++) r=RunFrame(image);
            if(name is "black" or "obstruct" or "teeth" or "smile" or "closed" or "round" or "rest")
                Check(r.Rig.Tongue.Out==0,name+" false positive");
            if(name=="blink") Check(r.Rig.LeftEye>.8f && r.Rig.RightEye>.8f && r.Rig.Tongue.Out>.3f,"independent blink");
            if(name is "dim" or "turn")
                Check(r.Rig.Tongue.Out<.06f || r.Rig.Tongue.Horizontal>.1f,name+" should point right or abstain");
            if(trace) Console.WriteLine($"{name} P={r.Raw.Score:F3} applied {r.Rig.Tongue.Out:F3} {r.Rig.Tongue.Horizontal:F3} {r.Rig.Tongue.Vertical:F3} "+
                $"jaw={r.Rig.Jaw:F2} eyes={r.Rig.LeftEye:F2}/{r.Rig.RightEye:F2}");
        }
        foreach(var (name,x,y) in new[]{("mixCentre",0,0),("mixLeft",-1,0),("mixDown",0,-1),("mixNoTongue",0,0)})
        {
            smooth=new();
            float narrow=0;
            foreach(float opening in new[]{.44f,.14f,.25f,.44f,.68f,.93f,.50f,.20f,0})
            {
                float ext=(name=="mixNoTongue" || opening==0)?0:.79f;
                using var frame=Synthetic.Draw(jaw:opening,tongue:ext,tongueX:x,tongueUp:y);
                var r=RunFrame(frame);
                for(int i=1;i<5;i++) r=RunFrame(frame);
                if(opening==.14f) narrow=r.Rig.Jaw;
                if(opening==.93f) Check(r.Rig.Jaw>narrow+.15f,name+" jaw motion while holding tongue");
                if(name=="mixNoTongue") Check(r.Rig.Tongue.Out==0,"ordinary speech motion");
                if(trace) Console.WriteLine($"{name} {opening:0.00} P={r.Raw.Score:0.000} applied {r.Rig.Tongue.Out:0.000} jaw={r.Rig.Jaw:0.000} "+
                    $"raw={last.Metrics.RawJaw:F3} gap={last.Lips.Gap:F3} side={(last.Metrics.LeftGap+last.Metrics.RightGap)*.5f:F3} "+
                    $"band={last.Metrics.InnerBand:F3} width={last.Lips.Width:F3} chin={(last.Geometry.Chin.Y-last.Nose.Y)/last.Geometry.FaceWidth-neutral.ChinDrop:F3}");
            }
        }
        // Starting from speech at full excursion is different from sweeping
        // through the same endpoint while already latched. Reproduce the
        // packaged setup window's exact pixels and nominal exposure interval.
        foreach(var (name,x,y) in new[]{("right",1,0),("left",-1,0),("down",0,-1),("up",0,1)})
        {
            var plain=new Smoother();
            var mirrored=new Smoother();
            using var quiet=Synthetic.Draw(jaw:.06f);
            using var full=Synthetic.Draw(jaw:.44f,tongue:1,tongueX:x,tongueUp:y);
            TonguePose a=default,b=default;
            Observation raw=default;
            int start=-1;
            for(int i=-4;i<7;i++)
            {
                raw=model.Infer(i<0?quiet:full);
                long time=(i+5)*65;
                var sample=new Sample(raw,time);
                a=plain.At(time,sample,null,neutral,false,TrackingMode.Raise).Tongue;
                b=mirrored.At(time,sample,null,neutral,true,TrackingMode.Raise).Tongue;
                if(i<0) Check(a==default && b==default,"quiet speech before direct start");
                if(i>=0 && start<0 && a.Out>=.1f) start=i*65;
                Check(a.Reflect()==b,"direct exposure mirror");
            }
            Console.WriteLine($"Direct {name} P={raw.Tongue.Score:F4} start={start} ms applied {a.Out:F3}/{a.Horizontal:F3}/{a.Vertical:F3}");
            Check(start is >=65 and <=195 && a.Out>.35f && x*a.Horizontal+y*a.Vertical>.16f,
                "direct onset from speech "+name);
        }
        Check(processed>images*.85,"mouth localization");
        elapsed.Sort();
        Console.WriteLine($"Processed mouth crops {processed}/{images} p50={elapsed[images/2]:0.00} p95={elapsed[images*95/100]:0.00} ms");
        if(failures.Count!=0) throw new InvalidOperationException("Tongue image path: "+string.Join(", ",failures));
        Console.WriteLine($"PASS full face, mesh, tongue, articulation, occlusion and return, simulated onset={onset} ms release={release} ms edge={peakStep:F3}");
    }
}
