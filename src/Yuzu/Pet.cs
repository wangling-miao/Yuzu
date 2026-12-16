using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace Yuzu;

internal sealed class Pet : Window
{
    const int ExStyle=-20;
    const long Pass=0x20,NoActivate=0x08000000;
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW",SetLastError=true)]
    static extern nint GetStyle(nint hwnd,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW",SetLastError=true)]
    static extern nint SetStyle(nint hwnd,int index,nint style);
    readonly Scene scene=new();
    public Scene Stage=>scene;
    readonly Border demoBadge=new() {
        Background=new SolidColorBrush(Color.FromArgb(226,14,72,69)),
        CornerRadius=new CornerRadius(7), Padding=new Thickness(7,3,7,3),Margin=new Thickness(3),
        HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Bottom,
        IsHitTestVisible=false,Visibility=Visibility.Collapsed,
        Child=new TextBlock {Text="离线演示",Foreground=Brushes.White,FontSize=11}
    };
    public bool ShowingDemo => demoBadge.Visibility==Visibility.Visible;
    public Action? Menu;
    public Action? Settings;
    public Action? RequestExit;
    public Action? Moved;
    public double Zoom { get; private set; }
    public bool ClosingForExit { get; set; }
    public bool ClickThrough => IsLoaded && (GetStyle(new WindowInteropHelper(this).Handle,ExStyle).ToInt64()&Pass)!=0;
    public void SetPassthrough(bool enabled)
    {
        var hwnd=new WindowInteropHelper(this).EnsureHandle();
        var style=GetStyle(hwnd,ExStyle).ToInt64();
        var next=enabled ? style|Pass|NoActivate : style&~(Pass|NoActivate);
        if (SetStyle(hwnd,ExStyle,(nint)next)==0 && Marshal.GetLastPInvokeError()!=0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }
    public Pet(Preferences prefs)
    {
        Title="Yuzu · 桌宠";
        WindowStyle=WindowStyle.None;
        ResizeMode=ResizeMode.NoResize;
        AllowsTransparency=true;
        Background=Brushes.Transparent;
        Topmost=prefs.Topmost;
        ShowInTaskbar=false;
        ShowActivated=false;
        WindowStartupLocation=WindowStartupLocation.Manual;
        Content=new Grid { Background=Brushes.Transparent,Children={scene,demoBadge} };
        Resize(prefs.Size,false);
        if (prefs.Left is { } x && prefs.Top is { } y &&
            new Rect(SystemParameters.VirtualScreenLeft,SystemParameters.VirtualScreenTop,
                     SystemParameters.VirtualScreenWidth,SystemParameters.VirtualScreenHeight)
            .Contains(x+Width/2,y+Height/2)) { Left=x; Top=y; }
        else Dock();
        MouseLeftButtonDown+=(_,e)=>
        {
            if (e.ClickCount==2) { Settings?.Invoke();return; }
            if (e.ButtonState!=MouseButtonState.Pressed) return;
            try { DragMove(); Moved?.Invoke(); } catch(InvalidOperationException) { }
        };
        MouseRightButtonUp+=(_,_)=>Menu?.Invoke();
        MouseWheel+=(_,e)=>Resize(Zoom+.09*Math.Sign(e.Delta),true);
        Closing+=(_,e)=>{ if(!ClosingForExit) { e.Cancel=true; Dispatcher.InvokeAsync(()=>RequestExit?.Invoke()); } };
    }
    public void Resize(double scale,bool preserve)
    {
        double w=Width,h=Height;
        Zoom=Math.Clamp(scale,.55,2.5);
        Width=Math.Round(325*Zoom); Height=Math.Round(232*Zoom);
        if (preserve) { Left+=(w-Width)/2; Top+=h-Height; Moved?.Invoke(); }
    }
    public void Dock()
    {
        var work=SystemParameters.WorkArea;
        Left=work.Right-Width;
        Top=work.Bottom-Height;
        Moved?.Invoke();
    }
    public void LoadCharacter(Avatar model) => scene.Replace(new ModelView(model));
    public void Frame(Rig pose,double t,bool idle,bool demo=false)
    {
        demoBadge.Visibility=demo?Visibility.Visible:Visibility.Collapsed;
        scene.Set(pose,t,idle);
    }
}
