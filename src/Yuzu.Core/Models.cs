using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Yuzu.Core;

public sealed record Package(Uri Url, string Sha256, int MaxBytes, Dictionary<string,string> Files);
public sealed record Installed(string? FaceDirectory, string? PoseFile, string? PalmFile=null)
{
    public bool Ready => FaceDirectory != null && PoseFile != null && PalmFile != null;
    public bool ReadyFor(TrackingMode mode) => FaceDirectory!=null && (mode==TrackingMode.Face ||
        PoseFile!=null && (mode!=TrackingMode.Raise || PalmFile!=null));
    public string PathFor(Pipeline pipe) => (pipe switch { Pipeline.Face=>FaceDirectory, Pipeline.Pose=>PoseFile, Pipeline.Palm=>PalmFile, _=>null })
        ?? throw new FileNotFoundException("模型缺失或 SHA-256 不匹配，请在设置向导中修复。");
}

public sealed class ModelStore(string bundle, string cache, HttpClient http)
{
    static readonly Dictionary<string, Package> manifest = ReadManifest();
    static Dictionary<string, Package> ReadManifest()
    {
        using var data = typeof(ModelStore).Assembly.GetManifestResourceStream("Yuzu.models.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, Package>>(data, JsonSerializerOptions.Web)!;
    }
    public static Package Face => manifest["face"];
    public static Package Pose => manifest["pose"];
    public static Package Palm => manifest["palm"];
    public static string PoseName => Pose.Files.Keys.Single();

    static bool Valid(string dir, Package package)
    {
        try
        {
            foreach (var (name, sha) in package.Files)
            {
                using var file = File.OpenRead(Path.Combine(dir,name));
                if (file.Length > package.MaxBytes || Convert.ToHexStringLower(SHA256.HashData(file)) != sha)
                    return false;
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public Installed Inspect()
    {
        string? face = Valid(bundle, Face) ? bundle : Valid(cache, Face) ? cache : null;
        string? pose = Valid(cache, Pose) ? Path.Combine(cache, PoseName) : null;
        string? palm = Valid(bundle,Palm) ? Path.Combine(bundle,Palm.Files.Keys.Single()) :
            Valid(cache,Palm) ? Path.Combine(cache,Palm.Files.Keys.Single()) : null;
        return new(face,pose,palm);
    }

    public async Task DownloadAsync(Package package, IProgress<double>? progress, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        using var response = await http.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, limit.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
            throw new IOException("下载源必须使用 HTTPS。");
        long size = response.Content.Headers.ContentLength ?? package.MaxBytes;
        if (size > package.MaxBytes) throw new InvalidDataException("下载大小超出预期。");
        await using var data = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        await ImportAsync(package, data, progress, limit.Token).ConfigureAwait(false);
    }

    public async Task ImportAsync(Package package, Stream data, IProgress<double>? progress, CancellationToken token)
    {
        if (package != Pose && package != Face && package != Palm) throw new ArgumentException("未知模型。");
        using var source = new MemoryStream(package.MaxBytes);
        byte[] chunk = new byte[65536];
        int n;
        while ((n = await data.ReadAsync(chunk,token).ConfigureAwait(false)) != 0)
        {
            if (source.Length+n > package.MaxBytes) throw new InvalidDataException("文件大于官方模型。");
            source.Write(chunk,0,n);
            progress?.Report(.95*source.Length/package.MaxBytes);
        }
        source.Position = 0;
        if (Convert.ToHexStringLower(SHA256.HashData(source)) != package.Sha256)
            throw new InvalidDataException("SHA-256 校验失败，未安装下载内容。请重新下载官方文件。");
        source.Position = 0;
        Directory.CreateDirectory(cache);
        string stage = Path.Combine(cache, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            if (package == Face)
            {
                using var zip = new ZipArchive(source, ZipArchiveMode.Read, true);
                foreach (var name in package.Files.Keys)
                {
                    var entry = zip.GetEntry(name) ?? throw new InvalidDataException(name);
                    await using var output = File.Create(Path.Combine(stage,name));
                    await using var input = entry.Open();
                    await input.CopyToAsync(output, token).ConfigureAwait(false);
                }
            }
            else
            {
                await using var output = File.Create(Path.Combine(stage,package.Files.Keys.Single()));
                await source.CopyToAsync(output,token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            if (!Valid(stage, package)) throw new InvalidDataException("解包后校验失败，未启用。");
            foreach (var name in package.Files.Keys)
                File.Move(Path.Combine(stage,name),Path.Combine(cache,name),true);
            progress?.Report(1);
        }
        finally { Directory.Delete(stage,true); }
    }
}
