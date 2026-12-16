using System.Numerics;

namespace Yuzu.Core;

// A single opt-in preview, separate from capture and inference. It can drive
// any compatible rig so artists can inspect their import with the lens off.
public static class DemoMotion
{
    public const float Duration=19;
    // Continuous wrist examples for the camera-free preview, also used for
    // cross-renderer tests of the same hand at two different depths.
    public static Rig Hand(float x,float y,float forward,float cup=0,float weight=1)
    {
        return Rig.Neutral with {Right=Arm.Rest(1) with {
            Target=new(new(x,y),new(0,1),forward,cup,weight)
        }};
    }
    public static Rig At(float seconds)
    {
        if(!float.IsFinite(seconds) || seconds<=0 || seconds>=Duration) return Rig.Neutral;
        float Curve(float from,float to)
        {
            var x=Math.Clamp((seconds-from)/(to-from),0,1);
            return x*x*(3-2*x);
        }
        float Pulse(float start,float stop,float ease) => Curve(start,start+ease)*(1-Curve(stop-ease,stop));
        if(seconds>=13)
        {
            float amount=Pulse(13,Duration,.58f);
            float turn=Curve(13.68f,14.96f)*(1-Curve(15,16.05f));
            float close=Pulse(16.04f,17.33f,.42f);
            float point=Pulse(17.18f,18.68f,.31f);
            var aim=Hand(.72f,.37f,.75f,0,amount);
            DigitPose Bend(float f,float spread)=>new(70*f,91*f,57*f,(1-f)*spread);
            var hand=new HandPose(Quaternion.CreateFromAxisAngle(Vector3.UnitY,turn*MathF.PI),amount,
                new(18+19*close,12+28*close,23*close,41-15*close,80),Bend(close,7),Bend(close+point,0),
                Bend(close+point,-7),Bend(close+point,-15),0);
            return aim with { Right=aim.Right with {Hand=hand} };
        }
        if(seconds>=8)
        {
            float sweep=Curve(8.6f,9.8f);
            float cup=Curve(10.25f,11.3f);
            var x=1.04f-.97f*sweep;
            var y=.24f+.24f*sweep-.86f*cup;
            return Hand(x,y,.24f+.73f*sweep-.48f*cup,cup,Pulse(8,13,.65f));
        }
        float wave=Pulse(.18f,3.56f,.74f);
        float gaze=Pulse(.03f,4.2f,.86f);
        float wink=Pulse(1.05f,1.6f,.15f);
        float blink=Pulse(4.85f,5.18f,.12f);
        float happy=Pulse(.5f,3.7f,.45f);
        float sayA=Pulse(3.4f,4.37f,.26f);
        float sayO=Pulse(4.19f,5.12f,.25f);
        float sayU=Pulse(4.93f,5.84f,.26f);
        float sayE=Pulse(5.65f,6.66f,.27f);
        float seal=Pulse(6.55f,7.24f,.21f);
        float nod=Pulse(6.88f,7.84f,.46f);
        float tongue=Pulse(7.16f,8,.18f)*.83f;
        float sway=MathF.Sin((seconds-.9f)*MathF.Tau*1.6f);
        return Rig.Neutral with {
            Yaw=-11*gaze,Roll=-6*gaze,Pitch=10*nod-3*wave,
            LeftEye=blink,RightEye=wink+blink,
            Right=new(.10f*wave,12+77*wave,6+(159+18*sway)*wave,.14f*wave),
            Jaw=.17f*happy+.75f*sayA+.36f*sayO+.06f*sayU+.13f*sayE+.34f*tongue,
            Smile=.62f*happy+.18f*sayE+.42f*nod,
            Tongue=new(tongue,tongue*(1-2*Curve(7.33f,7.79f))*.82f,-.21f*tongue),
            Lips=new(.8f*sayO,.82f*sayU,.67f*sayE,.67f*sayE,.84f*seal)
        };
    }
}
