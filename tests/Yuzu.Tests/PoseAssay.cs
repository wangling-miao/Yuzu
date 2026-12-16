using System.Diagnostics;
using System.Security.Cryptography;
using Yuzu.Core;

namespace Yuzu.Tests;

// One process per variant isolates peak working sets. No downloads or frame files.
static class PoseAssay
{
    static VideoFrame Small()
    {
        using var full=Synthetic.Draw(lift:1);
        var half=new VideoFrame(320,240,0);
        for(int y=0;y<half.Height;y++)
        for(int x=0;x<half.Width;x++)
        {
            int i=y*2*full.Stride+8*x;
            for(int c=0;c<4;c++)
                half.Bytes[y*half.Stride+x*4+c]=(byte)((full.Bytes[i+c]+full.Bytes[i+4+c]+
                    full.Bytes[i+full.Stride+c]+full.Bytes[i+full.Stride+4+c]+2)/4);
        }
        return half;
    }
    static VideoFrame Occluded(bool elbow)
    {
        var f=Synthetic.Draw(lift:1,height:600);
        int x=elbow?521:437,y=elbow?259:294;
        for(int row=y-35;row<y+36;row++)
            f.Bytes.AsSpan(row*f.Stride+(x-37)*4,75*4).Fill(110);
        return f;
    }

    public static async Task Cache(string folder,string larger,string handTask)
    {
        string temp=Directory.CreateTempSubdirectory("yuzu-models-").FullName;
        try
        {
            using var http=new HttpClient();
            var store=new ModelStore(folder,temp,http);
            foreach(var key in Enum.GetValues<PoseVariant>())
            {
                var package=ModelStore.PoseFor(key);
                if(store.PosePath(key)!=null) throw new InvalidDataException("implicit YOLO activation");
                await using var file=File.OpenRead(Path.Combine(key==PoseVariant.Nano?folder:larger,package.Filename));
                await store.ImportAsync(package,file,null,default);
                if(store.Inspect(key).PoseFile!=Path.Combine(temp,package.Filename))
                    throw new InvalidDataException("variant cache");
            }
            var before=store.PosePath(PoseVariant.Small);
            await using(var wrong=File.OpenRead(Path.Combine(folder,ModelStore.PoseName)))
            {
                try
                {
                    await store.ImportAsync(ModelStore.PoseFor(PoseVariant.Small),wrong,null,default);
                    throw new Exception("wrong hash accepted");
                }
                catch(InvalidDataException) { }
            }
            if(before==null || before!=store.PosePath(PoseVariant.Small) ||
               Enum.GetValues<PoseVariant>().Any(k=>store.PosePath(k)==null))
                throw new InvalidDataException("failed import displaced an installed variant");
            await using(var file=File.OpenRead(handTask))
                await store.ImportAsync(ModelStore.Hand,file,null,default);
            var external=new ModelStore(Path.Combine(temp,"missing"),temp,http).Inspect();
            if(external.HandFile==null || external.PalmFile!=null || Directory.GetDirectories(temp).Length>0)
                throw new InvalidDataException("task extraction or leftover stage");
            Console.WriteLine("PASS three verified independent caches, rejected wrong variant, hand task extracted once");
        }
        finally { Directory.Delete(temp,true); }
    }

    public static void Run(string folder,string variant,string device,int rounds=6)
    {
        if(!Enum.TryParse<PoseVariant>(variant,true,out var key) || !Enum.IsDefined(key) ||
           !Enum.TryParse<Backend>(device,true,out var dev) || dev is not (Backend.CPU or Backend.NPU))
            throw new ArgumentException("Use Nano, Small or Medium and CPU or NPU");
        var package=ModelStore.PoseFor(key);
        var file=Path.Combine(folder,package.Files.Keys.Single());
        using(var stream=File.OpenRead(file))
            if(Convert.ToHexStringLower(SHA256.HashData(stream))!=package.Sha256)
                throw new InvalidDataException("Unverified weights");
        var frames=new (string Name,VideoFrame Image)[] {
            ("left",Synthetic.Draw(lift:1,height:600)),
            ("right",Synthetic.Draw(rightLift:1,height:600)),
            ("small",Small()),("near",Synthetic.Draw(height:342,nearHands:1,foreground:true)),
            ("shoulder-mask",Occluded(false)),("elbow-mask",Occluded(true)),
            ("near-blank",Synthetic.Draw(height:342)),("empty",new VideoFrame(320,240,0))
        };
        frames[^1].Image.Bytes.AsSpan(0,frames[^1].Image.ByteCount).Fill(128);
        try
        {
            using var process=Process.GetCurrentProcess();
            var began=Stopwatch.GetTimestamp();
            using var proc=new NativeProcessor(Pipeline.Pose,dev,file);
            Console.WriteLine($"YOLO11 {key} requested {device} actual {proc.Actual} create+probe {Stopwatch.GetElapsedTime(began).TotalMilliseconds:F1} ms");
            foreach(var (name,frame) in frames)
            {
                var data=proc.Infer(frame);
                string Points(Joint a,Joint b)=>$"{a.Score:F2}/{b.Score:F2}";
                Console.WriteLine($"{name,-14} subject {data.Confidence:F2} L/R shoulders {Points(data.ShoulderL,data.ShoulderR)} "+
                    $"elbows {Points(data.ElbowL,data.ElbowR)} wrists {Points(data.WristL,data.WristR)}");
                if(name.StartsWith("near",StringComparison.Ordinal) && data.Seen)
                {
                    var calibration=new Calibration(TrackingMode.Full);
                    var alignedFace=new Observation { Present=1,Confidence=1,Nose=data.Nose };
                    for(int i=0;i<Calibration.Needed+2;i++)
                    {
                        long time=i*67;
                        if(calibration.Add(new(alignedFace,time),new(data,time,0,frame.Width,frame.Height),time)!=null)
                            throw new InvalidDataException("cropped elbows cannot calibrate full arms");
                    }
                }
                if(name=="empty" && data.Seen) throw new InvalidDataException("false subject");
                if(name is "left" or "right")
                {
                    bool left=name=="left";
                    var wrist=left?data.WristL:data.WristR;
                    var elbow=left?data.ElbowL:data.ElbowR;
                    if(!data.Seen || data.ShoulderL.X<=data.ShoulderR.X || !wrist.Visible ||
                        wrist.Y+30>elbow.Y || (left?wrist.X<375:wrist.X>265))
                        throw new InvalidDataException("COCO side / decoded coordinates "+name);
                }
            }
            var samples=new List<double>();
            process.Refresh();
            var cpu=process.TotalProcessorTime;
            var start=Stopwatch.GetTimestamp();
            for(int i=0;i<rounds;i++)
            foreach(var (_,frame) in frames)
            {
                long t=Stopwatch.GetTimestamp();
                proc.Infer(frame);
                samples.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
            }
            double wall=Stopwatch.GetElapsedTime(start).TotalSeconds;
            process.Refresh();
            double cores=(process.TotalProcessorTime-cpu).TotalSeconds/wall;
            samples.Sort();
            Console.WriteLine($"Unpaced single lane, {samples.Count} frames {samples.Count/wall:F2} FPS "+
                $"p50 {samples[samples.Count/2]:F1} ms p95 {samples[(int)(samples.Count*.95)]:F1} ms "+
                $"CPU {cores:F2} cores peak RSS {process.PeakWorkingSet64/1048576.0:F1} MiB");
        }
        finally { foreach(var f in frames) f.Image.Dispose(); }
    }
}
