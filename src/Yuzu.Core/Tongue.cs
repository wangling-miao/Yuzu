using System.Numerics;

namespace Yuzu.Core;

// Horizontal is positive to the avatar's anatomical left. Vertical is positive
// upwards. The two direction weights are displacements and vanish at rest.
public readonly record struct TonguePose(float Out,float Horizontal,float Vertical)
{
    public TonguePose Reflect() => this with { Horizontal=-Horizontal };
    public TonguePose Bounded()
    {
        if(!float.IsFinite(Out+Horizontal+Vertical)) return default;
        float extension=Math.Clamp(Out,0,1);
        if(extension<.003f) return default;
        float divisor=Math.Max(1,float.Hypot(Horizontal,Vertical)/extension);
        return new(extension,Horizontal/divisor,Vertical/divisor);
    }
}

internal sealed class TongueTracker
{
    const float Enter=.94f, Stay=.79f;
    long exposure=-1;
    bool pending,visible;
    TonguePose target,value;

    // This is a projection of the independent mouth network. No jaw, smile,
    // lip colour, speech state or other face expression can initiate a tongue.
    internal static TonguePose Decode(TongueInput input,float threshold=Enter)
    {
        if(!(input.Score>=threshold && input.Score<=1 && input.Extension is >=.125f and <=1 &&
            MathF.Abs(input.Horizontal)<=1 && MathF.Abs(input.Vertical)<=1)) return default;
        float length=Math.Clamp((input.Extension-.09f)*1.23f,0,1);
        // Keep the rest band and endpoints fixed. A gentle concave mapping
        // makes smaller visible turns readable without amplifying extension
        // or turning the auxiliary classification into a direction switch.
        static float Direction(float v)
        {
            float t=Math.Clamp((MathF.Abs(v)-.072f)*1.24f,0,1);
            return MathF.CopySign(t*(1+.40f*(1-t)),v);
        }
        return new TonguePose(length,Direction(input.Horizontal)*length,
            Direction(input.Vertical)*length).Bounded();
    }

    // A clear, steady projected tip can start from rest even when visibility
    // falls just short of the two-exposure path. Require three fresh images,
    // agreement between two different regression targets, and a stable
    // displacement in face coordinates. Isolated crops lack this scale.
    const float Confirm=.90f;
    int consistent;
    Vector2 lastTip,lastAxis;

    bool ConfirmProjection(in Observation face)
    {
        var t=face.Tongue;
        float width=face.Geometry.FaceWidth;
        if(width>=55 && float.IsFinite(width) && t.Extension>=.45f &&
           t.RootX>0 && t.RootY>0 && t.TipX>0 && t.TipY>0)
        {
            // The ray is measured in image pixels with Y down. The signed
            // motion heads use the eye-aligned patch with Y up.
            var (s,c)=MathF.SinCos(face.Roll*(MathF.PI/180));
            float dx=(t.TipX-t.RootX)/width,dy=(t.TipY-t.RootY)/width;
            var tip=new Vector2(dx*c+dy*s,dx*s-dy*c);
            var axis=new Vector2(t.Horizontal,t.Vertical);
            float span=tip.Length();
            if(span is >=.085f and <=.46f && axis.Length()>=.30f)
            {
                axis=Vector2.Normalize(axis);
                if(Vector2.Dot(axis,tip)>=.70f*span)
                {
                    consistent=consistent>0 && Vector2.Dot(lastAxis,axis)>.86f &&
                        Vector2.Distance(lastTip,tip)<.045f ? consistent+1 : 1;
                    lastTip=tip;
                    lastAxis=axis;
                    return consistent>=3;
                }
            }
        }
        consistent=0;
        return false;
    }

    static bool Occluded(Sample face,Sample? palms)
    {
        if(palms==null || !palms.Data.Seen || Math.Abs(palms.Time-face.Time)>135) return false;
        var m=face.Data.Tongue;
        var width=face.Data.Geometry.FaceWidth;
        if(width<30 || !(m.RootX>0 && m.RootY>0)) return false;
        var root=new Vector2(m.RootX,m.RootY);
        bool Covers(in HandInput h)
        {
            if(h.Score<.65f) return false;
            for(int i=1;i<21;++i)
            {
                var a=h.Image[i%4==1?0:i-1];
                var b=h.Image[i];
                var start=new Vector2(a.X,a.Y);
                var segment=new Vector2(b.X,b.Y)-start;
                float t=Math.Clamp(Vector2.Dot(root-start,segment)/Math.Max(1,segment.LengthSquared()),0,1);
                if(Vector2.Distance(root,start+t*segment)<width*(i%4==1?.17f:.108f)) return true;
            }
            return false;
        }
        return Covers(palms.Data.FirstHand) || Covers(palms.Data.SecondHand);
    }

    public TonguePose Step(float dt,long now,Sample? face,Sample? palms,bool changed)
    {
        if(changed)
        {
            exposure=-1;
            value=default;
        }
        if(changed || face==null || !face.Current(now,185) || !face.Data.Seen ||
           MathF.Abs(face.Data.Yaw)>42 || MathF.Abs(face.Data.Pitch)>42 ||
           face.Time<exposure || Occluded(face,palms))
        {
            pending=visible=false;
            consistent=0;
            target=default;
        }
        else if(face.Time!=exposure)
        {
            if(face.Time-exposure>250)
            {
                pending=visible=false;
                consistent=0;
            }
            exposure=face.Time;
            var next=Decode(face.Data.Tongue,visible?Stay:Confirm);
            bool hit=next.Out>0;
            bool strong=hit && face.Data.Tongue.Score>=Enter;
            bool held=hit && !visible && ConfirmProjection(face.Data);
            visible=hit && (visible || strong && pending || held);
            pending=strong;
            if(!hit || visible) consistent=0;
            target=visible?next:default;
        }
        // Same exposure can advance the display filter, never the evidence
        // count. Retraction and lost observations have short, bounded tails.
        float a=1-MathF.Exp(-dt/(visible?44:55));
        float F(float x,float y)=>x+a*(y-x);
        return value=new TonguePose(F(value.Out,target.Out),F(value.Horizontal,target.Horizontal),
            F(value.Vertical,target.Vertical)).Bounded();
    }
}
