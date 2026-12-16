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
    public Smoother Filter { get; private set; }=new();
    public Func<ICamera> CameraFactory { get; set; }=()=>new Camera();
    public Func<Task<CameraInfo[]>> Cameras { get; set; }=Camera.ListAsync;
    public Func<Pipeline,Backend,Installed,IProcessor> Processor { get; set; }=
        (kind,backend,paths)=>new NativeProcessor(kind,backend,paths.PathFor(kind));
    public static string Bundled(string name) => Path.Combine(AppContext.BaseDirectory,"Characters",name+".glb");
    public static string DefaultModel => Bundled("Mint");
    public static string ModelPath(Preferences prefs) => string.IsNullOrEmpty(prefs.AvatarPath)?DefaultModel:prefs.AvatarPath;
    public Runtime(string? data=null,HttpMessageHandler? transport=null)
    {
        http=new(transport??new HttpClientHandler {UseCookies=false,MaxAutomaticRedirections=6})
            {Timeout=Timeout.InfiniteTimeSpan};
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Yuzu-Desktop/0.2");
        DataPath=data??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"YuzuDesktopPet");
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
        Filter=new();
        try { await next.OpenAsync(id,token); }
        catch
        {
            if (Session==next) await StopAsync();
            throw;
        }
    }
    public async Task TrackAsync(Preferences selected,CancellationToken token=default)
    {
        var current=Session??throw new InvalidOperationException("请先打开摄像头。");
        var paths=await Task.Run(Models.Inspect,token);
        if (!paths.Ready) throw new InvalidDataException("模型缺失或校验失败，请重新运行向导。");
        token.ThrowIfCancellationRequested();
        if (current!=Session) throw new OperationCanceledException();
        await current.EnableAsync(selected,(kind,device)=>Processor(kind,device,paths));
        token.ThrowIfCancellationRequested();
        if (!current.BothReady)
            throw new InvalidOperationException(string.Join("  ",new[]{current.FaceState.Error,current.PoseState.Error}.Where(x=>x!=null)));
    }
    public async Task StopAsync()
    {
        var prior=Session; Session=null;
        if (prior!=null) await prior.DisposeAsync();
    }
    public Rig Pose(long time,Preferences prefs) => Filter.At(time,Session?.Face,Session?.Pose,prefs.Zero,prefs.Mirror);
    public static string Friendly(Exception e) => e switch
    {
        DllNotFoundException or BadImageFormatException or EntryPointNotFoundException =>
            "无法加载 x64 推理运行库。请将压缩包完整解压至新目录，不要单独移动 EXE。"+e.Message,
        HttpRequestException => "下载失败，请检查网络或从官方地址手动导入。"+e.Message,
        OperationCanceledException => "操作取消或超时，请重试。",
        _=>e.Message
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
        string gpu=list.Count>0?string.Join("、",list.Distinct()):"未发现活动显示适配器";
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
    public void Dispose() => http.Dispose();
}
