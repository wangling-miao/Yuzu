using System.Numerics;

namespace Yuzu.Core;

// Relative to the observed chin, in face widths (+X right, +Y up). Axis
// describes the wrist -> middle MCP, not wrist rotation about that axis.
// Elbow is the observed upper arm in shoulder spans, not an invented joint.
public readonly record struct WristTarget(Vector2 Position,Vector2 Axis,float Forward,float Cup,float Weight,
                                          Vector2 Elbow=default,float ElbowWeight=0)
{
    public WristTarget Reflect()=>this with {
        Position=new(-Position.X,Position.Y),Axis=new(-Axis.X,Axis.Y),Elbow=new(-Elbow.X,Elbow.Y)
    };

    public WristTarget Approach(WristTarget next,float dt)
    {
        float Smooth(float tau)=>1-MathF.Exp(-dt/tau);
        if(next.Weight<=0)
        {
            float fade=Weight*(1-Smooth(126));
            return fade<.002f?default:this with { Weight=fade };
        }
        float w=Weight+(next.Weight-Weight)*Smooth(next.Weight>Weight?82:110);
        if(Weight<.002f) return next with { Weight=w };
        float distance=Vector2.Distance(Position,next.Position);
        float movement=Smooth(Math.Clamp(79-105*distance,33,79));
        Vector2 offset=next.Position-Position;
        float gate=Math.Clamp((distance-.006f)/.025f,0,1);
        offset*=Math.Min(float.Lerp(Smooth(215),movement,gate),dt*.00435f/Math.Max(distance,1e-7f));
        var axis=Vector2.Lerp(Axis,next.Axis,Smooth(76));
        var elbow=next.ElbowWeight>0?Vector2.Lerp(Elbow,next.Elbow,Smooth(65)):Elbow;
        return new(Position+offset,axis,float.Lerp(Forward,next.Forward,Smooth(Math.Clamp(190-565*Math.Abs(next.Forward-Forward),77,190))),
            float.Lerp(Cup,next.Cup,Smooth(96)),w,elbow,float.Lerp(ElbowWeight,next.ElbowWeight,Smooth(97)));
    }
}

// Two tracks, in unmirrored camera coordinates. Confidence rank is never a
// hand identifier. Gesture presets deliberately live in a different tracker.
internal sealed class WristTracker
{
    readonly record struct Candidate(Joint Wrist,PalmShape Shape,long Stamp,int Label=0,float Side=0)
    {
        public bool Valid=>Wrist.Visible;
        public Vector2 XY=>new(Wrist.X,Wrist.Y);
    }

    sealed class Track(int sign)
    {
        public long Stamp=-1,SeenAt=-1;
        public Vector2 Point,Velocity;
        public float Size;
        public int Hits;
        public WristTarget Target;
        public HandPose Fingers;
        public long DetailAt=-1;
        public void Forget()
        {
            Hits=0;
            Fingers=default;
            DetailAt=-1;
        }
        public bool Known(long now)=>Hits>0 && now-SeenAt<=485;
        public bool Following(long now)=>Hits>=2 && now-SeenAt<=215;
        public bool FromPalm=>Size>0;
        public int Sign=>sign;

        public float Cost(Candidate c,Anchor a,long now,bool canStart)
        {
            if(!c.Valid || c.Stamp<=Stamp || c.Label!=0 && c.Label!=sign) return 99;
            Vector2 relative=a.Relative(c.Wrist);
            if(Math.Abs(relative.X)>2.35f || relative.Y is < -2.4f or > 1.55f) return 99;
            if(!Known(now))
            {
                if(!canStart || c.Wrist.Score<.70f) return 99;
                // Never guess ownership from a lone hand arriving at the nose.
                if(c.Label==0 && (relative.Y< -1.07f || c.Side*sign<-.70f ||
                    sign*relative.X<.235f && c.Side*sign<.79f)) return 99;
                return 1.16f+.16f*Math.Abs(relative.X-sign*.78f)-.14f*c.Wrist.Score;
            }
            float gap=Math.Clamp(c.Stamp-Stamp,1,335);
            var predict=Point+Velocity*Math.Min(gap,105);
            float distance=Vector2.Distance(c.XY,predict)/a.Width;
            if(distance>Math.Min(1.24f,.375f+.0037f*gap)) return 99;
            float sizeChange=Size>0 && c.Shape.Size>0?Math.Abs(c.Shape.Size-Size)/a.Width:0;
            // Handedness is a tie-breaker during crossings. A single
            // uncertain label cannot swap two established trajectories.
            return distance+.29f*sizeChange+.09f*(1-c.Wrist.Score)+.16f*Math.Max(0,-sign*c.Side);
        }

        public void Accept(Candidate c,Anchor a,long now,Observation body,bool measuredArm)
        {
            if(c.Stamp<=Stamp) return;
            bool continuous=Known(now);
            if(!continuous) Forget();
            Vector2 speed=continuous?(c.XY-Point)/Math.Max(20,c.Stamp-Stamp):Vector2.Zero;
            float max=a.Width*.0048f;
            if(speed.Length()>max) speed=Vector2.Normalize(speed)*max;
            Velocity=continuous?Vector2.Lerp(Velocity,speed,.64f):default;
            Stamp=c.Stamp;
            SeenAt=now;
            Point=c.XY;
            Size=c.Shape.Size;
            Hits=continuous?Math.Min(10,Hits+1):1;
            var wrist=a.Relative(c.Wrist);
            var axis=c.Shape.Middle.Visible?a.Relative(c.Shape.Middle)-wrist:default;
            bool oriented=axis.LengthSquared()>.003f;
            Vector2 middle=oriented?wrist+axis*.53f:wrist+new Vector2(0,.15f);
            if(oriented) axis=Vector2.Normalize(axis);
            else if(continuous && !measuredArm && Target.Axis!=default) axis=Target.Axis;
            // A continuous overlap is a cue for the foreground, not metric Z.
            // A small distant palm alone carries little forward evidence.
            float overlap=Ramp(.68f,.33f,Math.Abs(middle.X))*Ramp(-.28f,.04f,middle.Y)*Ramp(1.32f,.85f,middle.Y);
            float scale=Ramp(.29f,.575f,Size/a.Width);
            float forward=Size>0 ? .12f+.80f*scale : .19f;
            if(continuous || measuredArm)
            {
                float evidence=Size>0?Ramp(.22f,.34f,Size/a.Width):.84f;
                forward=Math.Max(forward,overlap*evidence);
            }
            // Below-chin contact has a soft entry and exit, independent of
            // whether the wrist is a few pixels to the left or right of zero.
            float cup=Ramp(.48f,.17f,Math.Abs(middle.X))*Ramp(-.065f,-.23f,wrist.Y)*
                Ramp(-.69f,-.46f,wrist.Y)*Ramp(-.49f,-.24f,middle.Y);
            var shoulder=sign>0?body.ShoulderL:body.ShoulderR;
            var elbow=sign>0?body.ElbowL:body.ElbowR;
            var yolo=sign>0?body.WristL:body.WristR;
            var span=body.ShoulderL.Distance(body.ShoulderR);
            bool match=span>12 && shoulder.Visible && elbow.Score>=.55f && elbow.Visible &&
                yolo.Visible && yolo.Distance(c.Wrist)<.32f*a.Width &&
                shoulder.Distance(elbow)/span is >=.12f and <=1.32f && elbow.Distance(yolo)/span is >=.09f and <=1.28f;
            var pole=match?new Vector2(elbow.X-shoulder.X,shoulder.Y-elbow.Y)/span:default;
            var visibility=Ramp(.53f,.72f,c.Wrist.Score);
            Target=new(wrist,axis,forward,cup,.88f+.12f*visibility,pole,match?Ramp(.50f,.80f,elbow.Score):0);
        }
    }

    readonly record struct Anchor(Vector2 Chin,float Width)
    {
        public Vector2 Relative(Joint j)=>new((j.X-Chin.X)/Width,(Chin.Y-j.Y)/Width);
        public static Anchor Measure(Observation f,Observation p,Neutral zero,int frameWidth)
        {
            float span=p.Seen?p.ShoulderL.Distance(p.ShoulderR):0;
            float w=f.Geometry.FaceWidth;
            if(!(w>8 && float.IsFinite(w))) w=span>12?span*zero.FaceScale:frameWidth*.215f;
            if(!(w>8 && float.IsFinite(w))) return default;
            var chin=f.Geometry.Chin;
            Vector2 centre=chin.Visible && f.Nose.Distance(chin)/w is >.16f and <.89f?
                new(chin.X,chin.Y):new(f.Nose.X,f.Nose.Y+w*zero.ChinDrop);
            return new(centre,w);
        }
    }

    static float Ramp(float start,float end,float x)
    {
        float t=Math.Clamp((x-start)/(end-start),0,1);
        return t*t*(3-2*t);
    }

    readonly Track left=new(1),right=new(-1);
    Anchor anchor;
    long anchorStamp=-1,faceAt=-1,palmStamp=-1,bodyStamp=-1,detailStamp=-1;
    Joint lastShoulderL,lastShoulderR;
    public bool LeftActive { get; private set; }
    public bool RightActive { get; private set; }

    // A palm over the nose can remove the face completely or make the mesh
    // drift to a visible cheek. Extend only an established trajectory with
    // fresh palm evidence AND independently matching shoulders. Never seed
    // a new hand from the cached chin or reuse it after the torso disappears.
    public bool Covering(long now,Sample? body,Sample? palms)
    {
        if(anchor.Width<8 || body==null || palms==null || !body.Data.Seen || !palms.Data.Seen ||
            !lastShoulderL.Visible || !lastShoulderR.Visible ||
            !body.Contains(body.Data.ShoulderL) || !body.Contains(body.Data.ShoulderR) ||
            Math.Abs(body.Time-palms.Time)>Math.Min(480,180+body.Milliseconds+palms.Milliseconds) ||
            body.Data.ShoulderL.Distance(lastShoulderL)>.38f*anchor.Width ||
            body.Data.ShoulderR.Distance(lastShoulderR)>.38f*anchor.Width) return false;
        bool Matches(Joint w,PalmShape shape)
        {
            if(!palms.Contains(w,.67f) || !palms.Contains(shape.Middle) || shape.Size<.225f*anchor.Width) return false;
            Vector2 mid=(anchor.Relative(w)+anchor.Relative(shape.Middle))*.5f;
            if(Math.Abs(mid.X)>.37f || mid.Y is <.20f or >.94f) return false;
            bool Prior(Track t)=>t.Following(now) &&
                Vector2.Distance(t.Point,new(w.X,w.Y))<.44f*anchor.Width;
            return Prior(left) || Prior(right);
        }
        var h=palms.Data;
        return Matches(h.WristL,h.Geometry.First) || Matches(h.WristR,h.Geometry.Second);
    }

    public Rig Update(Rig goal,long now,Sample? face,Sample? body,Sample? palms,Neutral zero,bool full,bool covering)
    {
        var f=face?.Data??default;
        var p=body?.Data??default;
        bool shoulders=p.Seen && p.ShoulderL.Visible && p.ShoulderR.Visible;
        bool paired=shoulders && Motion.Paired(f,p);
        bool aligned=face!=null && body!=null && Math.Abs(body.Time-face.Time)<=
            Math.Min(600,195+body.Milliseconds+face.Milliseconds);
        if(shoulders && aligned && !paired) return Clear(goal);
        if(paired && aligned && !covering)
        {
            lastShoulderL=p.ShoulderL;
            lastShoulderR=p.ShoulderR;
        }
        if(face!=null && face.Time>anchorStamp)
        {
            var fresh=Anchor.Measure(f,paired?p:default,zero,face.Width);
            if(fresh.Width>8)
            {
                float k=anchor.Width==0 || now-faceAt>460 ? 1 :
                    Math.Clamp(1-MathF.Exp(-(face.Time-anchorStamp)/75f),.13f,1);
                if(covering) k=Math.Min(k,.05f);
                anchor=new(Vector2.Lerp(anchor.Chin,fresh.Chin,k),float.Lerp(anchor.Width,fresh.Width,k));
                anchorStamp=face.Time;
                faceAt=now;
            }
        }
        // Keep a continuing track across a brief palm-over-face occlusion.
        // No unseen subject may start a new track from a stale anchor.
        if(anchor.Width<=8 || (!covering && now-faceAt>640) || (face==null && shoulders && p.Nose.Visible &&
            Vector2.Distance(new(p.Nose.X,p.Nose.Y),anchor.Chin)>1.25f*anchor.Width)) return Clear(goal);
        bool canStart=face!=null && f.Seen;
        if(!full && palms!=null && palms.Time>palmStamp &&
           (covering || Math.Abs(palms.Time-anchorStamp)<=(canStart?300:690)))
        {
            palmStamp=palms.Time;
            var h=palms.Data;
            Candidate Palm(Joint j,PalmShape shape,in HandInput hand)
            {
                if(!h.Seen || !palms.Contains(j,.625f)) return default;
                if(!palms.Contains(shape.Middle)) shape=shape with { Middle=default };
                if(!float.IsFinite(shape.Size) || shape.Size<0) shape=default;
                float side=0;
                if(hand.Score>=.72f && hand.SubjectLeft is >=0 and <=1)
                {
                    var wp=hand.Image[0];
                    var mp=hand.Image[9];
                    var exact=new Joint(wp.X,wp.Y,hand.Score);
                    var mid=new Joint(mp.X,mp.Y,hand.Score);
                    if(palms.Contains(exact) && palms.Contains(mid) &&
                       exact.Distance(j)<.38f*anchor.Width && exact.Distance(mid)>.06f*anchor.Width)
                    {
                        j=exact;
                        shape=shape with { Middle=mid };
                        side=(hand.SubjectLeft*2-1)*hand.Score;
                    }
                }
                return new(j,shape,palms.Time,Side:side);
            }
            var first=Palm(h.WristL,h.Geometry.First,h.FirstHand);
            var second=Palm(h.WristR,h.Geometry.Second,h.SecondHand);
            bool pair=first.Valid && second.Valid && first.Wrist.Distance(second.Wrist)>.22f*anchor.Width;
            if(!pair && first.Valid) second=default;
            float Cost(Track t,Track other,Candidate c)=>t.Cost(c,anchor,now,canStart && (pair || !other.Known(now)));
            float a=Cost(left,right,first),b=Cost(left,right,second),c=Cost(right,left,first),d=Cost(right,left,second);
            // Solve the two possible assignments jointly. An ambiguous merged
            // palm is better coasted than assigned to the wrong wrist.
            void Take(Track t,Candidate candidate,float cost)
            {
                if(cost<2) t.Accept(candidate,anchor,now,paired && aligned?p:default,false);
            }
            if(pair)
            {
                float direct=Math.Min(a,2)+Math.Min(d,2),reverse=Math.Min(b,2)+Math.Min(c,2);
                if(Math.Abs(direct-reverse)>.042f)
                {
                    if(direct<reverse) { Take(left,first,a); Take(right,second,d); }
                    else { Take(left,second,b); Take(right,first,c); }
                }
            }
            else
            {
                if(!first.Valid) { first=second; a=b; c=d; }
                if(a+.055f<c) Take(left,first,a);
                if(c+.055f<a) Take(right,first,c);
            }
        }
        if(body!=null && aligned && paired && body.Time>bodyStamp)
        {
            bodyStamp=body.Time;
            void Pose(Track t,Track other,Joint wrist,Joint elbow)
            {
                if(!body.Contains(wrist,full?.55f:.68f) || body.Time<=t.Stamp) return;
                bool linked=body.Contains(elbow) && elbow.Distance(wrist)/p.ShoulderL.Distance(p.ShoulderR) is >=.09f and <=1.28f;
                if(full && !linked) return;
                if(!full)
                {
                    if(t.FromPalm && now-t.SeenAt<140 || !linked && wrist.Score<.81f) return;
                    if(other.Known(now) && Vector2.Distance(other.Point,new(wrist.X,wrist.Y))<.55f*anchor.Width) return;
                    if(!linked && (!t.Known(now) && other.Known(now) || t.Sign*anchor.Relative(wrist).X<.24f)) return;
                }
                var c=new Candidate(wrist,default,body.Time,t.Sign);
                if(full || t.Cost(c,anchor,now,canStart)<2) t.Accept(c,anchor,now,p,true);
            }
            Pose(left,right,p.WristL,p.ElbowL);
            Pose(right,left,p.WristR,p.ElbowR);
        }
        if(palms!=null && palms.Time>detailStamp && palms.Data.Seen &&
           (covering || Math.Abs(palms.Time-anchorStamp)<=(canStart?300:550)))
        {
            detailStamp=palms.Time;
            AssociateDetails(palms,now);
        }
        LeftActive=left.Following(now);
        RightActive=right.Following(now);
        Arm Drive(Arm arm,Track t,bool active)
        {
            if(!active) return arm;
            var target=t.Target;
            if(full)
            {
                // Preserve measured arm rotations away from the face. Increase
                // the wrist constraint as the arm approaches a contact region.
                var q=target.Position;
                float close=Ramp(1.12f,.47f,Math.Abs(q.X))*Ramp(-1.14f,-.52f,q.Y);
                target=target with { Weight=target.Weight*(.22f+.78f*close) };
            }
            var fingers=t.DetailAt>=0 && now-t.DetailAt<=128?t.Fingers:default;
            if(fingers.Weight>0 && target.Axis==default)
            {
                var axis=new Vector2(fingers.Axis.X,fingers.Axis.Y);
                if(axis.LengthSquared()>.08f) target=target with { Axis=Vector2.Normalize(axis) };
            }
            return arm with { Target=target,Hand=fingers };
        }
        return goal with { Right=Drive(goal.Right,left,LeftActive),Left=Drive(goal.Left,right,RightActive) };
    }

    void AssociateDetails(Sample palms,long now)
    {
        var packet=palms.Data;
        float Cost(Track t,in HandInput h)
        {
            if(h.Score<.65f || !t.Following(now) || Math.Abs(t.Stamp-palms.Time)>240) return 9;
            var p=h.Image[0];
            if(!palms.Contains(new(p.X,p.Y,h.Score))) return 9;
            float side=(h.SubjectLeft*2-1)*t.Sign;
            if(!(side>=-.8f && side<=1)) return 9;
            var predicted=t.Point+t.Velocity*Math.Clamp(palms.Time-t.Stamp,-90,90);
            float distance=Vector2.Distance(predicted,new(p.X,p.Y))/anchor.Width;
            return distance<=.43f?distance+.075f*(1-side):9;
        }
        void Take(Track t,in HandInput hand,float cost)
        {
            if(!(cost<1)) return;
            var decoded=HandMotion.Decode(hand,t.Sign>0);
            if(decoded.Weight<=0) return;
            if(now-t.DetailAt<120 && t.Fingers.Weight>0 &&
                Math.Abs(Quaternion.Dot(t.Fingers.Orientation,decoded.Orientation))<.34f) return;
            t.DetailAt=now;
            t.Fingers=decoded;
        }
        float a=Cost(left,packet.FirstHand),b=Cost(left,packet.SecondHand);
        float c=Cost(right,packet.FirstHand),d=Cost(right,packet.SecondHand);
        float direct=Math.Min(a,1)+Math.Min(d,1),reverse=Math.Min(b,1)+Math.Min(c,1);
        if(Math.Abs(direct-reverse)<.045f) return;
        if(direct<reverse)
        {
            Take(left,packet.FirstHand,a);
            Take(right,packet.SecondHand,d);
        }
        else
        {
            Take(left,packet.SecondHand,b);
            Take(right,packet.FirstHand,c);
        }
    }

    Rig Clear(Rig goal)
    {
        left.Forget(); right.Forget();
        LeftActive=RightActive=false;
        lastShoulderL=lastShoulderR=default;
        anchor=default;
        return goal;
    }
}
