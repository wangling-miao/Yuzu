using Yuzu.Core;

namespace Yuzu.Tests;

// A detail network consumes a crop from its parent, never the entire frame.
// Use the same seven graphs, three queues and preference rules as desktop.
internal sealed class ReplayLanes:IAsyncDisposable
{
    internal static readonly Pipeline[] Groups=[Pipeline.Face, Pipeline.Pose, Pipeline.Palm];
    internal List<InferenceLane> Running { get; }=[];
    ReplayLanes() { }

    internal static async Task<ReplayLanes> Start(string folder,TrackingMode mode,Backend backend)
    {
        var cfg=new Preferences {
            Mode=mode,Face=backend,Pose=backend,Hand=backend,
            FingerDevice=backend,TongueDevice=backend
        };
        using var http=new HttpClient();
        var models=new ModelStore(folder,folder,http).Inspect(cfg.PoseModel);
        if(!models.ReadyFor(cfg)) throw new InvalidDataException("Incomplete verified model set");
        var availability=DeviceAvailability.FromProbe(NativeProcessor.Probe());
        var result=new ReplayLanes();
        try
        {
            foreach(var group in Groups)
            {
                int rate=cfg.Rate(group);
                var processor=DevicePlan.Open(group,cfg,models,availability);
                var lane=new InferenceLane(processor,rate);
                result.Running.Add(lane);
                Console.WriteLine($"{group} requested={backend} actual={lane.State.Describe(group)} target={rate}Hz");
            }
            return result;
        }
        catch { await result.DisposeAsync();throw; }
    }
    public async ValueTask DisposeAsync()=>
        await Task.WhenAll(Running.Select(l=>l.DisposeAsync().AsTask()));
}
