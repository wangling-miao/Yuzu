using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Yuzu.Core;

public enum ReleaseStatus { Available, Current, Unstable, Unavailable, Limited, TimedOut, Invalid }

public sealed record ReleaseResult(ReleaseStatus Status, string? Tag=null, Uri? Page=null)
{
    public string Message => Status switch {
        ReleaseStatus.Available => $"发现新版本 {Tag}。要打开 GitHub 下载页吗？",
        ReleaseStatus.Current => "已是最新版本",
        ReleaseStatus.Limited => "GitHub 暂时限制了查询次数。请稍后再试。",
        ReleaseStatus.TimedOut => "检查更新超时。请稍后再试。",
        ReleaseStatus.Unstable => "暂时没有新的正式版",
        ReleaseStatus.Invalid => "无法确认版本信息。请稍后再试。",
        _ => "无法连接 GitHub。请检查网络后重试。"
    };
}

// This manual check has no camera, settings or model dependencies. The release
// body, assets, download URLs and all account identifiers are ignored.
public sealed class ReleaseChecker(HttpClient client,TimeSpan? timeout=null)
{
    public static readonly Uri Latest=new("https://api.github.com/repos/wangling-miao/Yuzu/releases/latest");
    const string Root="https://github.com/wangling-miao/Yuzu/releases/tag/";
    const int Limit=256*1024;

    public static HttpClient CreateClient() => new(new HttpClientHandler {
        UseCookies=false, AllowAutoRedirect=false, UseDefaultCredentials=false
    }) { Timeout=Timeout.InfiniteTimeSpan };

    static bool TryStable(string tag,out Version? version)
    {
        version=null;
        if(tag.StartsWith('v')) tag=tag[1..];
        int build=tag.IndexOf('+');
        if(build>=0)
        {
            // Stable SemVer build metadata has no precedence. Keep it in
            // the canonical GitHub URL, never accept path or URI syntax.
            if(tag[(build+1)..].Split('.').Any(part=>part.Length==0 ||
                part.Any(c=>!char.IsAsciiLetterOrDigit(c) && c!='-'))) return false;
            tag=tag[..build];
        }
        string[] s=tag.Split('.');
        if(s.Length!=3 || s.Any(x=>x.Length==0 || x.Length>1 && x[0]=='0' ||
            !int.TryParse(x,NumberStyles.None,CultureInfo.InvariantCulture,out _) ||
            x.Any(c=>c<'0' || c>'9'))) return false;
        return Version.TryParse(tag,out version);
    }

    public async Task<ReleaseResult> CheckAsync(Version local,CancellationToken token=default)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token);
        linked.CancelAfter(timeout??TimeSpan.FromSeconds(12));
        try
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,Latest);
            request.Headers.UserAgent.ParseAdd("Yuzu-Desktop");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,linked.Token)
                .ConfigureAwait(false);
            if(response.RequestMessage?.RequestUri?.AbsoluteUri!=Latest.AbsoluteUri)
                return new(ReleaseStatus.Invalid);
            if(response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden)
                return new(ReleaseStatus.Limited);
            if(response.StatusCode!=HttpStatusCode.OK) return new(ReleaseStatus.Unavailable);
            if(response.Content.Headers.ContentLength>Limit) return new(ReleaseStatus.Invalid);
            await using var body=await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
            byte[] json=new byte[Limit+1];
            int n=await body.ReadAtLeastAsync(json,json.Length,throwOnEndOfStream:false,linked.Token).ConfigureAwait(false);
            if(n>Limit) return new(ReleaseStatus.Invalid);
            using var doc=JsonDocument.Parse(json.AsMemory(0,n),new JsonDocumentOptions { MaxDepth=32 });
            var data=doc.RootElement;
            if(data.ValueKind!=JsonValueKind.Object || !data.TryGetProperty("draft",out var draft) ||
               !data.TryGetProperty("prerelease",out var pre) || !data.TryGetProperty("tag_name",out var name) ||
               name.ValueKind!=JsonValueKind.String || name.GetString() is not {Length:>0 and <=40} tag)
                return new(ReleaseStatus.Invalid);
            if(draft.ValueKind==JsonValueKind.True || pre.ValueKind==JsonValueKind.True ||
               tag.Split('+',2)[0].Contains('-'))
                return new(ReleaseStatus.Unstable);
            if(draft.ValueKind!=JsonValueKind.False || pre.ValueKind!=JsonValueKind.False ||
               !TryStable(tag,out var latest)) return new(ReleaseStatus.Invalid);
            var page=new Uri(Root+tag);
            if(data.TryGetProperty("html_url",out var link) &&
               (link.ValueKind!=JsonValueKind.String || link.GetString()!=page.AbsoluteUri))
                return new(ReleaseStatus.Invalid);
            var installed=new Version(local.Major,local.Minor,Math.Max(local.Build,0));
            return latest>installed ? new(ReleaseStatus.Available,tag,page) : new(ReleaseStatus.Current,tag);
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested) { return new(ReleaseStatus.TimedOut); }
        catch(JsonException) { return new(ReleaseStatus.Invalid); }
        catch(Exception e) when(e is HttpRequestException or IOException) { return new(ReleaseStatus.Unavailable); }
    }
}
