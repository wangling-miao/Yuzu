using System.Numerics;

namespace Yuzu.Core;

public enum Expression { LeftBlink, RightBlink, Blink, Jaw, Smile, Funnel, Pucker, StretchLeft, StretchRight, Stretch, Close,
    TongueOut, TongueLeft, TongueRight, TongueUp, TongueDown }
public sealed record Surface(Vector4 Tint, byte[]? Image, Vector2[]? UV, Vector4[]? Colors, bool Unlit, float AlphaCutoff)
{
    // glTF RGB factors and vertex colors are linear. Texture RGB is decoded
    // from sRGB before multiplication. A negative cutoff represents BLEND.
    public Vector4 Color(Vector4 texture, Vector4 vertex)
    {
        var value=Vector4.Clamp(Tint*texture*vertex,Vector4.Zero,Vector4.One);
        if (AlphaCutoff>=0) value.W=value.W>=AlphaCutoff ? 1 : 0;
        return value;
    }
}
public sealed record Shape(Expression Channel, float Gain, Vector3[] Offsets);
public sealed record Skin(int[] Joints, Matrix4x4[] InverseBind, int[] Indices, float[] Weights);
public sealed record Part(int Node, Vector3[] Positions, int[] Triangles, Surface Surface, Shape[] Shapes, Skin? Skin);

// Everything here uses right-handed glTF coordinates, +Y up, +Z toward the
// viewer. System.Numerics transforms row vectors, so child precedes parent.
public sealed partial class Avatar
{
    public string Title { get; }
    public Part[] Parts { get; }
    public Vector3 Centre { get; }
    public float Height { get; }
    public float Span { get; }
    public IReadOnlyDictionary<string,int> Bones => bones;
    readonly HashSet<Expression> channels;
    public bool HasSmile => channels.Contains(Expression.Smile);
    public bool IndependentBlink => channels.Contains(Expression.LeftBlink) && channels.Contains(Expression.RightBlink);
    bool SeparateStretch => channels.Contains(Expression.StretchLeft) && channels.Contains(Expression.StretchRight);
    public bool Supports(Expression channel) => channels.Contains(channel);
    public string MouthSummary
    {
        get
        {
            var names=new List<string>{"张合"};
            if(Supports(Expression.Funnel)) names.Add("圆唇");
            if(Supports(Expression.Pucker)) names.Add("噘嘴");
            if(SeparateStretch || Supports(Expression.Stretch)) names.Add("拉伸嘴角");
            if(Supports(Expression.Close)) names.Add("闭唇");
            if(Supports(Expression.TongueOut)) names.Add("舌头");
            if(HasSmile) names.Add("微笑");
            return string.Join("、",names);
        }
    }

    readonly Dictionary<string,int> bones;
    readonly Matrix4x4[] rest, delta, world;
    readonly int[] parents,order;
    readonly bool[] driven;
    readonly float[] mix=new float[Enum.GetValues<Expression>().Length];
    public float Weight(Expression expression) => mix[(int)expression];
    const float Rad=MathF.PI/180;
    public Matrix4x4 Transform(int node) => world[node];
    public Vector3 JointPosition(string name) => world[bones[name]].Translation;
    Vector3 Bind(string name) => rest[bones[name]].Translation;

    internal Avatar(string title, Part[] parts, Dictionary<string,int> mapped, Matrix4x4[] restWorld,
                    int[] hierarchy, int[] ordered)
    {
        Title=title;
        Parts=parts;
        bones=mapped;
        rest=restWorld; order=ordered; parents=hierarchy;
        delta=new Matrix4x4[rest.Length];
        world=(Matrix4x4[])rest.Clone();
        driven=new bool[rest.Length];
        foreach (var bone in bones.Values) driven[bone]=true;
        foreach (var name in new[]{"head","leftUpperArm","rightUpperArm","leftLowerArm","rightLowerArm","leftHand","rightHand"})
            if (!bones.ContainsKey(name)) throw new InvalidDataException($"模型缺少骨骼或节点 {name}。请检查角色约定。");
        if (bones.Values.Distinct().Count()!=bones.Count) throw new InvalidDataException("多个骨骼指向同一个节点。");
        foreach (var side in new[]{"left","right"})
        {
            var a=Bind(side+"UpperArm"); var b=Bind(side+"LowerArm"); var c=Bind(side+"Hand");
            if (!(Vector3.Distance(a,b)>.00001f && Vector3.Distance(b,c)>.00001f))
                throw new InvalidDataException("手臂骨骼长度为零。");
        }
        channels=parts.SelectMany(p=>p.Shapes).Select(s=>s.Channel).ToHashSet();
        if (!channels.Contains(Expression.Jaw) || !(channels.Contains(Expression.Blink) || IndependentBlink))
            throw new InvalidDataException("找不到眼睛闭合与张嘴的形态键。需要 blink 或左右 blink，以及 jawOpen 或 aa。");
        var shoulders=(Bind("leftUpperArm")+Bind("rightUpperArm"))/2;
        Span=Vector3.Distance(Bind("leftUpperArm"),Bind("rightUpperArm"));
        if (Span<.0001f || Bind("leftUpperArm").X<=Bind("rightUpperArm").X)
            throw new InvalidDataException("请使用面朝 +Z、人物左臂在画面右边的模型。");
        float top=Bind("head").Y;
        foreach(var part in Parts)
        {
            var points=Vertices(part);
            foreach(var p in points)
            {
                if (!float.IsFinite(p.X+p.Y+p.Z)) throw new InvalidDataException("顶点变换包含非有限数值。");
                top=Math.Max(top,p.Y);
            }
        }
        if (!(top>shoulders.Y) || top-shoulders.Y>Span*6)
            throw new InvalidDataException("模型比例或朝向异常，请检查肩膀和头部。");
        float low=shoulders.Y-.55f*Span;
        Height=(top-low)*1.055f;
        Centre=new(shoulders.X,low+Height*.5f,shoulders.Z);
        marks=Measure(shoulders);
        leftFingers=BindDigits("left",1,marks.Left);
        rightFingers=BindDigits("right",-1,marks.Right);
        Apply(Rig.Neutral);
    }

    static Matrix4x4 Turn(Vector3 from,Vector3 to)
    {
        from=Vector3.Normalize(from); to=Vector3.Normalize(to);
        float dot=Math.Clamp(Vector3.Dot(from,to),-1,1);
        if (dot>.999999f) return Matrix4x4.Identity;
        Vector3 axis=Vector3.Cross(from,to);
        if (dot<-.999999f) axis=Vector3.Cross(from,Math.Abs(from.Z)<.85f?Vector3.UnitZ:Vector3.UnitX);
        return Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(axis),MathF.Acos(dot));
    }
    static Vector3 Direction(float angle,float reach) =>
        new(MathF.Sin(angle*Rad)*MathF.Cos(reach),-MathF.Cos(angle*Rad)*MathF.Cos(reach),MathF.Sin(reach));

    void ArmChain(string side,Arm arm)
    {
        string upper=side+"UpperArm", lower=side+"LowerArm", hand=side+"Hand";
        Vector3 a=Bind(upper), b=Bind(lower), c=Bind(hand);
        var lift=new Vector3(0,Span*arm.Lift*.72f,0);
        if (bones.TryGetValue(side+"Shoulder",out int shoulder)) delta[shoulder]=Matrix4x4.CreateTranslation(lift);
        var up=Direction(arm.Upper,arm.Reach*.75f);
        var low=Direction(arm.Lower,.08f+arm.Reach);
        var palm=Matrix4x4.Identity;
        float rotationWeight=0;
        if(arm.Target.Weight>0)
            Aim(side=="left"?1:-1,arm.Target,a+lift,(b-a).Length(),(c-b).Length(),ref up,ref low,out palm,out rotationWeight);
        var rotation=Turn(b-a,up);
        var upperMotion=Matrix4x4.CreateTranslation(-a)*rotation*Matrix4x4.CreateTranslation(a+lift);
        delta[bones[upper]]=upperMotion;
        Vector3 elbow=Vector3.Transform(b,upperMotion);
        var rotated=Vector3.TransformNormal(c-b,rotation);
        var foreRotation=rotation*Turn(rotated,low);
        var fore=Matrix4x4.CreateTranslation(-b)*foreRotation*Matrix4x4.CreateTranslation(elbow);
        delta[bones[hand]]=delta[bones[lower]]=fore;
        if(rotationWeight>0)
        {
            var wrist=Vector3.Transform(c,fore);
            var rot=Quaternion.Slerp(Quaternion.CreateFromRotationMatrix(foreRotation),
                Quaternion.CreateFromRotationMatrix(palm),rotationWeight);
            delta[bones[hand]]=Matrix4x4.CreateTranslation(-c)*Matrix4x4.CreateFromQuaternion(rot)*Matrix4x4.CreateTranslation(wrist);
        }
        PoseDigits(side=="left"?leftFingers:rightFingers,arm.Hand,low);
    }

    public void Apply(Rig rig)
    {
        Vector3 head=Bind("head");
        delta[bones["head"]]=Matrix4x4.CreateTranslation(-head)*
            Matrix4x4.CreateFromYawPitchRoll(rig.Yaw*Rad,rig.Pitch*Rad,-rig.Roll*Rad)*
            Matrix4x4.CreateTranslation(head);
        ArmChain("left",rig.Right);
        ArmChain("right",rig.Left);
        foreach(int i in order)
        {
            if (!driven[i]) delta[i]=parents[i]<0?Matrix4x4.Identity:delta[parents[i]];
            world[i]=rest[i]*delta[i];
        }
        mix[(int)Expression.LeftBlink]=rig.RightEye;
        mix[(int)Expression.RightBlink]=rig.LeftEye;
        mix[(int)Expression.Blink]=IndependentBlink?0:Math.Max(rig.LeftEye,rig.RightEye);
        mix[(int)Expression.Jaw]=rig.Jaw;
        var tongue=Supports(Expression.TongueOut)?rig.Tongue.Bounded():default;
        mix[(int)Expression.TongueOut]=tongue.Out;
        mix[(int)Expression.TongueLeft]=Math.Max(0,tongue.Horizontal);
        mix[(int)Expression.TongueRight]=Math.Max(0,-tongue.Horizontal);
        mix[(int)Expression.TongueUp]=Math.Max(0,tongue.Vertical);
        mix[(int)Expression.TongueDown]=Math.Max(0,-tongue.Vertical);
        mix[(int)Expression.Smile]=rig.Smile;
        var mouth=rig.Lips;
        mix[(int)Expression.Funnel]=mouth.Funnel;
        mix[(int)Expression.Pucker]=mouth.Pucker;
        mix[(int)Expression.Close]=mouth.Close;
        mix[(int)Expression.StretchLeft]=mouth.StretchLeft;
        mix[(int)Expression.StretchRight]=mouth.StretchRight;
        mix[(int)Expression.Stretch]=SeparateStretch?0:(mouth.StretchLeft+mouth.StretchRight)*.5f;
    }

    public Vector3[] Vertices(Part part)
    {
        var output=new Vector3[part.Positions.Length];
        Fill(part,output);
        return output;
    }

    public void Fill(Part part,Span<Vector3> output,bool local=false)
    {
        if (output.Length!=part.Positions.Length) throw new ArgumentException("顶点数不匹配。");
        part.Positions.CopyTo(output);
        foreach (var shape in part.Shapes)
        {
            float value=mix[(int)shape.Channel]*shape.Gain;
            if (value<.001f) continue;
            for(int i=0;i<output.Length;i++) output[i]+=shape.Offsets[i]*value;
        }
        if (part.Skin is { } skin)
        {
            Span<Matrix4x4> joints=stackalloc Matrix4x4[skin.Joints.Length];
            for(int j=0;j<joints.Length;j++) joints[j]=skin.InverseBind[j]*world[skin.Joints[j]];
            for(int i=0;i<output.Length;i++)
            {
                var vertex=output[i];
                Vector3 p=default;
                for(int j=4*i;j<4*i+4;j++)
                {
                    float w=skin.Weights[j];
                    if(w>0) p+=Vector3.Transform(vertex,joints[skin.Indices[j]])*w;
                }
                output[i]=p;
            }
        }
        else if (!local)
        {
            for(int i=0;i<output.Length;i++) output[i]=Vector3.Transform(output[i],world[part.Node]);
        }
    }
}
