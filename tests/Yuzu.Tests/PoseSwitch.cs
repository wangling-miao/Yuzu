using System.Diagnostics;
using Yuzu.Core;

namespace Yuzu.Tests;

// Opt-in benchmark: all three published ONNX files must already be in
// explicit local test directories. The only input is generated in memory.
static class PoseSwitch
{
    sealed class StreamCamera : ICamera
    {
        readonly CancellationTokenSource stop=new();
        Task? loop;
        internal int Frames,Opened,Released;
        public Task OpenAsync(string id,Action<VideoFrame> send,Action<Exception> fault,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(id!="generated" || ++Opened!=1) throw new InvalidOperationException("capture restarted");
            loop=Task.Factory.StartNew(()=>
            {
                try
                {
                    using var high=Synthetic.Draw(height:600,lift:1,nearHands:1,foreground:true,tongue:.8f,tongueUp:-1,jaw:.44f);
                    using var low=Synthetic.Draw(height:600,lift:.45f,nearHands:1,foreground:true,palmOffset:132,wristY:209);
                    while(!stop.IsCancellationRequested)
                    {
                        var image=Frames%90<45?high:low;
                        using var frame=new VideoFrame(image.Width,image.Height,Environment.TickCount64);
                        image.Bytes.AsSpan(0,image.ByteCount).CopyTo(frame.Bytes);
                        send(frame);
                        Interlocked.Increment(ref Frames);
                        if(stop.Token.WaitHandle.WaitOne(33)) break;
                    }
                }
                catch(Exception ex) { fault(ex); }
            },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            return Task.CompletedTask;
        }
        public async ValueTask DisposeAsync()
        {
            stop.Cancel();
            if(loop!=null) await loop;
            stop.Dispose();
            Released++;
        }
    }

    static void Check(bool ok,string text)
    {
        if(!ok) throw new InvalidOperationException(text);
    }
    static async Task Wait(Func<bool> ok)
    {
        var timer=Stopwatch.StartNew();
        while(!ok() && timer.ElapsedMilliseconds<12000) await Task.Delay(20);
        Check(ok(),"new frame timeout");
    }

    public static async Task Run(string baseFolder,string extraFolder,Backend device,int seconds)
    {
        if(device is not (Backend.CPU or Backend.NPU or Backend.Auto) || seconds is <2 or >60)
            throw new ArgumentException("CPU, NPU or Auto and 2..60 seconds");
        var camera=new StreamCamera();
        await using var capture=new CaptureSession(camera);
        using var http=new HttpClient();
        var files=Enum.GetValues<PoseVariant>().ToDictionary(v=>v,v=>
            new ModelStore(baseFolder,v==PoseVariant.Nano?baseFolder:extraFolder,http).Inspect(v));
        var prefs=new Preferences { Complete=true,CameraId="generated",Face=device,Hand=device,Pose=device,
            FingerDevice=device,TongueDevice=device,Mode=TrackingMode.Wrist };
        var available=DeviceAvailability.FromProbe(NativeProcessor.Probe());
        foreach(var (variant,paths) in files)
            Check(paths.ReadyFor(prefs with {PoseModel=variant}),"check required local models first: "+variant);
        await capture.OpenAsync(prefs.CameraId);
        var live=new LiveMotion(()=>(capture.Face,capture.Pose,capture.Palm));
        await capture.EnableAsync(prefs,(kind,_)=>DevicePlan.Open(kind,prefs,files[prefs.PoseModel],available),live.PalmCompleted);
        Check(capture.ReadyFor(prefs),string.Join(" / ",capture.FaceState,capture.PalmState,capture.PoseState));
        await Wait(()=>capture.Face!=null && capture.Palm!=null && capture.Pose!=null);
        Console.WriteLine($"Generated 30 Hz, {capture.FaceState.Describe(Pipeline.Face)}, {capture.PalmState.Describe(Pipeline.Palm)}");
        var face=capture.FaceState;
        var hands=capture.PalmState;
        int commits=0;
        using var process=Process.GetCurrentProcess();
        async Task Reject(Preferences desired,Installed input)
        {
            int saved=commits;
            var original=capture.PoseState;
            long before=capture.Pose!.Time;
            bool rejected=false;
            try
            {
                await capture.SwitchAsync(Pipeline.Pose,desired,()=>DevicePlan.Open(Pipeline.Pose,desired,input,available),
                    _=>commits++);
            }
            catch(Exception e) when(e is FileNotFoundException or InvalidOperationException or InvalidDataException)
            {
                rejected=true;
            }
            Check(rejected && saved==commits && ReferenceEquals(original,capture.PoseState),"rejected change altered active lane");
            await Wait(()=>capture.Pose?.Time>before);
        }
        async Task Change(PoseVariant target)
        {
            var desired=prefs with { PoseModel=target };
            long start=Stopwatch.GetTimestamp();
            long faceStamp=capture.Face!.Time,handStamp=capture.Palm!.Time,cut=-1;
            await capture.SwitchAsync(Pipeline.Pose,desired,()=>DevicePlan.Open(Pipeline.Pose,desired,files[target],available),
                state=>{ Check(state.Ready,"unprobed state"); cut=capture.LastFrame;commits++;prefs=desired; });
            double elapsed=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Check(cut>=0 && prefs.PoseModel==target,"new state was not committed");
            await Wait(()=>capture.Pose?.Time>cut && capture.Face?.Time>faceStamp && capture.Palm?.Time>handStamp);
            Check(ReferenceEquals(face,capture.FaceState) && ReferenceEquals(hands,capture.PalmState) &&
                camera.Opened==1 && camera.Released==0 && capture.ReadyFor(prefs),"unrelated lane restarted");
            Console.WriteLine($"  switch {target} activation {elapsed:F0} ms, first fresh {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms");
        }
        async Task Measure()
        {
            long start=Stopwatch.GetTimestamp(),prior=-1,lastFace=-1,lastPalm=-1;
            int shown=0,fresh=0,faceUpdates=0,handUpdates=0,persons=0,detectedHands=0,mouths=0;
            List<double> ms=[];
            var cpu=process.TotalProcessorTime;
            while(Stopwatch.GetElapsedTime(start).TotalSeconds<seconds)
            {
                var frame=live.Read(prefs);
                if(frame.Body is { } p)
                {
                    if(p.Time>prior)
                    {
                        prior=p.Time;
                        ms.Add(p.Milliseconds);
                        if(p.Data.Seen) persons++;
                    }
                    Check(p.Time>=prior,"stale pose reached display");
                    if(p.Current(frame.Time,360)) fresh++;
                }
                if(frame.Face is { } f && f.Time>lastFace)
                {
                    lastFace=f.Time;
                    faceUpdates++;
                    if(f.Data.Metrics.DetailCount>0) mouths++;
                }
                if(frame.Palm is { } h && h.Time>lastPalm)
                {
                    lastPalm=h.Time;
                    handUpdates++;
                    if(h.Data.Metrics.DetailCount>0) detectedHands++;
                }
                shown++;
                await Task.Delay(12);
            }
            double duration=Stopwatch.GetElapsedTime(start).TotalSeconds;
            process.Refresh();
            Check(ms.Count>=2 && persons>0 && faceUpdates>1 && handUpdates>1 && mouths>0 && detectedHands>0,
                $"no usable observations: {persons}/{ms.Count} face {mouths}/{faceUpdates} hand {detectedHands}/{handUpdates}");
            ms.Sort();
            Console.WriteLine($"{prefs.PoseModel} {capture.PoseState.Actual} measured result Hz {capture.Pose!.RateHz:F2} "+
                $"face {capture.Face!.RateHz:F2} hand {capture.Palm!.RateHz:F2} p50/p95 {ms[ms.Count/2]:F1}/{ms[ms.Count*95/100]:F1} ms "+
                $"poses {persons}/{ms.Count} current {fresh}/{shown} tongue crops {mouths}/{faceUpdates} hands {detectedHands}/{handUpdates} "+
                $"RSS {process.WorkingSet64/1048576d:F1} MiB peak {process.PeakWorkingSet64/1048576d:F1} MiB "+
                $"CPU {(process.TotalProcessorTime-cpu).TotalSeconds/duration:F2} cores");
        }
        await Measure();
        await Change(PoseVariant.Small);
        await Measure();
        await Reject(prefs with {PoseModel=PoseVariant.Medium},files[PoseVariant.Small]);
        await Reject(prefs with {PoseModel=PoseVariant.Medium},files[PoseVariant.Medium] with {PoseFile=null});
        if(!available.Intel) await Reject(prefs with {Pose=Backend.NPU},files[prefs.PoseModel]);
        await Change(PoseVariant.Medium);
        await Measure();
        await Change(PoseVariant.Nano);
        await Measure();
        await capture.DisposeAsync();
        Check(camera.Opened==1 && camera.Released==1 && commits==3,"unexpected capture lifecycle");
        Console.WriteLine($"PASS 3 live switches, rejected wrong variant and missing model, single camera lifetime, {camera.Frames} generated frames");
    }
}
