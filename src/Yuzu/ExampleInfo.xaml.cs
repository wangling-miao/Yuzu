using System.Diagnostics;

namespace Yuzu;

public partial class ExampleInfo : Window
{
    const string Origin="https://github.com/wangling-miao/Yuzu";
    static string Revision
    {
        get
        {
            var info=System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(ExampleInfo).Assembly);
            var id=info?.InformationalVersion.Split('+').LastOrDefault();
            return id?.Length==40 && id.All(Uri.IsHexDigit)?id:"main";
        }
    }
    public ExampleInfo()
    {
        InitializeComponent();
        var work=SystemParameters.WorkArea;
        Height=Math.Clamp(Height,MinHeight,Math.Max(MinHeight,work.Height-32));
        Width=Math.Clamp(Width,MinWidth,Math.Max(MinWidth,work.Width-32));
        AppLegal.Text=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"LICENSE"));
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
    void Source(object sender,RoutedEventArgs e)=>Visit($"{Origin}/blob/{Revision}/tools/make_examples.py");
    void AppSource(object sender,RoutedEventArgs e)=>Visit($"{Origin}/tree/{Revision}");
    void Notices(object sender,RoutedEventArgs e)
    {
        try
        {
            var path=Path.Combine(AppContext.BaseDirectory,"THIRD_PARTY.md");
            Process.Start(new ProcessStartInfo("notepad.exe"){ ArgumentList={path}, UseShellExecute=false });
        }
        catch(Exception) { MessageBox.Show("请打开应用目录中的 THIRD_PARTY.md。","Yuzu"); }
    }
    static void Visit(string url)
    {
        try { Process.Start(new ProcessStartInfo(url){UseShellExecute=true}); }
        catch(Exception) { MessageBox.Show("无法打开浏览器。请复制链接后访问。\n"+url,"Yuzu"); }
    }
}
