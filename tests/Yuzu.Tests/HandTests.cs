using System.Numerics;
using Yuzu.Core;

namespace Yuzu.Tests;

internal static class HandTests
{
    const float Rad=MathF.PI/180;
    static void Check(bool ok,string detail)
    {
        if(!ok) throw new InvalidOperationException("hand: "+detail);
    }

    // Forward kinematics fixture in metres, transformed into both camera
    // representations. These are controlled joint inputs, not detector results.
    public static HandInput Build(bool left,float angle=0,float curl=0,int only=-1,float pinch=0,
                                   float x=0,float y=215)
    {
        float sign=left?1:-1;
        if(x==0) x=320+sign*130;
        var radial=-sign*Vector3.UnitX;
        var up=Vector3.UnitY;
        var front=Vector3.UnitZ;
        Span<Vector3> p=stackalloc Vector3[21];
        p[0]=default;
        p[1]=radial*.026f+up*.023f;
        p[2]=radial*.052f+up*.057f+front*.005f;
        p[3]=radial*.070f+up*.076f+front*.005f;
        p[4]=radial*.086f+up*.093f+front*.005f;
        if(only<=0)
        {
            p[2]=Vector3.Lerp(p[2],radial*.046f+up*.054f+front*.019f,curl);
            p[3]=Vector3.Lerp(p[3],radial*.027f+up*.067f+front*.041f,curl);
            p[4]=Vector3.Lerp(p[4],radial*.003f+up*.070f+front*.041f,curl);
        }
        for(int digit=1;digit<=4;digit++)
        {
            int i=digit*4+1;
            p[i]=radial*(.03f-(digit-1)*.02f)+up*(.091f-Math.Abs(digit-2)*.007f);
            float active=only<0 || digit==only?curl:0;
            float bend=0;
            for(int j=1;j<=3;j++)
            {
                bend+=active*Rad*(j==1?68:j==2?96:63);
                p[i+j]=p[i+j-1]+(up*MathF.Cos(bend)+front*MathF.Sin(bend))*
                    (j==1?.042f:j==2?.028f:.021f)*(digit==4?.76f:1);
            }
        }
        if(pinch>0)
        {
            var tip=radial*.039f+up*.107f+front*.05f;
            p[2]=Vector3.Lerp(p[2],radial*.052f+up*.061f+front*.022f,pinch);
            p[3]=Vector3.Lerp(p[3],radial*.055f+up*.083f+front*.038f,pinch);
            p[4]=Vector3.Lerp(p[4],tip,pinch);
            p[6]=Vector3.Lerp(p[6],radial*.034f+up*.124f+front*.012f,pinch);
            p[7]=Vector3.Lerp(p[7],radial*.034f+up*.128f+front*.041f,pinch);
            p[8]=Vector3.Lerp(p[8],tip,pinch);
        }
        HandInput result=new(){ Score=.98f,SubjectLeft=left?.99f:.01f };
        for(int i=0;i<21;i++)
        {
            var v=Vector3.Transform(p[i],Quaternion.CreateFromAxisAngle(up,angle*Rad));
            result.World[i]=new(v.X,-v.Y,-v.Z);
            result.Image[i]=new Vector3(x,y,0)+result.World[i]*745;
        }
        return result;
    }

    static Observation Face()=>new() { Present=1, Confidence=.98f,Nose=new(320,164,1),
        Geometry=new(new(320,234,1),149,default,default) };

    static Observation Palms(HandInput one,HandInput two)
    {
        static Joint Point(Vector3 p,float score)=>new(p.X,p.Y,score);
        return new() {
            Present=1,Confidence=.97f,FirstHand=one,SecondHand=two,
            WristL=Point(one.Image[0],one.Score),WristR=Point(two.Image[0],two.Score),
            Geometry=new(default,0,new(Point(one.Image[9],one.Score),64),new(Point(two.Image[9],two.Score),64))
        };
    }

    static void CheckRig(string path)
    {
        var a=Glb.Load(path);
        Check(a.TrackedDigits==10,"ten digits bound "+a.Title);
        bool skinned=a.Title=="Orbit";
        int bone=a.Bones["leftIndexDistal"];
        var distal=a.Parts.First(p=>p.Skin is {} s?s.Joints[s.Indices[0]]==bone:p.Node==bone);
        Check((distal.Skin!=null)==skinned,"joint stream");
        Vector3 Tip(int i)=>a.Fingertip(true,i)??throw new InvalidOperationException("tip");
        Vector3 Joint(string name)=>a.JointPosition("left"+name);
        void Place(HandInput points)
        {
            var hand=HandMotion.Decode(points,true);
            var pose=DemoMotion.Hand(.84f,.47f,.85f);
            a.Apply(pose with { Right=pose.Right with { Hand=hand } });
        }
        Place(Build(true));
        var opposite=a.Fingertip(false,1);
        var wrist=Joint("Hand");
        var first=Tip(1);
        var little=Tip(4);
        var vertices=a.Vertices(distal);
        float width=Vector3.Distance(Joint("IndexProximal"),Joint("LittleProximal"));
        float length=Vector3.Distance(Joint("IndexProximal"),Joint("IndexIntermediate"));
        float separation=Vector3.Distance(Tip(1),Tip(0));
        Place(Build(true,curl:1,only:1));
        float bend=Vector3.Distance(first,Tip(1));
        float movement=vertices.Zip(a.Vertices(distal),Vector3.Distance).Max();
        Check(bend>width*.7f && movement>.56f*width && Vector3.Distance(little,Tip(4))<1e-4f,
            "actual isolated finger deformation "+a.Title);
        Check(a.Fingertip(false,1)==opposite && Vector3.Distance(Joint("Hand"),wrist)<1e-5f,"wrist pivot moved");
        Place(Build(true,pinch:1));
        float pinched=Vector3.Distance(Tip(1),Tip(0));
        Console.WriteLine($"{a.Title} {(skinned?"skin":"rigid")} 30 finger bones, bend={bend/width:F2} palm widths, "+
            $"vertex delta={movement/width:F2}, tip gap open/pinch={separation/width:F2}/{pinched/width:F2}");
        Check(pinched<separation*.56f && pinched<width*.55f,"pinch distance");
        float minAgreement=1;
        for(int j=0;j<=50;j++)
        {
            float angle=180f*j/50;
            Place(Build(true,angle));
            var y=Vector3.Normalize(Joint("MiddleProximal")-Joint("Hand"));
            var z=Vector3.Normalize(Vector3.Cross(y,Joint("IndexProximal")-Joint("LittleProximal")));
            minAgreement=Math.Min(minAgreement,Vector3.Dot(z,new(MathF.Sin(angle*Rad),0,MathF.Cos(angle*Rad))));
            Check(Math.Abs(Vector3.Distance(Joint("IndexProximal"),Joint("IndexIntermediate"))-length)<1e-5f,
                "rig finger length");
        }
        Check(minAgreement>.95f,"palm normals "+a.Title+" "+minAgreement);
        Console.WriteLine($"PASS {a.Title} front, profile and back mesh normal agreement >= {minAgreement:F3}");
    }

    public static void Run(string folder)
    {
        foreach(bool left in new[]{false,true})
        {
            var first=HandMotion.Decode(Build(left),left);
            Check(first.Weight>.9f && first.Normal.Z>.98f && first.Index.Middle<1,"flat");
            float prior=-1;
            for(int step=0;step<=10;step++)
            {
                var p=HandMotion.Decode(Build(left,curl:step*.1f),left);
                Check(p.Index.Base>prior && p.Index.Tip<83 && p.Index.Middle<109 && p.Index.Spread is >=-28 and <=28,
                    "continuous fist "+step);
                prior=p.Index.Base;
            }
            for(int digit=1;digit<=4;digit++)
            {
                var one=HandMotion.Decode(Build(left,curl:1,only:digit),left);
                Check(one.Digit(digit).Middle>88 && one.Digit(digit).Tip>55 &&
                    one.Digit(digit==4?1:digit+1).Middle<3,"independent digit "+digit);
            }
            var thumb=HandMotion.Decode(Build(left,curl:1,only:0),left);
            Check(thumb.Thumb.Middle>18 && thumb.Index.Middle<1,"independent thumb");
            var pinch=HandMotion.Decode(Build(left,pinch:1),left);
            Check(pinch.Pinch>.95f && first.Pinch<.01f && pinch.Index.Tip>30 && pinch.Little.Middle<1,"pinch");
            var hidden=Build(left,pinch:1);
            hidden.Image[4].Z+=100;
            Check(HandMotion.Decode(hidden,left).Pinch==0,"projected crossing without contact");
            for(int angle=-180;angle<=180;angle+=10)
            {
                var h=HandMotion.Decode(Build(left,angle,.5f),left);
                var n=new Vector3(MathF.Sin(angle*Rad),0,MathF.Cos(angle*Rad));
                Check(Vector3.Distance(h.Normal,n)<.005f && h.Index.Base is >33 and <35,"axial turn "+angle);
                Check(h.Reflect().Reflect()==h && Vector3.Distance(h.Reflect().Normal,n with {X=-n.X})<.005f,"mirror");
            }
            foreach(float curl in new[]{0f,.38f,.76f,1f})
            {
                var compressed=Build(left,curl:curl);
                float baseY=compressed.Image[0].Y;
                for(int j=1;j<21;j++)
                    compressed.Image[j].Y=baseY+.225f*(compressed.Image[j].Y-baseY);
                var decoded=HandMotion.Decode(compressed,left);
                var control=HandMotion.Decode(Build(left,curl:curl),left);
                Check(decoded.Weight>.95f && Math.Abs(decoded.Index.Middle-control.Index.Middle)<1 &&
                    Math.Abs(decoded.Little.Base-control.Little.Base)<1 && decoded.Pinch==0,
                    "short projection preserves individual bends "+curl);
                compressed.Score=.72f;
                Check(HandMotion.Decode(compressed,left)==default,"weak shortened palm");
                compressed.Score=.98f;
                compressed.Image[0].Y=baseY-31;
                Check(HandMotion.Decode(compressed,left)==default,"opposed wrist bases");
            }
            var bad=Build(left);
            bad.World[6]=new(float.NaN,0,0);
            Check(HandMotion.Decode(bad,left)==default,"non-finite");
            bad=Build(left);
            bad.World[5]=bad.World[17];
            Check(HandMotion.Decode(bad,left)==default,"singular basis");
        }
        var smooth=new Smoother();
        var mirror=new Smoother();
        var zero=new Neutral();
        var rig=Rig.Neutral;
        long now=0;
        float maxStep=0;
        Vector3 previous=default;
        for(int i=0;i<72;i++)
        {
            now+=33;
            float angle=Math.Clamp((i-7)*4,0,180);
            float shift=Math.Clamp((i-12)*5,0,194);
            var a=Build(true,angle,1,1,x:450-shift,y:210);
            var b=Build(false,0,1,4,x:190+shift,y:302);
            if(i is >=20 and <=30) a.SubjectLeft=.52f;
            var palms=i%2==0?Palms(a,b):Palms(b,a);
            rig=smooth.At(now,new(Face(),now),null,zero,false,TrackingMode.Wrist,new(palms,now));
            var other=mirror.At(now,new(Face(),now),null,zero,true,TrackingMode.Wrist,new(palms,now));
            Check(other==rig.Reflect(),"single reflection");
            if(i>10)
            {
                Check(rig.Right.Hand.Index.Base>62 && rig.Right.Hand.Little.Base<4 &&
                    rig.Left.Hand.Little.Base>62 && rig.Left.Hand.Index.Base<4,"two identities at "+i);
                if(previous!=default)
                    maxStep=Math.Max(maxStep,MathF.Acos(Math.Clamp(Vector3.Dot(previous,rig.Right.Hand.Normal),-1,1))/Rad);
                previous=rig.Right.Hand.Normal;
            }
        }
        Check(rig.Right.Hand.Normal.Z<-.96f && rig.Left.Hand.Normal.Z>.96f && maxStep<10,"filtered palm turn");
        for(int i=0;i<2;i++)
        {
            now+=33;
            rig=smooth.At(now,new(Face(),now),null,zero,false,TrackingMode.Wrist);
        }
        Check(rig.Right.Hand.Weight>.86f,"short dropout");
        for(int i=0;i<29;i++) rig=smooth.At(now+=33,new(Face(),now),null,zero,false,TrackingMode.Wrist);
        Check(rig.Right.Hand==default && rig.Left.Hand==default,"leave frame");
        var body=new Observation {Present=1,Confidence=.96f,Nose=new(320,164,1),ShoulderL=new(430,312,1),
            ShoulderR=new(210,312,1),ElbowL=new(531,297,1),WristL=new(450,215,1)};
        smooth=new();
        for(int i=0;i<12;i++)
        {
            now+=33;
            rig=smooth.At(now,new(Face(),now),new(body,now),zero,false,TrackingMode.Full,
                new(Palms(Build(true,90,1,2),default),now));
        }
        Check(rig.Right.Hand.Middle.Base>60 && rig.Right.Hand.Normal.X>.96f &&
            rig.Left.Hand.Weight==0 && rig.Right.Target.ElbowWeight>.7f,"body-linked wrist");
        foreach(string name in new[]{"Mint.glb","Orbit.glb"}) CheckRig(Path.Combine(folder,name));
        Console.WriteLine($"PASS synthetic 21 points, fist, pinch, five digits, bilateral crossing, edge to dorsal, max step {maxStep:F1} deg/33ms, loss");
    }
}
