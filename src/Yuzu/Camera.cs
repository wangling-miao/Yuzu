using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace Yuzu;

internal sealed class Camera : ICamera
{
    MediaCapture? capture;
    MediaFrameReader? reader;
    Action<VideoFrame>? receive;
    Action<Exception>? failed;
    int busy;
    volatile bool closed;

    public static async Task<CameraInfo[]> ListAsync()
    {
        var devices=await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
        return devices.Where(d=>d.IsEnabled).Select(d=>new CameraInfo(d.Id,d.Name)).ToArray();
    }

    public async Task OpenAsync(string id, Action<VideoFrame> frame, Action<Exception> fault,
                                CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        receive=frame;
        failed=fault;
        var c=capture=new MediaCapture();
        c.Failed+=CaptureFailed;
        // Called from the foreground STA so the system can display a consent prompt.
        await c.InitializeAsync(new MediaCaptureInitializationSettings {
            VideoDeviceId=id, StreamingCaptureMode=StreamingCaptureMode.Video,
            MemoryPreference=MediaCaptureMemoryPreference.Cpu,
            SharingMode=MediaCaptureSharingMode.SharedReadOnly
        });
        cancellation.ThrowIfCancellationRequested();
        var source=c.FrameSources.Values
            .Where(x=>x.Info.SourceKind==MediaFrameSourceKind.Color)
            .OrderByDescending(x=>x.Info.MediaStreamType==MediaStreamType.VideoPreview)
            .FirstOrDefault() ?? throw new InvalidOperationException("该设备没有彩色视频流。");
        var format=source.CurrentFormat.VideoFormat;
        var ratio=Math.Min(1, 960.0/Math.Max(format.Width,format.Height));
        var output=new BitmapSize {
            Width=(uint)Math.Max(2,(int)(format.Width*ratio)&~1),
            Height=(uint)Math.Max(2,(int)(format.Height*ratio)&~1)
        };
        // Request a small BGRA frame first. Some sensor drivers reject resizing
        // or conversion only at StartAsync, so retry format failures there too.
        for (int mode=0;mode<3;mode++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (closed) throw new OperationCanceledException(cancellation);
            MediaFrameReader next;
            try
            {
                next=mode switch
                {
                    0=>await c.CreateFrameReaderAsync(source,MediaEncodingSubtypes.Bgra8,output),
                    1=>await c.CreateFrameReaderAsync(source,MediaEncodingSubtypes.Bgra8),
                    _=>await c.CreateFrameReaderAsync(source)
                };
            }
            catch(Exception ex) when (mode<2 && ex is ArgumentException or NotSupportedException or System.Runtime.InteropServices.COMException)
            {
                continue;
            }
            if (closed || cancellation.IsCancellationRequested)
            {
                next.Dispose();
                throw new OperationCanceledException(cancellation);
            }
            reader=next;
            next.AcquisitionMode=MediaFrameReaderAcquisitionMode.Realtime;
            next.FrameArrived+=Arrived;
            var status=await next.StartAsync();
            if (status==MediaFrameReaderStartStatus.Success) return;
            if (closed || cancellation.IsCancellationRequested) throw new OperationCanceledException(cancellation);
            if (status!=MediaFrameReaderStartStatus.OutputFormatNotSupported || mode==2)
                throw status==MediaFrameReaderStartStatus.ExclusiveControlNotAvailable ?
                    new System.Runtime.InteropServices.COMException(status.ToString(),unchecked((int)0x80070020)) :
                    new InvalidOperationException($"摄像头启动失败 ({status})。");
            next.FrameArrived-=Arrived;
            reader=null;
            next.Dispose();
        }
    }

    void CaptureFailed(MediaCapture sender, MediaCaptureFailedEventArgs args)
    {
        if (!closed) failed?.Invoke(new System.Runtime.InteropServices.COMException(args.Message,unchecked((int)args.Code)));
    }

    internal static VideoFrame Copy(SoftwareBitmap bitmap,long timestamp)
    {
        using var converted=bitmap.BitmapPixelFormat==BitmapPixelFormat.Bgra8 ? null
            : SoftwareBitmap.Convert(bitmap,BitmapPixelFormat.Bgra8,BitmapAlphaMode.Ignore);
        var f=new VideoFrame(bitmap.PixelWidth,bitmap.PixelHeight,timestamp);
        try
        {
            (converted??bitmap).CopyToBuffer(f.Bytes.AsBuffer(0,f.ByteCount));
            return f;
        }
        catch { f.Dispose(); throw; }
    }

    void Arrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        if (closed || Interlocked.Exchange(ref busy,1)!=0) return;
        try
        {
            using var reference=sender.TryAcquireLatestFrame();
            using var bitmap=reference?.VideoMediaFrame?.SoftwareBitmap;
            if (bitmap==null) return;
            using var f=Copy(bitmap,Environment.TickCount64);
            if (!closed) receive?.Invoke(f);
        }
        catch (Exception ex) { if (!closed) failed?.Invoke(ex); }
        finally { Volatile.Write(ref busy,0); }
    }

    public async ValueTask DisposeAsync()
    {
        if (closed) return;
        closed=true;
        receive=null; failed=null;
        var r=reader; reader=null;
        var c=capture; capture=null;
        try
        {
            if (c!=null) c.Failed-=CaptureFailed;
            if (r!=null)
            {
                r.FrameArrived-=Arrived;
                try { await r.StopAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (Exception) { /* Removing a USB camera invalidates the reader. */ }
            }
        }
        finally { try { r?.Dispose(); } finally { c?.Dispose(); } }
    }
}
