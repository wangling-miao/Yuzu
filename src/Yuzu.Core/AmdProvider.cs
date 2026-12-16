using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Yuzu.Core;

// Acquired only from the certified Windows ML catalog. The host holds the
// checked runtime DLL for the life of the process. Each native engine retains
// the provider even if the UI closes its discovery handle during a switch.
public sealed class AmdProvider:SafeHandleZeroOrMinusOneIsInvalid
{
    const string Dll="yuzu_tracker";
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]
    static extern int yz_amd_open(uint abi,IntPtr entry,[MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        out IntPtr result,[Out] byte[] message,uint capacity);
    [DllImport(Dll,CallingConvention=CallingConvention.Cdecl)]
    static extern void yz_amd_close(IntPtr provider);

    internal AmdProvider(IntPtr entry,string path):base(true)
    {
        byte[] msg=new byte[4096];
        if(yz_amd_open(1,entry,path,out var p,msg,(uint)msg.Length)!=0)
            throw new InvalidOperationException(Encoding.UTF8.GetString(msg.AsSpan(0,Array.IndexOf(msg,(byte)0))));
        SetHandle(p);
    }
    protected override bool ReleaseHandle() { yz_amd_close(handle); return true; }
}
