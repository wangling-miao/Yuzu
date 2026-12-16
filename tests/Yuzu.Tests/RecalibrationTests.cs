using Yuzu.Core;

namespace Yuzu.Tests;

internal static class RecalibrationTests
{
    static void Require(bool ok,string message)
    {
        if(!ok) throw new InvalidOperationException("recalibration: "+message);
    }
    static void Refuse(Action action)
    {
        try { action(); }
        catch(InvalidOperationException) { return; }
        throw new Exception("draft unexpectedly saved");
    }
    static void Take(Recalibration edit,long now,bool blink=false,bool arms=true)
    {
        edit.Start(now,blink);
        for(int i=-3;i<edit.Needed && edit.Busy;i++)
        {
            long time=now+i*50;
            var face=new Observation { Present=1,Confidence=.98f,Nose=new(350,150,1),Yaw=4,Pitch=-3,
                BlinkLeft=blink?.62f:.09f,BlinkRight=blink?.54f:.07f,Geometry=new(new(350,206,1),106,default,default) };
            var body=new Observation { Present=1,Confidence=.99f,Nose=new(350,150,1),
                ShoulderL=new(450,285,1),ShoulderR=new(250,285,1),
                ElbowL=arms?new(475,385,1):default,ElbowR=arms?new(223,385,1):default,
                WristL=arms?new(485,485,1):default,WristR=arms?new(212,485,1):default };
            edit.Observe(new(face,time),new(body,time),Math.Max(time,now));
            if(i<0) Require(edit.Count==0,"stale pre-start samples ignored");
        }
    }
    static void Drafts(string path)
    {
        foreach(var mode in Enum.GetValues<TrackingMode>())
        {
            var saved=new Preferences { Complete=true,CameraId="virtual",Mode=mode,AvatarPath="external.glb",
                Face=Backend.NPU,Pose=Backend.Auto,Hand=Backend.CPU,PoseModel=PoseVariant.Small,
                Zero=new(ClosedL:.49f,ClosedR:.47f),StartTracking=true };
            saved.Save(path);
            var before=File.ReadAllBytes(path);
            var edit=new Recalibration(saved);
            Refuse(()=>edit.Commit(saved,p=>p.Save(path)));
            if(mode==TrackingMode.Full)
            {
                Take(edit,0,arms:false);
                edit.Observe(null,null,12001);
                Require(!edit.Ready && edit.Hint.Contains("双肘"),"missing arms never pass");
            }
            Take(edit,13000,arms:mode==TrackingMode.Full);
            Require(edit.Ready && edit.Draft is {Yaw:4,ClosedL:.49f,ClosedR:.47f} &&
                edit.Draft.ElbowsCalibrated==(mode==TrackingMode.Full),"pose draft and optional blink retention");
            if(mode.UsesPalm())
                Require(edit.Draft is {ShouldersCalibrated:true,FaceScale:>.52f and <.54f},"near reference");
            edit.Start(14000,true);
            Refuse(()=>edit.Commit(saved,p=>p.Save(path)));
            edit.Observe(null,null,20500);
            Require(edit.Ready && edit.Draft!.ClosedL==.49f,"closed eye timeout keeps valid draft");
            Take(edit,22000,true);
            Require(edit.Ready && edit.Draft!.ClosedL==.62f,"closed eye range");
            Refuse(()=>edit.Commit(saved with { CameraId="changed" },p=>p.Save(path)));
            Refuse(()=>edit.Commit(saved with { Zero=new() },p=>p.Save(path)));
            try { edit.Commit(saved,_=>throw new IOException("simulated disk failure")); }
            catch(IOException) {}
            Require(before.AsSpan().SequenceEqual(File.ReadAllBytes(path)) && edit.Ready,
                "cancel, camera change, timeout and disk failure preserve settings");
            var moved=saved with {Left=66,AvatarPath="next.glb",Pose=Backend.AMD};
            edit.Commit(moved,p=>p.Save(path));
            Require(Preferences.Load(path)==(moved with {Zero=edit.Draft!}),"only neutral committed");
            Refuse(()=>edit.Commit(moved,p=>p.Save(path)));
            if(mode==TrackingMode.Face)
            {
                var onlyEyes=new Recalibration(saved);
                Take(onlyEyes,0,true);
                Require(onlyEyes.Draft==saved.Zero with {ClosedL=.62f,ClosedR=.54f},"eyes only");
            }
        }
    }

    public static async Task Run()
    {
        string dir=Directory.CreateTempSubdirectory("yuzu-recal-").FullName;
        try { Drafts(Path.Combine(dir,"profile.json")); }
        finally { Directory.Delete(dir,true); }
        foreach(bool running in new[]{false,true})
        {
            var fake=new FakeCamera();
            var session=new CaptureSession(fake);
            int starts=0;
            async Task<CaptureSession> Open(CancellationToken token)
            {
                starts++;
                await session.OpenAsync("virtual",token);
                fake.Send(Environment.TickCount64);
                return session;
            }
            if(running) await Open(default);
            var preview=new CalibrationPreview(running?session:null,Open,s=>s.DisposeAsync().AsTask());
            await preview.DisposeAsync();
            Require(starts==(running?1:0) && fake.Released==0,"no camera on opening or cancelling window");
            preview=new(running?session:null,Open,s=>s.DisposeAsync().AsTask());
            await preview.OpenAsync(default);
            await preview.OpenAsync(default);
            fake.Send(Environment.TickCount64);
            using(var frame=session.TakePreview()) Require(starts==1 && frame!=null,"borrow existing camera once");
            fake.Send(Environment.TickCount64);
            await preview.DisposeAsync();
            if(running) fake.Send(Environment.TickCount64);
            Require(fake.Released==(running?0:1) && session.TakePreview()==null,"preview cleared and paused restored");
            await session.DisposeAsync();
            Require(fake.Released==1,"camera released exactly once");
        }
        var cancelled=new FakeCamera();
        using var source=new CancellationTokenSource();
        await using var interrupted=new CalibrationPreview(null,async token=>{
            var s=new CaptureSession(cancelled);
            await s.OpenAsync("virtual",token);
            source.Cancel();
            return s;
        },s=>s.DisposeAsync().AsTask());
        try { await interrupted.OpenAsync(source.Token); }
        catch(OperationCanceledException) {}
        Require(cancelled.Released==1 && interrupted.Active==null,"cancel during startup releases owned camera");
        Console.WriteLine("PASS recalibration: face, eyes, near, full, partial and timeout, atomic merge, active/paused preview and cancellation");
    }
}
