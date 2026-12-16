using System.Net.Http;
using System.Runtime.InteropServices;

namespace Yuzu;

internal sealed class Runtime : IDisposable
{
    readonly HttpClient http;
    readonly string settings;
    public string DataPath { get; }
    public ModelStore Models { get; }
    public Preferences Prefs { get; set; }
    public CaptureSession? Session { get; private set; }
    LiveMotion motion=new(()=>default);
    public Func<ICamera> CameraFactory { get; set; }=()=>new Camera();
    public Func<Task<CameraInfo[]>> Cameras { get; set; }=Camera.ListAsync;
    readonly WindowsMl winml;
    public AmdStatus? Amd { get; private set; }
    public DeviceAvailability Available { get; private set; }=new(false,false);
    public string IntelReport { get; private set; }="";
    public async Task DetectAsync(CancellationToken token=default,IProgress<double>? consentedDownload=null)
    {
        var report=await Task.Run(NativeProcessor.Probe,token);
        AmdStatus amd=consentedDownload==null?await winml.ProbeAsync(token):
            await winml.AcquireWithConsentAsync(consentedDownload,token);
        token.ThrowIfCancellationRequested();
        IntelReport=report;
        Amd=amd;
        Available=amd.Combine(report);
    }
    public static string Bundled(string name) => Path.Combine(AppContext.BaseDirectory,"Characters",name+".glb");
    public static string DefaultModel => Bundled("Mint");
    public static string ModelPath(Preferences prefs) => string.IsNullOrEmpty(prefs.AvatarPath)?DefaultModel:prefs.AvatarPath;
    public Runtime(string? data=null,HttpMessageHandler? transport=null)
    {
        http=new(transport??new HttpClientHandler {UseCookies=false,MaxAutomaticRedirections=6})
            {Timeout=Timeout.InfiniteTimeSpan};
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Yuzu-Desktop");
        DataPath=data??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"YuzuDesktopPet");
        winml=new(Path.Combine(DataPath,"backends"));
        settings=Path.Combine(DataPath,"settings.json");
        Prefs=Preferences.Load(settings);
        Models=new(Path.Combine(AppContext.BaseDirectory,"models"),Path.Combine(DataPath,"models"),http);
    }
    public void Save(Preferences prefs)
    {
        prefs.Save(settings);
        Prefs=prefs;
    }
    public async Task OpenAsync(string id, bool show, CancellationToken token=default)
    {
        await StopAsync();
        token.ThrowIfCancellationRequested();
        var next=new CaptureSession(CameraFactory()) { ShowPreview=show };
        Session=next;
        try { await next.OpenAsync(id,token); }
        catch
        {
            if (Session==next) await StopAsync();
            throw;
        }
    }
    public async Task TrackAsync(Preferences selected,CancellationToken token=default)
    {
        var current=Session??throw new InvalidOperationException("请先打开摄像头");
        var paths=await Task.Run(()=>Models.Inspect(selected.PoseModel),token);
        if(!paths.ReadyFor(selected)) throw new InvalidDataException("找不到已选模型。请在设置中检查文件。");
        await DetectAsync(token);
        token.ThrowIfCancellationRequested();
        if (current!=Session) throw new OperationCanceledException();
        var next=new LiveMotion(()=>(current.Face,current.Pose,current.Palm));
        motion=next;
        var devices=Available;
        var amd=Amd?.Provider;
        await current.EnableAsync(selected,(kind,_)=>DevicePlan.Open(kind,selected,paths,devices,amd),next.PalmCompleted);
        token.ThrowIfCancellationRequested();
        if (!current.ReadyFor(selected))
            throw new InvalidOperationException(string.Join("  ",new[]{current.FaceState.Error,current.PoseState.Error,current.PalmState.Error}.Where(x=>x!=null)));
    }
    // The chosen group is merged into the current preferences at commit
    // time, so a concurrent drag or change of character cannot be lost.
    public async Task<DeviceState> ChangeAsync(Pipeline group,Preferences request,CancellationToken token)
    {
        var before=Prefs;
        var current=Session;
        if(!before.Usable || !before.Enabled(group))
            throw new InvalidOperationException("请先在设置中启用这项跟踪");
        Preferences Update(Preferences p)=>group switch {
            Pipeline.Face=>p with { Face=request.Face,TongueDevice=request.TongueDevice,TrackTongue=request.TrackTongue },
            Pipeline.Palm=>p with { Hand=request.Hand,FingerDevice=request.FingerDevice },
            Pipeline.Pose=>p with { Pose=request.Pose,PoseModel=request.PoseModel },
            _=>throw new ArgumentOutOfRangeException(nameof(group))
        };
        var proposed=Update(before);
        var paths=await Task.Run(()=>Models.Inspect(proposed.PoseModel),token);
        await DetectAsync(token);
        if(current!=Session) throw new OperationCanceledException();
        var devices=Available;
        var amd=Amd?.Provider;
        IProcessor Candidate()=>DevicePlan.Open(group,proposed,paths,devices,amd);
        void Commit(DeviceState state)
        {
            token.ThrowIfCancellationRequested();
            if(current!=Session || before.CameraId!=Prefs.CameraId || before.Mode!=Prefs.Mode)
                throw new OperationCanceledException();
            if(group==Pipeline.Pose && before.PoseModel!=proposed.PoseModel && proposed.Pose==Backend.Auto &&
               current?.PoseState.Device is Backend.NPU or Backend.AMD && state.Device==Backend.CPU)
                throw new InvalidOperationException("新档位无法在 NPU 上运行。请先选择 CPU 再切换。");
            Save(Update(Prefs));
        }
        if(current!=null) return await current.SwitchAsync(group,proposed,Candidate,Commit,token);
        // A paused user never grants camera access by changing a backend.
        using var probe=await Task.Run(Candidate,token);
        Commit(probe.Status);
        return probe.Status;
    }

    // Called only after explicit preview/start or a previously saved start preference.
    // Never acquires models, providers or driver updates on this path.
    internal async Task<CaptureSession> StartSavedAsync(CancellationToken token)
    {
        if(Session!=null) throw new InvalidOperationException("摄像头已打开");
        var prefs=Prefs;
        var devices=await Cameras().WaitAsync(TimeSpan.FromSeconds(8),token);
        if(!devices.Any(d=>d.Id==prefs.CameraId))
            throw new InvalidOperationException("找不到上次的摄像头。请重新连接，或在设置向导中换一台。");
        try { await OpenAsync(prefs.CameraId,false,token); }
        catch(Exception e) { throw new InvalidOperationException(CameraErrors.Describe(e),e); }
        var opened=Session!;
        try
        {
            await TrackAsync(prefs,token);
            if(opened!=Session) throw new OperationCanceledException();
            return opened;
        }
        catch
        {
            if(opened==Session) await StopAsync();
            throw;
        }
    }

    public async Task StopAsync()
    {
        var prior=Session; Session=null;
        motion=new(()=>default);
        if (prior!=null) await prior.DisposeAsync();
    }
    public LiveFrame ReadMotion(Preferences prefs)=>motion.Read(prefs);
    public static string Friendly(Exception e) => e switch
    {
        DllNotFoundException or BadImageFormatException or EntryPointNotFoundException =>
            "应用文件不完整。请重新安装或完整解压便携版。",
        HttpRequestException => "下载失败。请检查网络后重试，或导入官方文件。",
        OperationCanceledException => "操作已取消或超时。请重试。",
        TimeoutException => "连接超时。请检查设备后重试。",
        UnauthorizedAccessException => "无法访问文件。请检查文件夹权限。",
        InvalidDataException => "文件校验失败。请重新下载或导入官方文件。",
        InvalidOperationException when e.Message.Contains("启动失败 · ") ||
            e.Message.Contains("推理中断 · ") =>
            "跟踪设备启动失败。请在设置向导中检查设备或改用 CPU。",
        InvalidOperationException when e.Message.Length<96 && e.Message.Any(c=>c is >= '一' and <= '龥') => e.Message,
        IOException => "无法读写文件。请检查文件位置和剩余空间。",
        _ => "操作失败。请重试或重新运行设置向导。"
    };

    public static string Detail(Exception e)
    {
        string line=e.Message;
        if(e.InnerException is { } inner && !line.Contains(inner.Message)) line+="\n"+inner.Message;
        return $"{line}\n0x{e.HResult:X8}";
    }

    public static string AvatarIssue(Exception e) => e switch
    {
        FileNotFoundException or DirectoryNotFoundException => "找不到角色文件。请重新选择。",
        UnauthorizedAccessException => "无法读取角色。请检查文件权限。",
        _ when e.Message.Contains("骨骼") => "角色骨骼不完整。请选择带头部和双臂骨骼的角色。",
        _ when e.Message.Contains("形态键") => "请选择能眨眼和张嘴的角色。",
        _ when e.Message.Contains("VRM 0") => "请先将角色转换为 VRM 1.0。",
        _ => "无法打开角色。请检查文件或换一个 GLB、VRM 1.0 角色。"
    };

    public static string Graphics()
    {
        var list=new List<string>();
        for(uint i=0;i<32;i++)
        {
            var d=new DisplayDevice { Size=Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevices(null,i,ref d,0)) break;
            if ((d.Flags&1)!=0 && !string.IsNullOrWhiteSpace(d.Description)) list.Add(d.Description);
        }
        string gpu=list.Count>0?string.Join("、",list.Distinct()):"未找到正在使用的显示设备";
        return $"{gpu} · WPF 渲染级别 {RenderCapability.Tier>>16}";
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string DeviceKey;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern bool EnumDisplayDevices(string? name,uint index,ref DisplayDevice device,uint flags);
    public void Dispose() { winml.Dispose(); http.Dispose(); }
}
