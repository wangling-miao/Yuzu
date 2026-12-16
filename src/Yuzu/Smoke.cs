using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using System.Windows.Media.Imaging;
using Yuzu.Tests;

namespace Yuzu;

public partial class App
{
    // Only enabled by the explicit --self-test entry point. Isolated settings,
    // generated input, no camera enumeration, recording or network requests.
    async Task RunSmokeAsync(string output,string weights)
    {
        static void Check(bool test,string reason)
        {
            if(!test) throw new InvalidOperationException(reason);
        }
        void Mark(string value)=>File.AppendAllText(Path.Combine(output,"smoke.txt"),"PASS "+value+"\n");
        async Task Until(Func<bool> ready,string step,int ms=20000)
        {
            var timer=Stopwatch.StartNew();
            while(!ready() && timer.ElapsedMilliseconds<ms) await Task.Delay(40);
            Check(ready(),step+" / "+wizard?.CurrentError+" / "+wizard?.CalibrationInfo.Text+" / "+wizard?.Tracking.Text);
        }
        static void Press(Button b)
        {
            Check(b.IsEnabled,"disabled button "+b.Content);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        static RenderTargetBitmap Snapshot(FrameworkElement source,string file)
        {
            source.UpdateLayout();
            var frame=new RenderTargetBitmap((int)Math.Ceiling(source.ActualWidth),(int)Math.Ceiling(source.ActualHeight),
                                             96,96,PixelFormats.Pbgra32);
            frame.Render(source);
            var png=new PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(frame));
            using var dest=File.Create(file);
            png.Save(dest);
            return frame;
        }

        // Real Windows bitmap conversion and buffer ownership, without
        // opening a sensor. Exercise both BGRA and a native gray format.
        using(var sample=Synthetic.Draw())
        using(var bitmap=SoftwareBitmap.CreateCopyFromBuffer(sample.Bytes.AsBuffer(0,sample.ByteCount),
            BitmapPixelFormat.Bgra8,sample.Width,sample.Height,BitmapAlphaMode.Ignore))
        using(var color=Camera.Copy(bitmap,37))
        using(var gray=SoftwareBitmap.Convert(bitmap,BitmapPixelFormat.Gray8))
        using(var converted=Camera.Copy(gray,99))
        {
            Check(color.Time==37 && color.Bytes.AsSpan(0,color.ByteCount).SequenceEqual(sample.Bytes.AsSpan(0,sample.ByteCount)),
                "WinRT BGRA buffer mismatch");
            Check(converted.Width==640 && converted.Height==480 && converted.Time==99 &&
                converted.Bytes[0]>100 && converted.Bytes[0]==converted.Bytes[2],"WinRT format conversion");
        }
        Mark("Windows SoftwareBitmap BGRA and Gray8 to camera frame (generated data)");
        int opens=0,releases=0,stimulus=0;
        bool available=false,occupied=false;
        runtime.Cameras=()=>Task.FromResult(available ? new[]{new CameraInfo("test","Synthetic • 无物理相机")} : Array.Empty<CameraInfo>());
        runtime.CameraFactory=()=>new SyntheticCamera(()=>opens++,()=>releases++,occupied,()=>Volatile.Read(ref stimulus));
        await StartForUserAsync(false);
        await Until(()=>wizard?.IsLoaded==true,"setup launch");
        var w=wizard!;
        Check(!runtime.Prefs.Complete && w.CurrentStep==0 && runtime.Session==null && opens==0,"privacy gate");
        Snapshot((FrameworkElement)w.Content,Path.Combine(output,"setup.png"));
        Mark("first launch wizard, privacy gate and packaged asset");
        var info=new ExampleInfo { Owner=w };
        info.Show();
        await Until(()=>info.IsLoaded,"sample details");
        Check(info.Legal.Text.Contains("CC0 1.0 Universal") && info.Legal.Text.Length>6000,"sample legal text");
        Snapshot((FrameworkElement)info.Content,Path.Combine(output,"examples.png"));
        info.Close();
        Mark("original sample details, two rendered cards and bundled CC0 text");
#pragma warning disable WPF0001
        ThemeMode=System.Windows.ThemeMode.Dark;
        await Task.Delay(160);
        Snapshot((FrameworkElement)w.Content,Path.Combine(output,"dark.png"));
        ThemeMode=System.Windows.ThemeMode.System;
#pragma warning restore WPF0001
        Press(w.Next);
        await Until(()=>!w.Busy && w.CurrentStep==1,"device check");
        Check(!w.Next.IsEnabled && runtime.Session==null,"absent camera should not pass");
        Mark("no camera blocked");
        available=true; occupied=true;
        Press(w.Refresh);
        await Until(()=>!w.Busy,"busy check");
        Check(!w.Next.IsEnabled && runtime.Session==null && w.CameraResult.Text.Contains("占用"),"camera busy");
        Mark("busy camera blocked, failure explained");
        occupied=false;
        Press(w.Refresh);
        await Until(()=>!w.Busy && w.Next.IsEnabled,"preview: "+w.RuntimeInfo.Text);
        Check(opens==2 && releases==1,"preview cleanup");
        Press(w.Next);
        await Until(()=>!w.Busy && w.CurrentStep==2,"installer");
        Check(runtime.Session==null && !w.Next.IsEnabled && !w.Accept.IsChecked.GetValueOrDefault(),"no model, no consent");
        await using(var stream=File.OpenRead(Path.Combine(weights,ModelStore.PoseName)))
            await runtime.Models.ImportAsync(ModelStore.Pose,stream,null,default);
        w.Accept.IsChecked=true;
        Press(w.Previous);
        await Until(()=>w.CurrentStep==1 && !w.Busy && w.Next.IsEnabled,"back");
        Press(w.Next);
        await Until(()=>w.CurrentStep==2 && !w.Busy && w.Next.IsEnabled,"verified models");
        Snapshot((FrameworkElement)w.Content,Path.Combine(output,"devices.png"));
        Mark("verified packaged face and offline pose import, camera re-open");
        if(!NativeProcessor.Probe().Contains("\nNPU",StringComparison.Ordinal))
        {
            w.FaceDevice.SelectedItem=Backend.NPU;
            Press(w.Next);
            await Until(()=>!w.Busy,"NPU failure",45000);
            Check(w.CurrentStep==2 && w.BackendInfo.Text.Contains("NPU") && runtime.Session==null,
                "missing NPU must not fall back to CPU");
            w.FaceDevice.SelectedItem=Backend.CPU;
            Mark("absent NPU refused by UI, explicitly selected CPU for retry");
        }
        Press(w.Next);
        await Until(()=>!w.Busy,"compile models",60000);
        Check(w.CurrentStep==3,w.CurrentError+" / "+w.BackendInfo.Text);
        Check(runtime.Session!.FaceState.Actual.StartsWith("CPU") && runtime.Session.PoseState.Actual.StartsWith("CPU"),"CPU execution");
        Press(w.Next);
        long lastMark=-1;
        bool Calibrated()
        {
            long now=Environment.TickCount64;
            if(lastMark<0 || now-lastMark>750)
            {
                lastMark=now;
                var s=runtime.Session;
                var f=s?.Face; var p=s?.Pose;
                File.AppendAllText(Path.Combine(output,"timing.txt"),
                    $"sample={w.Samples.Value} face={f?.Milliseconds:F1}ms age={now-f?.Time} pose={p?.Milliseconds:F1}ms age={now-p?.Time} {w.CalibrationInfo.Text}\n");
            }
            return w.Calibrated && w.CurrentStep==4;
        }
        await Until(Calibrated,"calibration");
        Snapshot((FrameworkElement)w.Content,Path.Combine(output,"tracking.png"));
        Mark("synthetic camera -> both actual OpenVINO CPU pipelines -> calibration");
        async Task Follow(int pattern,string label,Func<Rig,bool> matches)
        {
            Volatile.Write(ref stimulus,pattern);
            await Until(()=>matches(w.LastPose),"live "+label,7500);
            await Task.Delay(120);
            Snapshot(w.Stage,Path.Combine(output,"motion-"+label+".png"));
            var r=w.LastPose;
            Mark($"{label} jaw={r.Jaw:F2} funnel={r.Lips.Funnel:F2} pucker={r.Lips.Pucker:F2} stretch={r.Lips.Stretch:F2} close={r.Lips.Close:F2}");
        }
        await Follow(1,"open",r=>r.Jaw>.58f);
        await Follow(2,"round",r=>r.Lips.Funnel>.48f);
        await Follow(3,"wide",r=>r.Lips.Stretch>.4f && r.Jaw<.14f);
        await Follow(4,"sealed",r=>r.Lips.Close>.15f && r.Jaw<.04f);
        await Follow(5,"purse",r=>r.Lips.Pucker>.6f);
        await Follow(6,"left",r=>r.Right.Upper>55 && r.RightEye>.3 && r.LeftEye<.08 && r.Lips.Max<.1);
        w.PreviewMirror.IsChecked=false;
        w.PreviewMirror.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(280);
        Check(w.Flip.ScaleX==1 && w.LastPose.RightEye>.3 && w.LastPose.Right.Upper>55,"preview must not swap anatomy");
        w.MotionMirror.IsChecked=true;
        w.MotionMirror.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Follow(6,"reflected",r=>r.Left.Upper< -55 && r.LeftEye>.3 && r.RightEye<.08);
        w.MotionMirror.IsChecked=false;
        w.MotionMirror.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Follow(7,"absent",r=>runtime.Session?.Face?.Data.Seen==false && runtime.Session?.Pose?.Data.Seen==false &&
            r.LeftEye<.01 && r.RightEye<.01 && Math.Abs(r.Left.Upper+12)<.2 && r.Lips.Max<.01);
        await Follow(0,"neutral",r=>runtime.Session?.Face?.Data.Seen==true && runtime.Session?.Pose?.Data.Seen==true &&
            r.Lips.Max<.03 && r.Jaw<.03);
        Mark("live visual articulation, independent preview/action mirrors, neutral on loss and recovery");
        Press(w.Next);
        await Until(()=>pet?.IsVisible==true,"desk entry");
        var window=pet!;
        Check(wizard==null && window.AllowsTransparency && window.Topmost && window.WindowStyle==WindowStyle.None,"overlay flags");
        Check(!window.ShowInTaskbar && tray?.Visible==true,"tray present");
        using(var again=new Runtime(runtime.DataPath))
            Check(again.Prefs.Usable && !again.Prefs.StartTracking,"persisted restart with camera opt-in off");
        Mark("successful settings reload, transparent borderless topmost overlay");
        render.Stop();
        foreach(string name in new[]{"Mint","Orbit"})
        {
            ChangeModel(Runtime.Bundled(name));
            var rig=Rig.Neutral with {Right=new Arm(.09f,89,165,.11f),RightEye=1,Jaw=.7f,Smile=.8f,Roll=6};
            window.Frame(rig,0,false);
            await Task.Delay(90);
            var bitmap=Snapshot(window.Stage,Path.Combine(output,name+".png"));
            byte[] pixels=new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];
            bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0);
            int clear=0,visible=0;
            for(int i=3;i<pixels.Length;i+=4) { if(pixels[i]==0) clear++; if(pixels[i]>160) visible++; }
            Check(clear>pixels.Length/32 && visible>pixels.Length/64,"transparent alpha coverage "+clear+"/"+visible);
            Mark(name+" switched and rendered, clear pixels "+clear+", visible "+visible);
        }
        double original=window.Zoom;
        window.Resize(original+.2,true);
        Check(window.Zoom>original,"resize");
        window.Left=3; window.Top=4;
        pass.PerformClick();
        Check(window.ClickThrough,"click-through");
        Restore();
        Check(!window.ClickThrough && window.Left!=3,"restore via tray");
        pin.PerformClick();
        Check(!window.Topmost,"toggle topmost");
        Mark("scale, reposition, Win32 pass-through, tray restore, topmost");
        await ToggleAsync();
        Check(runtime.Session==null && releases==opens,"pause and release");
        await ToggleAsync();
        Check(runtime.Session?.BothReady==true,"restart");
        Mark("pause, camera release and restart");
        await ToggleAsync();
        int before=opens;
        var previousRuntime=runtime;
        runtime=new Runtime(previousRuntime.DataPath) {
            Cameras=previousRuntime.Cameras,CameraFactory=previousRuntime.CameraFactory };
        previousRuntime.Dispose();
        await StartForUserAsync(false);
        Check(wizard==null && pet?.IsVisible==true && opens==before && runtime.Session==null,
            "restart must honor camera opt-out");
        await ToggleAsync();
        Check(runtime.Session?.BothReady==true,"restart after reloading settings");
        Mark("settings restart through standard startup, wizard skipped, opt-out respected");
        leave.PerformClick();
        await Until(()=>releases==opens,"quit release");
    }

    sealed class SyntheticCamera(Action started,Action released,bool busy,Func<int> stimulus):ICamera
    {
        CancellationTokenSource? stop;
        Task? work;
        public Task OpenAsync(string id,Action<VideoFrame> frame,Action<Exception> fault,CancellationToken token)
        {
            started();
            if (busy) throw new System.Runtime.InteropServices.COMException("busy",unchecked((int)0x80070020));
            stop=CancellationTokenSource.CreateLinkedTokenSource(token);
            // All frames are generated and borrowed on this private test loop.
            var ct=stop.Token;
            work=Task.Run(async ()=>
            {
                using var neutral=Synthetic.Draw();
                using var open=Synthetic.Draw(jaw:1);
                using var round=Synthetic.Draw(jaw:.56f,mouthWidth:.58f);
                using var wide=Synthetic.Draw(jaw:.18f,mouthWidth:1.42f);
                using var closed=Synthetic.Draw(compression:1);
                using var purse=Synthetic.Draw(jaw:.11f,mouthWidth:.52f);
                using var left=Synthetic.Draw(lift:1,leftBlink:1);
                using var blank=new VideoFrame(640,480,0);
                blank.Bytes.AsSpan().Fill(123);
                VideoFrame[] sequence=[neutral,open,round,wide,closed,purse,left,blank];
                try
                {
                    while(!ct.IsCancellationRequested)
                    {
                        using var copy=new VideoFrame(640,480,Environment.TickCount64);
                        var data=sequence[stimulus()];
                        Buffer.BlockCopy(data.Bytes,0,copy.Bytes,0,data.ByteCount);
                        frame(copy);
                        await Task.Delay(65,ct);
                    }
                }
                catch(OperationCanceledException) { }
                catch(Exception ex) { fault(ex); }
            });
            return Task.CompletedTask;
        }
        public async ValueTask DisposeAsync()
        {
            stop?.Cancel();
            if(work!=null) await work;
            stop?.Dispose();
            released();
        }
    }
}
