using Yuzu.Core;

namespace Yuzu.Tests;

// Deterministic test image built entirely from shading functions. No camera,
// photograph or recorded inference result is used by this fixture.
static class Synthetic
{
    public static VideoFrame CloseWrist(string phase)
    {
        var (x,y)=phase switch {
            "side"=>(146,180),"up"=>(135,130),"middle"=>(125,195),"down"=>(120,256),
            "toward"=>(68,265),"chin"=>(42,270),"lift"=>(38,216),"cover"=>(22,171),
            _=>throw new ArgumentException("Unknown wrist phase",nameof(phase))
        };
        return Draw(height:342,nearHands:1,palmOffset:x,wristY:y,foreground:true,
            handRoll:phase=="chin"?-1.25f:0,curl:phase=="chin"?.35f:0);
    }

    public static VideoFrame Draw(float lift=0, float shut=0, float jaw=0, float roll=0, float? leftBlink=null, float? rightBlink=null,
                                  float mouthWidth=1, float compression=0,float smile=0, int height=480,
                                  float rightLift=0,float shrug=0,int nearHands=0,int palmOffset=164,int wristY=170,float nod=0,bool foreground=false,float handScale=1,float turn=0,
                                  float handRoll=0,float curl=0,bool glasses=false,float glint=0,float exposure=1,
                                  float tongue=0,float tongueX=0,float tongueUp=0,bool obstruct=false)
    {
        var f=new VideoFrame(640,height,Environment.TickCount64);
        var pixels=f.Bytes;
        for (int y=0;y<height;y++)
        for (int x=0;x<640;x++)
        {
            int i=(y*640+x)*4;
            int light=195+(x+y)/40;
            pixels[i]=(byte)(light+8); pixels[i+1]=(byte)(light+4); pixels[i+2]=(byte)light; pixels[i+3]=255;
        }
        void Spot(double cx,double cy,double rx,double ry,int color,double angle=0,double shade=0,double feather=.06)
        {
            double c=Math.Cos(angle),s=Math.Sin(angle);
            int ex=(int)Math.Ceiling(Math.Abs(rx*c)+Math.Abs(ry*s)), ey=(int)Math.Ceiling(Math.Abs(rx*s)+Math.Abs(ry*c));
            for(int y=Math.Max(0,(int)cy-ey);y<=Math.Min(f.Height-1,(int)cy+ey);++y)
            for(int x=Math.Max(0,(int)cx-ex);x<=Math.Min(f.Width-1,(int)cx+ex);++x)
            {
                double u=((x-cx)*c+(y-cy)*s)/rx,v=(-(x-cx)*s+(y-cy)*c)/ry;
                double d=u*u+v*v;
                if(d>1) continue;
                int p=(y*f.Width+x)*4;
                double a=Math.Min(1,(1-d)/feather);
                double light=1+shade*(.27-.64*d-.29*u-.26*v);
                for(int n=0;n<3;n++)
                {
                    double src=((color>>(n*8))&255)*light;
                    pixels[p+n]=(byte)Math.Clamp(pixels[p+n]*(1-a)+src*a,0,255);
                }
            }
        }
        void Segment(double ax,double ay,double bx,double by,double radius,int color)
        {
            double x=bx-ax,y=by-ay;
            Spot((ax+bx)/2,(ay+by)/2,Math.Sqrt(x*x+y*y)*.5+radius*.8,radius,color,Math.Atan2(y,x),.45);
        }
        // Shirt, raised/relaxed sleeves and hands.
        Spot(320,457,126,209,0x286789,0,.55);
        Spot(320,321-19*shrug,132,70,0x286789,-.2*shrug,.4);
        for(int side=-1;side<=1;side+=2)
        {
            double t=side==1?lift:rightLift;
            double sx=320+side*101,sy=298-(side==1?38*shrug:0),ex=sx+side*(32+t*62),ey=sy+111-t*143;
            double wx=ex+side*(13+t*20),wy=ey+107-t*230;
            Segment(sx,sy,ex,ey,41,0x286789);
            Segment(ex,ey,wx,wy,34,0x266184);
            Spot(wx,wy+(t>.5?-13:13),23,38,0xd49272,0,.46);
            if(t>.5)
                for(int i=-2;i<=2;i++) Spot(wx+i*9,wy-40+Math.Abs(i)*5,6,25,0xe6a582,i*.09,.4);
        }
        void DrawPalms()
        {
            // A closer framing: both elbows are below the bottom edge. Only
            // forearms and palms enter from below, independently of the sleeves.
            for(int side=-1;side<=1;side+=2)
            {
                if((nearHands & (side==1?1:2))==0) continue;
                int x=320+side*palmOffset,y=wristY;
                double scale=handScale;
                Segment(320+side*145,410,x,y+30*scale,32*scale,0x285d86);
                Segment(x+side*2*scale,y+51*scale,x,y,22*scale,0xc78765);
                double tilt=side*handRoll,ct=Math.Cos(tilt),st=Math.Sin(tilt);
                (double u,double v) Rotate(double dx,double dy)=>
                    (x+scale*(ct*dx-st*dy),y+scale*(st*dx+ct*dy));
                void Palm(double dx,double dy,double width,double height,int color,double angle,double shade,double feather=.06)
                {
                    var pt=Rotate(dx,dy);
                    Spot(pt.u,pt.v,width*scale,height*scale,color,angle+tilt,shade,feather);
                }
                void Finger(double dx,double dy,double endX,double endY,double radius,int color)
                {
                    var a=Rotate(dx,dy);var b=Rotate(endX,endY);
                    Segment(a.u,a.v,b.u,b.v,radius*scale,color);
                }
                Palm(0,-23,31,41,0xeda67d,0,.4);
                Palm(-side*15,-24,13,28,0xf2b28c,side*.36,.26,.3);
                Finger(-side*19,-21,-side*(48-10*curl),-55+9*curl,10,0xe8a17d);
                for(int i=0;i<4;i++)
                {
                    double start=side*(i*14-22),end=side*(i*(24-9*curl)-33+10*curl);
                    double tip=-new double[]{99,108,102,85}[i];
                    tip+=(-61-tip)*curl;
                    Finger(start,-43,end,tip,8.4,0xf1ad88);
                    Palm(end,tip+1,7.2,8.3,0xf4b48d,0,.28);
                    Palm(start,-47,8,11,0xefae8a,0,.26);
                }
            }
        }
        if(!foreground) DrawPalms();
        Spot(320,263,55,45,0x184055);
        Spot(320,230,41,68,0xba7959,0,.6);
        Spot(320,136,86,107,0x342422,0,.7);
        void Face(double x,double y,double rx,double ry,int color,double angle=0,double shade=0,double feather=.06)
        {
            // Keep the head silhouette fixed, project features on a rounded
            // surface. A projecting nose moves farther than the cheeks.
            bool baseFace=rx>55 && ry>55;
            double depth=Math.Sqrt(Math.Max(0,1-y*y/10000-x*x/5500))*51;
            if(Math.Abs(x)<13 && y>=8 && y<=27) depth+=17;
            if(!baseFace && turn!=0)
            {
                x=x*Math.Cos(turn)+Math.Sin(turn)*depth;
                rx*=Math.Max(.19,Math.Cos(turn));
            }
            double projected=baseFace?y:y*Math.Cos(nod)+Math.Sin(nod)*depth;
            Spot(320+x*Math.Cos(roll)-projected*Math.Sin(roll),146+x*Math.Sin(roll)+projected*Math.Cos(roll),
                rx,baseFace?ry:ry*Math.Cos(nod),color,angle+roll,shade,feather);
        }
        for(int s=-1;s<=1;s+=2) Face(72*s,8,11,22,0xd18e70,s*.2,.4);
        Face(0,1,73,95,0xe5a881,0,.52);
        Face(-6,15,62,79,0xf4b893,0,.32,.75);
        Face(-22,-79,62,27,0x382825,-.21,.7);
        Face(48,-62,33,22,0x382825,.78,.55);
        for(int s=-1;s<=1;s+=2)
        {
            double x=s*29;
            float closed=(s>0?leftBlink:rightBlink)??shut;
            Face(x,-7,26,18,0xa26852,0,.2,1);
            Face(x,-20,21,4,0x563024,s*-.11,.35,.5);
            Face(x,-4,17,1.5+6*(1-closed),0x492d26,-s*.06,.2);
            if(closed<.8)
            {
                Face(x,-3,15,6*(1-closed),0xf6ede5,-s*.06,.22);
                Face(x,-3,6.6,6.6*(1-closed),0x473126,0,.6);
                Face(x,-4,3.5,4*(1-closed),0x181614);
                Face(x-2,-6,1.7,1.6,0xffffff);
            }
            Face(s*41,23,20,13,0xe39682,0,.07,1);
        }
        if(glasses)
        {
            for(int s=-1;s<=1;s+=2)
            {
                // Thin synthetic rims, moving glint. No actual user image.
                for(int k=0;k<100;k++)
                {
                    double a=k*Math.PI/50;
                    Face(s*29+25*Math.Cos(a),-5+16*Math.Sin(a),1.14,1.1,0x382F32);
                }
                if(glint>0) Face(s*29-10+glint*6,-9,7*glint,1.48,0xEEE8DB,-.44,.1,.5);
            }
            Face(0,-6,5,1.5,0x382F32);
        }
        Face(4,10,11,28,0xab6d55,-.1,.2,1);
        Face(-1,10,9,25,0xf3ba93,0,.34,.65);
        Face(0,24,14,7,0xb9755c,0,.35,.4);
        Face(-2,21,8,6,0xf3b697,0,.5,.4);
        for(int s=-1;s<=1;s+=2) Face(8*s,26,4,2,0x67392e,0,.15,.5);
        Face(0,47+jaw*7,28*mouthWidth,7+jaw*15-compression*4,0xbc665f,0,.3,.46);
        Face(0,46+jaw*7,25*mouthWidth,1.5+jaw*14-compression*.65,0x532728,0,.3);
        if(jaw>.5) Face(0,46,20*mouthWidth,3,0xf4ded3,0,.3);
        if(compression<.5) Face(0,53+jaw*20,17*mouthWidth,3,0xeea096,0,.15,.7);
        if(smile>0)
            for(int s=-1;s<=1;s+=2)
                Face(s*23*mouthWidth,44+jaw*4-smile*2,12*mouthWidth,2.7,0x6c2f2f,-s*.57*smile,.22);
        if(tongue>0)
        {
            // Independent analytic fixture: curved centreline, depth-scaled
            // elliptical rings, central groove, cast shadow and a glint.
            // Mouth shape and eyes can be modulated without changing the path.
            double l=Math.Clamp(tongue,0,1);
            double x0=0,y0=47+jaw*7;
            double x1=tongueX*l*39,y1=y0+l*(14-tongueUp*24);
            double theta=Math.Atan2(y1-y0,x1-x0),reach=double.Hypot(x1-x0,y1-y0);
            double w=(8+5*l)*mouthWidth,h=Math.Clamp(.23*reach,4,7);
            for(int i=0;i<=14;i++)
            {
                double u=i/14.0;
                double arch=Math.Sin(u*Math.PI);
                double px=x0+u*(x1-x0),py=y0+u*(y1-y0)-arch*3.5;
                double r=w*(1+arch*.11-u*.09);
                Face(px,py+.9,h+1.6,r+1,0x772f3c,theta,.22,.4);
            }
            for(int i=0;i<=14;i++)
            {
                double u=i/14.0;
                double arch=Math.Sin(u*Math.PI);
                double px=x0+u*(x1-x0),py=y0+u*(y1-y0)-arch*3.5;
                double r=w*(1+arch*.11-u*.09);
                Face(px,py,h,r,0xdf7384,theta,.56,.44);
                if(i<12) Face(px,py,h,1.85,0xaf515b,theta,.27,.91);
            }
            Face(x1-3.6,y1-2,3.8,1.75,0xffb5b9,theta-.4,.1,.82);
        }
        if(obstruct) Face(0,57,29,30,0xc63333,-.2,.3);
        if(foreground) DrawPalms();
        if(exposure!=1)
            for(int i=0;i<f.ByteCount;i+=4)
                for(int channel=0;channel<3;channel++)
                    pixels[i+channel]=(byte)Math.Clamp(pixels[i+channel]*exposure,0,255);
        return f;
    }
}
