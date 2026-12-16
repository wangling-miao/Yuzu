using System.Numerics;

namespace Yuzu.Core;

// Degrees. Positive spread points towards the thumb on either hand. Base,
// middle and tip are separate hinges. Opposition rotates the thumb's bend
// plane towards the other fingers. These scalars do not change on reflection.
public readonly record struct DigitPose(float Base,float Middle,float Tip,float Spread,float Opposition=0)
{
    internal DigitPose Approach(DigitPose b,float t)
    {
        float F(float x,float y)=>float.Lerp(x,y,t);
        return new(F(Base,b.Base),F(Middle,b.Middle),F(Tip,b.Tip),F(Spread,b.Spread),F(Opposition,b.Opposition));
    }
}

// Local Y along the palm, local Z out of the palm, X=Y cross Z. This is an
// absolute orientation in avatar coordinates, not three ambiguous Euler angles.
public readonly record struct HandPose(Quaternion Orientation,float Weight,DigitPose Thumb,DigitPose Index,
                                       DigitPose Middle,DigitPose Ring,DigitPose Little,float Pinch)
{
    public DigitPose Digit(int i)=>i switch { 0=>Thumb,1=>Index,2=>Middle,3=>Ring,4=>Little,
        _=>throw new ArgumentOutOfRangeException(nameof(i)) };
    public Vector3 Normal=>Weight>0?Vector3.Transform(Vector3.UnitZ,Orientation):default;
    public Vector3 Axis=>Weight>0?Vector3.Transform(Vector3.UnitY,Orientation):default;
    public HandPose Reflect()=>this with { Orientation=new(Orientation.X,-Orientation.Y,-Orientation.Z,Orientation.W) };
    internal HandPose Approach(HandPose next,float dt)
    {
        float T(float tau)=>1-MathF.Exp(-dt/tau);
        if(next.Weight<=0)
        {
            float w=Weight*(1-T(89));
            return w<.003f?default:this with { Weight=w };
        }
        float strength=float.Lerp(Weight,next.Weight,T(61));
        if(Weight<.003f) return next with { Weight=strength };
        float d=MathF.Abs(Quaternion.Dot(Orientation,next.Orientation));
        float degrees=2*MathF.Acos(Math.Clamp(d,0,1))*180/MathF.PI;
        float amount=Math.Min(T(Math.Clamp(84-degrees*1.5f,32,84)),dt*.94f/Math.Max(.001f,degrees));
        var rot=Quaternion.Normalize(Quaternion.Slerp(Orientation,next.Orientation,amount));
        float smooth=T(49);
        return new(rot,strength,Thumb.Approach(next.Thumb,smooth),Index.Approach(next.Index,smooth),
            Middle.Approach(next.Middle,smooth),Ring.Approach(next.Ring,smooth),Little.Approach(next.Little,smooth),
            float.Lerp(Pinch,next.Pinch,smooth));
    }
}

public static class HandMotion
{
    const float Degrees=180/MathF.PI;
    static float Ramp(float start,float end,float x)
    {
        float t=Math.Clamp((x-start)/(end-start),0,1);
        return t*t*(3-2*t);
    }

    internal static bool Frame(Vector3 along,Vector3 radial,int sign,out Quaternion pose)
    {
        pose=Quaternion.Identity;
        if(!(along.LengthSquared()>1e-12f && radial.LengthSquared()>1e-12f)) return false;
        var y=Vector3.Normalize(along);
        var z=Vector3.Cross(Vector3.Normalize(radial),y)*-sign;
        if(!(z.LengthSquared()>.097f)) return false;
        z=Vector3.Normalize(z);
        var x=Vector3.Cross(y,z);
        pose=Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            x.X,x.Y,x.Z,0,y.X,y.Y,y.Z,0,z.X,z.Y,z.Z,0,0,0,0,1)));
        return float.IsFinite(pose.LengthSquared());
    }

    static Vector3 Camera(Vector3 p)=>new(p.X,-p.Y,-p.Z);
    static float DegreesBetween(Vector3 a,Vector3 b)=>Degrees*MathF.Atan2(Vector3.Cross(a,b).Length(),Vector3.Dot(a,b));

    static DigitPose Measure(Vector3 a,Vector3 b,Vector3 c,Vector3 radial,Vector3 along,
                             Vector3 normal,bool thumb,float contact)
    {
        float pitch=Degrees*MathF.Asin(Math.Clamp(Vector3.Dot(a,normal),-1,1));
        float spread=Degrees*MathF.Atan2(Vector3.Dot(a,radial),Vector3.Dot(a,along));
        // Splay becomes unobservable when the proximal phalanx points straight
        // into the camera. Attenuate it there instead of flipping 180 degrees.
        spread*=1-.93f*Ramp(60,88,Math.Abs(pitch));
        float middle=DegreesBetween(a,b),tip=DegreesBetween(b,c);
        if(!thumb)
        {
            // An open finger has slight joint noise. Preserve independent
            // flexion while bounding anatomically implausible hyperextension.
            return new(Math.Clamp(pitch,-12,91),Math.Clamp(middle-2,0,108),
                Math.Clamp(tip-2,0,82),Math.Clamp(spread,-28,28));
        }
        var inward=Vector3.Cross(a,normal);
        if(inward.LengthSquared()<.001f) inward=-radial;
        inward=Vector3.Normalize(inward);
        if(Vector3.Dot(inward,radial)>0) inward=-inward;
        float opposition=Degrees*MathF.Atan2(Vector3.Dot(b+c,inward),Vector3.Dot(b+c,normal)-2*Vector3.Dot(a,normal));
        float confidence=Ramp(3,21,middle+tip);
        opposition=float.Lerp(36,Math.Clamp(opposition,0,137),confidence);
        return new(Math.Clamp(pitch,-26,73),Math.Clamp(middle,0,65),
            Math.Clamp(tip,0,81),Math.Clamp(spread,-27,88),Math.Max(opposition,contact*66));
    }

    // The 21 image keypoints retain fingertip registration. The metric
    // estimate adds a second depth cue, particularly for edge-on palms.
    // Reject degenerate anatomy and large contradictions instead of guessing.
    public static HandPose Decode(in HandInput raw,bool subjectLeft)
    {
        int sign=subjectLeft?1:-1;
        if(!(raw.Score>=.65f && raw.Score<=1 && raw.SubjectLeft is >=0 and <=1)) return default;
        Span<Vector3> im=stackalloc Vector3[21],world=stackalloc Vector3[21];
        for(int i=0;i<21;i++)
        {
            im[i]=Camera(raw.Image[i]);
            world[i]=Camera(raw.World[i]);
            if(!float.IsFinite(im[i].LengthSquared()+world[i].LengthSquared())) return default;
            if(i==0) continue;
            int parent=i%4==1?0:i-1;
            if(Vector3.Distance(world[i],world[parent]) is <.002f or >.18f) return default;
        }
        float pixel=Vector3.Distance(im[0],im[9]);
        float metric=Vector3.Distance(world[0],world[9]);
        if(pixel is <12 or >6000 || metric is <.025f or >.18f) return default;
        var wide=world[5]-world[17];
        if(wide.Length()/metric is <.25f or >1.8f) return default;
        if(!Frame(world[9]-world[0],wide,sign,out var physical)) return default;
        var rotation=physical;
        float width=Vector3.Distance(im[5],im[17]);
        float apparent=width/pixel;
        // When the knuckles point at the lens the wrist-to-MCP projection
        // contracts, while the transverse span remains observable. Require
        // a second consistent basis before relying on the metric estimate.
        if(apparent>4 || width>6000) return default;
        float shortened=Ramp(1.05f,1.70f,apparent);
        float reference=Math.Max(pixel,width/1.05f);
        if(Frame(im[9]-im[0],im[5]-im[17],sign,out var image))
        {
            float agreement=Math.Abs(Quaternion.Dot(image,physical));
            if(agreement<.41f || shortened>.96f && (agreement<.81f || raw.Score<.86f))
                return default;
            float broadside=Math.Abs(Vector3.Transform(Vector3.UnitZ,physical).Z);
            float factor=.19f+.66f*Ramp(.18f,.72f,broadside)*Ramp(.21f,.52f,apparent);
            rotation=Quaternion.Normalize(Quaternion.Slerp(physical,image,factor*(1-shortened)));
        }
        else if(shortened>.5f) return default;
        Vector3 radial=Vector3.Transform(Vector3.UnitX,rotation)*-sign;
        Vector3 along=Vector3.Transform(Vector3.UnitY,rotation);
        Vector3 normal=Vector3.Transform(Vector3.UnitZ,rotation);
        var gap=(im[4]-im[8])/pixel;
        float separation=float.Hypot(gap.X,gap.Y);
        float contact=(1-shortened)*Ramp(.43f,.15f,separation)*Ramp(.48f,.18f,Math.Abs(gap.Z))*
            Ramp(1.25f,.91f,Vector3.Distance(world[4],world[8])/metric);
        Span<DigitPose> result=stackalloc DigitPose[5];
        Span<Vector3> v=stackalloc Vector3[3];
        for(int n=0;n<5;n++)
        {
            for(int j=0;j<3;j++)
            {
                int i=n*4+1+j;
                var projected=(im[i+1]-im[i])/reference;
                var actual=(world[i+1]-world[i])/metric;
                float length=projected.Length();
                if(length>1.65f || actual.Length()>1.45f) return default;
                var visible=length>.015f?projected/length:Vector3.Zero;
                float useImage=(1-shortened)*Ramp(.038f,.16f,length)*(.54f+.31f*Ramp(.26f,.75f,Math.Abs(normal.Z)));
                var bone=Vector3.Lerp(Vector3.Normalize(actual),visible,useImage);
                if(bone.LengthSquared()<.018f) return default;
                v[j]=Vector3.Normalize(bone);
            }
            result[n]=Measure(v[0],v[1],v[2],radial,along,normal,n==0,contact);
        }
        float weight=.75f+.25f*Ramp(.65f,.94f,raw.Score);
        return new(rotation,weight,result[0],result[1],result[2],result[3],result[4],contact);
    }
}
