using System.Numerics;

namespace Yuzu.Core;

public sealed partial class Avatar
{
    internal static readonly string[] Digits=["Thumb","Index","Middle","Ring","Little"];
    internal static string[] FingerJoints(string digit)=>digit=="Thumb"?
        ["Metacarpal","Proximal","Distal"]:["Proximal","Intermediate","Distal"];

    readonly record struct Chain(int A,int B,int C,Vector3 Start,Vector3 Hinge,Vector3 End,Vector3 Tip);
    sealed record HandBind(int Wrist,int Sign,Quaternion Basis,Chain?[] Chains);
    readonly HandBind leftFingers,rightFingers;
    public int TrackedDigits=>leftFingers.Chains.Count(x=>x.HasValue)+rightFingers.Chains.Count(x=>x.HasValue);

    HandBind BindDigits(string side,int sign,Palm palm)
    {
        var chains=new Chain?[5];
        int hand=bones[side+"Hand"];
        Vector3 wrist=rest[hand].Translation;
        bool Descends(int node,int ancestor)
        {
            for(int p=parents[node];p>=0;p=parents[p]) if(p==ancestor) return true;
            return false;
        }
        for(int d=0;d<5;d++)
        {
            string digit=Digits[d];
            int[] ids=FingerJoints(digit).Select(j=>bones.GetValueOrDefault(side+digit+j,-1)).ToArray();
            // A partial, detached or degenerate chain remains a regular child.
            foreach(int id in ids) if(id>=0) driven[id]=false;
            int a=ids[0],b=ids[1],c=ids[2];
            if(a<0 || b<0 || !Descends(a,hand) || !Descends(b,a)) continue;
            var p=rest[a].Translation;
            var q=rest[b].Translation;
            if(Vector3.Distance(p,q)<Span*.0005f) continue;
            if(c>=0 && (!Descends(c,b) || Vector3.Distance(rest[c].Translation,q)<Span*.0005f)) c=-1;
            var r=c<0?q+.72f*(q-p):rest[c].Translation;
            var tip=c<0?r:r+.78f*(r-q);
            driven[a]=driven[b]=true;
            if(c>=0) driven[c]=true;
            chains[d]=new(a,b,c,p,q,r,tip);
        }
        Quaternion basis;
        var axis=chains[2]?.Start??(chains[1] is {} i && chains[4] is {} l?
            (i.Start+l.Start)*.5f:wrist+palm.Axis);
        if(chains[1] is not {} index || chains[4] is not {} little ||
           !HandMotion.Frame(axis-wrist,index.Start-little.Start,sign,out basis))
        {
            // With no metacarpals there is no anatomical front/back marker.
            // Use the same mesh-derived plane as the legacy wrist solver.
            Vector3 across=Unit(Vector3.Cross(palm.Axis,Vector3.UnitZ),Vector3.UnitX);
            across=Vector3.Transform(across,Quaternion.CreateFromAxisAngle(palm.Axis,-palm.Twist));
            HandMotion.Frame(palm.Axis,across*-sign,sign,out basis);
        }
        return new(hand,sign,basis,chains);
    }

    static Matrix4x4 About(Vector3 pivot,Matrix4x4 r)=>
        Matrix4x4.CreateTranslation(-pivot)*r*Matrix4x4.CreateTranslation(pivot);
    static Matrix4x4 Weighted(Matrix4x4 r,float strength)
    {
        if(strength>=.9999f) return r;
        var q=Quaternion.CreateFromRotationMatrix(r);
        return Matrix4x4.CreateFromQuaternion(Quaternion.Slerp(Quaternion.Identity,q,strength));
    }

    void PoseDigits(HandBind hand,HandPose pose,Vector3 forearm)
    {
        int wrist=hand.Wrist;
        float strength=Math.Clamp(pose.Weight,0,1);
        var matrix=delta[wrist];
        if(!(strength>0 && pose.Orientation.LengthSquared() is >.96f and <1.04f))
        {
            foreach(var chain in hand.Chains)
                if(chain is {} f)
                {
                    delta[f.A]=delta[f.B]=matrix;
                    if(f.C>=0) delta[f.C]=matrix;
                }
            return;
        }

        // Carry both palm axes, including pronation and supination, around
        // the fixed wrist pivot. Limit bend without suppressing axial rolls.
        var bind=Matrix4x4.CreateFromQuaternion(hand.Basis);
        var orientation=Matrix4x4.CreateFromQuaternion(pose.Orientation);
        float angle=MathF.Acos(Math.Clamp(Vector3.Dot(pose.Axis,forearm),-1,1));
        if(angle>92*Rad)
        {
            var limited=BlendDirection(forearm,pose.Axis,92*Rad/angle);
            orientation*=Turn(pose.Axis,limited);
        }
        var aligned=Matrix4x4.Transpose(bind)*orientation;
        var currentRotation=Quaternion.CreateFromRotationMatrix(matrix);
        var targetRotation=Quaternion.CreateFromRotationMatrix(aligned);
        var rotation=Quaternion.Slerp(currentRotation,targetRotation,strength);
        var origin=rest[wrist].Translation;
        var centre=Vector3.Transform(origin,matrix);
        matrix=Matrix4x4.CreateTranslation(-origin)*Matrix4x4.CreateFromQuaternion(rotation)*
            Matrix4x4.CreateTranslation(centre);
        delta[wrist]=matrix;

        Vector3 radial=Vector3.Transform(Vector3.UnitX,hand.Basis)*-hand.Sign;
        Vector3 along=Vector3.Transform(Vector3.UnitY,hand.Basis);
        Vector3 normal=Vector3.Transform(Vector3.UnitZ,hand.Basis);
        for(int i=0;i<5;i++)
        {
            if(hand.Chains[i] is not {} f) continue;
            var digit=pose.Digit(i);
            bool thumb=i==0;
            float spread=Math.Clamp(digit.Spread,thumb?-27:-28,thumb?88:28)*Rad;
            float pitch=Math.Clamp(digit.Base,thumb?-26:-12,thumb?73:91)*Rad;
            float mid=Math.Clamp(digit.Middle,0,thumb?65:108)*Rad;
            float tip=Math.Clamp(digit.Tip,0,thumb?81:82)*Rad;
            Vector3 flat=along*MathF.Cos(spread)+radial*MathF.Sin(spread);
            Vector3 baseDir=flat*MathF.Cos(pitch)+normal*MathF.Sin(pitch);
            var baseRotation=Weighted(Turn(f.Hinge-f.Start,baseDir),strength);
            var first=About(f.Start,baseRotation);
            Vector3 flex=normal*MathF.Cos(pitch)-flat*MathF.Sin(pitch);
            if(thumb)
            {
                float opposition=Math.Clamp(digit.Opposition,0,137)*Rad;
                Vector3 inward=along*MathF.Sin(spread)-radial*MathF.Cos(spread);
                flex=flex*MathF.Cos(opposition)+inward*MathF.Sin(opposition);
            }
            var axis=Unit(Vector3.Cross(baseDir,flex),radial);
            var second=first*About(Vector3.Transform(f.Hinge,first),Matrix4x4.CreateFromAxisAngle(axis,mid*strength));
            delta[f.A]=first*matrix;
            delta[f.B]=second*matrix;
            if(f.C>=0)
            {
                var third=second*About(Vector3.Transform(f.End,second),Matrix4x4.CreateFromAxisAngle(axis,tip*strength));
                delta[f.C]=third*matrix;
            }
        }
        if(pose.Pinch>.01f && hand.Chains[0] is {} thumbChain && hand.Chains[1] is {} indexChain)
            Contact(thumbChain,indexChain,Math.Clamp(pose.Pinch,0,1)*strength);
    }

    Vector3 Tip(Chain c)=>Vector3.Transform(c.Tip,delta[c.C>=0?c.C:c.B]);
    void Contact(Chain thumb,Chain index,float weight)
    {
        // A continuous fingertip constraint, never a recognized gesture
        // preset. A 2-D crossing alone has no contact weight. Retain bone
        // lengths and limit the correction for unusual hand proportions.
        void Reach(Chain c,Vector3 goal)
        {
            var origin=Vector3.Transform(c.Start,delta[c.A]);
            var from=Tip(c)-origin;
            var to=goal-origin;
            if(from.Length()<1e-6f || to.Length()<1e-6f) return;
            float angle=MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(from),Vector3.Normalize(to)),-1,1));
            var move=About(origin,Weighted(Turn(from,to),weight*Math.Min(1,26*Rad/Math.Max(.001f,angle))));
            delta[c.A]*=move;
            delta[c.B]*=move;
            if(c.C>=0) delta[c.C]*=move;
        }
        var centre=(Tip(thumb)+Tip(index))*.5f;
        Reach(thumb,centre);
        Reach(index,centre);
    }

    // Numeric diagnostic from the rig. A typical GLB ends at the distal
    // pivot, so the fingertip uses the last phalanx length estimate.
    public Vector3? Fingertip(bool left,int digit)
    {
        if(digit is <0 or >=5) throw new ArgumentOutOfRangeException(nameof(digit));
        return (left?leftFingers:rightFingers).Chains[digit] is {} c?Tip(c):null;
    }
}
