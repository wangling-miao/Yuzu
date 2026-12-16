using Yuzu.Core;

namespace Yuzu.Tests;

internal static class DeviceTests
{
    const string Amd="AMD NPU (Vitis AI · 247 nodes)";
    sealed class Fake(string actual,bool fault=false,DeviceState? detail=null):IProcessor
    {
        public string Actual=>actual;
        public DeviceState Status=>new(Actual,Detail:detail);
        public int Calls,Closed;
        public long First=-1;
        public Observation Infer(VideoFrame frame)
        {
            if(fault) throw new InvalidOperationException("trial failure");
            if(Interlocked.Increment(ref Calls)==1) Interlocked.Exchange(ref First,frame.Time);
            return new() { Present=1,Confidence=.9f,Yaw=actual=="CPU"?5:10 };
        }
        public void Dispose()=>Interlocked.Increment(ref Closed);
    }

    static void Check(bool ok,string text)
    {
        if(!ok) throw new InvalidOperationException(text);
    }

    static void Selection()
    {
        var prefs=new Preferences();
        Check(prefs.Face==Backend.Auto && prefs.Hand==Backend.Auto && prefs.Pose==Backend.Auto,
            "auto first run");
        var both=DeviceAvailability.FromProbe("OpenVINO\nNPU.0 Intel\nGPU.0 GPU\nCPU Some CPU",true);
        var none=DeviceAvailability.FromProbe("OpenVINO\nGPU DirectML\nCPU Ryzen AI NPU");
        Check(both.Intel && both.Amd && !none.Intel && !none.Amd,"device token, not brand");
        var missed=new Fake("NPU.0,CPU");
        var fallback=DevicePlan.Choose(Pipeline.Hand,Backend.Auto,both,d=>d switch {
            Backend.NPU=>missed,Backend.AMD=>throw new InvalidOperationException("mixed CPU partition"),
            _=>new Fake("CPU") });
        Check(fallback.State.Device==Backend.CPU && fallback.State.Reason!.Contains("mixed CPU") &&
              fallback.State.Reason!.Contains("NPU.0,CPU") && missed.Closed==1,"mixed and failed reject");
        fallback.Processor.Dispose();
        var amd=DevicePlan.Choose(Pipeline.Pose,Backend.Auto,both,d=>
            d==Backend.NPU?throw new InvalidOperationException("bad Intel driver"):new Fake(Amd));
        Check(amd.State.Device==Backend.AMD && amd.State.Reason!.Contains("bad Intel"),"second accelerator");
        amd.Processor.Dispose();
        int attempted=0;
        var cpu=DevicePlan.Choose(Pipeline.Palm,Backend.Auto,none,d=>{ attempted++; return new Fake("CPU"); });
        Check(cpu.State.Device==Backend.CPU && attempted==1 && cpu.State.Reason!=null,"CPU only");
        cpu.Processor.Dispose();
        foreach(var backend in new[]{Backend.NPU,Backend.AMD})
        {
            try
            {
                DevicePlan.Choose(Pipeline.Palm,backend,none,_=>{ attempted++;return new Fake("CPU"); });
                throw new Exception("manual accelerator fell back");
            }
            catch(InvalidOperationException) { }
        }
        Check(attempted==1,"manual never attempted CPU");
        Check(new DeviceState("NPU.0",Detail:new("CPU")).Describe(Pipeline.Palm)=="混合 · 掌检测 Intel NPU.0 · 手指 CPU",
            "mixed device label");
        Check(Devices.Family("NPU.0 / CPU")==null && Devices.Family("AMD NPU")==null &&
            Devices.Family("DirectML")==null && Devices.Family("NPU.0 / NPU.1")==Backend.NPU &&
            Devices.Family("AMD NPU (Vitis AI · 0 nodes)")==null &&
            Devices.Family("AMD NPU (Vitis AI · CPU nodes)")==null &&
            Devices.Family(Amd+" / CPU")==null,"strict execution names");
        Console.WriteLine("PASS simulated selection, independently mixed hand details, missing devices and strict manual choices");
    }

    static async Task AmdChecks()
    {
        Check(AmdHardware.Identify(@"PCI\VEN_1022&DEV_1502&SUBSYS_00000000&REV_00")=="Phoenix / Hawk Point" &&
            AmdHardware.Identify(@"PCI\VEN_1022&DEV_17F0&REV_20")=="Krackan Point" &&
            AmdHardware.Identify(@"PCI\VEN_1022&DEV_17F0&REV_10")=="Strix","documented hardware IDs");
        Check(AmdHardware.Identify(@"PCI\VEN_1002&DEV_17F0&REV_10")=="" &&
            AmdHardware.Identify(@"PCI\VEN_1022&DEV_17F0&REV_AA")=="" &&
            AmdHardware.Identify("Ryzen AI PC NPU")=="","no brand, GPU or unknown revision shortcut");
        var valid=new AmdHardware("Strix",new Version(32,0,203,280),true,26100);
        Check(valid.Eligible && !(valid with { Driver=new Version(32,0,203,279) }).Eligible &&
            !(valid with { Started=false }).Eligible && !(valid with { Driver=null }).Eligible &&
            !(valid with { WindowsBuild=22631 }).Eligible,"AMD driver, state and OS boundaries");
        const string ep="VitisAIExecutionProvider";
        Check(WindowsMl.EligibleProvider(ep,1,0,false) && WindowsMl.EligibleProvider(ep,1,1,false) &&
            !WindowsMl.EligibleProvider(ep,1,2,false) && WindowsMl.EligibleProvider(ep,1,2,true) &&
            !WindowsMl.EligibleProvider(ep,2,0,true) && !WindowsMl.EligibleProvider(ep,0,0,true) &&
            !WindowsMl.EligibleProvider("DmlExecutionProvider",1,0,true) &&
            !WindowsMl.EligibleProvider("CPUExecutionProvider",1,0,true),"certified EP and consent gating");
        var noProvider=new AmdStatus(valid,"runtime missing");
        Check(!noProvider.Available && !noProvider.Combine("OpenVINO\nCPU").Amd,"hardware present is not usable");
        string missing=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        using var host=new WindowsMl(missing);
        var observed=await host.ProbeAsync();
        Check(!observed.Available && !Directory.Exists(missing),"offline enumeration must not install");
        Console.WriteLine("PASS driver and catalog policy fixtures, installed-only probe without a runtime, no hardware claim");
    }

    static void Upgrade(string path)
    {
        // Synthetic values in the 0.4.2 JSON layout. None of the 0.5
        // model, provider or speech-noise properties existed yet.
        File.WriteAllText(path,"""
            {
              "Version":1, "Complete":true, "Mode":3, "CameraId":"fixture-042",
              "Mirror":false, "PreviewMirror":true, "Face":1, "Pose":0,
              "FaceRate":24, "PoseRate":10, "Size":1.25, "Left":-80, "Top":112,
              "AvatarPath":"external/Example.glb", "StartTracking":false,
              "Zero":{
                "Yaw":-5.5, "Pitch":3.75, "Roll":1, "BlinkL":0.09, "BlinkR":0.13,
                "ClosedL":0.69, "ClosedR":0.73, "Jaw":0.02, "Smile":0.1,
                "ShoulderL":0.67, "ShoulderR":0.61, "ShouldersCalibrated":true,
                "FaceScale":0.62, "ChinDrop":0.44, "ElbowsCalibrated":false,
                "Lips":{"Width":0.55,"Gap":0.012,"Funnel":0.02,"Pucker":0.07}
              }
            }
            """);
        var old=Preferences.Load(path);
        Check(old.Usable && old.Mode==TrackingMode.Wrist && old.Hand==Backend.Auto &&
            old.For(Pipeline.Hand)==Backend.Auto && old.For(Pipeline.Tongue)==Backend.Auto &&
            old.Face==Backend.NPU && old.Pose==Backend.CPU && old.PoseModel==PoseVariant.Nano &&
            old.FaceRate==24 && old.PoseRate==10 && old.Sensitivity==MouthSensitivity.Standard &&
            old.CameraId=="fixture-042" && !old.StartTracking && old.PreviewMirror && !old.Mirror &&
            old.Zero.ShoulderL==.67f && old.Zero.ShouldersCalibrated && !old.Zero.ElbowsCalibrated &&
            !old.Zero.Mouth.Measured && old.Zero.ClosedR==.73f && old.Zero.Lips.Gap==.012f &&
            old.Left==-80 && old.Top==112 && old.Size==1.25 && old.AvatarPath=="external/Example.glb",
            "0.4.2 camera, lane, external avatar, face and wrist baselines");
        var split=old.Change(Pipeline.Palm,Backend.CPU) with {FingerDevice=Backend.NPU};
        split.Save(path);
        Check(Preferences.Load(path)==(old with {Hand=Backend.CPU,FingerDevice=Backend.NPU}),
            "upgrade and change just one group without changing existing settings");
        Console.WriteLine("PASS 0.4.2 preferences, mixed devices, paused startup preference, external avatar and wrist baseline");
    }

    public static async Task Run()
    {
        Selection();
        await AmdChecks();
        var camera=new FakeCamera();
        var prefs=new Preferences { Mode=TrackingMode.Wrist, TrackTongue=false, TrackFingers=false,
            Face=Backend.CPU,Pose=Backend.CPU,Hand=Backend.CPU,Complete=true,CameraId="demo" };
        var original=new[]{new Fake("CPU"),new Fake("CPU"),new Fake("CPU")};
        using var done=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=done.Token;
        var session=new CaptureSession(camera);
        long t=0,last=-1;
        async Task Pump(Func<bool> reached)
        {
            while(!reached())
            {
                token.ThrowIfCancellationRequested();
                camera.Send(t+=81);
                await Task.Delay(3,token);
                if(session.Face is { } f)
                {
                    Check(f.Time>=last,"pre-switch result played backwards");
                    last=f.Time;
                }
            }
        }
        string temp=Directory.CreateTempSubdirectory("Yuzu-switch-").FullName;
        string path=Path.Combine(temp,"settings.json");
        try
        {
            Upgrade(Path.Combine(temp,"old.json"));
            await session.OpenAsync(prefs.CameraId,token);
            int palmCallbacks=0;
            await session.EnableAsync(prefs,(kind,device)=>original[(int)kind-1],()=>Interlocked.Increment(ref palmCallbacks));
            await Pump(()=>session.Face!=null && session.Palm!=null && session.Pose!=null);
            Check(session.ReadyFor(prefs),"all ready");
            int saved=0;
            void Commit(Preferences next) { next.Save(path); prefs=next; saved++; }
            using var trigger=new ManualResetEventSlim(false);
            var intel=new Fake("NPU.0");
            var next=prefs.Change(Pipeline.Face,Backend.NPU);
            var active=session.SwitchAsync(Pipeline.Face,next,()=>{trigger.Wait(token);return intel;},
                _=>Commit(next),token);
            await Pump(()=>original.All(p=>p.Calls>=5));
            Check(session.FaceState.Actual=="CPU" && saved==0 && camera.Released==0,"old live during compile");
            trigger.Set();
            await Pump(()=>active.IsCompleted);
            var state=await active;
            Check(saved==1 && state.Actual=="NPU.0" && original[0].Closed==1 &&
                original[1].Closed==0 && original[2].Closed==0,"one route replaced");
            await Pump(()=>session.Face?.Data.Yaw==10);
            Check(session.Face!.Time>intel.First,"trial frame leaked into display");
            var failed=new Fake("CPU",true);
            var wrong=new Fake("NPU.0");
            var writeFailure=new Fake("CPU");
            foreach(var bad in new Func<IProcessor>[] { ()=>throw new InvalidOperationException("driver failed"),
                ()=>failed,()=>wrong,()=>writeFailure })
            {
                var change=session.SwitchAsync(Pipeline.Face,prefs.Change(Pipeline.Face,Backend.CPU),bad,
                    _=>throw new IOException("write interrupted"),token);
                await Pump(()=>change.IsCompleted);
                try { await change; throw new Exception("failed replacement accepted"); }
                catch(Exception e) when(e is InvalidOperationException or IOException) { }
                Check(session.FaceState.Actual=="NPU.0" && intel.Closed==0 && saved==1 &&
                    Preferences.Load(path).Face==Backend.NPU,"failed candidate must retain previous backend");
            }
            Check(failed.Closed==1 && wrong.Closed==1 && writeFailure.Closed==1,"failed processor ownership");
            for(int i=0;i<5;i++)
            {
                var target=i%2==0?Backend.CPU:Backend.NPU;
                var update=prefs.Change(Pipeline.Face,target);
                var change=session.SwitchAsync(Pipeline.Face,update,()=>new Fake(target==Backend.CPU?"CPU":"NPU.0"),
                    _=>Commit(update),token);
                await Pump(()=>change.IsCompleted);
                Check((await change).Device==target && Preferences.Load(path)==prefs,"reverse and repeat");
            }
            var before=palmCallbacks;
            var hands=prefs with { Hand=Backend.NPU,TrackFingers=true,FingerDevice=Backend.CPU };
            var split=new Fake("NPU.0",detail:new("CPU"));
            var mixed=session.SwitchAsync(Pipeline.Palm,hands,()=>split,_=>Commit(hands),token);
            await Pump(()=>mixed.IsCompleted);
            Check((await mixed).Mixed && session.ReadyFor(hands) && original[2].Closed==1,"mixed hand route");
            await Pump(()=>palmCallbacks>before && split.Calls>1);
            var savedHands=Preferences.Load(path);
            Check(savedHands.Hand==Backend.NPU && savedHands.FingerDevice==Backend.CPU && savedHands.Pose==Backend.CPU,
                "persist independent group choices");
            var candidate=new Fake(Amd);
            var larger=prefs with {PoseModel=PoseVariant.Small,Pose=Backend.AMD};
            var pose=session.SwitchAsync(Pipeline.Pose,larger,()=>candidate,_=>Commit(larger),token);
            await Pump(()=>pose.IsCompleted);
            Check((await pose).Device==Backend.AMD && original[1].Closed==1 && split.Closed==0 &&
                Preferences.Load(path).PoseModel==PoseVariant.Small && camera.Released==0,"model and provider together");
            using(var cancel=new CancellationTokenSource())
            {
                var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var aborted=new Fake("CPU");
                var pending=session.SwitchAsync(Pipeline.Face,prefs,()=>{started.SetResult();return aborted;},
                    _=>throw new Exception("aborted save"),cancel.Token);
                await started.Task.WaitAsync(token);
                cancel.Cancel();
                try { await pending; throw new Exception("cancel ignored"); }
                catch(OperationCanceledException) { }
                Check(aborted.Closed==1 && session.FaceState.Ready,"trial cancellation");
            }
            await session.DisableAsync();
            try
            {
                await session.SwitchAsync(Pipeline.Face,prefs,()=>throw new Exception("unexpected compile"));
                throw new Exception("missing route accepted");
            }
            catch(InvalidOperationException) { }
            Check(split.Closed==1 && candidate.Closed==1 && camera.Released==0,"disable releases only models");
            Console.WriteLine("PASS simulated live changes, compile/trial/save failure, pose size, cancellation, monotonic frames and preferences");
        }
        finally { await session.DisposeAsync(); Directory.Delete(temp,true); }
        Check(camera.Released==1,"camera released once");
    }
}
