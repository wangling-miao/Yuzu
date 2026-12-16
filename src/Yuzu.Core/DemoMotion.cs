namespace Yuzu.Core;

// A single opt-in preview, separate from capture and inference. It can drive
// any compatible rig so artists can inspect their import with the lens off.
public static class DemoMotion
{
    public const float Duration=8;
    public static Rig At(float seconds)
    {
        if(!float.IsFinite(seconds) || seconds<=0 || seconds>=Duration) return Rig.Neutral;
        float Curve(float from,float to)
        {
            var x=Math.Clamp((seconds-from)/(to-from),0,1);
            return x*x*(3-2*x);
        }
        float Pulse(float start,float stop,float ease) => Curve(start,start+ease)*(1-Curve(stop-ease,stop));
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
        float sway=MathF.Sin((seconds-.9f)*MathF.Tau*1.6f);
        return Rig.Neutral with {
            Yaw=-11*gaze,Roll=-6*gaze,Pitch=10*nod-3*wave,
            LeftEye=blink,RightEye=wink+blink,
            Right=new(.10f*wave,12+77*wave,6+(159+18*sway)*wave,.14f*wave),
            Jaw=.17f*happy+.75f*sayA+.36f*sayO+.06f*sayU+.13f*sayE,
            Smile=.62f*happy+.18f*sayE+.42f*nod,
            Lips=new(.8f*sayO,.82f*sayU,.67f*sayE,.67f*sayE,.84f*seal)
        };
    }
}
