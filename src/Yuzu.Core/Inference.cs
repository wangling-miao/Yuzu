using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;

namespace Yuzu.Core;

public enum Pipeline { Face = 1, Pose = 2, Palm = 3, Tongue = 4, Hand = 5 }
// Explicit values preserve existing profiles.
public enum Backend { CPU=0, NPU=1, Auto=2, AMD=3 }

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly record struct Joint(float X, float Y, float Score)
{
    public bool Visible => Score >= .48f && float.IsFinite(X) && float.IsFinite(Y);
    public float Distance(Joint other) => float.Hypot(X - other.X, Y - other.Y);
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly record struct LipInput(float Funnel, float Pucker, float StretchLeft, float StretchRight,
                                       float Close, float Press, float Width, float Gap);

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly record struct PalmShape(Joint Middle, float Size);

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly record struct Features(Joint Chin, float FaceWidth, PalmShape First, PalmShape Second);

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly record struct TongueInput(float Score, float Extension, float Horizontal, float Vertical,
    float RootX=0, float RootY=0, float TipX=0, float TipY=0);

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly record struct FrameMetrics(float RawJaw,float LeftGap,float RightGap,float EyeSpanPixels,
                                            float DetailMilliseconds,uint DetailCount,float InnerBand=0,float BandQuality=0);

[InlineArray(21)]
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct Points21
{
    Vector3 element;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct HandInput
{
    public float Score, SubjectLeft;
    public Points21 Image, World;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct Observation
{
    public uint Present;
    public float Confidence, Yaw, Pitch, Roll, BlinkLeft, BlinkRight, Jaw, Smile;
    public Joint Nose, ShoulderL, ShoulderR, ElbowL, ElbowR, WristL, WristR;
    public LipInput Lips;
    public Features Geometry;
    public TongueInput Tongue;
    public HandInput FirstHand, SecondHand;
    public FrameMetrics Metrics;
    public readonly bool Seen => Present == 1 && Confidence >= .45f;
}

public sealed record Sample(Observation Data, long Time, double Milliseconds = 0, int Width = 0, int Height = 0,
                            double RateHz = 0)
{
    // Width==0 is reserved for coordinate-only test inputs.
    public bool Contains(Joint point,float minScore=.55f) => point.Visible && point.Score>=minScore &&
        (Width==0 || point.X>=0 && point.X<Width && point.Y>=0 && point.Y<Height);
    // Time is the camera exposure timestamp, not when inference completed.
    // Give slow devices their measured inference latency, with a hard ceiling.
    public bool Current(long now,int lifetime) =>
        now-Time>=0 && now-Time<=Math.Min(900,lifetime+Math.Clamp(Milliseconds,0,600));
}
public interface IProcessor : IDisposable
{
    string Actual { get; }
    DeviceState Status=>new(Actual);
    Observation Infer(VideoFrame frame);
}

public sealed class NativeProcessor : SafeHandleZeroOrMinusOneIsInvalid, IProcessor
{
    const string Dll = "yuzu_tracker";
    const uint Abi = 1;
    const int Capacity = 4096;
    readonly byte[] message = new byte[Capacity];
    public string Actual { get; }
    public Pipeline Kind { get; }
    NativeProcessor? detail;
    public string? DetailDevice => detail?.Actual;

    // Only during construction, before ownership is transferred to a lane.
    // A safe-handle reference to this object also pins its child lifetime.
    internal void Attach(NativeProcessor child)
    {
        if ((Kind, child.Kind) is not ((Pipeline.Face,Pipeline.Tongue) or (Pipeline.Palm,Pipeline.Hand)) ||
            detail!=null || child.IsInvalid || child.IsClosed || IsClosed)
            throw new InvalidOperationException("跟踪模型组合不正确");
        detail=child;
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern uint yz_abi();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern int yz_probe([Out] byte[] message, uint capacity);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern int yz_create(uint abi, Pipeline kind,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string device, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        out IntPtr result, [Out] byte[] message, uint capacity);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern int yz_amd_create(uint abi,AmdProvider provider,Pipeline kind,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path,out IntPtr result,[Out] byte[] message,uint capacity);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern uint yz_sample_bytes();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern uint yz_motion_bytes();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern uint yz_live_bytes();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern int yz_run_live(NativeProcessor engine, IntPtr child, byte[] bgra, uint bytes, int width, int height, int stride,
        out Observation result, uint size, [Out] byte[] message, uint capacity);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern void yz_destroy(IntPtr engine);

    static string Decode(byte[] bytes) => Encoding.UTF8.GetString(bytes.AsSpan(0, Array.IndexOf(bytes, (byte)0)));
    static void CheckAbi()
    {
        if (yz_abi() != Abi || yz_sample_bytes()!=152 || yz_motion_bytes()!=200 || yz_live_bytes()!=1288 ||
            Unsafe.SizeOf<Observation>()!=1288 || Marshal.SizeOf<Observation>() !=1288 ||
            Marshal.OffsetOf<Observation>(nameof(Observation.Metrics)).ToInt32()!=1256 ||
            Marshal.SizeOf<Points21>()!=252 || Marshal.SizeOf<HandInput>()!=512 ||
            Marshal.OffsetOf<Observation>(nameof(Observation.FirstHand)).ToInt32()!=232 ||
            Marshal.OffsetOf<Observation>(nameof(Observation.SecondHand)).ToInt32()!=744 ||
            Marshal.OffsetOf<Observation>(nameof(Observation.Tongue)).ToInt32()!=200 ||
            Marshal.OffsetOf<Observation>(nameof(Observation.Geometry)).ToInt32()!=152 ||
            Marshal.OffsetOf<Observation>(nameof(Observation.Lips)).ToInt32() != 120 ||
            Marshal.OffsetOf<Observation>(nameof(Observation.Nose)).ToInt32() != 36)
            throw new InvalidDataException("推理库与程序版本不匹配，请重新完整解压。");
    }
    public static string Probe()
    {
        CheckAbi();
        var text = new byte[Capacity];
        if (yz_probe(text, Capacity) != 0) throw new InvalidOperationException(Decode(text));
        return Decode(text);
    }

    internal NativeProcessor(Pipeline kind,AmdProvider provider,string path) : base(true)
    {
        CheckAbi();
        Kind=kind;
        if(yz_amd_create(Abi,provider,kind,Path.GetFullPath(path),out var ptr,message,Capacity)!=0)
            throw new InvalidOperationException(Decode(message));
        SetHandle(ptr);
        Actual=Decode(message);
    }

    public NativeProcessor(Pipeline kind, Backend backend, string path) : base(true)
    {
        CheckAbi();
        Kind=kind;
        if(backend is not (Backend.CPU or Backend.NPU))
            throw new ArgumentException("请通过设备检查选择后端");
        if (yz_create(Abi, kind, backend.ToString(), Path.GetFullPath(path), out var ptr, message, Capacity) != 0)
            throw new InvalidOperationException(Decode(message));
        SetHandle(ptr);
        Actual = Decode(message);
    }

    public Observation Infer(VideoFrame frame)
    {
        if (yz_run_live(this, detail?.DangerousGetHandle()??IntPtr.Zero, frame.Bytes, (uint)frame.ByteCount, frame.Width, frame.Height, frame.Stride,
            out var output, (uint)Marshal.SizeOf<Observation>(), message, Capacity) != 0)
            throw new InvalidOperationException(Decode(message));
        return output;
    }

    protected override bool ReleaseHandle()
    {
        detail?.Dispose();
        yz_destroy(handle);
        return true;
    }
}

// The camera writes once and transfers one reference to the session. The preview
// and independent inference queues can share this memory. The final owner clears it.
public sealed class VideoFrame : IDisposable
{
    public byte[] Bytes { get; }
    public int Width { get; }
    public int Height { get; }
    public int Stride => Width * 4;
    public int ByteCount => Stride * Height;
    public long Time { get; }
    int owners = 1;

    public VideoFrame(int width, int height, long time)
    {
        if (width is < 1 or > 8192 || height is < 1 or > 8192) throw new ArgumentOutOfRangeException(nameof(width));
        Width = width;
        Height = height;
        Time = time;
        Bytes = ArrayPool<byte>.Shared.Rent(ByteCount);
    }
    internal VideoFrame Retain()
    {
        Interlocked.Increment(ref owners);
        return this;
    }
    public void Dispose()
    {
        var left = Interlocked.Decrement(ref owners);
        if (left == 0) ArrayPool<byte>.Shared.Return(Bytes, clearArray: true);
        else if (left < 0) throw new ObjectDisposedException(nameof(VideoFrame));
    }
}

// A slow model may drop work, but can never form a queue of old camera images.
public sealed class InferenceLane : IAsyncDisposable
{
    readonly Channel<VideoFrame> pending = Channel.CreateBounded<VideoFrame>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
        static dropped => dropped.Dispose());
    readonly Task worker;
    volatile int period;
    public void SetRate(int rate)=>period=1000/Math.Clamp(rate,1,60);
    long next;
    volatile bool closed;
    volatile Sample? latest;
    volatile DeviceState state;
    public Sample? Latest => latest;
    public DeviceState State => state;

    public InferenceLane(IProcessor processor, int framesPerSecond, Action? completedResult=null,
                         Sample? bridge=null,long after=-1)
    {
        period = 1000 / Math.Clamp(framesPerSecond, 1, 60);
        state=processor.Status;
        // Preserve the original capture time on the brief hand-off. Only
        // numeric results may bridge. Never requeue a trial or old frame.
        latest=bridge is null?null:bridge with { RateHz=0, Milliseconds=0 };
        next=after+1;
        worker = Task.Run(async () =>
        {
            try
            {
                // Throughput is measured at completion, not inferred from
                // latency or the configured cap. Store counters only.
                long interval=0;
                int completed=0;
                double hz=0;
                await foreach (var frame in pending.Reader.ReadAllAsync().ConfigureAwait(false))
                {
                    using (frame)
                    {
                        if (closed) continue;
                        var start = System.Diagnostics.Stopwatch.GetTimestamp();
                        var observation = processor.Infer(frame);
                        long ended=System.Diagnostics.Stopwatch.GetTimestamp();
                        if(interval==0) interval=ended;
                        else
                        {
                            completed++;
                            double elapsed=System.Diagnostics.Stopwatch.GetElapsedTime(interval,ended).TotalSeconds;
                            if(elapsed>=1.25)
                            {
                                hz=completed/elapsed;
                                interval=ended;
                                completed=0;
                            }
                        }
                        latest = new(observation, frame.Time,
                            System.Diagnostics.Stopwatch.GetElapsedTime(start,ended).TotalMilliseconds,frame.Width,frame.Height,hz);
                    }
                    if(!closed) completedResult?.Invoke();
                }
            }
            catch (Exception ex)
            {
                latest = null;
                state = new("", $"{processor.Actual} 推理中断 · {ex.Message}");
            }
            finally
            {
                closed = true;
                pending.Writer.TryComplete();
                while (pending.Reader.TryRead(out var frame)) frame.Dispose();
                processor.Dispose();
            }
        });
    }
    public void Offer(VideoFrame frame)
    {
        if (closed || frame.Time < next) return;
        next = frame.Time + period;
        if (!pending.Writer.TryWrite(frame.Retain())) frame.Dispose();
    }
    public async ValueTask DisposeAsync()
    {
        closed = true;
        pending.Writer.TryComplete();
        await worker.ConfigureAwait(false);
    }
}
