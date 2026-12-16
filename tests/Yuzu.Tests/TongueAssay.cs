using System.Diagnostics;
using System.Text;
using Yuzu.Core;

namespace Yuzu.Tests;

// Deliberately separate from the normal suite. Local CC0 RGB crops only.
// No per-image result, participant identifier or pixel is written to a log.
internal static class TongueAssay
{
    const int Rows=30231, Side=80, Bytes=Side*Side*3;
    static FileStream Open(string folder,string name,string type,string shape,int row)
    {
        var stream=File.OpenRead(Path.Combine(folder,name+".npy"));
        try
        {
            Span<byte> header=stackalloc byte[10];
            stream.ReadExactly(header);
            if(!header[..8].SequenceEqual(new byte[]{147,78,85,77,80,89,1,0}))
                throw new InvalidDataException("Expected NumPy v1 output of dataset.py");
            var meta=new byte[header[8]+256*header[9]];
            stream.ReadExactly(meta);
            string text=Encoding.ASCII.GetString(meta);
            if(!text.Contains("'shape': "+shape,StringComparison.Ordinal) ||
                !text.Contains("'descr': '"+type+"'",StringComparison.Ordinal) ||
                !text.Contains("'fortran_order': False",StringComparison.Ordinal) ||
                stream.Length-stream.Position!=Rows*row)
                throw new InvalidDataException("Invalid CC0 cache array");
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    // Seven coarse source states. No metric depth or continuous ground truth.
    // Sides in this specific data source refer to the original image.
    static int Direction(TonguePose t)
    {
        if(t.Out<.1f) return -1;
        float x=t.Horizontal,y=t.Vertical;
        if(Math.Max(Math.Abs(x),Math.Abs(y))<.32f*t.Out) return 2;
        return Math.Abs(x)>Math.Abs(y)?(x>0?4:3):(y>0?5:6);
    }

    sealed class Scores
    {
        public int[] Counts=new int[7],Visible=new int[7],Correct=new int[7];
        public void Add(int label,TonguePose t)
        {
            int direction=Direction(t);
            Counts[label]++;
            if(direction>=0) Visible[label]++;
            if(direction==label) Correct[label]++;
        }
        public void Report(string name)
        {
            Console.WriteLine(name+"  class: visible / total (direction matched)");
            string[] labels=["closed","open","centre","image-left","image-right","up","down"];
            for(int i=0;i<labels.Length;i++)
                Console.WriteLine($"  {labels[i]}: {Visible[i]}/{Counts[i]} ({Correct[i]})");
            int negatives=Counts[0]+Counts[1],positives=Counts.Sum()-negatives;
            int falseHits=Visible[0]+Visible[1],trueHits=Visible.Sum()-falseHits;
            Console.WriteLine($"  recall {trueHits}/{positives}  false positives {falseHits}/{negatives}  "+
                $"direction {Correct.Sum()}/{trueHits} detected or {Correct.Sum()}/{positives} all");
        }
    }

    // Optional acquisition stress on the same public crops. An 80px ROI
    // cannot stand in for a complete face detector. Keep synthetic corruption
    // distinct from the unmodified split and never write any processed frame.
    public static void Stress(string model,string cache,string split,string device)
    {
        int[] ids=split switch {
            "validation"=>[4,14], "test"=>[7,9,16],_=>throw new ArgumentException("Use validation or test")
        };
        if(!Enum.TryParse<Backend>(device,out var key) || key is not (Backend.CPU or Backend.NPU))
            throw new ArgumentException("CPU or NPU");
        using var engine=new NativeProcessor(Pipeline.Tongue,key,model);
        using var labels=new BinaryReader(Open(cache,"groups","<i4","(30231, 3)",12));
        using var images=Open(cache,"rgb","|u1","(30231, 80, 80, 3)",Bytes);
        long start=images.Position;
        var rgb=new byte[Bytes];
        string[] names=["original","flip","dim42","blur","mask","black"];
        var scores=names.Select(_=>new Scores()).ToArray();
        var filters=names.Select(_=>new Smoother()).ToArray();
        var previous=new TonguePose[names.Length];
        List<float> step=[],motion=[],horizontal=[],vertical=[],extension=[];
        int flipMatch=0,flipUnion=0,unreliable=0;
        long time=0;
        int who=-1,state=-1,index=-1;
        var zero=new Neutral();
        for(int i=0;i<Rows;i++)
        {
            int person=labels.ReadInt32(),label=labels.ReadInt32(),number=labels.ReadInt32();
            if(!ids.Contains(person)) continue;
            bool continuous=person==who && state==label && number-index is >=1 and <=3;
            if(!continuous) filters=names.Select(_=>new Smoother()).ToArray();
            time+=33L*Math.Clamp(number-index,1,3);
            who=person;state=label;index=number;
            images.Position=start+(long)i*Bytes;
            images.ReadExactly(rgb);
            using var frame=new VideoFrame(Side,Side,time);
            var b=frame.Bytes;
            for(int variant=0;variant<names.Length;variant++)
            {
                for(int y=0;y<Side;y++)
                for(int x=0;x<Side;x++)
                {
                    int to=4*(y*Side+x);
                    int from=3*(y*Side+(variant==1?Side-1-x:x));
                    for(int c=0;c<3;++c)
                    {
                        int p=from+2-c;
                        byte v=rgb[p];
                        if(variant==2) v=(byte)(v*.42f);
                        else if(variant==3 && x>=2 && x<Side-2)
                            v=(byte)((rgb[p-6]+rgb[p-3]+v+rgb[p+3]+rgb[p+6])/5);
                        else if(variant==4 && x is >=11 and <=68 && y is >=14 and <=69)
                            v=(byte)(c==0?78:c==1?92:188);
                        else if(variant==5) v=(byte)(v*.035f);
                        b[to+c]=v;
                    }
                    b[to+3]=255;
                }
                var raw=engine.Infer(frame).Tongue;
                var input=new Observation { Present=1,Confidence=1,Nose=new(40,22,1),Tongue=raw };
                var pose=filters[variant].At(time,new(input,time),null,zero,false,TrackingMode.Face).Tongue;
                scores[variant].Add(variant==1 && label is 3 or 4 ? 7-label:label,pose);
                if(variant==0 && continuous && pose.Out>=.1f && previous[0].Out>=.1f)
                {
                    step.Add(Math.Abs(pose.Out-previous[0].Out));
                    motion.Add(float.Hypot(pose.Horizontal-previous[0].Horizontal,pose.Vertical-previous[0].Vertical));
                }
                if(variant==1)
                {
                    var orig=previous[0];
                    if(orig.Out>=.1f || pose.Out>=.1f) flipUnion++;
                    if(orig.Out>=.1f && pose.Out>=.1f)
                    {
                        horizontal.Add(Math.Abs(orig.Horizontal+pose.Horizontal));
                        vertical.Add(Math.Abs(orig.Vertical-pose.Vertical));
                        extension.Add(Math.Abs(orig.Out-pose.Out));
                        flipMatch++;
                    }
                }
                if(variant==5 && (pose.Out!=0 || raw.Score!=0)) unreliable++;
                previous[variant]=pose;
            }
        }
        Array.Clear(rgb);
        Console.WriteLine($"{split} {engine.Actual}, registrations replayed at 33ms, stress transformations applied independently");
        for(int i=0;i<names.Length;i++)
        {
            var s=scores[i];
            Console.WriteLine($"{names[i]} positive emitted {s.Visible.Skip(2).Sum()}/{s.Counts.Skip(2).Sum()} "+
                $"direction {s.Correct.Sum()} closed/open false {s.Visible[0]}/{s.Counts[0]} + {s.Visible[1]}/{s.Counts[1]}");
        }
        static string Stats(List<float> values)
        {
            if(values.Count==0) return "none";
            values.Sort();
            return $"{values[values.Count/2]:F3}/{values[values.Count*95/100]:F3}";
        }
        Console.WriteLine($"p50/p95 adjacent extension {Stats(step)} tip displacement {Stats(motion)} count {step.Count}, flipped intersection {flipMatch}/{flipUnion}, "+
            $"absolute residual x {Stats(horizontal)} y {Stats(vertical)} length {Stats(extension)}");
        if(unreliable!=0 || step.Count==0) throw new InvalidOperationException("exposure guard or static input");
    }

    // Offline context stress, never part of camera capture or CI. Composite
    // each licensed crop on exactly the same neutral procedural face. Keep
    // the mouth RGB unmodified inside the feathered boundary. There is no
    // ground truth for registration, head pose or aperture in these frames.
    static void Composite(VideoFrame source,VideoFrame result,byte[] rgb,bool matchLighting)
    {
        source.Bytes.AsSpan(0,source.ByteCount).CopyTo(result.Bytes);
        if(matchLighting)
        {
            // Approximate illumination using a robust intensity estimate on
            // both cheeks. Adjust the procedural background, never the donor.
            Span<byte> patch=stackalloc byte[288];
            int count=0;
            for(int y=23;y<35;y++)
                for(int x=7;x<19;x++)
                    for(int sideIndex=0;sideIndex<2;sideIndex++)
                    {
                        int k=3*(y*Side+(sideIndex==0?x:Side-1-x));
                        patch[count++]=(byte)((77*rgb[k]+150*rgb[k+1]+29*rgb[k+2])>>8);
                    }
            patch.Sort();
            float gain=Math.Clamp(patch[count/2]/174f,.12f,1.15f);
            Span<byte> lut=stackalloc byte[256];
            for(int i=0;i<lut.Length;i++) lut[i]=(byte)Math.Min(255,Math.Round(i*gain));
            var pixels=result.Bytes;
            for(int i=0;i<result.ByteCount;i+=4)
            {
                pixels[i]=lut[pixels[i]];
                pixels[i+1]=lut[pixels[i+1]];
                pixels[i+2]=lut[pixels[i+2]];
            }
        }
        const int side=112;
        for(int y=0;y<side;y++)
            for(int x=0;x<side;x++)
            {
                float tx=(x+.5f)*Side/side-.5f,ty=(y+.5f)*Side/side-.5f;
                tx=Math.Clamp(tx,0,Side-1);
                ty=Math.Clamp(ty,0,Side-1);
                int u=Math.Min((int)tx,Side-2),v=Math.Min((int)ty,Side-2);
                float dx=tx-u,dy=ty-v;
                float a=(x-55.5f)/56,b=(y-56f)/(y<56?28:49);
                float weight=Math.Clamp((1-float.Hypot(a,b))/.24f,0f,1f);
                if(weight<=0) continue;
                int at=4*(320+x-56)+(194+y-56)*result.Stride;
                for(int k=0;k<3;k++)
                {
                    int p=3*(v*Side+u)+2-k,q=p+3*Side;
                    float r1=float.Lerp(rgb[p],rgb[p+3],dx);
                    float r2=float.Lerp(rgb[q],rgb[q+3],dx);
                    result.Bytes[at+k]=(byte)Math.Round(float.Lerp(result.Bytes[at+k],float.Lerp(r1,r2,dy),weight));
                }
            }
    }

    public static void Run(string model,string cache,string split,string device,string? faceModels=null,bool matchLighting=false)
    {
        int[] ids=split switch {
            "validation"=>[4,14], "test"=>[7,9,16],
            _=>throw new ArgumentException("Use validation or test")
        };
        var backend=device switch { "CPU"=>Backend.CPU,"NPU"=>Backend.NPU,
            _=>throw new ArgumentException("Use CPU or NPU") };
        var options=new Preferences { Mode=TrackingMode.Face,Face=backend,TongueDevice=backend };
        using IProcessor engine=faceModels==null?new NativeProcessor(Pipeline.Tongue,backend,model):
            DevicePlan.Open(Pipeline.Face,options,new(faceModels,null,TongueFile:model),
                DeviceAvailability.FromProbe(NativeProcessor.Probe()));
        using var background=faceModels==null?null:Synthetic.Draw(height:342);
        int seen=0,crops=0;
        if(background!=null) Console.WriteLine($"Synthetic head + CC0 mouth composite. Matched light {matchLighting}. No camera.");
        using var labels=new BinaryReader(Open(cache,"groups","<i4","(30231, 3)",12));
        using var images=Open(cache,"rgb","|u1","(30231, 80, 80, 3)",Bytes);
        var buf=new byte[Bytes];
        long start=images.Position;
        long time=0;
        int who=-1,previous=-1,seq=-1;
        Smoother filter=new();
        var neutral=new Neutral();
        var single=new Scores();
        var filtered=new Scores();
        // Report clusters as well as frame counts. Adjacent frames in a
        // single recording are correlated. Do not infer the number of
        // independent user mistakes from the number of positive frames.
        int runs=0,longest=0,streak=0;
        var durations=new List<int>();
        void EndRun()
        {
            if(streak==0) return;
            runs++;
            longest=Math.Max(longest,streak);
            durations.Add(streak);
            streak=0;
        }
        var timings=new List<double>();
        var proc=Process.GetCurrentProcess();
        long wall=Stopwatch.GetTimestamp();
        var cpu=proc.TotalProcessorTime;
        Console.WriteLine($"Tongue {split}, requested {device}, executed {engine.Actual}, replay 33 ms");
        for(int i=0;i<Rows;i++)
        {
            int person=labels.ReadInt32(),label=labels.ReadInt32(),number=labels.ReadInt32();
            if(!ids.Contains(person)) continue;
            if(label<0 || label>=7 || number<0) throw new InvalidDataException("Unexpected state");
            if(person!=who || label!=previous || number-seq is <1 or >3)
            {
                EndRun();
                filter=new();
            }
            time+=33L*Math.Clamp(number-seq,1,3);
            who=person;
            previous=label;
            seq=number;
            images.Position=start+(long)i*Bytes;
            images.ReadExactly(buf);
            using var frame=background==null?new VideoFrame(Side,Side,time):
                new VideoFrame(background.Width,background.Height,time);
            if(background!=null) Composite(background,frame,buf,matchLighting);
            else
                for(int offset=0;offset<Side*Side;offset++)
                {
                    frame.Bytes[4*offset]=buf[3*offset+2];
                    frame.Bytes[4*offset+1]=buf[3*offset+1];
                    frame.Bytes[4*offset+2]=buf[3*offset];
                    frame.Bytes[4*offset+3]=255;
                }
            long begin=Stopwatch.GetTimestamp();
            var raw=engine.Infer(frame);
            timings.Add(Stopwatch.GetElapsedTime(begin).TotalMilliseconds);
            if(raw.Seen) seen++;
            if(raw.Metrics.DetailCount>0) crops++;
            // Bypass the face detector only for isolated, pre-aligned ROIs.
            var f=background!=null?raw:new Observation { Present=1,Confidence=1,Nose=new(40,22,1),Tongue=raw.Tongue };
            single.Add(label,Motion.Map(f,default,neutral,false).Tongue);
            var t=filter.At(time,new(f,time),null,neutral,false,TrackingMode.Face).Tongue;
            filtered.Add(label,t);
            if(label<=1 && t.Out>=.1f) streak++;
            else EndRun();
        }
        Array.Clear(buf);
        var elapsed=Stopwatch.GetElapsedTime(wall);
        double cores=(proc.TotalProcessorTime-cpu).TotalSeconds/elapsed.TotalSeconds;
        single.Report("Single, score gate");
        filtered.Report("Sequenced, app smoothing");
        EndRun();
        durations.Sort();
        int median=runs==0?0:durations[runs/2];
        Console.WriteLine($"False activation runs {runs}, median/longest {median}/{longest} frames");
        timings.Sort();
        if(background!=null) Console.WriteLine($"Composite face {seen}/{timings.Count}, mouth processed {crops}");
        string kind=background==null?"ROI":"Composite";
        Console.WriteLine($"{kind} observations {timings.Count} median {timings[timings.Count/2]:F3} ms "+
            $"p95 {timings[timings.Count*95/100]:F3} ms, unpaced replay {timings.Count/elapsed.TotalSeconds:F1}/s "+
            $"process CPU {cores:F2} cores");
    }
}
