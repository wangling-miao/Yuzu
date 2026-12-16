using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Yuzu.Core;

public sealed record AmdStatus(AmdHardware Hardware,string Message,string? Detail=null,bool HasRuntime=false,
                               AmdProvider? Provider=null)
{
    public bool Available=>Hardware.Eligible && Provider is {IsInvalid:false,IsClosed:false};
    public DeviceAvailability Combine(string intelReport)=>DeviceAvailability.FromProbe(intelReport,Available,
        Hardware.Found && !Available?Message:null);
}

// Only the explicitly requested Vitis AI EP may be provisioned. No
// EnsureAndRegisterAll, no default GPU and no implicit provider downloads.
public sealed class WindowsMl(string directory):IDisposable
{
    readonly WindowsMlPackage package=new(directory);
    readonly SemaphoreSlim gate=new(1,1);
    readonly object lifetime=new();
    bool disposed;
    AmdProvider? bound;
    public Task<AmdStatus> ProbeAsync(CancellationToken token=default)=>
        CheckAsync(false,null,token);
    public Task<AmdStatus> AcquireWithConsentAsync(IProgress<double>? progress,CancellationToken token)=>
        CheckAsync(true,progress,token);

    async Task<AmdStatus> CheckAsync(bool consent,IProgress<double>? progress,CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        AmdHardware hw=new("",null,false,0);
        bool ready=false;
        try
        {
            lock(lifetime) ObjectDisposedException.ThrowIf(disposed,this);
            hw=await Task.Run(AmdHardware.Inspect,token).ConfigureAwait(false);
            if(!hw.Eligible) return new(hw,hw.Message);
            lock(lifetime)
                if(bound!=null) return new(hw,"已连接 AMD NPU",HasRuntime:true,Provider:bound);
            ready=await Task.Run(()=>package.Ready,token).ConfigureAwait(false);
            if(!ready)
            {
                if(!consent) return new(hw,"使用 AMD NPU 需要先获取 Windows ML");
                await package.AcquireAsync(progress,token).ConfigureAwait(false);
                ready=true;
            }
            var candidate=await Task.Run(()=>Bind(package,consent,token),token).ConfigureAwait(false);
            lock(lifetime)
            {
                if(disposed || token.IsCancellationRequested)
                {
                    candidate.Dispose();
                    throw new OperationCanceledException(token);
                }
                bound=candidate;
                return new(hw,"已连接 AMD NPU",HasRuntime:true,Provider:bound);
            }
        }
        catch(OperationCanceledException) { throw; }
        catch(Exception e)
        {
            var text=e switch {
                HttpRequestException=>"Windows ML 下载失败。请检查网络后重试。",
                InvalidDataException=>e.Message,
                InvalidOperationException when e.Message.StartsWith("请",StringComparison.Ordinal)=>e.Message,
                _ when !hw.Found=>"无法检查 AMD NPU",
                _=>"AMD NPU 暂时不可用。请检查驱动或改用 CPU。"
            };
            return new(hw,text,e.Message,ready);
        }
        finally { gate.Release(); }
    }

    public void Dispose()
    {
        lock(lifetime)
        {
            disposed=true;
            bound?.Dispose();
            bound=null;
        }
    }

    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr LoadLibraryExW(string path,IntPtr reserved,uint flags);
    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
    static extern uint GetModuleFileNameW(IntPtr module,StringBuilder path,uint count);
    [DllImport("combase.dll",ExactSpelling=true)] static extern int RoInitialize(uint mode);
    [DllImport("combase.dll",ExactSpelling=true)] static extern void RoUninitialize();

    static readonly object Modules=new();
    static IntPtr winml,ort;
    static string? loadedFolder;
    static IntPtr LoadChecked(WindowsMlPackage package,string filename)
    {
        string path=Path.Combine(package.Folder,filename);
        // Restrict dependency lookup to the checked module folder and System32.
        var module=LoadLibraryExW(path,IntPtr.Zero,0x100|0x800);
        if(module==IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        var canonical=new StringBuilder(32768);
        if(GetModuleFileNameW(module,canonical,(uint)canonical.Capacity)==0 ||
           !string.Equals(canonical.ToString(),path,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Windows ML 加载位置与已校验的位置不一致");
        return module;
    }
    static void LoadOnce(WindowsMlPackage package)
    {
        lock(Modules)
        {
            if(loadedFolder!=null)
            {
                if(!string.Equals(loadedFolder,package.Folder,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("请重启 Yuzu 后再更换 Windows ML");
                return;
            }
            // Pin all modules for the lifetime of ORT's process-wide API table.
            // Keep the three files locked against changes through LoadLibrary.
            using var a=package.OpenVerified(WindowsMlPackage.Direct);
            using var b=package.OpenVerified(WindowsMlPackage.Ort);
            using var c=package.OpenVerified(WindowsMlPackage.Catalog);
            LoadChecked(package,WindowsMlPackage.Direct); // dependency only; never selected
            ort=LoadChecked(package,WindowsMlPackage.Ort);
            winml=LoadChecked(package,WindowsMlPackage.Catalog);
            loadedFolder=package.Folder;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Info
    {
        public IntPtr Name,Version,Family,Library,Root;
        public int State,Certification;
    }
    delegate int Create(out IntPtr catalog);
    delegate void Release(IntPtr catalog);
    delegate int Enumerate(IntPtr catalog,Callback callback,IntPtr context);
    delegate int Callback(IntPtr ep,IntPtr info,IntPtr context);
    delegate int Ensure(IntPtr ep);
    delegate int Cert(IntPtr ep,out int value);
    delegate int Size(IntPtr ep,out nuint length);
    delegate int GetText(IntPtr ep,nuint length,[Out] byte[] buffer,out nuint used);
    static T Symbol<T>(string entry) where T:Delegate=>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(winml,"WinMLEp"+entry));
    static void Check(int hr) { if(hr<0) Marshal.ThrowExceptionForHR(hr); }

    static string ReadText(IntPtr ep,string field)
    {
        Check(Symbol<Size>("Get"+field+"Size")(ep,out var size));
        if(size is 0 or >131072) throw new InvalidDataException("Windows ML 返回的路径无效");
        byte[] bytes=new byte[(int)size+1];
        Check(Symbol<GetText>("Get"+field)(ep,(nuint)bytes.Length,bytes,out var used));
        if(used>(nuint)bytes.Length) throw new InvalidDataException("Windows ML 返回的路径过长");
        return Encoding.UTF8.GetString(bytes).TrimEnd('\0');
    }

    public static bool EligibleProvider(string? name,int certification,int state,bool consent)=>
        name=="VitisAIExecutionProvider" && certification==1 &&
        (state is 0 or 1 || state==2 && consent);

    static AmdProvider Bind(WindowsMlPackage package,bool consent,CancellationToken token)
    {
        LoadOnce(package);
        Check(RoInitialize(1));
        try
        {
            var release=Symbol<Release>("CatalogRelease");
            Check(Symbol<Create>("CatalogCreate")(out var catalog));
            try
            {
                Exception? failure=null;
                string? library=null;
                bool missing=false;
                int Visit(IntPtr ep,IntPtr entry,IntPtr _)
                {
                    // No exception is allowed to escape a native callback.
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        var info=Marshal.PtrToStructure<Info>(entry);
                        var name=Marshal.PtrToStringUTF8(info.Name);
                        if(name!="VitisAIExecutionProvider" || info.Certification!=1) return 1;
                        if(info.State==2) missing=true;
                        if(!EligibleProvider(name,info.Certification,info.State,consent)) return 1;
                        // For installed EPs this is the documented registration
                        // path. A NotPresent entry reaches it only with consent.
                        Check(Symbol<Ensure>("EnsureReady")(ep));
                        Check(Symbol<Cert>("GetCertification")(ep,out var certified));
                        if(certified!=1) throw new InvalidDataException("无法确认 AMD 组件的认证状态");
                        string path=ReadText(ep,"LibraryPath"),root=ReadText(ep,"PackageRootPath");
                        if(!Path.IsPathFullyQualified(root) || !Path.IsPathFullyQualified(path) ||
                           path.StartsWith(@"\\",StringComparison.Ordinal) ||
                           !string.Equals(Path.GetExtension(path),".dll",StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("AMD 组件位置无效");
                        var rel=Path.GetRelativePath(root,path);
                        if(Path.IsPathRooted(rel) || rel.StartsWith("..",StringComparison.Ordinal) || !File.Exists(path))
                            throw new InvalidDataException("找不到已认证的 AMD 组件");
                        library=path;
                        return 0;
                    }
                    catch(Exception e) { failure=e; return 0; }
                }
                Callback callback=Visit;
                int result=Symbol<Enumerate>("CatalogEnumProviders")(catalog,callback,IntPtr.Zero);
                GC.KeepAlive(callback);
                if(failure!=null) throw failure;
                Check(result);
                token.ThrowIfCancellationRequested();
                if(library==null) throw new InvalidOperationException(missing?
                    "请先获取 AMD 的 Vitis AI 组件":"请检查 AMD 驱动和 Windows ML 兼容性");
                return new AmdProvider(NativeLibrary.GetExport(ort,"OrtGetApiBase"),library);
            }
            finally { release(catalog); }
        }
        finally { RoUninitialize(); }
    }
}
