using Yuzu.Core;

namespace Yuzu.Tests;

// Same network inputs as the running app. Vary the analytic tip, lips and
// camera on every exposure rather than holding poses for the display filter.
// This is a robustness measurement, not a benchmark of real webcam accuracy.
internal static class TongueSweep
{
    // Compare both full cycles, not just held endpoints. All candidate lags
    // use the same inner window. This measures simulated frame lag from
    // projected motion and filtering, separate from wall time or camera latency.
    static (float Correlation,int Lag,int Bins) Response(List<(float Input,float Output)> sweep)
    {
        const int maxLag=6;
        (float Correlation,int Lag) best=(-1,0);
        int n=sweep.Count-2*maxLag;
        if(n<24) throw new InvalidOperationException("short sweep");
        for(int lag=0;lag<=maxLag;lag++)
        {
            double sx=0,sy=0,xx=0,yy=0,xy=0;
            for(int t=maxLag;t<sweep.Count-maxLag;t++)
            {
                double x=sweep[t].Input,y=sweep[t+lag].Output;
                sx+=x;
                sy+=y;
                xx+=x*x;
                yy+=y*y;
                xy+=x*y;
            }
            double denom=Math.Sqrt(Math.Max(0,(n*xx-sx*sx)*(n*yy-sy*sy)));
            if(denom<1e-6) continue;
            float r=(float)((n*xy-sx*sy)/denom);
            if(r>best.Correlation) best=(r,lag);
        }
        // Count occupied intervals in a fixed range of signed weights.
        // This catches a two-state sign switch even when timing looks good.
        int bins=sweep.Select(p=>(int)MathF.Round(p.Output*10f)).Distinct().Count();
        return (best.Correlation,best.Lag,bins);
    }

    public static void Run(string dir,string file,Backend backend)
    {
        var choice=new Preferences { Mode=TrackingMode.Face,Face=backend,TongueDevice=backend };
        using var model=DevicePlan.Open(Pipeline.Face,choice,new(dir,null,TongueFile:file),
            DeviceAvailability.FromProbe(NativeProcessor.Probe()));
        Console.WriteLine($"Moving procedural exposures, 33 ms clock, {model.Status.Describe(Pipeline.Face)}");
        foreach(var (name,brightness,turn,glasses) in new[]{
            ("clear",1f,0f,false),("oblique",.86f,.26f,true),("dim",.42f,-.15f,true)})
        {
            var calibration=new Calibration(TrackingMode.Face);
            Neutral? zero=null;
            using(var rest=Synthetic.Draw(exposure:brightness,turn:turn,glasses:glasses))
                for(int i=0;i<Calibration.Needed;++i) zero=calibration.Add(new(model.Infer(rest),i*33),null,i*33);
            if(zero==null) throw new Exception(name+" could not register");
            var raw=new Smoother();
            var reflected=new Smoother();
            int absent=0,seen=0,fp=0,visible=0,sides=0,direction=0,vertical=0,upDown=0,restored=0;
            float peak=0,last=0,minJaw=1,maxJaw=0;
            List<float> deltas=[];
            List<(float Input,float Output)> horizontalPath=[],verticalPath=[];
            const int frames=240;
            for(int i=0;i<frames;i++)
            {
                // 72 quiet or speaking frames, two horizontal and two
                // vertical sweeps, one abrupt cover and idle recovery.
                bool talk=i<72;
                int step=(i-72)%36;
                bool horizontal=i>=72 && i<144, upright=i>=144 && i<216;
                float wave=MathF.Sin(2*MathF.PI*step/36);
                float x=horizontal?wave:0,y=upright?wave:0;
                bool cover=i>=216 && i<224;
                float extension=talk || i>=224 ? 0 : .8f+.166f*MathF.Cos(.23f*i);
                float jaw=talk?.42f+.42f*MathF.Cos(.35f*i):.41f+.129f*MathF.Cos(.22f*i);
                using var image=Synthetic.Draw(jaw:jaw,exposure:brightness,turn:turn,
                    mouthWidth:talk?1+.32f*MathF.Sin(.18f*i):1,
                    smile:talk?.5f+.5f*MathF.Sin(.12f*i):0,glasses:glasses,
                    glint:glasses?.5f+.5f*MathF.Sin(.14f*i):0,roll:.12f*MathF.Cos(.1f*i),
                    tongue:extension,tongueX:x,tongueUp:y,obstruct:cover);
                var result=model.Infer(image);
                var t=(i+1)*33;
                var a=raw.At(t,new(result,t),null,zero,false,TrackingMode.Face);
                var b=reflected.At(t,new(result,t),null,zero,true,TrackingMode.Face);
                var q=a.Tongue;
                if(q.Reflect()!=b.Tongue || !float.IsFinite(q.Out+q.Horizontal+q.Vertical))
                    throw new Exception("invalid mirror "+name);
                if(talk)
                {
                    minJaw=Math.Min(minJaw,a.Jaw);
                    maxJaw=Math.Max(maxJaw,a.Jaw);
                    ++absent;
                    if(q.Out>.1f) ++fp;
                }
                if(horizontal || upright)
                {
                    ++seen;
                    if(horizontal) horizontalPath.Add((wave,q.Horizontal));
                    if(upright) verticalPath.Add((wave,q.Vertical));
                    if(q.Out>.1f) ++visible;
                    // Test the sign near the extremes, away from the
                    // reversal, where display filter delay matters most.
                    if(MathF.Abs(wave)>.81f)
                    {
                        if(horizontal)
                        {
                            ++sides;
                            if(q.Horizontal*wave>.095f) ++direction;
                        }
                        else
                        {
                            ++vertical;
                            if(q.Vertical*wave>.09f) ++upDown;
                        }
                    }
                }
                if(i>=221 && q.Out<.1f) restored++;
                peak=Math.Max(peak,q.Out);
                deltas.Add(Math.Abs(last-q.Out));
                last=q.Out;
            }
            deltas.Sort();
            var h=Response(horizontalPath);
            var v=Response(verticalPath);
            Console.WriteLine($"{name} trajectory x r={h.Correlation:F3} lag={33*h.Lag}ms bins={h.Bins}, "+
                $"y r={v.Correlation:F3} lag={33*v.Lag}ms bins={v.Bins} (simulated)");
            if(h.Correlation<.86f || v.Correlation<.86f || h.Lag>4 || v.Lag>4 || h.Bins<7 || v.Bins<7)
                throw new Exception("continuous tracking and response "+name);
            Console.WriteLine($"{name}: fp {fp}/{absent} speech jaw {minJaw:F2}..{maxJaw:F2}, visible {visible}/{seen}, "+
                $"lateral {direction}/{sides} vertical {upDown}/{vertical}, release {restored}/19, "+
                $"peak {peak:F2} delta p95/max {deltas[frames*95/100]:F3}/{deltas[^1]:F3}");
            if(last>.01f || maxJaw<minJaw+.18f || restored<15) throw new Exception("speech or recovery "+name);
            // Allow brief uncertainty near reversals. Regression on this
            // fixture must still show clear movement on both axes.
            if(fp>2 || visible<seen*.8f || direction<sides*.8f || upDown<vertical*.8f || peak<.5f)
                throw new Exception("moving tongue trajectory or speech false positives "+name);
        }
    }
}
