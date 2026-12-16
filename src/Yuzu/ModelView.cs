using System.Numerics;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace Yuzu;

internal sealed class ModelView : ICharacter
{
    public Model3DGroup Model { get; }=new();
    readonly Avatar asset;
    readonly List<Display> displays=[];
    readonly TranslateTransform3D idleShift=new();
    Rig last;
    bool initialized;
    sealed record Display(Part Part, MeshGeometry3D Mesh, MatrixTransform3D Placement, Vector3[] Points,
                          int[]? Remap, float[] Mix);

    public ModelView(Avatar avatar)
    {
        asset=avatar;
        var transforms=new Transform3DGroup();
        var centre=avatar.Centre;
        transforms.Children.Add(new TranslateTransform3D(-centre.X,-centre.Y,-centre.Z));
        double scale=3.86/avatar.Height;
        transforms.Children.Add(new ScaleTransform3D(scale,scale,scale));
        transforms.Children.Add(idleShift);
        Model.Transform=transforms;
        var materials=new SurfaceRenderer(avatar.Parts);
        foreach (var part in avatar.Parts)
        {
            var geometry=new MeshGeometry3D();
            var paint=materials.Build(part,geometry,out var remap);
            var local=new MatrixTransform3D();
            var piece=new GeometryModel3D(geometry,paint) { BackMaterial=paint,Transform=local };
            Model.Children.Add(piece);
            displays.Add(new(part,geometry,local,new Vector3[part.Positions.Length],remap,new float[part.Shapes.Length]));
        }
        Set(Rig.Neutral,0,true);
    }

    public void Set(Rig rig,double seconds,bool idle)
    {
        idleShift.OffsetY=Math.Sin(seconds*1.79)*.015;
        if (idle)
        {
            float blink=(float)Math.Max(0,1-Math.Abs(seconds%4.6-3.65)/.125);
            rig=rig with { LeftEye=blink,RightEye=blink };
        }
        if (initialized && rig==last) return;
        asset.Apply(rig);
        foreach(var d in displays)
        {
            var part=d.Part;
            if (part.Skin==null)
            {
                var m=asset.Transform(part.Node);
                d.Placement.Matrix=new Matrix3D(m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,
                    m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44);
                bool changed=!initialized;
                for (int k=0;k<part.Shapes.Length;k++)
                {
                    float value=asset.Weight(part.Shapes[k].Channel);
                    if (Math.Abs(d.Mix[k]-value)>.002f) { changed=true; d.Mix[k]=value; }
                }
                if (!changed) continue;
            }
            asset.Fill(part,d.Points,local:part.Skin==null);
            var points=new Point3DCollection(d.Remap?.Length??d.Points.Length);
            if (d.Remap==null)
            {
                foreach (var p in d.Points) points.Add(new Point3D(p.X,p.Y,p.Z));
            }
            else
            {
                foreach (int i in d.Remap)
                {
                    var p=d.Points[i];
                    points.Add(new Point3D(p.X,p.Y,p.Z));
                }
            }
            points.Freeze();
            d.Mesh.Positions=points;
        }
        last=rig;
        initialized=true;
    }
}

// WPF has no COLOR_0 vertex stream. Bake varying colors and the optional
// texture product into a per-triangle atlas once at import. Constant colors
// retain the full original texture resolution and shared mesh indices.
internal sealed class SurfaceRenderer
{
    sealed record Texture(int W,int H,byte[] Data);
    readonly Dictionary<byte[],Texture> decoded=[];
    readonly Dictionary<(Texture Image,Vector4 Tint,float AlphaCutoff),Brush> brushes=[];
    readonly int tile;
    int remaining=24_000_000;
    int rendered=30_000_000;
    public SurfaceRenderer(Part[] parts)
    {
        int faces=parts.Where(p=>p.Surface.Colors!=null).Sum(p=>p.Triangles.Length/3);
        tile=Math.Clamp((int)Math.Sqrt(9_000_000.0/Math.Max(1,faces)),5,36);
    }
    Texture? Read(byte[]? bytes)
    {
        if (bytes==null) return null;
        if (decoded.TryGetValue(bytes,out var texture)) return texture;
        using var stream=new MemoryStream(bytes,false);
        BitmapDecoder decoder=bytes[0]==137?
            new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.None):
            new JpegBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.None);
        var raw=decoder.Frames[0];
        int w=raw.PixelWidth,h=raw.PixelHeight;
        if (w is <1 or >4096 || h is <1 or >4096 || (remaining-=w*h)<0)
            throw new InvalidDataException("单张图片限 4096²，解码总量限 2400 万像素。");
        var frame=new FormatConvertedBitmap(raw,PixelFormats.Bgra32,null,0);
        byte[] pixels=new byte[w*h*4];
        frame.CopyPixels(pixels,w*4,0);
        return decoded[bytes]=new Texture(w,h,pixels);
    }
    static float Linear(float v) => v<=.04045f?v/12.92f:MathF.Pow((v+.055f)/1.055f,2.4f);
    static readonly float[] linear=Enumerable.Range(0,256).Select(i=>Linear(i/255f)).ToArray();
    static Vector4 Texel(Texture t,int i)
    {
        var d=t.Data;
        return new(linear[d[i+2]],linear[d[i+1]],linear[d[i]],d[i+3]/255f);
    }
    static Vector4 Sample(Texture? t,Vector2 uv)
    {
        if (t==null) return Vector4.One;
        int x=Math.Min(t.W-1,(int)((uv.X-MathF.Floor(uv.X))*t.W));
        int y=Math.Min(t.H-1,(int)((uv.Y-MathF.Floor(uv.Y))*t.H));
        return Texel(t,(y*t.W+x)*4);
    }
    static void Write(byte[] data,int n,Vector4 c)
    {
        var color=Color.FromScRgb(c.W,c.X,c.Y,c.Z);
        data[n]=color.B; data[n+1]=color.G; data[n+2]=color.R; data[n+3]=color.A;
    }
    byte[] Raster(int w,int h)
    {
        if ((rendered-=w*h)<0) throw new InvalidDataException("材质复杂度超过桌宠限制，请减少贴图或材质数量。");
        return new byte[w*h*4];
    }
    static Brush BrushFor(byte[] data,int w,int h)
    {
        var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,data,w*4);
        bitmap.Freeze();
        // glTF's UV origin is the upper left. The default relative viewport
        // expands the UV bounding box of each primitive to the whole atlas.
        // Preserve [0,1] even for primitives using a tiny color swatch.
        var brush=new ImageBrush(bitmap) {
            Stretch=Stretch.Fill,
            ViewportUnits=BrushMappingMode.Absolute, Viewport=new Rect(0,0,1,1),
            ViewboxUnits=BrushMappingMode.RelativeToBoundingBox, Viewbox=new Rect(0,0,1,1)
        };
        brush.Freeze();
        return brush;
    }

    public Material Build(Part part, MeshGeometry3D mesh, out int[]? remap)
    {
        var surface=part.Surface;
        var texture=Read(surface.Image);
        remap=null;
        Brush paint;
        if (surface.Colors is { } colors)
        {
            int count=part.Triangles.Length/3;
            int cols=(int)Math.Ceiling(Math.Sqrt(count));
            int w=cols*tile,h=(count+cols-1)/cols*tile;
            byte[] pixels=Raster(w,h);
            remap=part.Triangles;
            var uvs=new PointCollection(remap.Length);
            mesh.TriangleIndices=new Int32Collection(Enumerable.Range(0,remap.Length));
            for(int i=0;i<count;i++)
            {
                int x=i%cols*tile, y=i/cols*tile;
                int a=remap[i*3], b=remap[i*3+1], c=remap[i*3+2];
                double lo=1.5,hi=tile-1.5;
                uvs.Add(new((x+lo)/w,(y+lo)/h));
                uvs.Add(new((x+hi)/w,(y+lo)/h));
                uvs.Add(new((x+lo)/w,(y+hi)/h));
                for(int row=0;row<tile;row++)
                for(int col=0;col<tile;col++)
                {
                    float v=Math.Clamp((row-1f)/(tile-3),0,1),u=Math.Clamp((col-1f)/(tile-3),0,1);
                    float sum=Math.Max(1,u+v);
                    u/=sum; v/=sum;
                    float t=1-u-v;
                    Vector2 uv=surface.UV is { } tex ? t*tex[a]+u*tex[b]+v*tex[c] : Vector2.Zero;
                    Vector4 vertex=t*colors[a]+u*colors[b]+v*colors[c];
                    Write(pixels,4*((y+row)*w+x+col),surface.Color(Sample(texture,uv),vertex));
                }
            }
            mesh.TextureCoordinates=uvs;
            paint=BrushFor(pixels,w,h);
        }
        else
        {
            mesh.TriangleIndices=new Int32Collection(part.Triangles);
            if (texture!=null)
            {
                var key=(texture,surface.Tint,surface.AlphaCutoff);
                if(!brushes.TryGetValue(key,out var shared))
                {
                    var pixels=Raster(texture.W,texture.H);
                    for(int i=0;i<pixels.Length;i+=4)
                        Write(pixels,i,surface.Color(Texel(texture,i),Vector4.One));
                    shared=BrushFor(pixels,texture.W,texture.H);
                    brushes.Add(key,shared);
                }
                mesh.TextureCoordinates=new PointCollection(surface.UV!.Select(t=>new Point(t.X,t.Y)));
                paint=shared;
            }
            else
            {
                var tint=surface.Color(Vector4.One,Vector4.One);
                paint=new SolidColorBrush(Color.FromScRgb(tint.W,tint.X,tint.Y,tint.Z));
            }
        }
        // WPF EmissiveMaterial alone writes additive RGB but no coverage on
        // transparent render targets. Use a single alpha-bearing diffuse pass.
        // White ambient and zero directional response reproduce unlit glTF.
        Material material=new DiffuseMaterial(paint) {
            AmbientColor=surface.Unlit?Colors.White:Color.FromRgb(188,184,199),
            Color=surface.Unlit?Colors.Black:Colors.White
        };
        material.Freeze();
        return material;
    }
}
