using System.Diagnostics;
using Yuzu.Core;

namespace Yuzu.Tests;

// Same independent queues and exposure clock as the camera path, with
// procedurally drawn pixels. Never enumerate hardware cameras or save frames.
internal static class WristReplay
{
    public static async Task Run(string models,int seconds,Backend device)
    {
        if(seconds is <12 or >3600 || seconds%12!=0) throw new ArgumentOutOfRangeException(nameof(seconds));
        var cfg=new Preferences { Mode=TrackingMode.Wrist,Face=device,Pose=device };
        var paths=new Installed(models,Path.Combine(models,ModelStore.PoseName),Path.Combine(models,ModelStore.Palm.Files.Keys.Single()));
        var lanes=new List<InferenceLane>();
        var program=new List<VideoFrame>();
        try
        {
            foreach(var kind in Enum.GetValues<Pipeline>())
            {
                var backend=kind==Pipeline.Palm?Backend.CPU:device;
                int rate=kind==Pipeline.Face?cfg.FaceRate:kind==Pipeline.Pose?cfg.PoseRate:CaptureSession.PalmRate(cfg);
                var lane=new InferenceLane(new NativeProcessor(kind,backend,paths.PathFor(kind)),rate);
                lanes.Add(lane);
                Console.WriteLine($"{kind} requested={backend} actual={lane.State.Actual} target={rate}Hz");
            }
            // A phase lasts 1.5 s. Move over the first 0.6 s then hold.
            (int x,int y,int hands,float scale)[] goals=[
                (140,178,0,1),(140,178,1,1),(120,258,1,1),(10,275,1,1),
                (22,171,1,1),(-140,177,1,1),(-140,177,0,1),(116,178,3,1)];
            for(int phase=0;phase<goals.Length;phase++)
            {
                var goal=goals[phase];
                var start=phase is 0 or 1 or 6 or 7?goal:goals[phase-1];
                for(int i=0;i<8;i++)
                {
                    int x=(int)float.Lerp(start.x,goal.x,i/7f),y=(int)float.Lerp(start.y,goal.y,i/7f);
                    program.Add(Synthetic.Draw(height:342,nearHands:goal.hands,palmOffset:x,wristY:y,
                        handScale:goal.scale,foreground:true));
                }
            }
            var latency=lanes.Select(_=>new List<double>()).ToArray();
            var age=lanes.Select(_=>new List<long>()).ToArray();
            long[] seen=[-1,-1,-1];
            int frames=0,wrong=0,previous=-1;
            var hit=goals.Select(_=>new List<int>()).ToArray();
            var timer=Stopwatch.StartNew();
            var filter=new Smoother();
            var cal=new Calibration(TrackingMode.Wrist);
            Neutral? zero=null;
            long next=0,report=0;
            while(timer.ElapsedMilliseconds<seconds*1000)
            {
                long ms=timer.ElapsedMilliseconds;
                if(ms<next) { await Task.Delay((int)Math.Max(next-ms,1));continue; }
                long now=Environment.TickCount64;
                int step=(int)(ms/1500),phase=step%8,offset=(int)(ms%1500);
                var template=program[phase*8+Math.Min(7,offset/80)];
                using var frame=new VideoFrame(template.Width,template.Height,now);
                Buffer.BlockCopy(template.Bytes,0,frame.Bytes,0,frame.ByteCount);
                frames++;
                next=ms+34;
                for(int i=0;i<3;i++)
                {
                    var lane=lanes[i];
                    lane.Offer(frame);
                    if(!lane.State.Ready) throw new InvalidOperationException(lane.State.Error);
                    var output=lane.Latest;
                    if(output!=null && output.Time>seen[i])
                    {
                        latency[i].Add(output.Milliseconds);
                        age[i].Add(now-output.Time);
                        seen[i]=output.Time;
                    }
                }
                var face=lanes[0].Latest;
                var body=lanes[1].Latest;
                if(phase==0 && zero==null) zero=cal.Add(face,body,now);
                var rig=filter.At(now,face,body,zero??new(),false,cfg.Mode,lanes[2].Latest);
                var a=rig.Right.Target;
                var b=rig.Left.Target;
                bool single=a.Weight>.77f && b.Weight<.06f;
                bool ok=phase switch {
                    0 or 6=>a.Weight<.05f && b.Weight<.05f,
                    1=>single && a.Position.X>.78f && a.Position.Y>.19f,
                    2=>single && a.Position.Y<-.12f && a.Position.X>.59f,
                    3=>single && a.Cup>.84f,
                    4=>single && a.Forward>.8f && a.Position.Y>.24f && a.Cup<.2f,
                    5=>single && a.Position.X<-.75f,
                    7=>a.Weight>.74f && b.Weight>.74f,
                    _=>false
                };
                if(zero!=null && ok && previous!=step) { hit[phase].Add(offset);previous=step; }
                if(phase is >=1 and <=5 && offset>360 && b.Weight>.14f) wrong++;
                if(ms>=report)
                {
                    Console.WriteLine($"time={ms}ms offered={frames} hits={string.Join(',',hit.Select(h=>h.Count))} wrong={wrong} RSS={Environment.WorkingSet/1048576}MiB");
                    report+=60000;
                }
            }
            for(int i=0;i<3;i++)
            {
                var values=latency[i].Order().ToArray();
                var ages=age[i].Order().ToArray();
                int n=values.Length;
                if(n==0) throw new InvalidOperationException("no measured frames on "+i);
                Console.WriteLine($"{(Pipeline)(i+1)} {lanes[i].State.Actual}: observed={n} rate={n/(double)seconds:F1}Hz infer p50/p95={values[n/2]:F1}/{values[(int)(n*.95)]:F1}ms age p50/p95={ages[n/2]}/{ages[(int)(n*.95)]}ms");
            }
            string[] names=["rest","side","lower","chin","cover","cross","release","both"];
            for(int i=0;i<8;i++)
                Console.WriteLine($"{names[i]} {hit[i].Count}/{seconds/12} phase completion max={hit[i].DefaultIfEmpty(-1).Max()}ms");
            Console.WriteLine($"elapsed={timer.Elapsed.TotalSeconds:F2}s offered={frames} wrongSide={wrong}");
            if(wrong>0 || hit.Any(h=>h.Count<seconds/12)) throw new InvalidOperationException("missed hand movement");
            Console.WriteLine("PASS real-time generated 640x342, no sensor or recording");
        }
        finally
        {
            await Task.WhenAll(lanes.Select(l=>l.DisposeAsync().AsTask()));
            foreach(var image in program) image.Dispose();
        }
    }
}
