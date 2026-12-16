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

    public static void Run(string model,string cache,string split,string device)
    {
        int[] ids=split switch {
            "validation"=>[4,14], "test"=>[7,9,16],
            _=>throw new ArgumentException("Use validation or test")
        };
        var backend=device switch { "CPU"=>Backend.CPU,"NPU"=>Backend.NPU,
            _=>throw new ArgumentException("Use CPU or NPU") };
        using var engine=new NativeProcessor(Pipeline.Tongue,backend,model);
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
            if(person!=who || label!=previous || number-seq is <1 or >3) filter=new();
            time+=33L*Math.Clamp(number-seq,1,3);
            who=person;
            previous=label;
            seq=number;
            images.Position=start+(long)i*Bytes;
            images.ReadExactly(buf);
            using var frame=new VideoFrame(Side,Side,time);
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
            // The source contains no full faces. Simulate a stable upstream
            // registration so the two filters see exactly the same ROI result.
            var f=new Observation { Present=1,Confidence=1,Nose=new(40,22,1),Tongue=raw.Tongue };
            single.Add(label,Motion.Map(f,default,neutral,false).Tongue);
            filtered.Add(label,filter.At(time,new(f,time),null,neutral,false,TrackingMode.Face).Tongue);
        }
        Array.Clear(buf);
        var elapsed=Stopwatch.GetElapsedTime(wall);
        double cores=(proc.TotalProcessorTime-cpu).TotalSeconds/elapsed.TotalSeconds;
        single.Report("Single, score gate");
        filtered.Report("Sequenced, app smoothing");
        timings.Sort();
        Console.WriteLine($"ROI observations {timings.Count} median {timings[timings.Count/2]:F3} ms "+
            $"p95 {timings[timings.Count*95/100]:F3} ms, unpaced replay {timings.Count/elapsed.TotalSeconds:F1}/s "+
            $"process CPU {cores:F2} cores");
    }
}
