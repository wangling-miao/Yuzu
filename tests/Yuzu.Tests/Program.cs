using Yuzu.Core;
using Yuzu.Tests;
using System.Numerics;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;

static void Require(bool ok,string message)
{
    if(!ok) throw new InvalidOperationException(message);
}

static Observation Face() => new() {
    Present=1,Confidence=.97f,Nose=new(320,152,1),Yaw=17,Pitch=5,Roll=9,BlinkLeft=.94f };
static Observation Pose() => new() {
    Present=1,Confidence=.93f,Nose=new(321,153,1),
    ShoulderL=new(420,285,1),ShoulderR=new(220,285,1),
    ElbowL=new(530,285,1),ElbowR=new(199,384,1),
    WristL=new(530,177,1),WristR=new(189,484,1) };
static void CheckMotion()
{
    var zero=new Neutral();
    var f=Face(); var p=Pose();
    var a=Motion.Map(f,p,zero,false); var b=Motion.Map(f,p,zero,true);
    Require(a.RightEye==1 && a.LeftEye==0 && a.Right.Upper==90 && Math.Abs(a.Right.Lower)==180,"anatomical side");
    Require(a.Reflect()==b && b.LeftEye==1 && b.RightEye==0 && b.Yaw==-17 && b.Pitch==5 && b.Roll==-9,"one reflection");
    var bad=p; bad.WristL=new(10,20,.01f);
    var one=Motion.Map(f,bad,zero,false);
    Require(one.Right.Upper==90 && one.Right.Lower<90,"unreliable wrist");
    bad.ElbowL=default;
    Require(Motion.Map(f,bad,zero,false).Right.Upper==12,"missing elbow");
    bad.Nose=new(70,180,1);
    Require(Motion.Map(f,bad,zero,false).Right==Arm.Rest(1),"different people");
    p.ShoulderL=new(420,237,1);
    p.ShoulderR=new(220,280,1);
    var isolated=Motion.Map(f,p,zero,false);
    Require(isolated.Right.Lift>.2f && isolated.Left.Lift==0,"left shoulder and measurement noise");
    Require(Motion.Map(f,p,zero,true).Left.Lift==isolated.Right.Lift,"shoulder mirror");
    var previousLift=0f;
    for(int i=0;i<=200;i++)
    {
        var pose=Pose();
        pose.ShoulderL=new(420,285-i*.1f,1);
        float value=Motion.Map(f,pose,zero,false).Right.Lift;
        Require(value>=previousLift && value-previousLift<.003f,"smooth shoulder onset");
        previousLift=value;
    }
    var sm=new Smoother();
    var prior=sm.At(5,new(f,5),new(p,5),zero,true);
    Require(prior.LeftEye>.3f,"blink onset");
    for(long t=20;t<=1950;t+=16) prior=sm.At(t,new(f,5),new(p,5),zero,true);
    Require(Math.Abs(prior.Yaw)<.01 && prior.LeftEye<.01 && Math.Abs(prior.Left.Upper+12)<.01,"stale input neutral");
    var calibration=new Calibration();
    f.BlinkLeft=0;
    Require(calibration.Add(null,null,0)==null,"calibration without data");
    Neutral? result=null;
    for(int i=0;i<10;i++)
    {
        long t=i*80;
        var neutralPose=Pose(); neutralPose.ElbowL=new(441,384,1);
        result=calibration.Add(new(f,t),new(neutralPose,t),t);
        Require(calibration.Add(new(f,t),new(neutralPose,t),t)==null,"duplicate frame rejected");
    }
    Require(result is { Valid:true,ElbowsCalibrated:true } && result.Yaw==17,"calibrate from samples");
    // Pose results lag face by 320 ms. Rejecting only the two most recent
    // timestamps would make calibration impossible on this machine.
    var relaxed=Pose(); relaxed.ElbowL=new(441,384,1);
    var slow=new Calibration();
    Neutral? paired=null;
    for (long time=0;time<4800 && paired==null;time+=40)
    {
        long stamp=(time/360)*360;
        paired=slow.Add(new(f,time+320,30),new(relaxed,stamp,340),time+360);
    }
    Require(paired is {Valid:true},"pair delayed pose with the matching earlier face");
    // Inference completion gaps can temporarily leave the slow lane stale.
    // The next result must pair with a frame seen during that gap. Test both
    // directions, including rates well below the normal 15/30 fps targets.
    foreach(int period in new[]{360,380,460,600})
    foreach(bool slowBody in new[]{true,false})
    {
        var lag=new Calibration();
        Neutral? settled=null;
        for(long now=0;now<=period*10 && settled==null;now+=20)
        {
            long delayed=(now/period-1)*period;
            Sample? Lane(Observation data,bool heavy)
            {
                long stamp=heavy?delayed:now-20;
                return stamp<0?null:new(data,stamp,heavy?period-20:18);
            }
            settled=lag.Add(Lane(f,!slowBody),Lane(relaxed,slowBody),now);
            Require(lag.Count<=now/period,"one exposure counted more than once");
        }
        Require(settled is {Valid:true,ElbowsCalibrated:true} && lag.Count==Calibration.Needed,
            $"delayed calibration period={period} slowBody={slowBody}");
    }
    var stopped=new Calibration();
    for (long now=0;now<=3000;now+=20)
        Require(stopped.Add(new(f,now),new(relaxed,0,480),now)==null,"frozen pose cannot complete");
    Require(stopped.Count==1,"frozen exposure counted once");
    stopped.Add(new(f,3100),new(relaxed,3100),3100);
    Require(stopped.Count==1,"long interruption restarts the sample batch");
    var scene=new Calibration();
    scene.Add(new(f,0),null,0);
    scene.Add(new(default,100),null,100);
    scene.Add(new(f,400),new(relaxed,0,400),400);
    Require(scene.Count==0,"do not pair through an observed empty scene");
    var expired=new Calibration();
    expired.Add(new(f,0),null,0);
    expired.Add(new(f,940),new(relaxed,160,520),940);
    Require(expired.Count==0,"evict history older than 900 ms despite close timestamps");
    Console.WriteLine("PASS staggered 360..600 ms face or pose, freeze, empty scene, history cutoff");
    var frozen=new Sample(f,100,10000);
    Require(!frozen.Current(1100,350),"never revive stale results");
    Require(DemoMotion.At(-1)==Rig.Neutral && DemoMotion.At(DemoMotion.Duration)==Rig.Neutral,"demo neutral endpoints");
    Require(DemoMotion.At(1.32f).Right.Upper>80 && DemoMotion.At(1.32f).RightEye>.9 &&
            DemoMotion.At(4.6f).Lips.Funnel>.7 && DemoMotion.At(5.4f).Lips.Pucker>.7 &&
            DemoMotion.At(6.2f).Lips.Stretch>.5 && DemoMotion.At(6.9f).Lips.Close>.6,"demo sequence");
    Console.WriteLine("PASS mirrored mapping, angle limits, occlusion, wrong person rejection, calibration, stale input");
}

static void CheckAvatar(string file,bool skin)
{
    var model=Glb.Load(file);
    Require(model.IndependentBlink && model.HasSmile && model.Parts.Any(p=>(p.Skin!=null)==skin),"asset channels");
    if(skin)
    {
        var panel=model.Parts.Single(p=>p.Surface.Colors!=null).Surface;
        Require(panel.Unlit && panel.Image is { Length:>0 } && panel.UV!=null,"unlit textured test panel");
        var tex=new Vector4(.5f,.8f,.7f,1);
        var vertex=panel.Colors![0];
        var actual=panel.Color(tex,vertex);
        Require(Vector4.Distance(actual,panel.Tint*tex*vertex)<1e-6,"linear RGB product");
        Require(panel.Color(tex with {W=.1f},vertex).W==0,"alpha mask");
    }
    var parts=new[]{
        model.Parts.First(p=>p.Shapes.Any(s=>s.Channel==Expression.LeftBlink)),
        model.Parts.First(p=>p.Shapes.Any(s=>s.Channel==Expression.RightBlink)),
        model.Parts.First(p=>p.Shapes.Any(s=>s.Channel==Expression.Jaw)) };
    static float Height(Vector3[] points)=>points.Max(p=>p.Y)-points.Min(p=>p.Y);
    model.Apply(Rig.Neutral);
    var initial=parts.Select(p=>Height(model.Vertices(p))).ToArray();
    var left=model.JointPosition("leftHand"); var right=model.JointPosition("rightHand");
    foreach(bool mirror in new[]{false,true})
    {
        var f=Face(); f.Yaw=f.Pitch=f.Roll=0; f.Jaw=.7f;
        var rig=Motion.Map(f,Pose(),new(),mirror);
        model.Apply(rig);
        var current=parts.Select(p=>Height(model.Vertices(p))).ToArray();
        int closed=mirror?1:0;
        Require(current[closed]<initial[closed]*.1 && Math.Abs(current[1-closed]-initial[1-closed])<.001,"unilateral blink");
        Require(current[2]>initial[2]*3,"jaw morph");
        var dl=Vector3.Distance(left,model.JointPosition("leftHand"));
        var dr=Vector3.Distance(right,model.JointPosition("rightHand"));
        Require((mirror?dr:dl)>1 && (mirror?dl:dr)<.04,$"one elbow flexed, opposite hand neutral {dl} / {dr}");
        Console.WriteLine($"PASS {model.Title} {(skin?"skinned":"rigid")} mirror={mirror} blink={(mirror?"right":"left")} hand displacement L={dl:F3} R={dr:F3}");
    }
}
static void CheckCpu(string models,string characters)
{
    Console.WriteLine(NativeProcessor.Probe());
    using var face = new NativeProcessor(Pipeline.Face,Backend.CPU,models);
    using var body = new NativeProcessor(Pipeline.Pose,Backend.CPU,Path.Combine(models,ModelStore.PoseName));
    Require(face.Actual.StartsWith("CPU") && body.Actual.StartsWith("CPU"),"execution device");
    HeadTests.Generated(face);
    using var neutral=Synthetic.Draw();
    using var raised=Synthetic.Draw(1,1,1);
    using var tilt=Synthetic.Draw(1,0,1,.2f);
    var a=face.Infer(neutral); var b=face.Infer(raised); var c=face.Infer(tilt);
    using var leftOnly=Synthetic.Draw(lift:1,leftBlink:1);
    using var rightOnly=Synthetic.Draw(rightBlink:1);
    var lf=face.Infer(leftOnly); var rf=face.Infer(rightOnly);
    Console.WriteLine($"CPU left wink L={lf.BlinkLeft:F3} R={lf.BlinkRight:F3}, right wink L={rf.BlinkLeft:F3} R={rf.BlinkRight:F3}");
    Require(lf.Seen && rf.Seen && lf.BlinkLeft>lf.BlinkRight+.12f && rf.BlinkRight>rf.BlinkLeft+.12f,
        "actual image left/right eye semantics");
    var p=body.Infer(raised);
    var plain=body.Infer(neutral);
    var calibration=new Calibration(TrackingMode.Raise);
    Neutral? zero=null;
    for (int i=0;i<Calibration.Needed;i++)
    {
        long time=i*80;
        zero=calibration.Add(new(a,time),new(plain,time),time);
    }
    Console.WriteLine($"CPU neutral yaw={a.Yaw:F2} pitch={a.Pitch:F2} roll={a.Roll:F2} paired={Motion.Paired(a,plain)} nose={plain.Nose} shoulders={plain.ShoulderL} / {plain.ShoulderR}");
    Require(zero is { Valid:true },"CPU neutral calibration: "+calibration.Hint);
    Speech.Run(face,characters,zero!);
    QuietSpeech.Run(face,characters);
    Gestures.Pixels(models,face,body,zero!);
    var single=Motion.Map(lf,body.Infer(leftOnly),zero!,false);
    Console.WriteLine($"CPU unilateral left eye={single.RightEye:F2}, other={single.LeftEye:F2}, arm={single.Right.Upper:F1}, mouth={single.Lips.Max:F2}");
    Require(single.RightEye>.3 && single.LeftEye<.08 && single.Right.Upper>55 && single.Lips.Max<.1,
        "CPU unilateral blink and elbow from one image");
    Console.WriteLine($"CPU synthetic face={a.Confidence:F3} blink={a.BlinkLeft:F2}->{b.BlinkLeft:F2}/{b.BlinkRight:F2} jaw={a.Jaw:F2}->{b.Jaw:F2} roll={a.Roll:F2}->{c.Roll:F2}");
    Console.WriteLine($"CPU synthetic pose={p.Confidence:F3} shoulder={p.ShoulderL.Score:F2} elbow={p.ElbowL.Score:F2} wrist={p.WristL.Score:F2}");
    Require(a.Seen && b.Seen && c.Seen && p.Seen,"synthetic subject detected");
    Require(b.BlinkLeft>a.BlinkLeft+.18 && b.BlinkRight>a.BlinkRight+.18 && b.Jaw>a.Jaw+.16,"synthetic blink and jaw");
    Require(c.Roll-a.Roll>6 && Motion.Paired(b,p),"synthetic roll and pairing");
    Require(p.WristL.Visible && p.ElbowL.Visible && p.WristL.Y<p.ElbowL.Y-35,"raised arm detected");
    var driven=Motion.Map(b,p,new(),false);
    Require(driven.Right.Upper>55 && driven.Right.Lower>120 && driven.Jaw>.2,"pixel to rig");
    using var full=Synthetic.Draw(height:600);
    using var shrug=Synthetic.Draw(height:600,shrug:1);
    using var secondSide=Synthetic.Draw(height:600,rightLift:1,rightBlink:1);
    var fullFace=face.Infer(full); var fullBody=body.Infer(full);
    calibration=new Calibration();
    for(int i=0;i<Calibration.Needed;i++)
    {
        long time=i*80;
        zero=calibration.Add(new(fullFace,time),new(fullBody,time),time);
    }
    Require(zero is {ElbowsCalibrated:true} && fullBody.WristL.Visible && fullBody.WristR.Visible,"full arm calibration");
    var shoulders=Motion.Map(face.Infer(shrug),body.Infer(shrug),zero!,false);
    var right=Motion.Map(face.Infer(secondSide),body.Infer(secondSide),zero!,false);
    Require(shoulders.Right.Lift>.055 && shoulders.Right.Lift>shoulders.Left.Lift+.025,"one-sided shoulder lift");
    Require(right.Left.Upper< -55 && right.LeftEye>.17 && right.RightEye<.08,"opposite side arm and wink");
    foreach(var id in new[]{"Mint","Orbit"})
    {
        var avatar=Glb.Load(Path.Combine(characters,id+".glb"));
        float y=avatar.JointPosition("leftUpperArm").Y;
        float other=avatar.JointPosition("rightUpperArm").Y;
        avatar.Apply(shoulders);
        var rise=(avatar.JointPosition("leftUpperArm").Y-y)/avatar.Span;
        var motion=(avatar.JointPosition("rightUpperArm").Y-other)/avatar.Span;
        Require(rise>.035 && Math.Abs(motion)<.008,"upper arm follows shoulder "+id);
        Console.WriteLine($"PASS {id} both elbows calibrated, shoulder rise/width left={rise:F3} right={motion:F3}, right-arm angle={right.Left.Upper:F1}, right blink={right.LeftEye:F2}");
    }
    using var blank=new VideoFrame(640,480,Environment.TickCount64);
    blank.Bytes.AsSpan().Fill(127);
    Require(!face.Infer(blank).Seen && !body.Infer(blank).Seen,"no false detection on blank");
    Console.WriteLine("PASS actual C# ABI -> C++ -> five CPU networks -> rig -> tracking loss");
}

static async Task CheckSession(string modelRoot)
{
    var fake=new FakeCamera();
    var s=new CaptureSession(fake) { ShowPreview=true };
    await s.OpenAsync("usb-A");
    using (var seen=s.TakePreview()) Require(seen?.Width==64,"preview delivered");
    await s.EnableAsync(new Preferences { Face=Backend.NPU },(kind,device)=>
        device==Backend.NPU ? throw new InvalidOperationException("driver unavailable") : new FakeProcessor(false));
    Require(!s.FaceState.Ready && s.FaceState.Error!.Contains("NPU") && s.PoseState.Actual=="CPU","independent failure, no fallback");
    await s.EnableAsync(new(),(kind,device)=>new FakeProcessor(kind==Pipeline.Face));
    fake.Send(100);
    await Until(()=>s.FaceState.Error!=null && s.Pose!=null);
    Require(s.PoseState.Ready && s.FaceState.Error!.Contains("bad driver"),"runtime fault isolated");
    Require(s.Problem(3400)!=null,"stalled camera");
    fake.Drop();
    Require(s.Problem(110)!=null,"unplug detected");
    await s.DisposeAsync(); await s.DisposeAsync();
    Require(fake.Released==1,"idempotent release");
    fake.Send(700);
    Require(s.TakePreview()==null,"late callback ignored");
    await using var recovered=new CaptureSession(new FakeCamera());
    await recovered.OpenAsync("usb-B");
    await recovered.EnableAsync(new(),(_,_)=>new FakeProcessor(false));
    Require(recovered.BothReady && recovered.Problem(100)==null,"manual CPU restart and camera switch");
    var prefs=new Preferences { Mode=TrackingMode.Raise,Face=Backend.NPU,Pose=Backend.NPU,Hand=Backend.CPU };
    await recovered.EnableAsync(prefs,(kind,device)=>
        kind==Pipeline.Palm && device==Backend.CPU?throw new InvalidOperationException("palm unavailable"):new FakeProcessor(false));
    Require(recovered.BothReady && !recovered.ReadyFor(TrackingMode.Raise) && !recovered.ReadyFor(TrackingMode.Wrist) &&
        recovered.PalmState.Error!.Contains("palm unavailable"),"palm compilation failure cannot claim ready");
    await recovered.EnableAsync(prefs with {Mode=TrackingMode.Face},(kind,device)=>
        kind!=Pipeline.Face?throw new InvalidOperationException("unexpected processor"):new FakeProcessor(false));
    Require(recovered.ReadyFor(TrackingMode.Face) && !recovered.BothReady && recovered.PoseState.Error==null &&
        recovered.PalmState.Error==null && !recovered.PalmState.Ready,"face only requires no body or palm");
    Console.WriteLine("PASS independent palm failure and explicit face-only mode");
    if(!NativeProcessor.Probe().Contains("\nNPU",StringComparison.OrdinalIgnoreCase))
    {
        var files=new Installed(modelRoot,Path.Combine(modelRoot,ModelStore.PoseName),
            Path.Combine(modelRoot,ModelStore.Palm.Files.Keys.Single()));
        var near=prefs with { Mode=TrackingMode.Wrist };
        await recovered.EnableAsync(near,(kind,device)=>new NativeProcessor(kind,device,files.PathFor(kind)));
        Require(!recovered.ReadyFor(near.Mode) && !recovered.FaceState.Ready && !recovered.PoseState.Ready &&
            recovered.FaceState.Error?.Contains("NPU")==true && recovered.PoseState.Error?.Contains("NPU")==true &&
            recovered.PalmState is { Ready:true } && recovered.PalmState.Actual.StartsWith("CPU"),
            "absent NPU must not fall back during wrist startup");
        await recovered.EnableAsync(near with { Face=Backend.CPU,Pose=Backend.CPU },
            (kind,device)=>new NativeProcessor(kind,device,files.PathFor(kind)));
        Require(recovered.ReadyFor(near.Mode) && recovered.FaceState.Actual.StartsWith("CPU") &&
            recovered.PoseState.Actual.StartsWith("CPU"),"explicit retry on both CPU pipelines");
        Console.WriteLine("PASS actual OpenVINO wrist startup without NPU, independent CPU palm, explicit full CPU retry");
    }
    foreach (Exception e in new Exception[]{new UnauthorizedAccessException(),new COMException("busy",unchecked((int)0x80070020)),new IOException("no device")})
    {
        var camera=new FakeCamera(e);
        await using var failed=new CaptureSession(camera);
        bool rejected=false;
        try { await failed.OpenAsync("missing"); }
        catch(Exception error) { rejected=CameraErrors.Describe(error).Contains(e switch {
            UnauthorizedAccessException=>"权限",COMException=>"占用",_=>"不可用" }); }
        Require(rejected,"actionable camera failure");
    }
    Console.WriteLine("PASS camera permission/busy/absent, stall, hot unplug, switch, driver fault, explicit CPU retry, release");
}

static async Task Until(Func<bool> condition)
{
    var timer=Stopwatch.StartNew();
    while(!condition() && timer.ElapsedMilliseconds<3000) await Task.Delay(15);
    Require(condition(),"timed out");
}

static async Task CheckInstall(string models,string temp)
{
    var file=Path.Combine(temp,"settings.json");
    Require(!Preferences.Load(file).Usable,"first launch");
    var config=new Preferences { Complete=true,CameraId="usb-A",Face=Backend.NPU,StartTracking=false };
    config.Save(file);
    Require(Preferences.Load(file)==config,"success persists");
    File.WriteAllText(file,"""{"Version":1,"Complete":true,"CameraId":"usb-A","Face":1,"Pose":1,"Mirror":false,"PreviewMirror":true,"Zero":{"BlinkL":0.17,"BlinkR":0.06,"ElbowsCalibrated":false}}""");
    var old=Preferences.Load(file);
    Require(old.Usable && !old.Mirror && old.PreviewMirror && old.Face==Backend.NPU && old.Pose==Backend.NPU &&
        !old.Zero.ElbowsCalibrated && old.Mode==TrackingMode.Full && old.Zero.ClosedL==0,"old profile preserves choices");
    var updated=old with { Mode=TrackingMode.Raise,Zero=old.Zero with { ClosedL=.64f,ClosedR=.51f } };
    updated.Save(file);
    Require(Preferences.Load(file)==updated,"new calibration fields persist");
    File.WriteAllText(file,"""{"Version":1,"Complete":true,"CameraId":"usb-B","Mode":1,"Face":1,"Pose":1,"Mirror":false,"PreviewMirror":true,"StartTracking":false,"AvatarPath":"角色.glb","Zero":{"ClosedL":0.60,"ClosedR":0.55,"ElbowsCalibrated":false}}""");
    var legacy=Preferences.Load(file);
    Require(legacy.Usable && legacy.Mode==TrackingMode.Raise && legacy.Zero.FaceScale==.6f &&
        legacy.Zero.ChinDrop==.49f && !legacy.Zero.ShouldersCalibrated &&
        legacy.Face==Backend.NPU && legacy.Pose==Backend.NPU && !legacy.StartTracking && !legacy.Mirror &&
        legacy.PreviewMirror && legacy.AvatarPath=="角色.glb","upgrade from existing 0.3.0 settings");
    var wrist=legacy with {Mode=TrackingMode.Wrist,Zero=legacy.Zero with { FaceScale=.58f,ChinDrop=.45f,ShouldersCalibrated=true }};
    wrist.Save(file);
    Require(Preferences.Load(file)==wrist && CaptureSession.PalmRate(wrist)==30 &&
        CaptureSession.PalmRate(legacy)==15,"preserve wrist mode and calibration after restart");
    Console.WriteLine("PASS 0.2 and 0.3 settings, old mirror, external path, NPU, closed eyes, gesture and wrist settings restart");
    File.WriteAllText(file,"{");
    Require(!Preferences.Load(file).Complete,"broken preferences restart");
    using var http=new HttpClient(new TestTransport(Path.Combine(models,ModelStore.PoseName)));
    var store=new ModelStore(models,temp,http);
    Require(!store.Inspect().Ready,"pose absent before opt-in");
    for (int step=0;step<3;step++)
    {
        try { await store.DownloadAsync(ModelStore.Pose,null,default); }
        catch(Exception e) when (e is HttpRequestException or InvalidDataException)
        {
            Require(step<2 && !store.Inspect().Ready,"bad download not installed");
        }
    }
    Require(store.Inspect().Ready,"download retry");
    var lean=Path.Combine(temp,"just-face");
    Directory.CreateDirectory(lean);
    foreach(var name in ModelStore.Face.Files.Keys) File.Copy(Path.Combine(models,name),Path.Combine(lean,name));
    var optional=new ModelStore(lean,temp,http);
    Require(optional.Inspect().ReadyFor(TrackingMode.Full) && optional.Inspect().ReadyFor(TrackingMode.Face) &&
        !optional.Inspect().ReadyFor(TrackingMode.Raise) && !optional.Inspect().ReadyFor(TrackingMode.Wrist),"missing palm affects near mode alone");
    using(var source=File.OpenRead(Path.Combine(models,ModelStore.Palm.Files.Keys.Single())))
        await optional.ImportAsync(ModelStore.Palm,source,null,default);
    Require(optional.Inspect().ReadyFor(TrackingMode.Raise),"offline repair of optional palm detector");
    Console.WriteLine("PASS mode-specific dependency checks and verified offline palm repair");
    File.WriteAllText(Path.Combine(temp,ModelStore.PoseName),"tampered");
    Require(!store.Inspect().Ready,"integrity on restart");
    Console.WriteLine("PASS first run, restart, HTTP failure, digest failure, retry, tamper detection");
}

if(args is [var wrDir,"--soak-wrist",var wrSeconds,var device])
{
    await WristReplay.Run(wrDir,int.Parse(wrSeconds),Enum.Parse<Backend>(device));
    return;
}
if(args is ["--wrist-detail",var wristModels])
{
    WristDetailPath.Run(wristModels);
    return;
}
if(args is ["--hand-pixels",var handDir])
{
    using var fp=new NativeProcessor(Pipeline.Face,Backend.CPU,handDir);
    using var pp=new NativeProcessor(Pipeline.Pose,Backend.CPU,Path.Combine(handDir,ModelStore.PoseName));
    Gestures.Pixels(handDir,fp,pp,new());
    return;
}
if(args is ["--rig-gallery",var fixtureFolder,var png])
{
    RigRaster.Gallery(fixtureFolder,png);
    return;
}
if(args is ["--articulation",var speechDir,var speechCharacters,..])
{
    using var mouthProcessor=new NativeProcessor(Pipeline.Face,Backend.CPU,speechDir);
    QuietSpeech.Run(mouthProcessor,speechCharacters,args.Length==4?args[3]:null);
    return;
}
if(args is ["--detail-rig",var detailFolder])
{
    string scratch=Directory.CreateTempSubdirectory("yuzu-rig-").FullName;
    try
    {
        HandTests.Run(detailFolder);
        TongueTests.Run(detailFolder);
        Integration.Variants(detailFolder,scratch);
    }
    finally { Directory.Delete(scratch,true); }
    return;
}
if(args is ["--tongue-sweep",var sweepDir,var sweepFile,var sweepTarget])
{
    TongueSweep.Run(sweepDir,sweepFile,Enum.Parse<Backend>(sweepTarget));
    return;
}
if(args is ["--tongue-path",var faceFolder,var tongueFile,var target])
{
    TonguePath.Run(faceFolder,tongueFile,Enum.Parse<Backend>(target));
    return;
}
if(args is ["--tongue-stress",var stressModel,var pixelsDir,var groupStress,var stressDevice])
{
    TongueAssay.Stress(stressModel,pixelsDir,groupStress,stressDevice);
    return;
}
if(args is [var contextMode,var backdropModels,var contextModel,var contextCache,var contextSplit,var contextBackend] &&
   contextMode is "--tongue-context" or "--tongue-lit")
{
    TongueAssay.Run(contextModel,contextCache,contextSplit,contextBackend,backdropModels,contextMode=="--tongue-lit");
    return;
}
if(args is ["--tongue-assay",var tongueModel,var cacheDir,var split,var assayDevice])
{
    TongueAssay.Run(tongueModel,cacheDir,split,assayDevice);
    return;
}
if(args is ["--wrists",var examples])
{
    WristTests.Controlled(examples);
    return;
}
if(args is ["--head",var headDir])
{
    HeadTests.Controlled();
    using var processor=new NativeProcessor(Pipeline.Face,Backend.CPU,headDir);
    HeadTests.Generated(processor);
    return;
}
if (args is ["--blender",var glb])
{
    Integration.Blender(glb);
    return;
}
if(args is ["--check-winml",var winmlPackage])
{
    WindowsMlPackage.VerifyArchive(winmlPackage);
    Console.WriteLine("PASS Windows ML NuGet archive, three x64 runtimes and both notices; no DLL was loaded");
    return;
}
if(args is ["--observe-static",var staticDir,var width,var height,var mode])
{
    DetailInference.ReadStatic(staticDir,int.Parse(width),int.Parse(height),mode=="hands");
    return;
}
if(args is ["--seven",var sevenDir,var backend,var cycles])
{
    DetailInference.Run(sevenDir,Enum.Parse<Backend>(backend),int.Parse(cycles));
    return;
}
if(args is ["--calibration"])
{
    await RecalibrationTests.Run();
    return;
}
if(args is ["--devices"])
{
    await DeviceTests.Run();
    return;
}
if(args is ["--model-cache",var nanoDir,var largeDir,var handTask])
{
    await PoseAssay.Cache(nanoDir,largeDir,handTask);
    return;
}
if(args is ["--pose-switch",var smallFolder,var extraFolder,var requested,var spanSeconds])
{
    await PoseSwitch.Run(smallFolder,extraFolder,Enum.Parse<Backend>(requested),int.Parse(spanSeconds));
    return;
}
if(args is ["--pose-assay",var poseDirectory,var variant,var poseDevice])
{
    PoseAssay.Run(poseDirectory,variant,poseDevice);
    return;
}
if(args is ["--recovery"] or ["--recovery",_])
{
    await RecoveryTests.Run(args.Length==2?args[1]:null);
    return;
}
if(args is ["--updates"])
{
    await ReleaseTests.Run();
    return;
}
if(args is ["--updates-live"])
{
    await ReleaseTests.Live();
    return;
}
if (args is ["--verify-downloads"])
{
    await Integration.Downloads();
    return;
}
if (args is [var location,"--soak-near",var seconds])
{
    await CloseReplay.Run(location,int.Parse(seconds));
    return;
}
if (args is [var folder,"--soak",var duration])
{
    await Soak.Run(folder,int.Parse(duration));
    return;
}
Require(args.Length==2,"usage: Yuzu.Tests MODEL_DIR CHARACTER_DIR");
string tmp=Directory.CreateTempSubdirectory("yuzu-test-").FullName;
try
{
    CheckMotion();
    HandTests.Run(args[1]);
    TongueTests.Run(args[1]);
    HeadTests.Controlled();
    WristTests.Controlled(args[1]);
    Gestures.Controlled();
    CheckAvatar(Path.Combine(args[1],"Mint.glb"),false);
    CheckAvatar(Path.Combine(args[1],"Orbit.glb"),true);
    Integration.Variants(args[1],tmp);
    await ReleaseTests.Run();
    await DeviceTests.Run();
    await RecalibrationTests.Run();
    await RecoveryTests.Run(args[0]);
    await CheckSession(args[0]);
    await CheckInstall(args[0],tmp);
    CheckCpu(args[0],args[1]);
    DetailInference.Run(args[0],Backend.CPU);
    WristDetailPath.Run(args[0]);
    TonguePath.Run(args[0],Path.Combine(args[0],"tongue-v1.onnx"),Backend.CPU,false);
    TongueSweep.Run(args[0],Path.Combine(args[0],"tongue-v1.onnx"),Backend.CPU);
}
finally { Directory.Delete(tmp,true); }

sealed class TestTransport(string file):HttpMessageHandler
{
    int calls;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,CancellationToken token)
    {
        ++calls;
        return Task.FromResult(new HttpResponseMessage(calls==1?HttpStatusCode.BadGateway:HttpStatusCode.OK) {
            RequestMessage=message,Content=new ByteArrayContent(calls==3?File.ReadAllBytes(file):new byte[]{3,2,1}) });
    }
}
sealed class FakeProcessor(bool fail) : IProcessor
{
    public string Actual=>"CPU";
    public Observation Infer(VideoFrame frame)=>fail?throw new InvalidOperationException("bad driver"):default;
    public void Dispose() { }
}
sealed class FakeCamera(Exception? error=null) : ICamera
{
    Action<VideoFrame>? callback;
    Action<Exception>? fault;
    public List<string> Opened { get; }=[];
    public int Released {get;private set;}
    public Task OpenAsync(string id,Action<VideoFrame> frame,Action<Exception> fail,CancellationToken token)
    {
        Opened.Add(id);
        if (error!=null) throw error;
        callback=frame;fault=fail;Send(0);return Task.CompletedTask;
    }
    public void Send(long time)
    {
        using var f=new VideoFrame(64,48,time);
        callback?.Invoke(f);
    }
    public void Drop()=>fault?.Invoke(new IOException("unplugged"));
    public ValueTask DisposeAsync() { Released++;return ValueTask.CompletedTask; }
}
