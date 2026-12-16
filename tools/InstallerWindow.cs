// Loaded only by the disposable Windows installer acceptance test.
// All clicks and window renders are limited to the Yuzu installer dialogs.
using System;
using System.Text;
using System.Runtime.InteropServices;

public static class InstallerWindow
{
    [ComImport,Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLink { }
    [ComImport,Guid("000214F9-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int capacity, IntPtr fileInfo, uint flags);
    }
    // Open the Unicode shortcut read-only. WScript.Shell.CreateShortcut can
    // also create a new, empty shortcut when the file doesn't resolve.
    public static string LinkTarget(string file)
    {
        var link=new ShellLink();
        try {
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(file,0);
            var path=new StringBuilder(32768);
            ((IShellLinkW)link).GetPath(path,path.Capacity,IntPtr.Zero,0);
            return path.ToString();
        } finally { Marshal.FinalReleaseComObject(link); }
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetExitCodeProcess(Microsoft.Win32.SafeHandles.SafeProcessHandle handle,out uint exitCode);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern uint WaitForSingleObject(Microsoft.Win32.SafeHandles.SafeProcessHandle handle,uint timeout);
    public static uint WaitForExit(Microsoft.Win32.SafeHandles.SafeProcessHandle handle)
    {
        if(WaitForSingleObject(handle,45000)!=0) throw new TimeoutException("The application did not exit");
        uint exitCode;
        if(!GetExitCodeProcess(handle,out exitCode)) throw new System.ComponentModel.Win32Exception();
        return exitCode;
    }
    delegate bool Visitor(IntPtr hwnd, IntPtr data);
    [DllImport("user32")] static extern bool EnumWindows(Visitor cb, IntPtr data);
    [DllImport("user32")] static extern bool EnumChildWindows(IntPtr parent, Visitor cb, IntPtr data);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32")] static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder b, int size);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder b, int size);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, uint m, UIntPtr w, StringBuilder s, uint flags, uint ms, out UIntPtr result);
    [DllImport("user32")] static extern IntPtr GetDlgItem(IntPtr hwnd, int id);
    [DllImport("user32")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr h, out Rect rect);
    [DllImport("user32")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }
    public static Rect Bounds(IntPtr hwnd)
    {
        Rect r;
        if (!GetWindowRect(hwnd, out r)) throw new InvalidOperationException("Missing window");
        return r;
    }
    public static string VisibleText(IntPtr parent)
    {
        var text=new StringBuilder();
        EnumChildWindows(parent, (h, _) => {
            if(IsWindowVisible(h))
            {
                var b=new StringBuilder(2048);
                UIntPtr result;
                SendMessageTimeout(h,13,(UIntPtr)2048,b,2,500,out result);
                if(b.Length>0) text.AppendLine(b.ToString());
            }
            return true;
        }, IntPtr.Zero);
        return text.ToString();
    }
    public static string Report(uint pid,string caption)
    {
        var text=new StringBuilder();
        EnumWindows((h, _) => {
            uint owner;
            GetWindowThreadProcessId(h,out owner);
            if ((pid!=0 && pid!=owner) || !IsWindowVisible(h)) return true;
            var b=new StringBuilder(256);
            GetClassName(h,b,256);
            if(b.ToString()!="#32770") return true;
            GetWindowText(h,b,256);
            if(pid==0 && !b.ToString().StartsWith(caption,StringComparison.Ordinal)) return true;
            var button=GetDlgItem(h,1);
            text.AppendFormat("pid={0} window={1} enabled={2} next={3} title={4}\n", owner,h,
               IsWindowEnabled(h),button!=IntPtr.Zero && IsWindowEnabled(button),b);
            text.Append(VisibleText(h));
            return true;
        },IntPtr.Zero);
        return text.ToString();
    }
    public static IntPtr Find(uint pid,string caption,string page)
    {
        IntPtr found=IntPtr.Zero;
        EnumWindows((h, _) => {
            uint owner;
            GetWindowThreadProcessId(h,out owner);
            if((pid!=0 && pid!=owner) || !IsWindowVisible(h)) return true;
            var b=new StringBuilder(128);
            GetClassName(h,b,128);
            if(b.ToString()!="#32770") return true;
            GetWindowText(h,b,128);
            if(!b.ToString().StartsWith(caption,StringComparison.Ordinal)) return true;
            var button=GetDlgItem(h,1);
            if(!IsWindowEnabled(h) || button==IntPtr.Zero || !IsWindowVisible(button) ||
               !IsWindowEnabled(button) || !VisibleText(h).Contains(page)) return true;
            found=h;
            return false;
        }, IntPtr.Zero);
        return found;
    }
    public static void Next(IntPtr hwnd)
    {
        var button=GetDlgItem(hwnd,1);
        // WM_COMMAND, IDOK / BN_CLICKED. BM_CLICK can be lost if the
        // hosted runner's desktop does not grant activation to this dialog.
        if (button==IntPtr.Zero || !IsWindowEnabled(hwnd) || !IsWindowVisible(button) ||
            !IsWindowEnabled(button) || !PostMessage(hwnd,0x111,(IntPtr)1,button))
            throw new InvalidOperationException("Cannot click the setup button");
    }
}
