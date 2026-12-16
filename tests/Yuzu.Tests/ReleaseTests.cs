using System.Net;
using System.Text;
using System.Text.Json;
using Yuzu.Core;

namespace Yuzu.Tests;

static class ReleaseTests
{
    sealed class TestHandler(Func<CancellationToken,Task<HttpResponseMessage>> answer):HttpMessageHandler
    {
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)
        {
            Calls++;
            if(req.Method!=HttpMethod.Get || req.RequestUri!=ReleaseChecker.Latest || req.Content!=null ||
               req.Headers.Any(x=>x.Key is not ("User-Agent" or "Accept")) ||
               req.Headers.UserAgent.ToString()!="Yuzu-Desktop") throw new InvalidOperationException("update request");
            var response=await answer(token);
            response.RequestMessage??=req;
            return response;
        }
    }

    public static async Task Run()
    {
        var local=new Version(0,4,2,99);
        static string Json(string tag,bool draft=false,bool pre=false,string? link=null)=>
            JsonSerializer.Serialize(new {tag_name=tag,draft,prerelease=pre,
                html_url=link??"https://github.com/wangling-miao/Yuzu/releases/tag/"+tag});
        static HttpResponseMessage Reply(string json,HttpStatusCode status=HttpStatusCode.OK)=>
            new(status) { Content=new StringContent(json,Encoding.UTF8,"application/json") };
        async Task Expect(ReleaseStatus expected,Func<CancellationToken,Task<HttpResponseMessage>> reply)
        {
            using var handler=new TestHandler(reply);
            using var client=new HttpClient(handler);
            var result=await new ReleaseChecker(client,TimeSpan.FromMilliseconds(200)).CheckAsync(local);
            if(result.Status!=expected || handler.Calls!=1 ||
               (result.Page!=null)!=(expected==ReleaseStatus.Available) ||
               result.Page!=null && result.Page.AbsoluteUri!="https://github.com/wangling-miao/Yuzu/releases/tag/"+result.Tag)
                throw new InvalidOperationException($"Update expected {expected}, got {result}");
        }
        Task Check(string json,ReleaseStatus status)=>Expect(status,_=>Task.FromResult(Reply(json)));
        foreach(var s in new[]{"v0.4.10","0.10.0","v1.0.0","v0.4.10+win-x64.002"}) await Check(Json(s),ReleaseStatus.Available);
        foreach(var s in new[]{"v0.4.2","0.4.1","v0.3.99","0.4.2+rebuild.2"}) await Check(Json(s),ReleaseStatus.Current);
        foreach(var s in new[]{Json("v1.0.0-rc.1"),Json("v1.0.0-preview+win-x64"),Json("v1.0.0",true),Json("v1.0.0",false,true)})
            await Check(s,ReleaseStatus.Unstable);
        foreach(var s in new[]{"{","[]","{}",Json("v0.4"),Json("v0.4.0009"),Json("v0.4.10/quit"),
            Json("v0.4.10+"),Json("v0.4.10+win..x64"),Json("v1.2.3+win/other"),Json("v1.2.3+meta?x"),
            Json("v0.4.10",link:"https://github.com.other.invalid/download"),Json("v0.4.10",link:"file:///x"),
            new string(' ',256*1024+1)}) await Check(s,ReleaseStatus.Invalid);
        await Expect(ReleaseStatus.Limited,_=>Task.FromResult(Reply("",HttpStatusCode.TooManyRequests)));
        await Expect(ReleaseStatus.Limited,_=>Task.FromResult(Reply("",HttpStatusCode.Forbidden)));
        await Expect(ReleaseStatus.Unavailable,_=>Task.FromResult(Reply("",HttpStatusCode.BadGateway)));
        await Expect(ReleaseStatus.Unavailable,_=>throw new HttpRequestException("offline"));
        await Expect(ReleaseStatus.TimedOut,async token=>{ await Task.Delay(Timeout.Infinite,token); return Reply(""); });
        await Expect(ReleaseStatus.Invalid,_=>{
            var response=Reply(Json("v1.0.0"));
            response.RequestMessage=new(HttpMethod.Get,"https://other.invalid/releases/latest");
            return Task.FromResult(response);
        });
        Console.WriteLine("PASS GitHub stable release, numerical versions, drafts, host, size, offline, timeout and rate limit");
    }

    public static async Task Live()
    {
        using var client=ReleaseChecker.CreateClient();
        var result=await new ReleaseChecker(client).CheckAsync(new Version(0,0,0));
        Console.WriteLine($"Anonymous GitHub check {result.Status} {result.Tag} {result.Page}");
        if(result.Page==null)
        {
            Console.Error.WriteLine(result.Message);
            Environment.ExitCode=2;
        }
    }
}
