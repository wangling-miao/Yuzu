using System.Diagnostics;

namespace Yuzu;

public partial class AmdPanel:UserControl
{
    internal Action? Requested;
    public AmdPanel()=>InitializeComponent();

    internal void Refresh(AmdStatus? amd)
    {
        Visibility=amd?.Hardware.Found==true?Visibility.Visible:Visibility.Collapsed;
        if(amd==null) return;
        State.Text=amd.Message;
        Offer.Visibility=amd.Hardware.Eligible && !amd.Available?Visibility.Visible:Visibility.Collapsed;
        Drivers.Visibility=amd.Available?Visibility.Collapsed:Visibility.Visible;
        Detail.Text=amd.Hardware.Message+"\n"+(amd.Detail??"AMD Ryzen AI NPU 尚未经实机测试");
        Description.Text=(amd.HasRuntime?"通过 Windows ML 获取 AMD 组件。":
            "将从微软 NuGet 获取 Windows ML（52.2 MB），再由 Windows 获取 AMD 组件。")+
            "微软可能接收运行诊断信息。也可以直接用 CPU。";
        Get.Content=amd.HasRuntime?"获取 AMD 组件":"获取 AMD 支持";
    }

    internal async Task AcquireAsync(Runtime runtime,CancellationToken token)
    {
        Bar.Visibility=Visibility.Visible;
        Bar.IsIndeterminate=runtime.Amd?.HasRuntime==true;
        Bar.Value=0;
        var progress=new Progress<double>(p=>{
            if(token.IsCancellationRequested || !Bar.IsVisible) return;
            Bar.IsIndeterminate=p>=1;
            Bar.Value=p;
            State.Text=p>=1?"正在检查 AMD 组件…":$"正在下载 Windows ML　{p:P0}";
        });
        try { await runtime.DetectAsync(token,progress); }
        finally { Bar.Visibility=Visibility.Collapsed;Refresh(runtime.Amd); }
    }
    void Download(object sender,RoutedEventArgs e)
    {
        if(MessageBox.Show(Window.GetWindow(this),
            "请先阅读微软许可与 AMD 组件条款。是否同意并从官方来源获取所需组件？",
            "Yuzu · 获取 AMD 支持",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
            Requested?.Invoke();
    }
    void Link(string url)
    {
        try { Process.Start(new ProcessStartInfo(url){UseShellExecute=true}); }
        catch(Exception) { State.Text="无法打开链接。请检查默认浏览器。"; }
    }
    void License(object sender,RoutedEventArgs e)=>Link(WindowsMlPackage.License);
    void Terms(object sender,RoutedEventArgs e)=>Link(WindowsMlPackage.ProviderTerms);
    void Guide(object sender,RoutedEventArgs e)=>Link(WindowsMlPackage.DriverHelp);
}
