using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Yuzu.Core;

// PCI match is a prerequisite only. It never declares a graph runnable.
public sealed record AmdHardware(string Family,Version? Driver,bool Started,int WindowsBuild)
{
    public static readonly Version MinimumDriver=new(32,0,203,280);
    public bool Found=>Family.Length!=0;
    public bool Eligible=>Found && Started && Driver>=MinimumDriver && WindowsBuild>=26100;
    public string Message=>!Found?"找不到 AMD NPU":
        WindowsBuild<26100?"AMD NPU 需要 Windows 11 24H2 或更新版本":
        !Started?"AMD NPU 未启动。请检查设备管理器和驱动。":
        Driver==null?"无法确认 AMD NPU 驱动版本":
        Driver<MinimumDriver?"请先更新 AMD NPU 驱动":
        $"AMD NPU · {Family} · 驱动 {Driver}";

    public static string Identify(string hardwareId)
    {
        // Documented revision list, PCI bus IDs only. No device instance
        // paths, unique serial numbers or persistent inventory are retained.
        var id=hardwareId.ToUpperInvariant();
        if(!id.StartsWith(@"PCI\VEN_1022&DEV_",StringComparison.Ordinal)) return "";
        var fields=id.Split('&');
        var rev=fields.FirstOrDefault(x=>x.StartsWith("REV_",StringComparison.Ordinal));
        return (fields[1],rev) switch {
            ("DEV_1502","REV_00")=>"Phoenix / Hawk Point",
            ("DEV_17F0","REV_00" or "REV_10" or "REV_11")=>"Strix",
            ("DEV_17F0","REV_20")=>"Krackan Point",
            _=>""
        };
    }

    public static AmdHardware Inspect()
    {
        if(!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture!=Architecture.X64)
            return new("",null,false,0);
        int build=Environment.OSVersion.Version.Build;
        const uint present=2,allClasses=4,hardwareIds=1,started=8,hasProblem=0x400;
        var list=SetupDiGetClassDevsW(IntPtr.Zero,"PCI",IntPtr.Zero,present|allClasses);
        if(list==new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            AmdHardware found=new("",null,false,build);
            byte[] bytes=new byte[8192];
            for(uint i=0;;++i)
            {
                var info=new Info { Size=(uint)Marshal.SizeOf<Info>() };
                if(!SetupDiEnumDeviceInfo(list,i,ref info))
                {
                    int error=Marshal.GetLastWin32Error();
                    if(error==259) return found;
                    throw new Win32Exception(error);
                }
                if(!SetupDiGetDeviceRegistryPropertyW(list,ref info,hardwareIds,out _,bytes,
                    (uint)bytes.Length,out uint size) || size>bytes.Length) continue;
                var family=Encoding.Unicode.GetString(bytes,0,(int)size).Split('\0')
                    .Select(Identify).FirstOrDefault(x=>x.Length>0);
                if(family==null) continue;
                bool ok=CM_Get_DevNode_Status(out var flags,out var problem,info.DevInst,0)==0 &&
                    problem==0 && (flags&(started|hasProblem))==started;
                // DEVPKEY_Device_DriverVersion (DEVPROP_TYPE_STRING).
                var key=new PropertyKey { Id=new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"),Pid=3 };
                Version? version=null;
                if(SetupDiGetDevicePropertyW(list,ref info,ref key,out uint type,bytes,
                    (uint)bytes.Length,out var length,0) && type==18 && length<=bytes.Length)
                    Version.TryParse(Encoding.Unicode.GetString(bytes,0,(int)length).TrimEnd('\0'),out version);
                found=new(family,version,ok,build);
                if(found.Eligible) return found;
            }
        }
        finally { SetupDiDestroyDeviceInfoList(list); }
    }

    [StructLayout(LayoutKind.Sequential)] struct Info { public uint Size; public Guid Class; public uint DevInst; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] struct PropertyKey { public Guid Id; public uint Pid; }
    [DllImport("setupapi.dll",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr SetupDiGetClassDevsW(IntPtr cls,string enumerator,IntPtr parent,uint flags);
    [DllImport("setupapi.dll",ExactSpelling=true,SetLastError=true)]
    static extern bool SetupDiEnumDeviceInfo(IntPtr list,uint index,ref Info info);
    [DllImport("setupapi.dll",ExactSpelling=true)]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr list);
    [DllImport("setupapi.dll",ExactSpelling=true)]
    static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr list,ref Info info,uint key,out uint type,
        [Out] byte[] bytes,uint size,out uint required);
    [DllImport("setupapi.dll",ExactSpelling=true)]
    static extern bool SetupDiGetDevicePropertyW(IntPtr list,ref Info info,ref PropertyKey key,out uint type,
        [Out] byte[] bytes,uint size,out uint required,uint flags);
    [DllImport("cfgmgr32.dll",ExactSpelling=true)]
    static extern uint CM_Get_DevNode_Status(out uint flags,out uint problem,uint devInst,uint reserved);
}
