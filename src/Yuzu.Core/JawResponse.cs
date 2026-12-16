namespace Yuzu.Core;

// All distances in the saved calibration are ratios, never camera pixels.
public readonly record struct MouthRest(float RawJaw,float SideGap,float GapNoise,float JawNoise,bool Measured,
                                         float Band=0,float BandNoise=0,float BandQuality=0)
{
    public bool Valid=>RawJaw is >=0 and <=1 && SideGap is >=0 and <=1 &&
        GapNoise is >=0 and <=1 && JawNoise is >=0 and <=1 &&
        Band is >=0 and <=1 && BandNoise is >=0 and <=1 && BandQuality is >=0 and <=1;
    internal static MouthRest From(Observation f)=>f.Metrics.EyeSpanPixels>=8?
        new(f.Metrics.RawJaw,(f.Metrics.LeftGap+f.Metrics.RightGap)*.5f,0,0,true,f.Metrics.InnerBand,0,f.Metrics.BandQuality):default;
}

public enum MouthSensitivity { Standard, Responsive, Steady }

internal sealed class JawResponse
{
    long stamp=-1;
    bool pending,active;
    float requested;

    internal readonly record struct Reading(float Weight,bool Enter,bool Stay,bool Clear);
    static float U(float x)=>Math.Clamp(x,0,1);
    internal static Reading Read(Observation f,Neutral zero,LipPose lips,MouthSensitivity sensitivity)
    {
        if(!f.Seen) return default;
        var m=f.Lips;
        var n=zero.Lips;
        var diag=f.Metrics;
        var rest=zero.Mouth;
        bool measured=m.Width>.12f && n.Width>.12f;
        bool multiple=measured && diag.EyeSpanPixels>=8;
        float delta=measured?m.Gap-n.Gap:0;
        float side=multiple?(diag.LeftGap+diag.RightGap)*.5f-(rest.Measured?rest.SideGap:n.Gap):delta;
        float raw=multiple?diag.RawJaw-(rest.Measured?rest.RawJaw:zero.Jaw):f.Jaw-zero.Jaw;
        if(!float.IsFinite(delta+side+raw+f.Jaw)) return default;
        float factor=sensitivity switch {MouthSensitivity.Responsive=>1.25f,MouthSensitivity.Steady=>.77f,_=>1};
        float angle=Math.Max(Math.Abs(f.Pitch-zero.Pitch),Math.Abs(f.Yaw-zero.Yaw));
        float turn=U((angle-13)/24);
        float size=multiple?Math.Clamp(.34f/diag.EyeSpanPixels,.0028f,.012f):.005f;
        float apertureGate=(Math.Max(size,Math.Min(.025f,rest.GapNoise*2.85f+.0012f))+.009f*turn)/factor;
        float rawGate=(Math.Clamp(.014f+rest.JawNoise*2.9f,.014f,.073f)+.025f*turn)/factor;
        // One noisy centre landmark must not open the mouth. Give a short,
        // coherent displacement of all three inner-lip samples a fast path.
        float aperture=multiple?Math.Max(0,Math.Min(delta,.48f*delta+.72f*side)):Math.Max(0,delta);
        float evidence=Math.Max(aperture/apertureGate,raw/rawGate);
        float reveal=U((aperture-apertureGate*.62f)/.246f);
        float blend=U((raw-rawGate*.67f)/Math.Max(.32f,.70f-zero.Jaw*.5f));
        if(measured && delta<apertureGate*.6f) blend*=.5f+.5f*U((raw-.04f)/.16f);
        // A moving reflection can perturb the whole face mesh even when
        // the mouth pixels stay unchanged. Require a second exposure in
        // that case. A luminance change alone can never open the mouth.
        bool local=multiple && rest.BandQuality>=.53f && diag.BandQuality>=.53f &&
            Math.Abs(m.Width-n.Width)<.15f*n.Width && turn<.66f;
        float bandDelta=diag.InnerBand-rest.Band;
        float bandGate=Math.Max(.011f,rest.BandNoise*3+.004f);
        bool corroborated=local && bandDelta>bandGate && Math.Min(delta,side)>.00165f &&
            aperture>rest.GapNoise*2.45f && lips.Close<.34f;
        bool uncertain=local && Math.Abs(bandDelta)<bandGate && raw<rawGate &&
            aperture<.014f && apertureGate<.011f;
        if(uncertain) evidence*=.58f;
        if(corroborated)
        {
            evidence=Math.Max(evidence,1.05f);
            reveal=Math.Max(reveal,Math.Clamp((bandDelta-bandGate*.54f)*.96f,0,.043f));
        }
        float small=Math.Max(reveal,blend);
        float soft=small+.184f*factor*(1-MathF.Exp(-small/.032f))*MathF.Exp(-4.25f*small);
        // Preserve the large-motion response and independent round/wide/close
        // channels. Sensitivity changes only the small-motion shoulder.
        float old=U((f.Jaw-zero.Jaw-.032f)/Math.Max(.13f,.70f-zero.Jaw*.5f));
        if(measured) old=.45f*old+.55f*U((delta-.009f)/.26f);
        float mix=U((Math.Max(old,small)-.103f)/.31f);
        float value=float.Lerp(Math.Max(old,soft),old,mix*mix*(3-2*mix));
        float allowed=(1-lips.Close)*(1-.24f*lips.Pucker);
        float strength=U(value)*allowed;
        // Weak signals require consecutive exposures. A strong lip press
        // closes the mouth even when the preceding jaw score lingers.
        bool clear=corroborated || !uncertain && evidence>=1.85f && (!multiple || raw>=rawGate*1.85f ||
            side>=.65f*apertureGate && delta>=1.7f*apertureGate);
        bool enter=evidence>=1 && lips.Close<.70f;
        return new(strength,enter,evidence>=.64f && lips.Close<.78f,clear);
    }

    // The lower lip can be hidden by a tongue. The fitted lip ring may
    // then follow the tip. Give a change in aperture less leverage until
    // confirmed by movement of the jaw score or of the lower face. The
    // tongue channel never supplies an opening, only measurement quality.
    bool clearReference;
    float priorJaw,priorDrop,priorWeight;
    float ReliableOpening(Observation f,Neutral zero,LipPose lips,float weight)
    {
        float raw=f.Metrics.RawJaw;
        float drop=f.Geometry.Chin.Visible && f.Nose.Visible && f.Geometry.FaceWidth>=30?
            f.Geometry.Chin.Distance(f.Nose)/f.Geometry.FaceWidth:0;
        if(!(raw is >=0 and <=1 && f.Metrics.EyeSpanPixels>=8 && drop is >=.15f and <1))
        {
            clearReference=false;
            return weight;
        }
        var evidence=TongueTracker.Decode(f.Tongue,.79f);
        if(evidence.Out<.05f)
        {
            clearReference=true;
            priorJaw=raw;
            priorDrop=drop;
            priorWeight=weight;
            return weight;
        }
        if(lips.Close>.35f || weight<=0) return weight;
        float anchor=clearReference?priorWeight:0;
        float jaw=raw-(clearReference?priorJaw:zero.Mouth.RawJaw);
        float chin=drop-(clearReference?priorDrop:zero.ChinDrop);
        float direction=Math.Sign(weight-anchor);
        float support=Math.Max(0,direction*jaw-.022f)*1.9f+
                      Math.Max(0,direction*chin-.014f)*4.1f;
        // A tongue may already be out on acquisition. Do not reuse a stale
        // pre-loss pose or assume the user's current jaw is closed.
        float response=clearReference?.13f:.54f;
        float movement=Math.Abs(weight-anchor);
        float ceiling=(clearReference?.018f:0)+response*movement+support;
        float reliable=anchor+direction*Math.Min(ceiling,movement);
        float obscured=U((f.Tongue.Score-.79f)/.14f)*U(evidence.Out/.27f);
        return U(float.Lerp(weight,reliable,obscured));
    }

    internal float Step(float previous,float dt,Sample? face,Neutral zero,LipPose lips,
                        MouthSensitivity sensitivity,bool changed)
    {
        if(face==null || !face.Data.Seen || changed || face.Time<stamp)
        {
            pending=active=clearReference=false;
            requested=0;
            if(changed) { stamp=-1; return 0; }
        }
        else if(face.Time!=stamp)
        {
            if(face.Time-stamp>260) pending=active=clearReference=false;
            stamp=face.Time;
            var x=Read(face.Data,zero,lips,sensitivity);
            active=(active && x.Stay) || (x.Enter && (pending || x.Clear));
            pending=x.Enter;
            requested=ReliableOpening(face.Data,zero,lips,active?x.Weight:0);
        }
        float distance=requested-previous;
        float tau=face==null?58:distance>0?
            float.Lerp(20,44,U((distance-.19f)/.38f)):lips.Close>.3f?36:47;
        float result=previous+distance*(1-MathF.Exp(-dt/tau));
        return result<.001f?0:result;
    }
}
