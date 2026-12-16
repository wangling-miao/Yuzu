using System.Diagnostics;
using System.Net.Http;
using Forms=System.Windows.Forms;

namespace Yuzu;

public partial class App
{
    readonly Forms.ToolStripMenuItem checkUpdates=new("检查更新");
    bool checking;
    // The packaged --self-test replaces only the transport, prompt and
    // browser. It still clicks the same menu action and parses the response.
    Func<HttpClient> updateClient=ReleaseChecker.CreateClient;
    Func<ReleaseResult,string,bool> updatePrompt=PromptUpdate;
    Action<Uri> openUpdate=page=>Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute=true });

    static bool PromptUpdate(ReleaseResult result,string caption)
    {
        if(result.Status==ReleaseStatus.Available && result.Page!=null)
            return MessageBox.Show(result.Message,caption,MessageBoxButton.YesNo,MessageBoxImage.Information)==MessageBoxResult.Yes;
        MessageBox.Show(result.Message,caption,MessageBoxButton.OK,MessageBoxImage.Information);
        return false;
    }

    async Task CheckUpdatesAsync()
    {
        if(checking || exiting) return;
        checking=true;
        checkUpdates.Enabled=false;
        checkUpdates.Text="正在检查更新…";
        try
        {
            using var client=updateClient();
            var version=typeof(App).Assembly.GetName().Version!;
            var result=await new ReleaseChecker(client).CheckAsync(version,exit.Token);
            if(exiting) return;
            string caption="Yuzu "+version.ToString(3);
            if(updatePrompt(result,caption) && result is {Status:ReleaseStatus.Available,Page:{} page})
                openUpdate(page);
        }
        catch(OperationCanceledException) when(exiting) { }
        catch(Exception) { if(!exiting) Notify("无法打开更新页面。请稍后再试。"); }
        finally
        {
            checking=false;
            if(!exiting)
            {
                checkUpdates.Text="检查更新";
                checkUpdates.Enabled=true;
            }
        }
    }
}
