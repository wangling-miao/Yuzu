using System.Globalization;
using System.Windows.Data;

namespace Yuzu;

public sealed class OptionLabel:IValueConverter
{
    public object Convert(object value,Type target,object parameter,CultureInfo culture)=>value switch {
        Backend d=>d.Label(), PoseVariant p=>p.Label()+"  ·  "+ModelStore.PoseFor(p).Size,
        _=>value?.ToString()??""
    };
    public object ConvertBack(object value,Type target,object parameter,CultureInfo culture)=>Binding.DoNothing;
}

internal static class DeviceUi
{
    internal static readonly string[] SpeechChoices=["标准","灵敏 · 轻声说话","平稳 · 减少误动"];

    public static void Fit(Window window)
    {
        var area=SystemParameters.WorkArea;
        window.MaxWidth=Math.Max(380,area.Width-12);
        window.MaxHeight=Math.Max(380,area.Height-12);
        window.MinWidth=Math.Min(window.MinWidth,window.MaxWidth);
        window.MinHeight=Math.Min(window.MinHeight,window.MaxHeight);
        window.Width=Math.Min(window.Width,window.MaxWidth);
        window.Height=Math.Min(window.Height,window.MaxHeight);
    }
    internal static readonly Backend[] Choices=[Backend.Auto,Backend.CPU,Backend.NPU,Backend.AMD];
    public static bool Candidate(Backend d,DeviceAvailability available)=>d switch {
        Backend.Auto or Backend.CPU=>true, Backend.NPU=>available.Intel,Backend.AMD=>available.Amd,_=>false
    };
    public static string Failed(Exception e)
    {
        if(e.Message.Contains("找不到 Intel NPU",StringComparison.Ordinal))
            return "找不到 Intel NPU。已保留原设置，可改用 CPU。";
        if(e.Message.Contains("启动失败",StringComparison.Ordinal) || e.Message.Contains("跟踪方式不匹配",StringComparison.Ordinal))
            return "设备试跑失败。已保留原设置，可改用 CPU。";
        if(e is FileNotFoundException) return "找不到模型。请重新导入所选文件。";
        return Runtime.Friendly(e);
    }
    public static string Changed(Pipeline group,DeviceState state,bool active)
    {
        string run=(active?"正在使用":"试跑通过，摄像头仍关闭") + " · " + Lane(group,state);
        return state.Notes(group).Any(n=>n.Contains("NPU ·",StringComparison.Ordinal))?
            "部分模型未通过 NPU 试跑。"+run:run;
    }
    public static void BackendBox(ComboBox box,Backend? device,string? inherit=null,DeviceAvailability? available=null)
    {
        box.ItemTemplate=(DataTemplate)Application.Current.FindResource("OptionTemplate");
        var visible=Choices.Where(d=>available==null || Candidate(d,available) || d==device).Cast<object>().ToArray();
        box.ItemsSource=inherit==null?visible:[inherit,..visible];
        box.SelectedItem=device.HasValue?(object)device.Value:inherit;
    }
    public static void ModelBox(ComboBox box,PoseVariant variant)
    {
        box.ItemTemplate=(DataTemplate)Application.Current.FindResource("OptionTemplate");
        box.ItemsSource=Enum.GetValues<PoseVariant>();
        box.SelectedItem=variant;
    }
    public static Backend Selected(ComboBox box)=>box.SelectedItem is Backend d?d:Backend.Auto;
    public static Backend? Override(ComboBox box)=>box.SelectedItem is Backend d?d:null;
    public static string Note(CaptureSession s)
    {
        var notes=new[]{Pipeline.Face,Pipeline.Pose,Pipeline.Palm}.SelectMany(k=>s.State(k).Notes(k));
        return string.Join("\n",notes.Distinct());
    }

    public static string Lane(Pipeline key,DeviceState state)
    {
        if(!state.Ready) return state.Error==null?"暂停":"启动失败";
        return state.Detail!=null ? state.Describe(key) : key.Label()+" "+state.Short;
    }

    public static string FallbackHint(CaptureSession session)
    {
        var lanes=new[]{Pipeline.Face,Pipeline.Pose,Pipeline.Palm};
        var failed=lanes.SelectMany(key=>new[]{(key,session.State(key)),
                (key==Pipeline.Face?Pipeline.Tongue:Pipeline.Hand,session.State(key).Detail)})
            .Where(x=>x.Item2?.Reason is { } reason && (reason.Contains("Intel NPU ·",StringComparison.Ordinal) ||
                reason.Contains("AMD NPU ·",StringComparison.Ordinal)))
            .Select(x=>x.Item1.Label()+"改用 "+x.Item2!.Short).ToArray();
        return failed.Length==0?"":"部分模型未通过设备测试，"+string.Join("，",failed)+"。";
    }
}
