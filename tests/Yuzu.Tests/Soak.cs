using System.Diagnostics;
using Yuzu.Core;

namespace Yuzu.Tests;

// Optional real-time endurance test. No input or output image files.
internal static class Soak
{
    sealed class Meter(Pipeline kind,string models) : IProcessor
    {
        readonly NativeProcessor native=new(kind,Backend.CPU,kind==Pipeline.Face?models:Path.Combine(models,ModelStore.PoseName));
        readonly List<double> elapsed=[];
        public string Actual=>native.Actual;
        public int Frames=>elapsed.Count;
        public Observation Infer(VideoFrame frame)
        {
            var start=Stopwatch.GetTimestamp();
            var result=native.Infer(frame);
            elapsed.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            return result;
        }
        public void Dispose()=>native.Dispose();
        public void Summarize(double seconds)
        {
            elapsed.Sort();
            if(elapsed.Count==0) throw new InvalidOperationException("empty stream");
            Console.WriteLine($"{kind} {Actual} n={Frames}, {Frames/seconds:F1} fps, inference median={elapsed[Frames/2]:F1} ms p95={elapsed[(int)(Frames*.95)]:F1} ms");
        }
    }

    public static async Task Run(string models,int seconds)
    {
        if (seconds<12 || seconds>3600) throw new ArgumentOutOfRangeException(nameof(seconds));
        using var plain=Synthetic.Draw();
        using var lifted=Synthetic.Draw(1,0,1,.20f);
        using var blink=Synthetic.Draw(1,1,1);
        using var round=Synthetic.Draw(jaw:.56f,mouthWidth:.58f);
        using var purse=Synthetic.Draw(jaw:.11f,mouthWidth:.52f);
        using var wide=Synthetic.Draw(jaw:.18f,mouthWidth:1.42f);
        using var sealedLips=Synthetic.Draw(compression:1);
        var crossed=new HashSet<(int period,int segment)>();
        using var empty=new VideoFrame(640,480,0);
        empty.Bytes.AsSpan().Fill(124);
        var face=new Meter(Pipeline.Face,models);
        var body=new Meter(Pipeline.Pose,models);
        var smoother=new Smoother();
        var calibration=new Calibration(TrackingMode.Raise);
        bool calibrated=false;
        var zero=new Neutral(Smile:.5f);
        int offered=0,loss=0,recovery=0,actions=0,lastLoss=-1,lastRecovery=-1,lastAction=-1,report=0;
        var watch=Stopwatch.StartNew();
        await using(var a=new InferenceLane(face,30))
        await using(var b=new InferenceLane(body,15))
        {
            long next=0;
            while (watch.Elapsed.TotalSeconds<seconds)
            {
                long ms=watch.ElapsedMilliseconds;
                if(ms<next) { await Task.Delay((int)Math.Max(1,next-ms));continue; }
                next=ms+34;
                int phase=(int)(ms%12000),period=(int)(ms/12000);
                var template=phase switch {
                    <2500=>plain, <3200=>lifted, <3900=>round, <4600=>purse, <5300=>wide,
                    <6000=>sealedLips, <7500=>blink, <10000=>empty, _=>plain };
                long now=Environment.TickCount64;
                using var f=new VideoFrame(640,480,now);
                Buffer.BlockCopy(template.Bytes,0,f.Bytes,0,f.ByteCount);
                a.Offer(f); b.Offer(f); offered++;
                if(!a.State.Ready || !b.State.Ready) throw new InvalidOperationException(a.State.Error??b.State.Error);
                if(!calibrated && phase<2500 && calibration.Add(a.Latest,b.Latest,now) is { Valid:true } sample)
                {
                    calibrated=true;
                    zero=sample;
                    Console.WriteLine($"PASS calibrated face in close-up mode at {ms}ms");
                }
                var rig=smoother.At(now,a.Latest,b.Latest,zero,false);
                if(phase is >=2500 and <6000)
                {
                    int segment=(phase-2500)/700;
                    bool matched=segment switch {
                        0=>rig.Jaw>.56,1=>rig.Lips.Funnel>.5,2=>rig.Lips.Pucker>.6,
                        3=>rig.Lips.Stretch>.36 && rig.Jaw<.1,4=>rig.Lips.Close>.15 && rig.Jaw<.04,_=>false };
                    if(matched) crossed.Add((period,segment));
                }
                if(phase is >6200 and <7400 && lastAction!=period && rig.RightEye>.5 && rig.Right.Upper>50 && rig.Jaw>.5)
                    { actions++;lastAction=period; }
                if(phase is >9000 and <9800 && lastLoss!=period && a.Latest?.Data.Seen==false && b.Latest?.Data.Seen==false &&
                    rig.RightEye<.01 && Math.Abs(rig.Right.Upper-12)<.12 && rig.Jaw<.01 && rig.Lips.Max<.01)
                    { loss++;lastLoss=period; }
                if(phase>11000 && lastRecovery!=period && a.Latest?.Data.Seen==true && b.Latest?.Data.Seen==true)
                    { recovery++;lastRecovery=period; }
                if(ms>=report)
                {
                    Console.WriteLine($"t={ms/1000}s offered={offered}, face={face.Frames}, body={body.Frames}, mouth={crossed.Count}, actions={actions}, lost={loss}, recovered={recovery}, process MiB={Environment.WorkingSet/1048576}");
                    report+=60000;
                }
            }
        }
        watch.Stop();
        face.Summarize(watch.Elapsed.TotalSeconds);
        body.Summarize(watch.Elapsed.TotalSeconds);
        int cycles=seconds/12;
        Console.WriteLine($"duration={watch.Elapsed.TotalSeconds:F2}s, input={offered}, mouth={crossed.Count}/{cycles*5}, action={actions}/{cycles}, neutral={loss}/{cycles}, reacquired={recovery}/{cycles}");
        if(!calibrated) throw new InvalidOperationException("no calibration within initial neutral periods");
        if(crossed.Count<cycles*5 || actions<cycles || loss<cycles || recovery<cycles) throw new InvalidOperationException("missed one or more cycles");
        Console.WriteLine("PASS actual CPU inference endurance (synthetic input only)");
    }
}
