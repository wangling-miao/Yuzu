using System.Runtime.InteropServices;
using Yuzu.Core;

namespace Yuzu.Tests;

internal static class RecoveryTests
{
    static void Check(bool ok,string message)
    {
        if(!ok) throw new InvalidOperationException(message);
    }

    static async Task<Exception> Failure(Task operation)
    {
        try { await operation; }
        catch(Exception ex) { return ex; }
        throw new InvalidOperationException("expected a failure");
    }

    // Deliver one full chunk, then fail the next read after a write has succeeded.
    sealed class Interrupted(IOException error,Action? interrupt=null):MemoryStream(new byte[65536])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default)
        {
            if(Position<Length) return base.ReadAsync(buffer,token);
            interrupt?.Invoke();
            throw error;
        }
    }

    sealed class Transport:HttpMessageHandler
    {
        public int Calls { get; private set; }
        public required Func<Stream> Body { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Calls++;
            var stream=Body();
            var content=new StreamContent(stream);
            if(stream is Interrupted) content.Headers.ContentLength=131072;
            return Task.FromResult(new HttpResponseMessage { RequestMessage=request,Content=content });
        }
    }

    static async Task Download(string root,string? models)
    {
        var package=ModelStore.Palm;
        string cache=Path.Combine(root,"cache");
        var ended=new HttpIOException(HttpRequestError.ResponseEnded,"response ended after 65536 bytes");
        var transport=new Transport { Body=()=>new Interrupted(ended) };
        using var client=new HttpClient(transport);
        var store=new ModelStore(root,cache,client);
        Task Fetch(CancellationToken token=default)=>store.DownloadAsync(package,null,token);
        void Empty()=>Check(store.Inspect().PalmFile==null && !Directory.EnumerateFileSystemEntries(cache).Any(),
            "partial model or staging files left behind");

        var failure=await Failure(Fetch());
        Empty();
        Check(transport.Calls==1 && failure is HttpRequestException && failure.InnerException==ended,
            $"interrupted HTTP body must report a download failure, got {failure.GetType().Name}");
        var reset=new IOException("connection reset");
        transport.Body=()=>new Interrupted(reset);
        Check((await Failure(Fetch())) is HttpRequestException { InnerException:var cause } && cause==reset,
            "connection reset during body read");
        using var local=new Interrupted(reset);
        Check(await Failure(store.ImportAsync(package,local,null,default))==reset,"local import error reclassified");
        using var cancel=new CancellationTokenSource();
        transport.Body=()=>new Interrupted(reset,cancel.Cancel);
        Check(await Failure(Fetch(cancel.Token)) is OperationCanceledException,"cancel during a read");
        transport.Body=()=>new MemoryStream([1,2,3]);
        Check(await Failure(Fetch()) is InvalidDataException,"checksum failure reclassified");
        Empty();
        string blocked=Path.Combine(root,"file");
        File.WriteAllText(blocked,"occupied");
        var unwritable=new ModelStore(root,blocked,client);
        Check(await Failure(unwritable.DownloadAsync(package,null,default)) is IOException,"cache error reclassified");
        Console.WriteLine("PASS interrupted HTTP body, local import, cancellation, checksum, cache IO and cleanup");

        if(models==null) return;
        string name=package.Files.Keys.Single();
        transport.Body=()=>File.OpenRead(Path.Combine(models,name));
        await Fetch();
        string installed=Path.Combine(cache,name);
        Check(store.Inspect().PalmFile==installed,"manual retry did not install a verified model");
        if(OperatingSystem.IsWindows())
        {
            // Hold the verified target open without delete sharing. The staging write
            // succeeds, but the final replacement must still report a file error.
            using var locked=File.OpenRead(installed);
            var error=await Failure(Fetch());
            Check(error is IOException or UnauthorizedAccessException,$"locked destination returned {error.GetType().Name}");
            Console.WriteLine($"PASS locked destination remains a file error ({error.GetType().Name})");
        }
        transport.Body=()=>new Interrupted(ended);
        Check(await Failure(Fetch()) is HttpRequestException && store.Inspect().PalmFile==installed &&
            Directory.EnumerateFileSystemEntries(cache).Single()==installed,"interruption displaced a verified model");
        Console.WriteLine("PASS manual retry, verified palm model kept after another interruption");
    }

    sealed class Processor:IProcessor
    {
        public string Actual=>"CPU";
        public Observation Infer(VideoFrame frame)=>new() { Present=1,Confidence=1 };
        public void Dispose() { }
    }

    static async Task Camera(string root)
    {
        string file=Path.Combine(root,"settings.json");
        var prefs=new Preferences { Complete=true,CameraId="usb-A",Mode=TrackingMode.Wrist,
            Face=Backend.CPU,Pose=Backend.CPU,Hand=Backend.CPU,TrackFingers=false,TrackTongue=false,
            AvatarPath="avatar.glb",Zero=new() { ClosedL=.60f,ClosedR=.55f } };
        prefs.Save(file);
        var busy=new FakeCamera(new COMException("busy",unchecked((int)0x80070020)));
        await using(var failed=new CaptureSession(busy))
        {
            var error=await Failure(failed.OpenAsync(prefs.CameraId));
            Check(CameraErrors.Describe(error).Contains("占用") && failed.LastFrame<0,"busy camera reported ready");
        }
        Check(busy.Released==1 && busy.Opened is ["usb-A"],"busy handle release or unexpected retry");

        async Task Start(CaptureSession session,FakeCamera camera,long stamp)
        {
            var saved=Preferences.Load(file);
            Check(saved==prefs && saved.Usable,"profile or calibration changed");
            await session.OpenAsync(saved.CameraId);
            await session.EnableAsync(saved,(_,_)=>new Processor());
            camera.Send(stamp);
            using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while(session.Face?.Time!=stamp || session.Pose?.Time!=stamp || session.Palm?.Time!=stamp)
                await Task.Delay(10,limit.Token);
            Check(session.ReadyFor(saved) && session.Problem(stamp)==null && camera.Opened is ["usb-A"],
                "manual restart without fresh tracking on the saved device");
        }
        var first=new FakeCamera();
        await using(var live=new CaptureSession(first))
        {
            await Start(live,first,100);
            Check(live.Problem(3301)!=null,"silent stall undetected");
            first.Drop();
            first.Send(200);
            Check(live.Problem(200)!=null && live.LastFrame==100,"late frame hid stream loss");
        }
        var next=new FakeCamera();
        var restarted=new CaptureSession(next);
        await using(restarted)
        {
            await Start(restarted,next,4000);
            first.Send(4100);
            Check(first.Released==1 && restarted.LastFrame==4000,"old camera affected new session");
        }
        next.Send(4200);
        Check(restarted.LastFrame==4000 && next.Released==1 && next.Opened.Count==1 &&
            Preferences.Load(file)==prefs,"stop or profile");
        Console.WriteLine("PASS busy camera, manual retry, stall, disconnect, late frames and fresh wrist tracking");
    }

    public static async Task Run(string? models)
    {
        var root=Directory.CreateTempSubdirectory("yuzu-recovery-");
        try
        {
            await Camera(root.FullName);
            await Download(root.FullName,models);
        }
        finally { root.Delete(true); }
    }
}
