using Yuzu.Core;
using System.Numerics;

namespace Yuzu.Tests;

internal static class Speech
{
    static void Check(bool ok,string reason)
    {
        if(!ok) throw new InvalidOperationException(reason);
    }
    public static void Run(NativeProcessor processor,string characters,Neutral zero)
    {
        var samples=new Dictionary<string,Observation>();
        foreach (var (label,jaw,width,press,smile) in new[]{
            ("neutral",0f,1f,0f,0f),("open",1f,1f,0f,0f),("round",.56f,.58f,0f,0f),
            ("purse",.11f,.52f,0f,0f),("wide",.18f,1.42f,0f,0f),
            ("closed",0f,1f,1f,0f),("happy",.2f,1.2f,0f,1f)})
        {
            using var image=Synthetic.Draw(jaw:jaw,mouthWidth:width,compression:press,smile:smile);
            var d=samples[label]=processor.Infer(image);
            Check(d.Seen,"face absent for "+label);
            var rig=Motion.Map(d,default,zero,false);
            var h=rig.Lips;
            Console.WriteLine($"CPU visual speech {label} jaw={rig.Jaw:F3} smile={rig.Smile:F3} funnel={h.Funnel:F3} pucker={h.Pucker:F3} stretch={h.StretchLeft:F3}/{h.StretchRight:F3} close={h.Close:F3}");
            Check(h.Funnel+h.Pucker<=1.0001 && rig.Jaw+h.Close<=1.0001,"conflicting lips");
            Check(label switch {
                "neutral"=>h.Max<.02 && rig.Jaw<.02,
                "open"=>rig.Jaw>.58 && h.Funnel<.25,
                "round"=>h.Funnel>.42 && h.Stretch<.2,
                "purse"=>h.Pucker>.56 && rig.Jaw<.25,
                "wide"=>h.Stretch>.33 && h.Pucker<.15,
                "closed"=>h.Close>.13 && rig.Jaw<.07,
                "happy"=>rig.Smile>.45,
                _=>false
            },"failed speech mapping "+label);
        }
        // Feed independent blinks into otherwise identical face observations.
        // The same articulation must reach the rig with either eye closed.
        var asymmetric=samples["neutral"];
        asymmetric.BlinkLeft=1;
        asymmetric.Lips=asymmetric.Lips with { StretchLeft=.90f };
        var m=Motion.Map(asymmetric,default,zero,false);
        var flipped=Motion.Map(asymmetric,default,zero,true);
        Check(m.RightEye>.99 && m.Lips.StretchLeft>.95 && m.Lips.StretchRight<.01 &&
            flipped.LeftEye>.99 && flipped.Lips==m.Lips.Reflect(),"one-sided stretch");
        var smoother=new Smoother();
        Rig previous=Rig.Neutral;
        long now=0;
        float maxStep=0;
        foreach(var label in new[]{"neutral","open","round","wide","closed","purse","happy","neutral","round","lost"})
        {
            Observation f=samples.GetValueOrDefault(label);
            for(int i=0;i<42;i++)
            {
                now+=16;
                f.BlinkLeft=i is >12 and <22?1:zero.BlinkL;
                var rig=smoother.At(now,label=="lost"?null:new(f,now),null,zero,false);
                float[] a=[previous.Jaw,previous.Smile,previous.Lips.Funnel,previous.Lips.Pucker,
                    previous.Lips.StretchLeft,previous.Lips.StretchRight,previous.Lips.Close];
                float[] b=[rig.Jaw,rig.Smile,rig.Lips.Funnel,rig.Lips.Pucker,
                    rig.Lips.StretchLeft,rig.Lips.StretchRight,rig.Lips.Close];
                for(int j=0;j<a.Length;j++)
                {
                    Check(float.IsFinite(b[j]) && b[j] is >=0 and <=1,"invalid weight");
                    maxStep=Math.Max(maxStep,Math.Abs(b[j]-a[j]));
                }
                if (i==20 && label!="lost")
                {
                    var target=Motion.Map(f,default,zero,false);
                    Check(rig.RightEye>.96 && Math.Abs(target.Jaw-rig.Jaw)<.02 &&
                        Math.Abs(target.Lips.Funnel-rig.Lips.Funnel)<.02,"blink perturbed speech");
                }
                previous=rig;
            }
            if(label is "neutral" or "lost")
                Check(previous.Lips.Max<.002 && previous.Jaw<.002 && previous.Smile<.002,"mouth failed to relax");
        }
        Check(maxStep<.32f,"mouth snapped at 16ms");
        Console.WriteLine($"PASS timed open/round/wide/close, blink independent, rest and loss, max step at 16ms={maxStep:F3}");

        foreach(string name in new[]{"Mint","Orbit"})
        {
            var avatar=Glb.Load(Path.Combine(characters,name+".glb"));
            var lip=avatar.Parts.First(p=>p.Shapes.Any(s=>s.Channel==Expression.Jaw));
            Vector3 Span(string label)
            {
                var rig=Motion.Map(samples[label],default,zero,false);
                avatar.Apply(rig with { Yaw=0,Pitch=0,Roll=0 });
                var points=avatar.Vertices(lip);
                return new(points.Max(p=>p.X)-points.Min(p=>p.X),points.Max(p=>p.Y)-points.Min(p=>p.Y),
                    points.Average(p=>p.Z));
            }
            var plain=Span("neutral"); var open=Span("open"); var wide=Span("wide");
            var round=Span("round"); var purse=Span("purse"); var closed=Span("closed");
            Check(open.Y>plain.Y*3 && round.X<plain.X*.84f && round.Y>plain.Y*1.5 &&
                purse.Z>plain.Z+.025 && wide.X>plain.X*1.16 && closed.Y<plain.Y*.92,"morph ring did not deform "+name);
            Console.WriteLine($"PASS {name} actual mesh mouth widths neutral/round/wide={plain.X:F3}/{round.X:F3}/{wide.X:F3} heights open/closed={open.Y:F3}/{closed.Y:F3}");
        }
    }
}
