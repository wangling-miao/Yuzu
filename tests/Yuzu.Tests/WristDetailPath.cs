using Yuzu.Core;

namespace Yuzu.Tests;

// Feed the same pixels as the packaged UI to all graphs, including 21-point
// hand refinement. Time is simulated. No model output is synthesized.
internal static class WristDetailPath
{
    internal static void Run(string folder)
    {
        var cfg=new Preferences { Mode=TrackingMode.Wrist, Face=Backend.CPU, Pose=Backend.CPU,
            Hand=Backend.CPU, FingerDevice=Backend.CPU, TongueDevice=Backend.CPU, Mirror=false };
        using var http=new HttpClient();
        var files=new ModelStore(folder,folder,http).Inspect(cfg.PoseModel);
        var available=DeviceAvailability.FromProbe(NativeProcessor.Probe());
        using var face=DevicePlan.Open(Pipeline.Face,cfg,files,available);
        using var pose=DevicePlan.Open(Pipeline.Pose,cfg,files,available);
        using var palms=DevicePlan.Open(Pipeline.Palm,cfg,files,available);
        if(palms.Status.Detail?.Ready!=true) throw new Exception("Missing 21-point stage");
        long now=0;
        var calibration=new Calibration(TrackingMode.Wrist);
        Neutral? zero=null;
        using(var idle=Synthetic.Draw())
        {
            var f=face.Infer(idle);
            var p=pose.Infer(idle);
            for(int i=0;i<Calibration.Needed;i++,now+=66)
                zero=calibration.Add(new(f,now,0,640,480),new(p,now,0,640,480),now);
        }
        cfg=cfg with { Zero=zero??throw new Exception("Wrist baseline failed") };
        Sample? head=null,body=null,hands=null;
        var motion=new LiveMotion(()=>(head,body,hands),()=>now);
        var targets=new List<WristTarget>();
        foreach(string phase in new[]{"side","up","middle","down","toward","chin","lift","cover"})
        {
            using var frame=Synthetic.CloseWrist(phase);
            var f=face.Infer(frame); var p=pose.Infer(frame); var h=palms.Infer(frame);
            LiveFrame live=default;
            for(int i=0;i<15;i++)
            {
                head=new(f,now,0,640,342);
                if(i%2==0) body=new(p,now,0,640,342);
                hands=new(h,now,0,640,342);
                live=motion.Read(cfg); now+=33;
                live=motion.Read(cfg); now+=33;
            }
            var t=live.Pose.Right.Target;
            Console.WriteLine($"wrist {phase}: coarse {h.WristL.X:F1},{h.WristL.Y:F1} detail {h.FirstHand.Score:F2} {h.FirstHand.Image[0].X:F1},{h.FirstHand.Image[0].Y:F1} anchor {f.Geometry.Chin.Y:F1}/{f.Geometry.FaceWidth:F1} target {t.Position.X:F3},{t.Position.Y:F3} depth {t.Forward:F2} cup {t.Cup:F2} weight {t.Weight:F2} other {live.Pose.Left.Target.Weight:F2}");
            targets.Add(t);
            if(t.Weight<.82f || live.Pose.Left.Target.Weight>.04f) throw new Exception("Wrong or missing hand "+phase);
        }
        float Y(int i)=>targets[i].Position.Y;
        if(Y(1)-Y(2)<.26f || Y(2)-Y(3)<.25f || Y(1)-Y(3)<.68f || targets[3].Position.X-targets[4].Position.X<.22f ||
            targets[5].Cup<.63f || targets[6].Cup>.24f || targets[7].Forward<.85f || Y(7)<.28f)
            throw new Exception("Close hand movement did not follow the wrist");
        Console.WriteLine("PASS seven graphs and calibrated high, middle, low, chin and cover with fingers enabled");
    }
}
