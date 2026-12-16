using Forms=System.Windows.Forms;

namespace Yuzu;

public partial class App
{
    readonly Forms.ToolStripMenuItem compute=new("计算设备");
    readonly Forms.ToolStripMenuItem settingsItem=new("跟踪设置…");
    readonly Forms.ToolStripMenuItem recalibrate=new("重新校准");
    readonly Forms.ToolStripMenuItem setupItem=new("重新运行设置向导");
    readonly Dictionary<Pipeline,Forms.ToolStripMenuItem> groups=[];
    readonly Dictionary<(Pipeline,Backend),Forms.ToolStripMenuItem> choices=[];
    Window? tool;
    Task pending=Task.CompletedTask;
    string switchingText="";
    static string GroupName(Pipeline group)=>group==Pipeline.Palm?"手部":group.Label();

    void BuildTrackingMenu()
    {
        menu.Items.Add(compute);
        foreach(var key in new[]{Pipeline.Face,Pipeline.Pose,Pipeline.Palm})
        {
            var group=new Forms.ToolStripMenuItem(GroupName(key));
            groups.Add(key,group);
            compute.DropDownItems.Add(group);
            foreach(var backend in DeviceUi.Choices)
            {
                var item=new Forms.ToolStripMenuItem(backend.Label());
                choices.Add((key,backend),item);
                group.DropDownItems.Add(item);
                item.Click+=(_,_)=>BeginTool(()=>SwitchAsync(key,backend));
            }
        }
        settingsItem.Click+=(_,_)=>OpenSettings();
        recalibrate.Click+=(_,_)=>BeginTool(CalibrateAsync);
        setupItem.Click+=async (_,_)=>await ConfigureAsync();
        menu.Items.Add(settingsItem);
        menu.Items.Add(recalibrate);
        menu.Items.Add(setupItem);
    }

    void OpenSettings()
    {
        if(!runtime.Prefs.Usable) { _=ConfigureAsync();return; }
        BeginTool(SettingsAsync);
    }

    void RefreshTrackingMenu(bool active)
    {
        var p=runtime.Prefs;
        var s=runtime.Session;
        setupItem.Enabled=!switching && !exiting;
        settingsItem.Enabled=recalibrate.Enabled=compute.Enabled=active && p.Usable;
        foreach(var (key,group) in groups)
        {
            bool enabled=p.Usable && p.Enabled(key);
            var live=s?.State(key);
            string actual=enabled?live is {Ready:true}?live.Describe(key):live?.Error!=null?"启动失败":"已暂停":"未开启";
            group.Text=GroupName(key)+"　·　"+actual;
            group.Enabled=enabled;
            group.ToolTipText=live==null?"":string.Join("\n",live.Notes(key));
            foreach(var backend in DeviceUi.Choices)
            {
                var item=choices[(key,backend)];
                item.Checked=p.For(key)==backend;
                bool available=DeviceUi.Candidate(backend,runtime.Available);
                item.Available=available || item.Checked;
                item.Enabled=enabled && available;
                string suffix=!available?"（不可用）":backend==Backend.Auto?"":
                    live?.Device==backend?(live.Mixed?"（部分使用）":"（使用中）"):
                    backend==Backend.CPU?"":"（先试跑）";
                item.Text=backend.Label()+suffix;
                item.ToolTipText=p.Detail(key)!=null?"此选择同时应用到整组。可在跟踪设置中单独指定设备。":"试跑通过后切换";
            }
        }
        if(switchingText.Length>0) status.Text=switchingText;
    }

    async Task DiscoverAsync(Runtime host)
    {
        try
        {
            await host.DetectAsync(exit.Token);
            if(!exiting && host==runtime) UpdateMenu();
        }
        catch(Exception) { /* The original probe error is shown on an explicit settings check. */ }
    }

    void BeginTool(Func<Task> action)
    {
        if(tool!=null) { Restore();return; }
        if(switching || exiting || wizard!=null || pet?.IsVisible!=true || !runtime.Prefs.Usable) return;
        pending=RunToolAsync(action);
    }
    async Task RunToolAsync(Func<Task> action)
    {
        switching=true;
        try { UpdateMenu(); await action(); }
        catch(OperationCanceledException) when(exiting) { }
        catch(Exception ex) { if(!exiting) Notify(DeviceUi.Failed(ex)); }
        finally
        {
            switching=false;
            switchingText="";
            tool=null;
            if(!exiting) UpdateMenu();
        }
    }
    async Task SwitchAsync(Pipeline key,Backend target)
    {
        switchingText="正在试跑"+GroupName(key)+"设备…";
        UpdateMenu();
        var state=await runtime.ChangeAsync(key,runtime.Prefs.Change(key,target),exit.Token);
        Notify(DeviceUi.Changed(key,state,runtime.Session!=null));
    }

    async Task PresentAsync(Window window)
    {
        tool=window;
        var end=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed+=(_,_)=>end.TrySetResult();
        window.Show();
        window.Activate();
        await end.Task;
    }

    async Task SettingsAsync()
    {
        var editor=new DeviceSettings(runtime,exit.Token);
        await PresentAsync(editor);
        await editor.Finished;
        if(!exiting && editor.RequestCalibration) await CalibrateAsync();
    }

    async Task CalibrateAsync()
    {
        await using var editor=new Recalibrate(runtime,exit.Token);
        await PresentAsync(editor);
        if(editor.Saved) Notify("已保存校准");
    }
}
