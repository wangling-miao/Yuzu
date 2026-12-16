using System.Diagnostics;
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
            png.Frames.Add(BitmapFrame.Create(frame));
            using var dest=File.Create(file);
            png.Save(dest);
            return frame;
        }

        int opens=0,releases=0;
        bool available=false,occupied=false;
        runtime.Cameras=()=>Task.FromResult(available ? new[]{new CameraInfo("test","Synthetic • 无物理相机")} : Array.Empty<CameraInfo>());
        runtime.CameraFactory=()=>new SyntheticCamera(()=>opens++,()=>releases++,occupied);
        await ConfigureAsync();
        await Until(()=>wizard?.IsLoaded==true,"setup launch");
        var w=wizard!;
        Check(!runtime.Prefs.Complete && w.CurrentStep==0 && runtime.Session==null && opens==0,"privacy gate");
        Snapshot((FrameworkElement)w.Content,Path.Combine(output,"setup.png"));
        Mark("first launch wizard, privacy gate and packaged asset");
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
        leave.PerformClick();
        await Until(()=>releases==opens,"quit release");
    }

    sealed class SyntheticCamera(Action started,Action released,bool busy):ICamera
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
                using var data=Synthetic.Draw();
                try
                {
                    while(!ct.IsCancellationRequested)
                    {
                        using var copy=new VideoFrame(640,480,Environment.TickCount64);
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
