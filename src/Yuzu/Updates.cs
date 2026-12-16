using System.Diagnostics;
using Forms=System.Windows.Forms;

namespace Yuzu;

public partial class App
{
    readonly Forms.ToolStripMenuItem checkUpdates=new("检查更新");
    bool checking;

    async Task CheckUpdatesAsync()
    {
        if(checking || exiting) return;
        checking=true;
        checkUpdates.Enabled=false;
        checkUpdates.Text="正在检查更新…";
        try
        {
            using var client=ReleaseChecker.CreateClient();
            var version=typeof(App).Assembly.GetName().Version!;
            var result=await new ReleaseChecker(client).CheckAsync(version,exit.Token);
            if(exiting) return;
            string caption="Yuzu "+version.ToString(3);
            if(result.Status==ReleaseStatus.Available && result.Page!=null)
            {
                if(MessageBox.Show(result.Message,caption,MessageBoxButton.YesNo,MessageBoxImage.Information)==MessageBoxResult.Yes)
                    Process.Start(new ProcessStartInfo(result.Page.AbsoluteUri) { UseShellExecute=true });
            }
            else MessageBox.Show(result.Message,caption,MessageBoxButton.OK,MessageBoxImage.Information);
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
