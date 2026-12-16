using System.IO.Compression;
using System.Security.Cryptography;

namespace Yuzu.Core;

// User-acquired Windows-only dependency. No NuGet executables or provider
// binaries are copied into the Yuzu source tree or installer.
public sealed class WindowsMlPackage(string root)
{
    public const string Version="2.5.96";
    public const string License="https://www.nuget.org/packages/Microsoft.Windows.AI.MachineLearning/2.5.96/License";
    public const string ProviderTerms="https://learn.microsoft.com/windows/ai/new-windows-ml/third-party-notices";
    public const string DriverHelp="https://ryzenai.docs.amd.com/projects/WinML/en/stable/installation.html";
    public static readonly Uri Url=new("https://api.nuget.org/v3-flatcontainer/microsoft.windows.ai.machinelearning/2.5.96/microsoft.windows.ai.machinelearning.2.5.96.nupkg");
    const string Digest="35d6e84feb4142e8cecaf36704fa3ab0fc8251d892850fb80e8341f7d09653a3";
    const int Length=52_171_134;
    internal const string Catalog="Microsoft.Windows.AI.MachineLearning.dll",Ort="onnxruntime.dll",Direct="DirectML.dll";
    static readonly Dictionary<string,string> Files=new() {
        [Catalog]="8205a572b36423860a7a584e67d6c4f2dd2ece497ab8a3c82129c114fb6d7be0",
        [Ort]="f4904f839c48216fa98c83847a9eb8ded25e3258105630cad98916329a0538ef",
        [Direct]="82c6e345cc62a9d1e06874aac4e3e1f990432a2baeae5888477933e26b2c0894",
        ["license.txt"]="66395f8cb219087fae2bd025010bd9076b736c14f03b48f20295471c0c376814",
        ["ThirdPartyNotices.txt"]="fb0af774b4d7cffc5b9d046f2aaeade2f37df2f80abf8033c95dfffcc77a8866"
    };
    internal string Folder=>Path.GetFullPath(Path.Combine(root,"WindowsML-"+Version));
    static string InArchive(string file)=>file.EndsWith(".dll",StringComparison.Ordinal) ?
        "runtimes/win-x64/native/"+file:file;
    static bool Valid(Stream stream,string sha)=>stream.Length<=Length &&
        Convert.ToHexStringLower(SHA256.HashData(stream))==sha;

    static bool Check(string directory)
    {
        try
        {
            foreach(var (file,digest) in Files)
            {
                using var stream=File.OpenRead(Path.Combine(directory,file));
                if(!Valid(stream,digest)) return false;
            }
            return true;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { return false; }
    }
    public bool Ready=>Check(Folder);

    internal FileStream OpenVerified(string file)
    {
        var stream=new FileStream(Path.Combine(Folder,file),FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            if(!Valid(stream,Files[file])) throw new InvalidDataException("Windows ML 文件校验失败");
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    public static void VerifyArchive(string package)
    {
        using var file=File.OpenRead(package);
        if(file.Length!=Length || !Valid(file,Digest))
            throw new InvalidDataException("Windows ML 下载校验失败。请重新下载。");
        file.Position=0;
        using var zip=new ZipArchive(file,ZipArchiveMode.Read);
        foreach(var (name,digest) in Files)
        {
            var entry=zip.GetEntry(InArchive(name))??throw new InvalidDataException(name);
            using var bytes=entry.Open();
            if(entry.Length>Length || Convert.ToHexStringLower(SHA256.HashData(bytes))!=digest)
                throw new InvalidDataException("Windows ML 解包校验失败");
        }
    }

    // Called only after an explicit action showing the source, license terms
    // and diagnostics notice. No credentials, device IDs or frames are sent.
    internal async Task AcquireAsync(IProgress<double>? progress,CancellationToken token)
    {
        if(Ready) return;
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,26100)) throw new PlatformNotSupportedException();
        Directory.CreateDirectory(root);
        string temp=Path.Combine(root,Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(token);
            linked.CancelAfter(TimeSpan.FromMinutes(6));
            using var client=new HttpClient(new HttpClientHandler { UseCookies=false,AllowAutoRedirect=false })
                { Timeout=Timeout.InfiniteTimeSpan };
            using var reply=await client.GetAsync(Url,HttpCompletionOption.ResponseHeadersRead,linked.Token).ConfigureAwait(false);
            reply.EnsureSuccessStatusCode();
            if(reply.RequestMessage?.RequestUri!=Url || reply.Content.Headers.ContentLength>Length)
                throw new InvalidDataException("Windows ML 的来源或大小不符合预期");
            string path=Path.Combine(temp,"package.nupkg");
            await using(var input=await reply.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false))
            await using(var output=File.Create(path))
            {
                byte[] bytes=new byte[65536];
                int read,total=0,last=0;
                while((read=await input.ReadAsync(bytes,linked.Token).ConfigureAwait(false))!=0)
                {
                    total+=read;
                    if(total>Length) throw new InvalidDataException("Windows ML 的文件大小不符合预期");
                    await output.WriteAsync(bytes.AsMemory(0,read),linked.Token).ConfigureAwait(false);
                    if(total-last>Length/100) { progress?.Report((double)total/Length);last=total; }
                }
            }
            VerifyArchive(path);
            string stage=Path.Combine(temp,"checked");
            Directory.CreateDirectory(stage);
            using(var zip=ZipFile.OpenRead(path))
                foreach(string file in Files.Keys)
                    zip.GetEntry(InArchive(file))!.ExtractToFile(Path.Combine(stage,file));
            linked.Token.ThrowIfCancellationRequested();
            if(!Check(stage)) throw new InvalidDataException("Windows ML 校验失败。请重试。");
            if(!Directory.Exists(Folder)) Directory.Move(stage,Folder);
            else
            {
                // Repair known files only. Never delete an existing folder.
                foreach(string file in Files.Keys)
                    File.Move(Path.Combine(stage,file),Path.Combine(Folder,file),true);
            }
            progress?.Report(1);
        }
        finally { Directory.Delete(temp,true); }
    }
}
