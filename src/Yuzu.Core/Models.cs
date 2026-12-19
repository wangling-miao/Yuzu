using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Yuzu.Core;

public enum PoseVariant { Nano, Small, Medium }

public static class PoseOptions
{
    public static string Label(this PoseVariant value)=>value switch
    {
        PoseVariant.Nano=>"YOLO11n · 轻量",
        PoseVariant.Small=>"YOLO11s · 均衡",
        PoseVariant.Medium=>"YOLO11m · 精度优先",
        _=>throw new ArgumentOutOfRangeException(nameof(value))
    };
}

public sealed record Package(Uri Url, string Sha256, int MaxBytes, Dictionary<string,string> Files)
{
    public string Filename=>Url.Segments[^1];
    public string Size=>$"{MaxBytes/1_000_000.0:F1} MB";
}
public sealed record Installed(string? FaceDirectory,string? PoseFile,string? PalmFile=null,string? HandFile=null,
    string? TongueFile=null,string? OnnxDirectory=null,PoseVariant Variant=PoseVariant.Nano)
{
    public bool Ready => FaceDirectory != null && PoseFile != null && PalmFile != null;
    public bool ReadyFor(Preferences prefs)=>ReadyFor(prefs.Mode) &&
        (prefs.Mode==TrackingMode.Face || prefs.PoseModel==Variant) &&
        (!prefs.TrackTongue || TongueFile!=null) && (!prefs.NeedsPalm || PalmFile!=null) &&
        (!prefs.UsesFingers || HandFile!=null);
    public bool ReadyFor(TrackingMode mode) => FaceDirectory!=null && (mode==TrackingMode.Face ||
        PoseFile!=null && (!mode.UsesPalm() || PalmFile!=null));
    public string PathFor(Pipeline pipe) => (pipe switch {
        Pipeline.Face=>FaceDirectory, Pipeline.Pose=>PoseFile, Pipeline.Palm=>PalmFile,
        Pipeline.Hand=>HandFile, Pipeline.Tongue=>TongueFile, _=>null })
        ?? throw new FileNotFoundException("跟踪文件不完整。请在设置中修复。");

    public string OnnxPath(Pipeline pipe)
    {
        if(pipe is Pipeline.Pose or Pipeline.Tongue) return PathFor(pipe);
        if(OnnxDirectory==null) throw new FileNotFoundException("请重新安装以恢复 AMD 模型。");
        var graph=pipe switch { Pipeline.Face=>ModelStore.Face, Pipeline.Palm=>ModelStore.Palm,
            Pipeline.Hand=>ModelStore.Hand, _=>throw new ArgumentOutOfRangeException(nameof(pipe)) };
        foreach(string source in graph.Files.Keys)
        {
            string name=Path.ChangeExtension(source,".onnx");
            if(!ModelStore.ValidOnnx(OnnxDirectory,name))
                throw new InvalidDataException("AMD 模型校验失败。请重新安装后再试。");
        }
        return pipe==Pipeline.Face ? OnnxDirectory :
            Path.Combine(OnnxDirectory,Path.ChangeExtension(graph.Files.Keys.Single(),".onnx"));
    }
}

public sealed class ModelStore(string bundle, string cache, HttpClient http)
{
    static readonly Dictionary<string,Package> manifest=Read<Package>("models");
    static readonly Dictionary<string,string> onnx=Read<string>("onnx");
    static Dictionary<string,T> Read<T>(string name)
    {
        using var data=typeof(ModelStore).Assembly.GetManifestResourceStream($"Yuzu.{name}.json")!;
        return JsonSerializer.Deserialize<Dictionary<string,T>>(data,JsonSerializerOptions.Web)!;
    }
    public static Package Face => manifest["face"];
    public static Package Pose => manifest["pose"];
    public static Package Palm => manifest["palm"];
    public static Package Hand => manifest["hand"];
    public static Package Tongue => manifest["tongue"];
    public static Package PoseFor(PoseVariant variant) => variant switch {
        PoseVariant.Nano=>Pose, PoseVariant.Small=>manifest["poseSmall"], PoseVariant.Medium=>manifest["poseMedium"],
        _=>throw new ArgumentOutOfRangeException(nameof(variant))
    };
    public static string PoseName => Pose.Files.Keys.Single();
    static bool ValidFile(string path,string sha,int max)
    {
        try
        {
            using var file=File.OpenRead(path);
            return file.Length<=max && Convert.ToHexStringLower(SHA256.HashData(file))==sha;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static bool ValidOnnx(string dir,string name) => onnx.TryGetValue(name,out var sha)
        && ValidFile(Path.Combine(dir,name),sha,16*1024*1024);

    static bool Valid(string dir,Package package) =>
        package.Files.All(p=>ValidFile(Path.Combine(dir,p.Key),p.Value,package.MaxBytes));

    string? Find(Package package)
    {
        var dir=Valid(bundle,package) ? bundle : Valid(cache,package) ? cache : null;
        if(dir==null || package==Face) return dir;
        return Path.Combine(dir,package.Files.Keys.Single());
    }
    public string? PosePath(PoseVariant variant)
    {
        var pkg=PoseFor(variant);
        return Valid(cache,pkg) ? Path.Combine(cache,pkg.Files.Keys.Single()) : null;
    }
    public Installed Inspect()=>Inspect(PoseVariant.Nano);
    public Installed Inspect(PoseVariant variant)=>new(Find(Face),PosePath(variant),Find(Palm),Find(Hand),
        Find(Tongue),Path.Combine(bundle,"amd"),variant);

    static void CheckPackage(Package package)
    {
        if(!manifest.Values.Any(p=>ReferenceEquals(package,p))) throw new ArgumentException("无法识别这个模型。");
    }
    public async Task DownloadAsync(Package package,IProgress<double>? progress,CancellationToken token)
    {
        CheckPackage(package);
        if(package.Url.Scheme!=Uri.UriSchemeHttps)
            throw new InvalidOperationException("请从完整的 Yuzu 安装包恢复这个模型。");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(10));
        using var response=await http.GetAsync(package.Url,HttpCompletionOption.ResponseHeadersRead,limit.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if(response.RequestMessage?.RequestUri?.Scheme!=Uri.UriSchemeHttps)
            throw new IOException("下载源必须使用 HTTPS。");
        if(response.Content.Headers.ContentLength>package.MaxBytes)
            throw new InvalidDataException("下载大小超出预期。");
        await using var data=await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        await InstallAsync(package,data,progress,limit.Token,download:true).ConfigureAwait(false);
    }

    public async Task ImportAsync(Package package,Stream data,IProgress<double>? progress,CancellationToken token)
    {
        CheckPackage(package);
        await InstallAsync(package,data,progress,token,download:false).ConfigureAwait(false);
    }

    // Stream to a private staging directory. A cancelled 84 MB download cannot
    // displace a working model or require an equally large managed allocation.
    async Task InstallAsync(Package package,Stream data,IProgress<double>? progress,CancellationToken token,bool download)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(cache);
        string stage=Path.Combine(cache,Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            bool task=package==Face || package==Hand;
            string raw=Path.Combine(stage,task?"download.task":package.Files.Keys.Single());
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using(var output=new FileStream(raw,FileMode.CreateNew,FileAccess.Write,FileShare.None,
                                                  65536,FileOptions.Asynchronous|FileOptions.SequentialScan))
            {
                long size=0,last=0;
                byte[] chunk=new byte[65536];
                while(true)
                {
                    // ResponseHeadersRead can surface a disconnect here, after a successful GET.
                    // Only the source read is network I/O. Staging writes must keep their file errors.
                    int n;
                    try { n=await data.ReadAsync(chunk,token).ConfigureAwait(false); }
                    catch(IOException ex) when(download)
                    {
                        token.ThrowIfCancellationRequested();
                        throw new HttpRequestException("模型下载中断。",ex);
                    }
                    if(n==0) break;
                    size+=n;
                    if(size>package.MaxBytes) throw new InvalidDataException("文件大于官方模型。");
                    hash.AppendData(chunk,0,n);
                    await output.WriteAsync(chunk.AsMemory(0,n),token).ConfigureAwait(false);
                    if(size-last>=package.MaxBytes/150)
                    {
                        progress?.Report(.95*size/package.MaxBytes);
                        last=size;
                    }
                }
            }
            if(Convert.ToHexStringLower(hash.GetHashAndReset())!=package.Sha256)
                throw new InvalidDataException("SHA-256 校验失败，未安装下载内容。请重新下载官方文件。");
            if(task)
            {
                using var zip=ZipFile.OpenRead(raw);
                foreach(var name in package.Files.Keys)
                {
                    var entry=zip.GetEntry(name)??throw new InvalidDataException(name);
                    await using var output=File.Create(Path.Combine(stage,name));
                    await using var input=entry.Open();
                    await input.CopyToAsync(output,token).ConfigureAwait(false);
                }
                if(!Valid(stage,package)) throw new InvalidDataException("解包后校验失败，未启用。");
            }
            token.ThrowIfCancellationRequested();
            foreach(var name in package.Files.Keys)
                File.Move(Path.Combine(stage,name),Path.Combine(cache,name),true);
            progress?.Report(1);
        }
        finally { Directory.Delete(stage,true); }
    }
}
