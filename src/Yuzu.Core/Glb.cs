using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using J = System.Text.Json.JsonElement;

namespace Yuzu.Core;

// Small glTF 2.0 reader for the documented local avatar subset. Never resolves a
// URI. Budgets below are cumulative, including primitives that reuse accessors.
public sealed class Glb
{
    const int FileLimit = 64*1024*1024;
    readonly J root;
    readonly ReadOnlyMemory<byte> binary;
    readonly Dictionary<int,byte[]> images=[];
    readonly Dictionary<string,int> bones=[];
    readonly Dictionary<(int,int),List<(Expression,float)>> binds=[];
    int scalarBudget=28_000_000, vertexBudget=220_000, triangleBudget=360_000, imageBudget=24*1024*1024;
    Glb(J json,ReadOnlyMemory<byte> data) { root=json; binary=data; }

    public static Avatar Load(string path)
    {
        using var stream=File.OpenRead(path);
        if (stream.Length is < 28 or > FileLimit) throw new InvalidDataException("模型需为不超过 64 MiB 的 GLB 或 VRM 1.0 文件。");
        using var reader=new BinaryReader(stream);
        if (reader.ReadUInt32()!=0x46546C67 || reader.ReadUInt32()!=2 || reader.ReadUInt32()!=stream.Length)
            throw new InvalidDataException("GLB 文件标头或版本不正确。");
        byte[] Chunk(uint tag)
        {
            var len=reader.ReadUInt32();
            if (reader.ReadUInt32()!=tag || len>stream.Length-stream.Position || len%4!=0)
                throw new InvalidDataException("GLB 数据块损坏。");
            return reader.ReadBytes((int)len);
        }
        var json=Chunk(0x4e4f534a);
        if (json.Length>8*1024*1024) throw new InvalidDataException("模型元数据过大。");
        using var document=JsonDocument.Parse(json);
        var blob=Chunk(0x004e4942);
        var loader=new Glb(document.RootElement,blob);
        return loader.Parse(Path.GetFileNameWithoutExtension(path));
    }
    static int Number(J j,string name,int def=0) => j.TryGetProperty(name,out var v)?v.GetInt32():def;
    static string Text(J j,string name) => j.TryGetProperty(name,out var v)?v.GetString()??"":"";
    static void Need(bool ok,string explanation="模型数据损坏或不符合 glTF 2.0 约定。")
    {
        if (!ok) throw new InvalidDataException(explanation);
    }
    static float Real(J v) { float x=v.GetSingle(); Need(float.IsFinite(x)); return x; }
    static Vector3 Vec3(J v) => new(Real(v[0]),Real(v[1]),Real(v[2]));
    static Matrix4x4 Mat(ReadOnlySpan<float> a) =>
        new(a[0],a[1],a[2],a[3],a[4],a[5],a[6],a[7],a[8],a[9],a[10],a[11],a[12],a[13],a[14],a[15]);
    static Matrix4x4 Local(J node)
    {
        if (node.TryGetProperty("matrix",out var m))
        {
            Need(m.GetArrayLength()==16);
            return Mat(m.EnumerateArray().Select(Real).ToArray());
        }
        Vector3 translation=node.TryGetProperty("translation",out var t)?Vec3(t):Vector3.Zero;
        Vector3 scale=node.TryGetProperty("scale",out var s)?Vec3(s):Vector3.One;
        Quaternion q=Quaternion.Identity;
        if (node.TryGetProperty("rotation",out var r))
        {
            q=new(Vec3(r),Real(r[3]));
            Need(q.LengthSquared() is > .98f and < 1.02f);
            q=Quaternion.Normalize(q);
        }
        return Matrix4x4.CreateScale(scale)*Matrix4x4.CreateFromQuaternion(q)*Matrix4x4.CreateTranslation(translation);
    }

    ReadOnlySpan<byte> View(int index,out int stride)
    {
        var v=root.GetProperty("bufferViews")[index];
        int start=Number(v,"byteOffset"),count=Number(v,"byteLength");
        stride=Number(v,"byteStride");
        Need(Number(v,"buffer")==0 && start>=0 && count>0 && start<=binary.Length-count && stride is >=0 and <=252);
        return binary.Span.Slice(start,count);
    }
    static int Width(int type) => type switch
    {
        5120 or 5121=>1, 5122 or 5123=>2, 5125 or 5126=>4, _=>throw new InvalidDataException("不支持该顶点编码。")
    };
    static float ReadValue(ReadOnlySpan<byte> data,int type,bool norm) => type switch
    {
        5120 => norm? Math.Max(-1,(sbyte)data[0]/127f):(sbyte)data[0],
        5121 => norm? data[0]/255f:data[0],
        5122 => norm? Math.Max(-1,BinaryPrimitives.ReadInt16LittleEndian(data)/32767f):BinaryPrimitives.ReadInt16LittleEndian(data),
        5123 => norm? BinaryPrimitives.ReadUInt16LittleEndian(data)/65535f:BinaryPrimitives.ReadUInt16LittleEndian(data),
        5125 => BinaryPrimitives.ReadUInt32LittleEndian(data),
        5126 => BinaryPrimitives.ReadSingleLittleEndian(data),
        _=>throw new InvalidDataException()
    };

    float[] Access(int index,int dim,int expected=-1)
    {
        var acc=root.GetProperty("accessors")[index];
        string kind=dim switch { 1=>"SCALAR",16=>"MAT4",_=>"VEC"+dim };
        int count=Number(acc,"count"),type=Number(acc,"componentType"),width=Width(type);
        Need(Text(acc,"type")==kind && count>0 && (expected<0 || count==expected) &&
             count<=1_100_000 && (scalarBudget-=count*dim)>=0,"模型数据过大或顶点格式错误。");
        bool norm=acc.TryGetProperty("normalized",out var n) && n.GetBoolean();
        var values=new float[count*dim];
        void Fill(J slice,int rows,int[]? indices)
        {
            var span=View(slice.GetProperty("bufferView").GetInt32(),out int stride);
            if (stride==0) stride=width*dim;
            int start=Number(slice,"byteOffset");
            Need(start>=0 && stride>=width*dim && (long)start+(rows-1L)*stride+dim*width<=span.Length);
            for (int row=0;row<rows;row++)
            for (int i=0;i<dim;i++)
            {
                var v=ReadValue(span[(start+row*stride+i*width)..],type,norm);
                Need(float.IsFinite(v));
                values[(indices?[row]??row)*dim+i]=v;
            }
        }
        if (acc.TryGetProperty("bufferView",out _)) Fill(acc,count,null);
        if (acc.TryGetProperty("sparse",out var sparse))
        {
            int len=Number(sparse,"count");
            Need(len>0 && len<=count);
            var ind=sparse.GetProperty("indices");
            int format=Number(ind,"componentType"),step=Width(format),offset=Number(ind,"byteOffset");
            var bytes=View(Number(ind,"bufferView",-1),out _);
            Need(format is 5121 or 5123 or 5125 && offset>=0 && offset<=bytes.Length-len*step);
            var rows=new int[len];
            for(int i=0;i<len;i++)
            {
                rows[i]=checked((int)ReadValue(bytes[(offset+i*step)..],format,false));
                Need(rows[i]>=0 && rows[i]<count && (i==0 || rows[i]>rows[i-1]));
            }
            Fill(sparse.GetProperty("values"),len,rows);
        }
        return values;
    }
    Vector3[] Positions(int index,int count=-1)
    {
        float[] xyz=Access(index,3,count);
        var array=new Vector3[xyz.Length/3];
        for(int i=0;i<array.Length;i++) array[i]=new(xyz[i*3],xyz[i*3+1],xyz[i*3+2]);
        return array;
    }
    static int[] Integer(float[] values,int max)
    {
        var result=new int[values.Length];
        for(int i=0;i<values.Length;i++)
        {
            float value=values[i];
            Need(value>=0 && value<max && value==(int)value,"模型索引越界。");
            result[i]=(int)value;
        }
        return result;
    }

    static string Key(string name) => string.Concat(name.ToLowerInvariant().Where(char.IsLetterOrDigit))
        .Replace("mixamorig","").Replace("jbip","");

    static string? Bone(string original)
    {
        string n=Key(original);
        if (n=="head") return "head";
        foreach (var side in new[]{"left","right"})
        {
            string l=side[..1];
            foreach(var (role,aliases) in Roles)
                foreach(var alias in aliases)
                    if (n==side+alias || n==l+alias || n==alias+l || n==alias+side) return side+role;
        }
        return null;
    }
    static readonly (string,string[])[] Roles=[
        ("Shoulder",["shoulder","clavicle"]),("UpperArm",["upperarm","arm"]),
        ("LowerArm",["lowerarm","forearm","elbow"]),("Hand",["hand","wrist"]),
        ..FingerRoles()
    ];
    static IEnumerable<(string,string[])> FingerRoles()
    {
        foreach(string digit in Avatar.Digits)
        {
            string[] joints=Avatar.FingerJoints(digit);
            for(int i=0;i<3;i++)
            {
                var aliases=new List<string>();
                string[] roots=digit=="Little"?["little","pinky"]: [digit.ToLowerInvariant()];
                foreach(string prefix in roots)
                {
                    string segment=prefix+joints[i].ToLowerInvariant();
                    aliases.AddRange([segment,"hand"+segment,prefix+(i+1),prefix+"0"+(i+1),"hand"+prefix+(i+1)]);
                }
                yield return (digit+joints[i],aliases.ToArray());
            }
        }
    }

    static Expression? Channel(string name) => Key(name) switch
    {
        "eyeblinkleft" or "blinkleft" or "blinkl" or "eyeblinkl" or "eyeclosel" or "leftblink"=>Expression.LeftBlink,
        "eyeblinkright" or "blinkright" or "blinkr" or "eyeblinkr" or "eyecloser" or "rightblink"=>Expression.RightBlink,
        "blink" or "eyeblink" or "eyeclose"=>Expression.Blink,
        "jawopen" or "mouthopen" or "aa" or "a"=>Expression.Jaw,
        "mouthfunnel" or "funnel"=>Expression.Funnel,
        "mouthpucker" or "pucker"=>Expression.Pucker,
        "mouthstretchleft" or "mouthstretchl"=>Expression.StretchLeft,
        "mouthstretchright" or "mouthstretchr"=>Expression.StretchRight,
        "mouthstretch"=>Expression.Stretch,
        "mouthclose" or "lipclose"=>Expression.Close,
        "tongueout" or "tongueextend"=>Expression.TongueOut,
        "tongueleft" or "tonguel"=>Expression.TongueLeft,
        "tongueright" or "tonguer"=>Expression.TongueRight,
        "tongueup"=>Expression.TongueUp,
        "tonguedown"=>Expression.TongueDown,
        "happy" or "joy" or "smile" or "mouthsmile" or "mouthsmileleft" or "mouthsmileright"=>Expression.Smile,
        _=>null
    };

    void Vrm(J vrm, bool[] active)
    {
        foreach(var item in vrm.GetProperty("humanoid").GetProperty("humanBones").EnumerateObject())
        {
            string? name=Bone(item.Name);
            if (name==null) continue;
            int i=item.Value.GetProperty("node").GetInt32();
            Need(active[i]);
            bones[name]=i;
        }
        if (!vrm.TryGetProperty("expressions",out var expressions)) return;
        if(expressions.TryGetProperty("preset",out var presets)) AddBindings(presets);
        if(expressions.TryGetProperty("custom",out var custom)) AddBindings(custom);
    }

    void AddBindings(J group)
    {
        foreach(var preset in group.EnumerateObject())
        {
            if (Channel(preset.Name) is not { } expression || !preset.Value.TryGetProperty("morphTargetBinds",out var shapes)) continue;
            foreach(var shape in shapes.EnumerateArray())
            {
                var key=(Number(shape,"node",-1),Number(shape,"index",-1));
                if (!binds.TryGetValue(key,out var list)) binds[key]=list=[];
                Need(list.Count<12);
                float gain=shape.TryGetProperty("weight",out var w)?Real(w):1;
                list.Add((expression,Math.Clamp(gain,0,1)));
            }
        }
    }

    Shape[] Shapes(int node,J mesh,J primitive,int count)
    {
        var shapes=new List<Shape>();
        if (!primitive.TryGetProperty("targets",out var targets)) return [];
        J names=default;
        if (mesh.TryGetProperty("extras",out var ext) && ext.ValueKind==JsonValueKind.Object)
            ext.TryGetProperty("targetNames",out names);
        int total=targets.GetArrayLength();
        Need(total<=256);
        for(int i=0;i<total;i++)
        {
            if (!targets[i].TryGetProperty("POSITION",out var index)) continue;
            if (binds.TryGetValue((node,i),out var links))
            {
                // Prefer distinct left/right eyelids to the combined pose when
                // both VRM presets bind the same shape.
                var selected=links.OrderBy(pair=>pair.Item1==Expression.Blink?1:0).First();
                shapes.Add(new(selected.Item1,selected.Item2,Positions(index.GetInt32(),count)));
            }
            else if (names.ValueKind==JsonValueKind.Array && names.GetArrayLength()>i &&
                     Channel(names[i].GetString()??"") is { } channel)
                shapes.Add(new(channel,1,Positions(index.GetInt32(),count)));
        }
        return shapes.ToArray();
    }

    Skin? SkinFor(J node,J attrs,int count,bool[] active)
    {
        if (!node.TryGetProperty("skin",out var s)) return null;
        var skin=root.GetProperty("skins")[s.GetInt32()];
        var joints=skin.GetProperty("joints").EnumerateArray().Select(j=>j.GetInt32()).ToArray();
        Need(joints.Length is > 0 and <= 512 && joints.All(i=>active[i]),"骨骼表不可用。");
        var matrices=Enumerable.Repeat(Matrix4x4.Identity,joints.Length).ToArray();
        if (skin.TryGetProperty("inverseBindMatrices",out var bindsIndex))
        {
            var data=Access(bindsIndex.GetInt32(),16,joints.Length);
            for(int i=0;i<joints.Length;i++) matrices[i]=Mat(data.AsSpan(i*16));
        }
        Need(!attrs.TryGetProperty("JOINTS_1",out _),"请将每个顶点的骨骼影响数限制为 4。");
        var ids=Integer(Access(attrs.GetProperty("JOINTS_0").GetInt32(),4,count),joints.Length);
        var weights=Access(attrs.GetProperty("WEIGHTS_0").GetInt32(),4,count);
        for(int i=0;i<weights.Length;i+=4)
        {
            float sum=0;
            for(int j=0;j<4;j++) { Need(weights[i+j] is >= 0 and <= 1.001f); sum+=weights[i+j]; }
            Need(sum>.0001f,"存在未绑定的蒙皮顶点。");
            for(int j=0;j<4;j++) weights[i+j]/=sum;
        }
        return new(joints,matrices,ids,weights);
    }

    Surface Material(J primitive,J attrs,int count)
    {
        var tint=Vector4.One;
        Vector4[]? colors=null;
        if (attrs.TryGetProperty("COLOR_0",out var colorsIndex))
        {
            int index=colorsIndex.GetInt32();
            int dim=Text(root.GetProperty("accessors")[index],"type")=="VEC3"?3:4;
            var values=Access(index,dim,count);
            colors=new Vector4[count];
            for (int i=0;i<count;i++)
                colors[i]=new(values[i*dim],values[i*dim+1],values[i*dim+2],dim==4?values[i*dim+3]:1);
            if (colors.All(c=>c==colors[0])) { tint*=colors[0]; colors=null; }
        }
        if (!primitive.TryGetProperty("material",out var m)) return new(tint,null,null,colors,false,0);
        var material=root.GetProperty("materials")[m.GetInt32()];
        bool unlit=material.TryGetProperty("extensions",out var extensions) && extensions.TryGetProperty("KHR_materials_unlit",out _);
        var cutoff=Text(material,"alphaMode") switch
        {
            "BLEND"=>-1f, "MASK"=>material.TryGetProperty("alphaCutoff",out var edge)?Real(edge):.5f, _=>0f
        };
        if (!material.TryGetProperty("pbrMetallicRoughness",out var pbr)) return new(tint,null,null,colors,unlit,cutoff);
        if (pbr.TryGetProperty("baseColorFactor",out var rgba))
            tint*=Vector4.Clamp(new(Vec3(rgba),Real(rgba[3])),Vector4.Zero,Vector4.One);
        if (!pbr.TryGetProperty("baseColorTexture",out var tex)) return new(tint,null,null,colors,unlit,cutoff);
        Need(Number(tex,"texCoord")==0,"仅支持第一套 UV。");
        var texture=root.GetProperty("textures")[tex.GetProperty("index").GetInt32()];
        int source=texture.GetProperty("source").GetInt32();
        if (!images.TryGetValue(source,out var data))
        {
            var image=root.GetProperty("images")[source];
            Need(Text(image,"mimeType") is "image/png" or "image/jpeg","请将 PNG 或 JPEG 贴图嵌入 GLB。");
            var bytes=View(image.GetProperty("bufferView").GetInt32(),out _);
            Need((imageBudget-=bytes.Length)>=0 && images.Count<32,"贴图总量过大。");
            images[source]=data=bytes.ToArray();
        }
        var coords=Access(attrs.GetProperty("TEXCOORD_0").GetInt32(),2,count);
        var uv=new Vector2[count];
        for(int i=0;i<count;i++) uv[i]=new(coords[2*i],coords[2*i+1]);
        return new(tint,data,uv,colors,unlit,cutoff);
    }

    Avatar Parse(string title)
    {
        Need(Text(root.GetProperty("asset"),"version")=="2.0");
        var buffers=root.GetProperty("buffers");
        Need(buffers.GetArrayLength()==1 && !buffers[0].TryGetProperty("uri",out _) &&
             Number(buffers[0],"byteLength")<=binary.Length,"只支持单一内嵌缓冲区。");
        if (root.TryGetProperty("images",out var pictures))
            foreach(var img in pictures.EnumerateArray())
                Need(!img.TryGetProperty("uri",out _),"不加载外部贴图或网络地址，请嵌入图片。");
        if (root.TryGetProperty("extensionsRequired",out var required))
            foreach(var ext in required.EnumerateArray())
                Need(ext.GetString() is "VRMC_vrm" or "KHR_materials_unlit" or "VRMC_materials_mtoon",
                     "模型依赖暂不支持的扩展 "+ext.GetString());
        var nodes=root.GetProperty("nodes");
        int n=nodes.GetArrayLength();
        Need(n is > 0 and <= 4096);
        var parents=Enumerable.Repeat(-1,n).ToArray();
        var rest=new Matrix4x4[n];
        var active=new bool[n];
        var order=new List<int>();
        void Visit(int i,int parent,int depth)
        {
            Need(depth<=96 && i>=0 && i<n && !active[i],"节点循环、重复或嵌套过深。");
            active[i]=true;
            order.Add(i);
            parents[i]=parent;
            rest[i]=Local(nodes[i])*(parent<0?Matrix4x4.Identity:rest[parent]);
            if (Bone(Text(nodes[i],"name")) is { } bone) bones.TryAdd(bone,i);
            if (nodes[i].TryGetProperty("children",out var children))
                foreach(var child in children.EnumerateArray()) Visit(child.GetInt32(),i,depth+1);
        }
        foreach(var start in root.GetProperty("scenes")[Number(root,"scene")].GetProperty("nodes").EnumerateArray())
            Visit(start.GetInt32(),-1,0);
        if (root.TryGetProperty("extensions",out var extRoot))
        {
            if (extRoot.TryGetProperty("VRMC_vrm",out var vrm)) Vrm(vrm,active);
            else if (extRoot.TryGetProperty("VRM",out _))
                throw new InvalidDataException("请先将 VRM 0.x 转为 VRM 1.0。");
        }
        var parts=new List<Part>();
        foreach(var id in order)
        {
            var node=nodes[id];
            if (!node.TryGetProperty("mesh",out var meshIndex)) continue;
            var mesh=root.GetProperty("meshes")[meshIndex.GetInt32()];
            foreach(var prim in mesh.GetProperty("primitives").EnumerateArray())
            {
                Need(Number(prim,"mode",4)==4 && parts.Count<1024,"需要未压缩三角形网格，且图元数不超过 1024。");
                var attrs=prim.GetProperty("attributes");
                var xyz=Positions(attrs.GetProperty("POSITION").GetInt32());
                int count=xyz.Length;
                Need((vertexBudget-=count)>=0,"模型超过 22 万顶点。");
                var indices=prim.TryGetProperty("indices",out var idx)?Integer(Access(idx.GetInt32(),1),count):
                    Enumerable.Range(0,count).ToArray();
                Need(indices.Length%3==0 && (triangleBudget-=indices.Length/3)>=0,"三角形数量异常或超过 36 万。");
                parts.Add(new(id,xyz,indices,Material(prim,attrs,count),Shapes(id,mesh,prim,count),SkinFor(node,attrs,count,active)));
            }
        }
        Need(parts.Count>0,"模型没有可显示的网格。");
        return new Avatar(title,parts.ToArray(),bones,rest,parents,order.ToArray());
    }
}
