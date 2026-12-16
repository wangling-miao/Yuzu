using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using Yuzu.Core;

namespace Yuzu.Tests;

// A software geometry check for the two generated fixtures at desktop size.
// No WPF device is required here. Windows Smoke separately renders real WPF.
// These fixtures are opaque and their only embedded texture is a constant tint.
internal static class RigRaster
{
    const int Side=200, Sample=3, N=Side*Sample;
    static int Byte(float linear)=>Math.Clamp((int)Math.Round(255*(linear<.0031308f?
        12.92f*linear:1.055f*MathF.Pow(linear,1/2.4f)-.055f)),0,255);

    public static byte[] Render(Avatar avatar,Rig pose,bool omitTongue=false)
    {
        avatar.Apply(pose);
        var depth=new float[N*N];
        Array.Fill(depth,float.NegativeInfinity);
        var color=new int[N*N];
        Array.Fill(color,0xE7E9E3);
        float scale=3.86f/4.55f*N/avatar.Height;
        Vector3 screen(Vector3 p)=>(p-avatar.Centre)*new Vector3(scale,-scale,1)+new Vector3(N/2,N/2,0);
        foreach(var part in avatar.Parts)
        {
            if(omitTongue && part.Shapes.Any(s=>s.Channel==Expression.TongueOut)) continue;
            var points=avatar.Vertices(part);
            var s=part.Surface;
            var tex=s.Image==null?Vector4.One:new Vector4(.871f,1,1,1);
            for(int j=0;j<part.Triangles.Length;j+=3)
            {
                int i=part.Triangles[j];
                var a=screen(points[i]);
                var b=screen(points[part.Triangles[j+1]]);
                var c=screen(points[part.Triangles[j+2]]);
                Vector3 e=b-a,f=c-a;
                float determinant=e.X*f.Y-e.Y*f.X;
                if(Math.Abs(determinant)<1e-6f) continue;
                int minX=Math.Clamp((int)MathF.Floor(Math.Min(a.X,Math.Min(b.X,c.X))),0,N-1);
                int maxX=Math.Clamp((int)MathF.Ceiling(Math.Max(a.X,Math.Max(b.X,c.X))),0,N-1);
                int minY=Math.Clamp((int)MathF.Floor(Math.Min(a.Y,Math.Min(b.Y,c.Y))),0,N-1);
                int maxY=Math.Clamp((int)MathF.Ceiling(Math.Max(a.Y,Math.Max(b.Y,c.Y))),0,N-1);
                var rgb=s.Color(tex,s.Colors?[i]??Vector4.One);
                if(rgb.W<.5f) continue;
                int tint=(Byte(rgb.X)<<16)|(Byte(rgb.Y)<<8)|Byte(rgb.Z);
                for(int y=minY;y<=maxY;y++)
                for(int x=minX;x<=maxX;x++)
                {
                    float dx=x+.5f-a.X,dy=y+.5f-a.Y;
                    float u=(dx*f.Y-dy*f.X)/determinant;
                    float v=(dy*e.X-dx*e.Y)/determinant;
                    if(u<0 || v<0 || u+v>1) continue;
                    int k=y*N+x;
                    float z=a.Z+u*e.Z+v*f.Z;
                    if(z<=depth[k]) continue;
                    depth[k]=z;
                    color[k]=tint;
                }
            }
        }
        byte[] data=new byte[Side*Side*3];
        for(int y=0;y<Side;y++)
        for(int x=0;x<Side;x++)
        for(int c=0;c<3;c++)
        {
            int acc=0;
            for(int v=0;v<Sample;v++)
            for(int u=0;u<Sample;u++)
                acc+=(color[(y*Sample+v)*N+x*Sample+u]>>(16-c*8))&255;
            data[(y*Side+x)*3+c]=(byte)(acc/(Sample*Sample));
        }
        return data;
    }

    public static int Changed(byte[] a,byte[] b,int threshold=39)
    {
        int count=0;
        for(int i=0;i<a.Length;i+=3)
            if(Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>=threshold) count++;
        return count;
    }

    public static void Save(string path,List<byte[]> frames,int columns)
    {
        if(frames.Count%columns!=0) throw new ArgumentException("incomplete raster row");
        int width=Side*columns,height=Side*frames.Count/columns;
        using var stream=File.Create(path);
        stream.Write(new byte[]{137,80,78,71,13,10,26,10});
        void Block(string type,byte[] bytes)
        {
            Span<byte> integer=stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(integer,bytes.Length);
            stream.Write(integer);
            byte[] name=Encoding.ASCII.GetBytes(type);
            stream.Write(name);
            stream.Write(bytes);
            uint crc=uint.MaxValue;
            foreach(byte val in name.Concat(bytes))
            {
                crc^=val;
                for(int k=0;k<8;k++) crc=(crc&1)==1?(crc>>1)^0xEDB88320:crc>>1;
            }
            BinaryPrimitives.WriteUInt32BigEndian(integer,~crc);
            stream.Write(integer);
        }
        byte[] header=new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header,width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4),height);
        header[8]=8; header[9]=2;
        Block("IHDR",header);
        using var packed=new MemoryStream();
        using(var zip=new ZLibStream(packed,CompressionLevel.Optimal,true))
            for(int y=0;y<height;y++)
            {
                zip.WriteByte(0);
                for(int i=0;i<columns;i++)
                    zip.Write(frames[y/Side*columns+i],y%Side*Side*3,Side*3);
            }
        Block("IDAT",packed.ToArray());
        Block("IEND",[]);
    }

    // The warm-up poses use typical live weights, not artificially full
    // flexion. Changing the bend must move a surface with nonzero area.
    public static List<byte[]> TongueGallery(Avatar avatar)
    {
        List<byte[]> frames=[];
        foreach(var tongue in new TonguePose[]{default,new(.58f,0,0),new(.67f,.31f,0),
                    new(.67f,-.31f,0),new(.57f,0,.43f),new(.74f,0,-.63f)})
            frames.Add(Render(avatar,Rig.Neutral with {Tongue=tongue,Jaw=.22f}));
        return frames;
    }

    public static void Gallery(string folder,string path)
    {
        List<byte[]> result=[];
        foreach(string name in new[]{"Mint","Orbit"})
        {
            var a=Glb.Load(Path.Combine(folder,name+".glb"));
            foreach(float roll in new[]{0f,90,180,0,0,0})
            {
                int j=result.Count%6;
                var hand=HandMotion.Decode(HandTests.Build(true,roll,j is 3 or 4?1:0,j==4?1:-1,j==5?1:0),true);
                var pose=DemoMotion.Hand(.75f,.39f,.77f);
                result.Add(Render(a,pose with { Right=pose.Right with { Hand=hand } }));
            }
            result.AddRange(TongueGallery(a));
            foreach(var tongue in new TonguePose[]{default,new(.36f,0,0),new(.94f,.74f,0),
                        new(.94f,-.74f,0),new(.94f,0,.91f),new(.94f,0,-.91f)})
                result.Add(Render(a,Rig.Neutral with {Tongue=tongue,Jaw=.34f}));
        }
        Save(path,result,6);
    }
}
