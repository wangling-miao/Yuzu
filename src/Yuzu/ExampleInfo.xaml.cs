using System.Diagnostics;

namespace Yuzu;

public partial class ExampleInfo : Window
{
    internal const string Url="https://github.com/wangling-miao/anime-desktop-pet/blob/main/tools/make_examples.py";
    public ExampleInfo()
    {
        InitializeComponent();
        var work=SystemParameters.WorkArea;
        Height=Math.Clamp(Height,MinHeight,Math.Max(MinHeight,work.Height-32));
        Width=Math.Clamp(Width,MinWidth,Math.Max(MinWidth,work.Width-32));
        Legal.Text=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"docs","CC0-1.0.txt"));
        Mint.Replace(new ModelView(Glb.Load(Runtime.Bundled("Mint"))));
        Orbit.Replace(new ModelView(Glb.Load(Runtime.Bundled("Orbit"))));
        Mint.Set(Rig.Neutral with {Smile=.44f,Roll=-3},0,false);
        Orbit.Set(Rig.Neutral with {Right=new Arm(.05f,80f,160f,.1f),Jaw=.25f},0,false);
    }
    internal static void Open(Window? owner)
    {
        try
        {
            var info=new ExampleInfo();
            if(owner?.IsVisible==true) info.Owner=owner;
            if(owner is not Setup) info.WindowStartupLocation=WindowStartupLocation.CenterScreen;
            info.ShowDialog();
        }
        catch(Exception ex) { MessageBox.Show(Runtime.Friendly(ex),"Yuzu · 示例与许可"); }
    }
    void Dismiss(object sender,RoutedEventArgs e)=>Close();
    void Source(object sender,RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(Url){UseShellExecute=true}); }
        catch(Exception) { MessageBox.Show("无法打开浏览器。请复制链接后访问。\n"+Url,"Yuzu"); }
    }
}
