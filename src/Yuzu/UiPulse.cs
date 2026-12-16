using System.Windows.Threading;

namespace Yuzu;

// Sample the latest state once per refresh. A dispatcher timer depends on
// low-priority WM_TIMER delivery, which can stall during continuous rendering.
// Keep at most one queued or active callback, even across a slow UI frame.
internal sealed class UiPulse(int milliseconds)
{
    readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;
    Timer? timer;
    public bool IsEnabled=>timer!=null;
    public event EventHandler? Tick;

    public void Start()
    {
        dispatcher.VerifyAccess();
        if(timer!=null) return;
        int pending=0;
        Timer? owner=null;
        owner=timer=new Timer(_=>{
            if(Interlocked.Exchange(ref pending,1)!=0) return;
            dispatcher.BeginInvoke(DispatcherPriority.Normal,new Action(()=>{
                try
                {
                    // Stop / restart invalidates any callback still in the queue.
                    if(owner==timer) Tick?.Invoke(this,EventArgs.Empty);
                }
                finally { Volatile.Write(ref pending,0); }
            }));
        },null,Timeout.Infinite,Timeout.Infinite);
        timer.Change(milliseconds,milliseconds);
    }

    public void Stop()
    {
        dispatcher.VerifyAccess();
        timer?.Dispose();
        timer=null;
    }
}
