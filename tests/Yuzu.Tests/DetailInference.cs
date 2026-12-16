using System.Diagnostics;
using System.Numerics;
using Yuzu.Core;

namespace Yuzu.Tests;

internal static class DetailInference
{
    static void Check(bool ok,string text)
    {
        if(!ok) throw new InvalidOperationException(text);
    }
    static Installed Files(string dir,Preferences prefs)
    {
        using var http=new HttpClient();
        var files=new ModelStore(dir,dir,http).Inspect(prefs.PoseModel);
        Check(files.ReadyFor(prefs),"missing verified weights");
        foreach(var group in Enum.GetValues<Pipeline>())
        {
            var path=files.OnnxPath(group);
            Check(group==Pipeline.Face?Directory.Exists(path):File.Exists(path),"missing ONNX graph");
        }
        return files;
    }
    static void Print(in HandInput h)
    {
        if(h.Score==0) { Console.Write(" missing");return; }
        bool left=h.SubjectLeft>=.5;
        var pose=HandMotion.Decode(h,left);
        Console.Write($" score={h.Score:F3} pLeft={h.SubjectLeft:F3} weight={pose.Weight:F2} "+
            $"normalZ={pose.Normal.Z:F2} pinch={pose.Pinch:F2} "+
            $"curl={pose.Thumb.Middle:F1}/{pose.Index.Middle:F1}/{pose.Middle.Middle:F1}/{pose.Ring.Middle:F1}/{pose.Little.Middle:F1}");
    }

    // Optional private evaluation. One authorized, public static image at a
    // time, supplied via a pipe. Only aggregate gesture scores are printed.
    public static void ReadStatic(string dir,int width,int height,bool hands)
    {
        var p=new Preferences { Mode=TrackingMode.Wrist };
        using var lane=DevicePlan.Open(hands?Pipeline.Palm:Pipeline.Face,p,Files(dir,p),new(false,false));
        using var frame=new VideoFrame(width,height,0);
        using var input=Console.OpenStandardInput();
        input.ReadExactly(frame.Bytes.AsSpan(0,frame.ByteCount));
        var result=lane.Infer(frame);
        Console.Write($"CPU detections {result.Metrics.DetailCount}");
        if(hands)
        {
            Print(result.FirstHand);
            Print(result.SecondHand);
        }
        else Console.Write($" face={result.Confidence:F3} tongue P={result.Tongue.Score:F3} "+
            $"extension={result.Tongue.Extension:F3} x={result.Tongue.Horizontal:F3} up={result.Tongue.Vertical:F3}");
        Console.WriteLine();
    }

    static void Measure(IProcessor processor,VideoFrame[] frames,string label,int repeat)
    {
        var times=new List<double>();
        var extra=new List<float>();
        int rois=0;
        using var process=Process.GetCurrentProcess();
        var cpu=process.TotalProcessorTime;
        long start=Stopwatch.GetTimestamp();
        for(int i=0;i<repeat;i++)
        foreach(var image in frames)
        {
            long b=Stopwatch.GetTimestamp();
            var o=processor.Infer(image);
            times.Add(Stopwatch.GetElapsedTime(b).TotalMilliseconds);
            if(o.Metrics.DetailCount>0)
            {
                extra.Add(o.Metrics.DetailMilliseconds);
                rois+=(int)o.Metrics.DetailCount;
            }
        }
        double sec=Stopwatch.GetElapsedTime(start).TotalSeconds;
        process.Refresh();
        times.Sort();extra.Sort();
        Console.WriteLine($"{label} {times.Count} exposures unpaced {times.Count/sec:F1} FPS "+
            $"p50/p95 {times[times.Count/2]:F2}/{times[(int)(.95*times.Count)]:F2} ms "+
            $"child inferences {rois} p50 total {(extra.Count==0?0:extra[extra.Count/2]):F2} ms "+
            $"CPU {(process.TotalProcessorTime-cpu).TotalSeconds/sec:F2} cores");
    }

    public static void Run(string dir,Backend device=Backend.Auto,int repeat=2)
    {
        var p=new Preferences { Mode=TrackingMode.Wrist,Face=device,Pose=device,Hand=device,TongueDevice=device };
        var files=Files(dir,p);
        var found=DeviceAvailability.FromProbe(NativeProcessor.Probe());
        using var f=DevicePlan.Open(Pipeline.Face,p,files,found);
        using var b=DevicePlan.Open(Pipeline.Pose,p,files,found);
        using var h=DevicePlan.Open(Pipeline.Palm,p,files,found);
        Console.WriteLine($"Requested {device}, executing {f.Status.Describe(Pipeline.Face)}, pose {b.Actual}, {h.Status.Describe(Pipeline.Palm)}");
        Check(f.Status.Detail?.Ready==true && h.Status.Detail?.Ready==true,"child graph not compiled");
        using var rest=Synthetic.Draw();
        using var teeth=Synthetic.Draw(jaw:.85f);
        using var raised=Synthetic.Draw(lift:1,leftBlink:1);
        using var one=Synthetic.Draw(height:342,nearHands:1,foreground:true);
        using var two=Synthetic.Draw(height:342,nearHands:3,foreground:true);
        using var bent=Synthetic.Draw(height:342,nearHands:1,foreground:true,curl:.68f);
        using var empty=new VideoFrame(320,240,0);
        empty.Bytes.AsSpan(0,empty.ByteCount).Fill(105);
        using var extended=Synthetic.Draw(jaw:.44f,tongue:1,tongueUp:-1);
        var a=f.Infer(rest);var o=f.Infer(teeth);var full=f.Infer(extended);
        Console.WriteLine($"Generated rest/open/extended P={a.Tongue.Score:F3}/{o.Tongue.Score:F3}/{full.Tongue.Score:F3} "+
            $"passes {a.Metrics.DetailCount}/{o.Metrics.DetailCount}/{full.Metrics.DetailCount}");
        // A confident first observation is always checked horizontally
        // reflected, including uncertain open mouths. This is still one
        // camera exposure. A single pass cannot assert high confidence.
        static bool MouthObserved(Observation sample)=>sample.Seen &&
            (sample.Metrics.DetailCount==2 || sample.Metrics.DetailCount==1 && sample.Tongue.Score<.55f);
        Check(MouthObserved(a) && MouthObserved(o) && o.Jaw>a.Jaw+.16f,"same-face tongue crop and expressions");
        Check(full.Seen && full.Metrics.DetailCount==2 && full.Tongue.Score>=.94f &&
            full.Tongue.Vertical<-.4f,"extended tip must be verified on both views");
        Check(a.Tongue.Score<.94f && o.Tongue.Score<.94f,"plain open mistaken for tongue");
        Check(f.Infer(empty).Metrics.DetailCount==0 && h.Infer(empty).Metrics.DetailCount==0,"no ROI on absence");
        var raisedBody=b.Infer(raised);
        Check(raisedBody.Seen && raisedBody.WristL.Visible,"pose path");
        int valid=0;
        foreach(var frame in new[]{one,two,bent})
        {
            var hand=h.Infer(frame);
            Console.Write($"Synthetic hand ROIs {hand.Metrics.DetailCount}");
            foreach(var raw in new[]{hand.FirstHand,hand.SecondHand})
            {
                Print(raw);
                if(raw.Score>.52f)
                {
                    Check(float.IsFinite(raw.Image[20].Length()+raw.World[20].Length()) &&
                        Vector3.Distance(raw.World[0],raw.World[9])>.015f,"bad world hand output");
                    valid++;
                }
            }
            Console.WriteLine();
            Check(hand.Metrics.DetailCount>0 && hand.Metrics.DetailCount<=2,"actual hand ROI inference");
        }
        Console.WriteLine($"Generated hands: {valid} accepted candidates (rejected crops remain neutral)");
        Measure(f,[rest,teeth,raised],"Face+tongue",repeat);
        Measure(h,[one,two,bent],"Palm+fingers",repeat);
        Measure(b,[rest,raised],"Body",repeat);
        Console.WriteLine("PASS seven real networks, same-frame subgraphs, confidence gating, idle and missing person");
    }
}
