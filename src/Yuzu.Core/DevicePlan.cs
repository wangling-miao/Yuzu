namespace Yuzu.Core;

public sealed record DeviceAvailability(bool Intel,bool Amd,string? IntelReason=null,string? AmdReason=null)
{
    public static DeviceAvailability FromProbe(string report,bool amd=false,string? amdReason=null)
    {
        bool intel=report.Split('\n',StringSplitOptions.TrimEntries)
            .Any(s=>Devices.Family(s.Split(' ',2)[0])==Backend.NPU);
        return new(intel,amd,intel?null:"找不到 Intel NPU",amdReason);
    }
}

public static class Devices
{
    public static string Label(this Backend value)=>value switch {
        Backend.Auto=>"自动",Backend.NPU=>"Intel NPU",Backend.AMD=>"AMD NPU",Backend.CPU=>"CPU",
        _=>throw new ArgumentOutOfRangeException(nameof(value))
    };
    public static string Label(this Pipeline value)=>value switch {
        Pipeline.Face=>"面部", Pipeline.Pose=>"上半身", Pipeline.Palm=>"掌检测", Pipeline.Hand=>"手指",
        Pipeline.Tongue=>"舌部", _=>throw new ArgumentOutOfRangeException(nameof(value))
    };
    public static Backend? Family(string name)
    {
        static bool Device(string s,string text)=>s==text ||
            s.StartsWith(text+".",StringComparison.Ordinal) && s.Length>text.Length+1 &&
            s[(text.Length+1)..].All(char.IsAsciiDigit);
        var parts=name.Split([',','/'],StringSplitOptions.TrimEntries);
        if(parts.All(s=>Device(s,"CPU"))) return Backend.CPU;
        if(parts.All(s=>Device(s,"NPU"))) return Backend.NPU;
        const string prefix="AMD NPU (Vitis AI · ", suffix=" nodes)";
        if(parts.All(s=>s.StartsWith(prefix,StringComparison.Ordinal) && s.EndsWith(suffix,StringComparison.Ordinal) &&
            s.Length>prefix.Length+suffix.Length &&
            int.TryParse(s.AsSpan(prefix.Length,s.Length-prefix.Length-suffix.Length),
                System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out int count) &&
            count>0)) return Backend.AMD;
        return null;
    }
    public static Backend For(this Preferences p,Pipeline kind)=>kind switch {
        Pipeline.Face=>p.Face, Pipeline.Pose=>p.Pose, Pipeline.Palm=>p.Hand,
        Pipeline.Hand=>p.FingerDevice??p.Hand, Pipeline.Tongue=>p.TongueDevice??p.Face,
        _=>throw new ArgumentOutOfRangeException(nameof(kind))
    };
    public static Preferences Change(this Preferences p,Pipeline group,Backend device)=>group switch {
        Pipeline.Face=>p with { Face=device,TongueDevice=null },
        Pipeline.Pose=>p with { Pose=device },
        Pipeline.Palm=>p with { Hand=device,FingerDevice=null },
        _=>throw new ArgumentException("请选择面部、上半身或手部")
    };
    public static Pipeline? Detail(this Preferences p,Pipeline group)=>group switch {
        Pipeline.Face when p.TrackTongue=>Pipeline.Tongue,
        Pipeline.Palm when p.UsesFingers=>Pipeline.Hand,
        _=>null
    };
    public static bool Enabled(this Preferences p,Pipeline group)=>group switch {
        Pipeline.Face=>true, Pipeline.Pose=>p.Mode!=TrackingMode.Face, Pipeline.Palm=>p.NeedsPalm, _=>false
    };
    public static int Rate(this Preferences p,Pipeline group)=>group switch {
        Pipeline.Face=>p.FaceRate,Pipeline.Pose=>p.PoseRate,Pipeline.Palm=>CaptureSession.PalmRate(p),
        _=>throw new ArgumentOutOfRangeException(nameof(group))
    };
}

public sealed record DeviceState(string Actual,string? Error=null,string? Reason=null,DeviceState? Detail=null)
{
    public bool Ready=>Actual.Length>0 && Error==null && (Detail==null || Detail.Ready);
    public Backend? Device=>Devices.Family(Actual);
    public bool Mixed=>Detail is {Ready:true} child && child.Device!=Device;
    public string Short=>Device==Backend.AMD ? "AMD NPU" : Device==Backend.NPU ? "Intel "+Actual : Actual;
    public override string ToString()=>Error??(Ready?Actual:"未启动");
    public string Describe(Pipeline group)
    {
        if(!Ready) return ToString();
        if(Detail==null) return Short;
        string extra=group==Pipeline.Face?"舌部":"手指";
        string prefix=Mixed?"混合 · ":"";
        return $"{prefix}{group.Label()} {Short} · {extra} {Detail.Short}";
    }
    public IEnumerable<string> Notes(Pipeline group)
    {
        if(!string.IsNullOrEmpty(Reason)) yield return $"{group.Label()} · {Short} · {Reason}";
        if(Detail?.Reason!=null) yield return $"{(group==Pipeline.Face?"舌部":"手指")} · {Detail.Short} · {Detail.Reason}";
    }
}

public static class DevicePlan
{
    // The callback must compile, query provider placement and run a valid
    // warm-up before returning. Discovery only controls the order of attempts.
    public static (T Processor,DeviceState State) Choose<T>(Pipeline kind,Backend request,
        DeviceAvailability available,Func<Backend,T> compile) where T:class,IProcessor
    {
        var attempts=new List<Backend>();
        if(request==Backend.Auto)
        {
            if(available.Intel) attempts.Add(Backend.NPU);
            if(available.Amd) attempts.Add(Backend.AMD);
            attempts.Add(Backend.CPU);
        }
        else if(Enum.IsDefined(request)) attempts.Add(request);
        else throw new ArgumentOutOfRangeException(nameof(request));

        var failures=new List<string>();
        foreach(var target in attempts)
        {
            T? worker=null;
            try
            {
                if(target==Backend.NPU && !available.Intel)
                    throw new InvalidOperationException(available.IntelReason??"找不到 Intel NPU");
                if(target==Backend.AMD && !available.Amd)
                    throw new InvalidOperationException(available.AmdReason??"请先在设置中检查 AMD NPU");
                worker=compile(target);
                if(Devices.Family(worker.Actual)!=target)
                    throw new InvalidOperationException("返回了其他执行设备 "+worker.Actual);
                string? reason=failures.Count>0 ? string.Join("\n",failures) : null;
                if(request==Backend.Auto && target==Backend.CPU && reason==null)
                    reason=available.AmdReason??available.IntelReason??"未检测到可用的 NPU";
                return (worker,new DeviceState(worker.Actual,Reason:reason));
            }
            catch(Exception ex)
            {
                worker?.Dispose();
                if(ex is OperationCanceledException or OutOfMemoryException) throw;
                failures.Add(target.Label()+" · "+ex.Message);
            }
        }
        throw new InvalidOperationException($"{kind.Label()}启动失败\n"+string.Join("\n",failures));
    }

    public static IProcessor Open(Pipeline group,Preferences settings,Installed paths,
                                  DeviceAvailability availability,AmdProvider? amd=null)
    {
        if(!settings.Enabled(group)) throw new InvalidOperationException("这项跟踪已关闭");
        if(group==Pipeline.Pose && settings.PoseModel!=paths.Variant)
            throw new InvalidOperationException("姿态模型与所选档位不匹配");
        (NativeProcessor Processor,DeviceState State) Start(Pipeline kind)=>
            Choose(kind,settings.For(kind),availability,device=>device switch {
                Backend.AMD when amd!=null=>new NativeProcessor(kind,amd,paths.OnnxPath(kind)),
                Backend.AMD=>throw new InvalidOperationException("请先连接 AMD NPU"),
                _=>new NativeProcessor(kind,device,paths.PathFor(kind))
            });
        var primary=Start(group);
        NativeProcessor? pending=null;
        try
        {
            var state=primary.State;
            if(settings.Detail(group) is { } kind)
            {
                var child=Start(kind);
                pending=child.Processor;
                primary.Processor.Attach(pending);
                pending=null;
                state=state with { Detail=child.State };
            }
            return new Configured(primary.Processor,state);
        }
        catch { pending?.Dispose(); primary.Processor.Dispose(); throw; }
    }
    sealed class Configured(NativeProcessor native,DeviceState state):IProcessor
    {
        public string Actual=>state.Actual;
        public DeviceState Status=>state;
        public Observation Infer(VideoFrame frame)=>native.Infer(frame);
        public void Dispose()=>native.Dispose();
    }
}
