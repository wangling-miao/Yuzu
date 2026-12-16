using System.Numerics;

namespace Yuzu.Core;

public sealed partial class Avatar
{
    // All dimensions come from the imported bind pose. A rigid mesh and a
    // skinned mesh share the same solver. No named material, mesh or preset.
    readonly record struct Palm(Vector3 Axis,float Twist,float HalfWidth,float Back,float Length);
    readonly record struct Landmarks(Vector3 Chin,Vector3 Front,float FaceWidth,float Sweep,Palm Left,Palm Right);
    readonly Landmarks marks;
    public Vector3 ChinPosition=>Vector3.Transform(marks.Chin,delta[bones["head"]]);
    public Vector3 FaceFront=>Vector3.Transform(marks.Front,delta[bones["head"]]);

    static Vector3 Unit(Vector3 v,Vector3 fallback)
        =>v.LengthSquared()>1e-14f?Vector3.Normalize(v):fallback;

    Landmarks Measure(Vector3 shoulders)
    {
        var head=Bind("head");
        var face=new List<Vector3>();
        var left=new List<Vector3>();
        var right=new List<Vector3>();
        int[] owner=new int[parents.Length];
        // 1=head, 2=left hand, 3=right hand. Include descendants (fingers).
        foreach(int node in order)
            owner[node]=node==bones["head"]?1:node==bones["leftHand"]?2:node==bones["rightHand"]?3:
                parents[node]<0?0:owner[parents[node]];
        Vector3 l=default,r=default,mouth=default;
        int nl=0,nr=0,nm=0;
        foreach(var part in Parts)
        {
            var v=Vertices(part);
            for(int i=0;i<v.Length;i++)
            {
                int region=owner[part.Node];
                if(part.Skin is { } skin)
                {
                    int j=i*4;
                    for(int k=j+1;k<i*4+4;k++) if(skin.Weights[k]>skin.Weights[j]) j=k;
                    region=owner[skin.Joints[skin.Indices[j]]];
                }
                var p=v[i];
                if(region==1 && Math.Abs(p.X-head.X)<Span*.38f && p.Z>head.Z-Span*.04f &&
                   p.Z<head.Z+Span*1.6f && p.Y>shoulders.Y-.12f*Span) face.Add(p);
                if(region==2) left.Add(p-Bind("leftHand"));
                if(region==3) right.Add(p-Bind("rightHand"));
            }
            foreach(var s in part.Shapes)
            {
                if(s.Channel is not (Expression.LeftBlink or Expression.RightBlink or Expression.Blink or Expression.Jaw)) continue;
                for(int i=0;i<v.Length;i++)
                {
                    if(s.Offsets[i].LengthSquared()<1e-14f) continue;
                    if(s.Channel==Expression.Jaw) { mouth+=v[i];nm++; }
                    else if(v[i].X>=head.X) { l+=v[i];nl++; }
                    else { r+=v[i];nr++; }
                }
            }
        }
        if(nl>0) l/=nl;
        if(nr>0) r/=nr;
        float gap=nl>0 && nr>0?Math.Abs(l.X-r.X):Span*.38f;
        float width=Math.Clamp(1.94f*gap,Span*.42f,Span*1.23f);
        if(nm>0) mouth/=nm; else mouth=head+new Vector3(0,.08f*width,.35f*width);
        var eyes=nl>0 && nr>0?(l+r)*.5f:mouth+new Vector3(0,.29f*width,.04f*width);
        float floor=mouth.Y-.25f*width,front=Math.Max(eyes.Z,mouth.Z);
        bool hasBottom=false;
        foreach(var p in face)
        {
            if(Math.Abs(p.X-head.X)<.14f*width && p.Y<=mouth.Y && p.Y>mouth.Y-.53f*width)
            {
                floor=hasBottom?Math.Min(floor,p.Y):p.Y;
                hasBottom=true;
            }
            if(p.Y<mouth.Y-.3f*width || p.Y>eyes.Y+.21f*width) continue;
            front=Math.Max(front,p.Z);
        }
        floor=Math.Clamp(floor,shoulders.Y-.15f*Span,Math.Max(shoulders.Y,eyes.Y-.16f*width));
        floor=VisibleJaw(owner,head,mouth,floor,width);
        front=Math.Clamp(front,head.Z+.105f*width,head.Z+width*1.24f);
        var chin=new Vector3(head.X,floor,float.Lerp(head.Z,front,.69f));
        var surface=new Vector3(head.X,eyes.Y,front);
        float sweep=Math.Clamp((eyes.Y-floor)/.64f,width*.76f,width*1.28f);
        Palm Hand(List<Vector3> points,string side)
        {
            Vector3 restAxis=Unit(Bind(side+"Hand")-Bind(side+"LowerArm"),-Vector3.UnitY);
            Vector3 centre=default;
            foreach(var p in points) if(p.Length()<.72f*Span) centre+=p;
            var axis=Unit(centre,restAxis);
            if(Vector3.Dot(axis,restAxis)<.14f) axis=restAxis;
            var lateral=Unit(Vector3.Cross(axis,Vector3.UnitZ),Vector3.UnitX);
            var normal=Unit(Vector3.Cross(lateral,axis),Vector3.UnitZ);
            // Some rigs start with the palm facing the thigh. Infer its broad
            // side from the dominant variance perpendicular to the hand axis,
            // so a forward palm presents its surface instead of a thin edge.
            float xx=0,zz=0,xz=0;
            foreach(var p in points)
            {
                if(p.Length()>.72f*Span || Vector3.Dot(p,axis)<0) continue;
                float a=Vector3.Dot(p,lateral),b=Vector3.Dot(p,normal);
                xx+=a*a; zz+=b*b; xz+=a*b;
            }
            float contrast=float.Hypot(xx-zz,2*xz);
            float twist=contrast>.18f*(xx+zz)?.5f*MathF.Atan2(2*xz,xx-zz):0;
            // Resolve near-edge-on ambiguity consistently for mirrored limbs.
            if(Math.Abs(twist)>1.32f) twist=side=="left"?MathF.Abs(twist):-MathF.Abs(twist);
            var breadth=lateral*MathF.Cos(twist)+normal*MathF.Sin(twist);
            normal=normal*MathF.Cos(twist)-lateral*MathF.Sin(twist);
            float extent=0,back=0,length=0;
            foreach(var p in points)
            {
                extent=Math.Max(extent,Math.Abs(Vector3.Dot(p,breadth)));
                back=Math.Max(back,-Vector3.Dot(p,normal));
                length=Math.Max(length,Vector3.Dot(p,axis));
            }
            return new(axis,twist,Math.Clamp(extent,Span*.04f,Span*.27f),
                Math.Clamp(back,Span*.035f,Span*.19f),Math.Clamp(length,Span*.1f,Span*.53f));
        }
        return new(chin,surface,width,sweep,Hand(left,"left"),Hand(right,"right"));
    }

    // A head can extend into the neck, behind clothing. Find the projected
    // lower edge of the *visible* jaw by intersecting the bind-pose triangles
    // with a vertical line below the mouth. Run once, independent of materials
    // or avatar names. Skip translucent parts and retain the geometric fallback
    // if there is no clear transition from head surface to collar.
    float VisibleJaw(int[] owner,Vector3 head,Vector3 mouth,float floor,float width)
    {
        const int rows=80;
        float top=mouth.Y-.105f*width;
        float step=(top-floor)/(rows-1);
        if(step<=width*.0001f) return floor;
        var face=new float[rows];
        var other=new float[rows];
        Array.Fill(face,float.NegativeInfinity);
        Array.Fill(other,float.NegativeInfinity);
        foreach(var part in Parts)
        {
            if(part.Surface.AlphaCutoff<0 || part.Surface.Tint.W<.9f) continue;
            var v=Vertices(part);
            int Region(int i)
            {
                if(part.Skin is not { } skin) return owner[part.Node];
                int k=i*4;
                for(int j=k+1;j<i*4+4;j++) if(skin.Weights[j]>skin.Weights[k]) k=j;
                return owner[skin.Joints[skin.Indices[k]]];
            }
            var indices=part.Triangles;
            for(int i=0;i<indices.Length;i+=3)
            {
                int a=indices[i],b=indices[i+1],c=indices[i+2];
                var p=v[a]; var u=v[b]; var w=v[c];
                if(head.X<Math.Min(p.X,Math.Min(u.X,w.X)) || head.X>Math.Max(p.X,Math.Max(u.X,w.X))) continue;
                float lo=Math.Max(floor,Math.Min(p.Y,Math.Min(u.Y,w.Y)));
                float hi=Math.Min(top,Math.Max(p.Y,Math.Max(u.Y,w.Y)));
                if(hi<lo) continue;
                int region=Region(a);
                if(region>1 || Region(b)!=region || Region(c)!=region) continue;
                u-=p; w-=p;
                float det=u.X*w.Y-u.Y*w.X;
                if(Math.Abs(det)<width*width*1e-10f) continue;
                float x=head.X-p.X;
                var buffer=region==1?face:other;
                for(int j=Math.Max(0,(int)((lo-floor)/step));j<rows && floor+j*step<=hi;j++)
                {
                    float y=floor+j*step-p.Y;
                    float s=(x*w.Y-y*w.X)/det,r=(u.X*y-u.Y*x)/det;
                    if(s<-.00001f || r<-.00001f || s+r>1.00001f) continue;
                    buffer[j]=Math.Max(buffer[j],p.Z+s*u.Z+r*w.Z);
                }
            }
        }
        int hidden=0;
        for(int j=0;j<rows-2;j++)
        {
            if(float.IsFinite(other[j]) && other[j]>face[j]) hidden++;
            else if(float.IsFinite(face[j]) && face[j]>=other[j] && face[j+1]>=other[j+1] && face[j+2]>=other[j+2])
                return hidden>=3?Math.Min(floor+j*step,floor+.22f*width):floor;
        }
        return floor;
    }

    static float Smooth(float lo,float hi,float x)
    {
        float v=Math.Clamp((x-lo)/(hi-lo),0,1);
        return v*v*(3-2*v);
    }

    // Align a palm to the screen without the twist singularity of a shortest
    // arc between a hanging hand and an upright one (almost antiparallel).
    static Matrix4x4 Orient(Vector3 restAxis,Vector3 axis)
    {
        Vector3 planar=Unit(new(restAxis.X,restAxis.Y,0),-Vector3.UnitY);
        var sweep=Turn(restAxis,planar);
        var turn=MathF.Atan2(axis.Y,axis.X)-MathF.Atan2(planar.Y,planar.X);
        return sweep*Matrix4x4.CreateRotationZ(turn);
    }
    static Vector3 BlendDirection(Vector3 start,Vector3 end,float amount)
    {
        if(amount>=.9999f) return end;
        var q=Quaternion.CreateFromRotationMatrix(Turn(start,end));
        return Vector3.Transform(start,Quaternion.Slerp(Quaternion.Identity,q,amount));
    }

    void Aim(int sign,WristTarget t,Vector3 shoulder,float u,float v,
             ref Vector3 upper,ref Vector3 lower,out Matrix4x4 orientation,out float orientWeight)
    {
        Palm hand=sign>0?marks.Left:marks.Right;
        var chin=ChinPosition;
        var front=FaceFront;
        var pos=t.Position;
        float centre=Smooth(1.04f,.385f,Math.Abs(pos.X));
        float over=centre*Smooth(-.36f,.035f,pos.Y)*Smooth(1.47f,.97f,pos.Y);
        over*=Smooth(.16f,.685f,t.Forward);
        float cup=t.Cup;
        // At the chin use a tangent palm underneath the mesh. When it travels
        // upwards, move it in front of the face before crossing the silhouette.
        var axis=Unit(new(t.Axis,0),Vector3.UnitY);
        var tangent=new Vector3(-sign,0,0);
        axis=Unit(Vector3.Lerp(axis,tangent,cup),tangent);
        orientation=Matrix4x4.CreateFromAxisAngle(hand.Axis,hand.Twist)*Orient(hand.Axis,axis);
        orientWeight=t.Weight*Math.Max(cup,Math.Max(over,Smooth(.01f,.54f,t.Axis.Length())));
        float sideReach=marks.FaceWidth*.73f;
        float x=Math.Clamp(pos.X,-.58f,.58f)*marks.FaceWidth+
            (pos.X-Math.Clamp(pos.X,-.58f,.58f))*sideReach;
        float y=pos.Y*marks.Sweep;
        var goal=new Vector3(chin.X+x,chin.Y+y,shoulder.Z+Span*(.16f+.50f*t.Forward));
        var surface=Math.Max(front.Z,chin.Z)+hand.Back+.022f*Span;
        goal.Z=float.Lerp(goal.Z,Math.Max(surface,goal.Z),over);
        // Depth from apparent size is bounded, but large approaching hands
        // must be able to pass the model's own nose, including stylized heads.
        goal.Z+=.15f*Span*t.Forward*Smooth(.60f,.96f,t.Forward);
        float nearX=chin.X+sign*hand.Length*.47f+Math.Clamp(pos.X*marks.FaceWidth*.48f,-hand.Length*.32f,hand.Length*.32f);
        var contact=new Vector3(nearX,chin.Y-hand.HalfWidth-.008f*Span,
            Math.Max(chin.Z+hand.Back,shoulder.Z+.23f*Span));
        goal=Vector3.Lerp(goal,contact,cup);

        // Two-bone analytic IK. Clamp the reachable distance to a 6..146
        // degree elbow bend. Preserve depth at face crossings as far as reach
        // permits, scaling XY rather than lengthening either limb.
        float Reach(float angle)=>MathF.Sqrt(Math.Max(1e-14f,u*u+v*v+2*u*v*MathF.Cos(angle*Rad)));
        float min=Reach(146),max=Reach(6);
        Vector3 ray=goal-shoulder;
        if(ray.Length()>max && over>.01f)
        {
            // Spend spare reach on forward motion, not at the cost of
            // sliding a centered wrist off the nose of a short-armed avatar.
            float room=MathF.Sqrt(Math.Max(0,max*max-ray.X*ray.X-ray.Y*ray.Y));
            float z=Math.Clamp(Math.Min(ray.Z,Math.Max(surface-shoulder.Z,room)),.05f*max,.85f*max);
            var xy=Unit(new(ray.X,ray.Y,0),-Vector3.UnitY)*MathF.Sqrt(max*max-z*z);
            ray=Vector3.Lerp(ray,new(xy.X,xy.Y,z),over);
        }
        var n=Unit(ray,Vector3.UnitZ);
        float distance=ray.Length();
        float d=Math.Clamp(distance,min,max);
        // Slow down as the chain approaches full extension, where a small
        // change of wrist position otherwise causes a large elbow swing.
        float band=max*.058f;
        if(distance>max-band && distance<max+band)
        {
            float gap=max+band-distance;
            d=Math.Max(min,max-gap*gap/(4*band));
        }
        float along=(u*u+d*d-v*v)/(2*d);
        float radius=MathF.Sqrt(Math.Max(0,u*u-along*along));
        var down=new Vector3(.56f*sign,-.96f,.17f);
        var real=Unit(new(t.Elbow,.11f),down);
        var pole=Vector3.Lerp(down,real,.88f*t.ElbowWeight);
        var side=Unit(pole-n*Vector3.Dot(pole,n),Unit(Vector3.Cross(n,Vector3.UnitZ),Vector3.UnitY));
        var bend=Unit(n*along+side*radius,-Vector3.UnitY);
        // Keep shoulders out of reverse flexion and extreme abduction.
        bend.Z=Math.Max(-.39f,bend.Z);
        bend.X=sign*Math.Max(-.84f,sign*bend.X);
        bend=Unit(bend,-Vector3.UnitY);
        if(bend.Y>.963f)
            bend=Unit(new Vector3(bend.X+.26f*sign,.85f,bend.Z+.11f),-Vector3.UnitY);
        var fore=Unit(n*d-u*bend,n);
        upper=BlendDirection(upper,bend,t.Weight);
        lower=BlendDirection(lower,fore,t.Weight);
        float angle=MathF.Acos(Math.Clamp(Vector3.Dot(upper,lower),-1,1));
        if(angle>148*Rad) lower=BlendDirection(upper,lower,148*Rad/angle);
    }
}
