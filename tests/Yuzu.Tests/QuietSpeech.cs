using Yuzu.Core;

namespace Yuzu.Tests;

internal static class QuietSpeech
{
    static void Check(bool ok,string detail)
    {
        if(!ok) throw new InvalidOperationException("speech: "+detail);
    }
    static VideoFrame Half(VideoFrame source)
    {
        var down=new VideoFrame(source.Width/2,source.Height/2,source.Time);
        var b=source.Bytes;
        for(int y=0;y<down.Height;y++)
        for(int x=0;x<down.Width;x++)
        for(int c=0;c<4;c++)
        {
            int i=y*source.Stride*2+x*8+c;
            down.Bytes[y*down.Stride+x*4+c]=(byte)((b[i]+b[i+4]+b[i+source.Stride]+b[i+source.Stride+4]+2)/4);
        }
        return down;
    }

    static void Jitter(Observation neutral)
    {
        // Isolate the gate with controlled, correlated centre/side noise.
        var filter=new Smoother();
        var calibration=new Calibration(TrackingMode.Face);
        Neutral? zero=null;
        long time=0;
        Observation Offset(float amount,bool both=true, float raw=0)
        {
            var f=neutral;
            f.Lips=f.Lips with { Gap=f.Lips.Gap+amount };
            f.Metrics=f.Metrics with { LeftGap=f.Metrics.LeftGap+(both?amount:0),
                RightGap=f.Metrics.RightGap+(both?amount:0),RawJaw=f.Metrics.RawJaw+raw };
            f.Jaw=Math.Max(f.Metrics.RawJaw,Math.Clamp((f.Lips.Gap/f.Lips.Width-.025f)*1.65f,0,1));
            return f;
        }
        for(int i=0;i<Calibration.Needed;i++)
            zero=calibration.Add(new(Offset(.004f*MathF.Sin(i*1.84f)),time+=33),null,time);
        Check(zero is {Mouth.GapNoise:>.002f},"noise calibration");
        var baseline=zero!;
        float max=0;
        for(int n=0;n<180;n++)
        {
            var f=Offset(.0045f*MathF.Sin(n*.79f));
            if(n==50 || n==120) f=Offset(.017f,false);
            var rig=filter.At(time+=33,new(f,time),null,baseline,false);
            max=Math.Max(max,rig.Jaw);
        }
        Check(max<.012f,"rest jitter "+max);
        var shadow=Offset(0);
        shadow.Metrics=shadow.Metrics with { InnerBand=.72f };
        for(int i=0;i<6;i++)
            Check(filter.At(time+=33,new(shadow,time),null,baseline,false).Jaw==0,"local contrast alone");
        var act=Offset(.028f);
        var response=filter.At(time+=33,new(act,time),null,baseline,false).Jaw;
        Check(response>.08f,"short onset after noisy rest");
        var closed=Offset(0);
        closed.Lips=closed.Lips with { Press=.97f,Close=.96f };
        Rig final=default;
        for(int i=0;i<6;i++) final=filter.At(time+=33,new(closed,time),null,baseline,false);
        Check(final.Jaw<.005f && final.Lips.Close>.8f,"bilabial seal");
        var noise=Offset(.015f);
        float responsive=Motion.Map(noise,default,baseline,false,MouthSensitivity.Responsive).Jaw;
        float steady=Motion.Map(noise,default,baseline,false,MouthSensitivity.Steady).Jaw;
        Check(responsive>steady+.018f,"sensitivity");
        var wide=Offset(.231f);
        Check(Math.Abs(Motion.Map(wide,default,baseline,false,MouthSensitivity.Responsive).Jaw-
            Motion.Map(wide,default,baseline,false,MouthSensitivity.Steady).Jaw)<.002f,"large opening unchanged");
        for(int i=0;i<6;i++) final=filter.At(time+=33,new(wide,time),null,baseline,false);
        for(int i=0;i<17;i++) final=filter.At(time+=33,null,null,baseline,false);
        Check(final.Jaw==0,"lost frame return");
        Console.WriteLine($"PASS rest MAD sigma={baseline.Mouth.GapNoise:F4} max jaw={max:F4}, 33ms={response:F3}, "+
            $"sensitivity steady/fast={steady:F3}/{responsive:F3}, seal and loss");
    }

    public static void Run(NativeProcessor processor,string characters,string? imagePath=null)
    {
        List<float> preview=[];
        foreach(var mode in new[]{"normal","glasses","glint","dim","yaw","nod","distance"})
        {
            var filter=new Smoother();
            var cal=new Calibration(TrackingMode.Face);
            Neutral? zero=null;
            long time=0;
            Observation Frame(float jaw,int k=0,float press=0)
            {
                using var image=Synthetic.Draw(jaw:jaw,glasses:mode is "glasses" or "glint",
                    glint:mode=="glint" && k>=10?.7f+.29f*MathF.Sin(k):0,
                    exposure:(mode=="dim"?.38f:1)*(1+.013f*MathF.Sin(k*1.72f)),
                    turn:mode=="yaw"?.51f:0,nod:mode=="nod"?.3f:0,compression:press);
                if(mode!="distance") return processor.Infer(image);
                using var scaled=Half(image);
                return processor.Infer(scaled);
            }
            for(int i=0;i<Calibration.Needed;i++)
            {
                var f=Frame(0,i);
                zero=cal.Add(new(f,time+=33),null,time);
            }
            Check(zero is {Valid:true},"neutral alignment "+mode);
            float motionless=0;
            for(int i=0;i<12;i++)
            {
                var f=Frame(0,10+i);
                var r=filter.At(time+=33,new(f,time),null,zero!,false);
                if(r.Jaw>.015f) Console.WriteLine($"  rest {mode} {i} raw={f.Metrics.RawJaw:F4} gap={f.Lips.Gap:F4} "+
                    $"band={f.Metrics.InnerBand:F4} quality={f.Metrics.BandQuality:F2} jaw={r.Jaw:F4}");
                motionless=Math.Max(motionless,r.Jaw);
            }
            float Peak(float x)
            {
                var o=Frame(x,22);
                var mapped=Motion.Map(o,default,zero!,false);
                var applied=filter.At(time+=33,new(o,time),null,zero!,false);
                Console.WriteLine($"{mode} x={x:F2} raw={o.Metrics.RawJaw:F4} merged={o.Jaw:F4} gap={o.Lips.Gap:F4} "+
                    $"sides={o.Metrics.LeftGap:F4}/{o.Metrics.RightGap:F4} span={o.Metrics.EyeSpanPixels:F1} "+
                    $"band={zero!.Mouth.Band:F4}->{o.Metrics.InnerBand:F4}/{o.Metrics.BandQuality:F2} base={zero.Lips.Gap:F4} map={mapped.Jaw:F4} applied={applied.Jaw:F4} restMax={motionless:F4}");
                return applied.Jaw;
            }
            var soft=Peak(.06f);
            var quiet=Peak(.13f);
            var typical=Peak(.64f);
            var neutral=Frame(0);
            for(int n=0;n<12;n++) filter.At(time+=33,new(neutral,time),null,zero!,false);
            Check(typical>.19f && quiet>.074f,"normal response "+mode);
            Check(motionless<.035f,"resting false trigger "+mode+" "+motionless);
            if(mode=="normal")
            {
                Check(motionless<.033f && soft>.061f && quiet>soft,"transient or quiet rest");
                preview.AddRange([0,soft,quiet,typical,0]);
                Jitter(neutral);
            }
        }
        List<byte[]> frames=[];
        foreach(string name in new[]{"Mint","Orbit"})
        {
            var avatar=Glb.Load(Path.Combine(characters,name+".glb"));
            var samples=preview.Select(j=>RigRaster.Render(avatar,Rig.Neutral with {Jaw=j})).ToArray();
            int changed=RigRaster.Changed(samples[0],samples[1]);
            Check(changed>=5 && RigRaster.Changed(samples[0],samples[4])==0,"200px mouth "+name);
            frames.AddRange(samples);
            Console.WriteLine($"PASS {name} 200px software raster, jaw={preview[1]:F3}, {changed} changed pixels, zero drift");
        }
        if(imagePath!=null) RigRaster.Save(imagePath,frames,5);
    }
}
