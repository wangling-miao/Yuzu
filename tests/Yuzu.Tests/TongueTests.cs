using System.Numerics;
using Yuzu.Core;

namespace Yuzu.Tests;

internal static class TongueTests
{
    static void Require(bool ok,string detail)
    {
        if(!ok) throw new InvalidOperationException("tongue: "+detail);
    }

    static Observation Face(TongueInput input)=>new() { Present=1,Confidence=.98f,Nose=new(320,150,1),
        Geometry=new(new(320,220,1),140,default,default), Tongue=input };

    static void ConfirmVisibleTip()
    {
        var zero=new Neutral();
        var track=new Smoother();
        var ray=new TongueInput(.92f,.66f,.45f,0,320,190,338,190);
        float Feed(long now,TongueInput t,long? exposure=null,float width=140,float roll=0)
        {
            var f=Face(t);
            f.Geometry=f.Geometry with {FaceWidth=width};
            f.Roll=roll;
            return track.At(now,new(f,exposure??now),null,zero,false,TrackingMode.Face).Tongue.Out;
        }
        foreach(var bad in new[] { ray with {Score=.87f},ray with {TipX=325},ray with {Horizontal=-.4f},
            ray with {Horizontal=.01f},ray with {TipX=float.NaN},ray with {Extension=.14f} })
        {
            track=new();
            for(int i=0;i<9;i++) Require(Feed(i*33,bad)==0,"uncertain or inconsistent tip");
        }
        track=new();
        for(int i=0;i<9;i++)
            Require(Feed(33*i,ray,width:0)==0,"tip without a face scale");
        track=new();
        for(int i=0;i<10;i++) Require(Feed(i*33,i%2==0?ray:ray with {Horizontal=-.5f,TipX=302})==0,
            "unstable direction cannot confirm");
        track=new();
        for(int i=0;i<10;i++) Require(Feed(i*33,i%2==0?ray:ray with {TipX=352})==0,
            "unstable displacement cannot confirm");
        track=new();
        Require(Feed(0,ray)==0 && Feed(12,ray,0)==0 && Feed(33,ray)==0 && Feed(52,ray,33)==0,
            "duplicate draws must not advance tentative evidence");
        Require(Feed(66,default)==0 && Feed(99,ray)==0 && Feed(132,ray)==0 &&
            Feed(462,ray)==0 && Feed(495,ray)==0 && Feed(528,ray)>.1f,
            "gap or missing score restarts confirmation");
        // The same displacement after in-plane rotation and a change in scale.
        track=new();
        var turned=ray with { TipX=324.5f,TipY=197.79423f };
        Require(Feed(0,turned,width:70,roll:60)==0 && Feed(33,turned,width:70,roll:60)==0 &&
            Feed(66,turned,width:70,roll:60)>.1f,"scale and head roll compensation");
        Console.WriteLine("PASS projected tip confirmation, fresh timestamps, direction, displacement, scale and roll");
    }

    static void LipOcclusion()
    {
        var baseline=new Neutral(ChinDrop:.5f,Lips:new(0,0,0,0,0,0,.58f,.02f),
            Mouth:new(.007f,.018f,.002f,.003f,true));
        var track=new Smoother();
        long clock=0;
        Rig Next(float gap,float jaw,float raw,float chin,TongueInput tongue,bool seal=false)
        {
            var input=Face(tongue);
            input.Jaw=jaw;
            input.Lips=new(0,0,0,0,0,seal?1:0,.58f,gap);
            input.Metrics=new(raw,gap*.97f,gap*.97f,89,0,1);
            input.Geometry=input.Geometry with { Chin=new(320,150+140*chin,1) };
            Rig r=default;
            for(int i=0;i<8;i++)
            {
                clock+=33;
                r=track.At(clock,new(input,clock),null,baseline,false,TrackingMode.Face);
            }
            return r;
        }
        var rest=Next(.126f,.31f,.01f,.505f,default);
        var down=new TongueInput(.998f,.85f,0,-.8f);
        var covered=Next(.31f,.89f,.019f,.511f,down);
        Require(rest.Jaw>.3f && covered.Tongue.Vertical<-.5f &&
            Math.Abs(covered.Jaw-rest.Jaw)<.14f,"lower lip followed tongue");
        var open=Next(.31f,.89f,.44f,.60f,down);
        Require(open.Jaw>covered.Jaw+.24f,"visible jaw motion suppressed");
        var pressed=Next(.02f,0,0,.5f,down,true);
        Require(pressed.Jaw<.015f && pressed.Lips.Close>.7f,"press not respected");
        for(int i=0;i<10;i++) track.At(clock+=33,null,null,baseline,false,TrackingMode.Face);
        var resumed=Next(.079f,.17f,.013f,.503f,down);
        track=new();
        var fresh=Next(.079f,.17f,.013f,.503f,down);
        Require(Math.Abs(fresh.Jaw-resumed.Jaw)<.02f && fresh.Jaw>.04f,"stale mouth reference after loss");
    }

    public static void Run(string folder)
    {
        LipOcclusion();
        ConfirmVisibleTip();
        TonguePose Project(float x,float y)=>Motion.Map(Face(new(.997f,.72f,x,y)),default,new(),false).Tongue;
        var middle=Project(0,0);
        Require(middle.Out>.6f && Project(.07f,-.07f)==middle,"quiet directional band");
        var prior=middle;
        for(int i=1;i<=40;++i)
        {
            float d=.07f+.02f*i;
            var lateral=Project(d,0);
            var vertical=Project(0,d);
            Require(lateral.Reflect()==Project(-d,0) && lateral.Horizontal==vertical.Vertical &&
                vertical.Vertical==-Project(0,-d).Vertical && lateral.Out==middle.Out &&
                vertical.Out==middle.Out,"independent signed axes");
            Require(lateral.Horizontal>prior.Horizontal && lateral.Horizontal-prior.Horizontal<.03f,
                "continuous projected motion");
            var diagonal=Project(d,-d);
            Require(diagonal.Horizontal>0 && diagonal.Vertical==-diagonal.Horizontal &&
                float.Hypot(diagonal.Horizontal,diagonal.Vertical)<=middle.Out+.001f,"diagonal span");
            prior=lateral;
        }
        Require(prior.Horizontal>.97f*middle.Out && Project(.28f,0).Horizontal>.32f*middle.Out,
            "small motion and full extension");
        var f=Face(default);
        f.Jaw=f.Smile=f.BlinkLeft=1;
        f.Lips=new(1,1,1,1,1,1,.43f,.25f);
        var zero=new Neutral();
        var smooth=new Smoother();
        for(int i=0;i<12;i++)
            Require(smooth.At(i*33,new(f,i*33),null,zero,false).Tongue==default,"speech or jaw leak");

        f.Tongue=new(.99f,.62f,.72f,-.36f,320,192,340,202);
        var one=new Sample(f,400);
        for(int i=0;i<4;i++)
            Require(smooth.At(400+10*i,one,null,zero,false).Tongue==default,"duplicate exposures counted");
        var initial=smooth.At(433,new(f,433),null,zero,false);
        Require(initial.Tongue.Out>0 && initial.Tongue.Out<.2f,"onset");
        var mirrored=Motion.Map(f,default,zero,true);
        var unmirrored=Motion.Map(f,default,zero,false);
        Require(mirrored==unmirrored.Reflect() && mirrored.Tongue.Horizontal<0 && mirrored.Tongue.Vertical<0,
            "mirror swaps only horizontal component");
        var rig=Rig.Neutral;
        long now=433;
        foreach(float e in new[]{.18f,.34f,.55f,.76f,.98f,.77f,.43f,.22f})
        {
            f.Tongue=f.Tongue with { Extension=e };
            for(int n=0;n<8;n++)
            {
                now+=33;
                rig=smooth.At(now,new(f,now),null,zero,false);
                Require(float.Hypot(rig.Tongue.Horizontal,rig.Tongue.Vertical)<=rig.Tongue.Out+.001f,"direction bound");
            }
            Require(Math.Abs(rig.Tongue.Out-Math.Clamp((e-.09f)*1.23f,0,1))<.01f,"continuous extension");
        }
        Require(rig.Jaw>.45f && rig.RightEye==1 && rig.Tongue.Out>.1f,"independent eye and mouth shapes");
        f.Tongue=f.Tongue with { Extension=.84f,Score=.85f };
        for(int n=0;n<7;n++) rig=smooth.At(now+=33,new(f,now),null,zero,false);
        Require(rig.Tongue.Out>.84f,"hysteresis");
        var palms=new Observation { Present=1, Confidence=.94f };
        palms.FirstHand.Score=.94f;
        palms.FirstHand.Image[0]=new(330,230,0);
        palms.FirstHand.Image[1]=new(319,185,0);
        for(int n=0;n<10;n++) rig=smooth.At(now+=33,new(f,now),null,zero,false,TrackingMode.Face,new(palms,now));
        Require(rig.Tongue.Out<.004f,"visible hand occlusion");
        for(int n=0;n<7;n++) rig=smooth.At(now+=33,new(f,now),null,zero,false);
        Require(rig.Tongue==default,"low confidence re-entry");
        f.Tongue=f.Tongue with { Score=1 };
        for(int n=0;n<7;n++) rig=smooth.At(now+=33,new(f,now),null,zero,false);
        f.Yaw=57;
        for(int n=0;n<11;n++) rig=smooth.At(now+=33,new(f,now),null,zero,false);
        Require(rig.Tongue==default,"oblique view release");
        f.Yaw=0;
        for(int n=0;n<8;n++) rig=smooth.At(now+=33,new(f,now),null,zero,false);
        Require(rig.Tongue.Out>.72f,"reacquisition");
        for(int n=0;n<10;n++) rig=smooth.At(now+=33,null,null,zero,false);
        Require(rig.Tongue==default,"lost face release");
        Require(Motion.Map(Face(new(1,float.NaN,0,0)),default,zero,false).Tongue==default,"non-finite rejection");

        foreach(string file in new[]{"Mint.glb","Orbit.glb"})
        {
            var avatar=Glb.Load(Path.Combine(folder,file));
            var parts=avatar.Parts.Where(p=>p.Shapes.Any(s=>s.Channel==Expression.TongueOut)).ToArray();
            Require(parts.Length>0,"morph bindings");
            Vector3 Centre(Rig pose)
            {
                avatar.Apply(pose);
                var v=avatar.Vertices(parts[0]);
                return v.Aggregate(Vector3.Zero,(x,y)=>x+y)/v.Length;
            }
            var rest=Centre(Rig.Neutral);
            Vector3 At(float h,float v)=>Centre(Rig.Neutral with {Tongue=new(.92f,h,v),Jaw=.7f,LeftEye=1});
            var back=At(0,0);
            Require(back.Z>rest.Z+.1f && At(.8f,0).X>At(-.8f,0).X+.075f && At(0,.8f).Y>At(0,-.8f).Y+.081f,
                "tip vertices "+file);
            Require(avatar.Weight(Expression.TongueDown)>.7f && avatar.Weight(Expression.TongueUp)==0 &&
                avatar.Weight(Expression.Jaw)==.7f && avatar.Weight(Expression.RightBlink)==1,"mix "+file);
            Require(Centre(Rig.Neutral)==rest,"neutral restore "+file);
            // The model can produce the right weight yet fold the entire
            // mesh edge-on. Compare against an identical mouth opening.
            var pixels=RigRaster.TongueGallery(avatar);
            var changes=pixels.Skip(1).Select(p=>RigRaster.Changed(pixels[0],p)).ToArray();
            var centres=pixels.Skip(1).Select(p=>{
                Vector2 sum=default;
                int count=0;
                for(int i=0;i<p.Length;i+=3)
                {
                    var basis=pixels[0];
                    if(Math.Abs(basis[i]-p[i])+Math.Abs(basis[i+1]-p[i+1])+Math.Abs(basis[i+2]-p[i+2])<39) continue;
                    sum+=new Vector2(i/3%200,i/600);
                    count++;
                }
                return sum/Math.Max(1,count);
            }).ToArray();
            Console.WriteLine($"{file} 200px tongue deltas {string.Join(',',changes)} "+
                $"projected left-right {centres[1].X-centres[2].X:F2} down-up {centres[4].Y-centres[3].Y:F2}");
            Require(changes.Min()>=7 && centres[1].X>centres[2].X+1.5f &&
                centres[4].Y>centres[3].Y+3f,"mid-weight projected tongue "+file);
            foreach(var pose in new[]{ Rig.Neutral,Rig.Neutral with { Jaw=.63f },
                       Rig.Neutral with {Yaw=-27,Pitch=14},Rig.Neutral with {Yaw=35,Pitch=-15} })
                Require(RigRaster.Changed(RigRaster.Render(avatar,pose),RigRaster.Render(avatar,pose,true))==0,
                    "tongue visible at rest "+file+" yaw "+pose.Yaw);
        }
        Console.WriteLine("PASS tongue distinct frames, 8 extension steps, occlusion, rest, mirror, morph and skin");
    }
}
