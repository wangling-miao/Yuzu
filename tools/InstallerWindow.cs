// Loaded only by the disposable Windows installer acceptance test.
// All clicks and window renders are limited to the Yuzu installer dialogs.
using System;
using System.Text;
using System.Runtime.InteropServices;

public static class InstallerWindow
{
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
            if(button==IntPtr.Zero || !IsWindowEnabled(button) || !VisibleText(h).Contains(page)) return true;
            found=h;
            return false;
        }, IntPtr.Zero);
        return found;
    }
    public static void Next(IntPtr hwnd)
    {
        var button=GetDlgItem(hwnd,1);
        if (button==IntPtr.Zero || !IsWindowEnabled(button) || !PostMessage(button,0xF5,IntPtr.Zero,IntPtr.Zero))
            throw new InvalidOperationException("Cannot click the setup button");
    }
}
