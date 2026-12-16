using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Drawing=System.Drawing;
using Format=System.Drawing.Imaging.PixelFormat;

namespace Yuzu;

// For the isolated --self-test only. Ask our comparison dialog to paint its
// own client area. Never enumerate windows or capture the desktop. This tests
// the composited pair of live views, not a second offscreen 3D render pass.
internal static class ComparisonPixels
{
    [StructLayout(LayoutKind.Sequential)]
    struct Bounds { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")]
    static extern bool GetClientRect(nint window,out Bounds bounds);
    [DllImport("user32.dll")]
    static extern bool ClientToScreen(nint window,ref Drawing.Point point);
    [DllImport("user32.dll")]
    static extern bool PrintWindow(nint window,nint dc,uint flags);

    internal static (AvatarCheck.Frame Mint, AvatarCheck.Frame Orbit) Capture(
        Window dialog,Scene mint,Scene orbit,string path)
    {
        dialog.Dispatcher.VerifyAccess();
        if(!dialog.IsLoaded || !dialog.IsVisible || Window.GetWindow(mint)!=dialog ||
            Window.GetWindow(orbit)!=dialog)
            throw new InvalidOperationException("Comparison dialog is not visible");
        var handle=new WindowInteropHelper(dialog).Handle;
        var offset=new Drawing.Point();
        if(handle==0 || !GetClientRect(handle,out var r) || !ClientToScreen(handle,ref offset))
            throw new InvalidOperationException("Comparison window has no client area");
        int width=r.Right-r.Left,height=r.Bottom-r.Top;
        if(width is <100 or >8192 || height is <100 or >8192)
            throw new InvalidOperationException($"Invalid comparison size {width} x {height}");
        using var image=new Drawing.Bitmap(width,height,Format.Format32bppRgb);
        using(var g=Drawing.Graphics.FromImage(image))
        {
            var dc=g.GetHdc();
            const uint clientOnly=1,renderFullContent=2;
            try
            {
                if(!PrintWindow(handle,dc,clientOnly|renderFullContent))
                    throw new InvalidOperationException("Comparison client paint failed");
            }
            finally { g.ReleaseHdc(dc); }
        }
        image.Save(path,Drawing.Imaging.ImageFormat.Png);
        var data=new byte[checked(width*height*4)];
        var bits=image.LockBits(new Drawing.Rectangle(0,0,width,height),
            Drawing.Imaging.ImageLockMode.ReadOnly,Format.Format32bppRgb);
        try
        {
            for(int i=0;i<height;i++)
                Marshal.Copy(bits.Scan0+i*bits.Stride,data,i*width*4,width*4);
        }
        finally { image.UnlockBits(bits); }
        for(int i=3;i<data.Length;i+=4) data[i]=255;
        var frame=BitmapSource.Create(width,height,96,96,PixelFormats.Pbgra32,null,data,width*4);
        AvatarCheck.Frame Part(Scene scene)
        {
            var a=scene.PointToScreen(new Point(0,0));
            var b=scene.PointToScreen(new Point(scene.ActualWidth,scene.ActualHeight));
            int x=(int)Math.Ceiling(a.X)-offset.X+1,y=(int)Math.Ceiling(a.Y)-offset.Y+1;
            int w=(int)Math.Floor(b.X-a.X)-3,h=(int)Math.Floor(b.Y-a.Y)-3;
            if(x<0 || y<0 || x+w>width || y+h>height || w<100 || h<100)
                throw new InvalidOperationException($"Clipped comparison {x},{y} {w}x{h} in {width}x{height}");
            return AvatarCheck.Region(frame,new Int32Rect(x,y,w,h));
        }
        return (Part(mint),Part(orbit));
    }
}
