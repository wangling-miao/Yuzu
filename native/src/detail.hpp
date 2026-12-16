#pragma once
#include "geometry.hpp"

namespace yz {
// An unmirrored square in camera coordinates. Estimate roll from the eyes,
// not the moving lips. A tongue mesh is NOT part of the face detector.
inline Square mouth_box(const std::array<V3,478>& p,const yz_result& face,float width) {
    const auto eye=p[263]-p[33],lip=p[291]-p[61],mid=(p[291]+p[61])*.5f;
    float d=std::hypot(eye.x,eye.y);
    const float span=std::hypot(lip.x,lip.y);
    if(!(d>25 && width>55 && span>20 && span>.15f*width && span<.62f*width &&
         std::isfinite(mid.x+mid.y+d) && std::abs(face.yaw)<=42 && std::abs(face.pitch)<=42)) return {};
    return {mid.x,mid.y,2.48f*std::clamp(span,width*.29f,width*.43f),eye.x/d,eye.y/d};
}

// A corroborating cue for weak lip motion only. Integrate a dark aperture
// relative to the local bright region, with no hue test. The result never
// enters the tongue detector. Discard the temporary sample on return.
inline void inner_band(const Frame& f,const std::array<V3,478>& p,yz_diagnostics& diag) {
    auto edge=p[291]-p[61],centre=(p[13]+p[14])*.5f;
    float span=std::hypot(edge.x,edge.y);
    if(!(span>12 && diag.eye_span_pixels>=20 && std::isfinite(centre.x+centre.y+span))) return;
    float side=.72f*std::clamp(span,.42f*diag.eye_span_pixels,.82f*diag.eye_span_pixels);
    if(!(centre.x>=.70f*side && centre.x<=f.w-.70f*side &&
         centre.y>=.70f*side && centre.y<=f.h-.70f*side)) return;
    constexpr int n=28;
    std::array<float,n*n*3> pixels{};
    sample<n,false>(f,{centre.x,centre.y,side,edge.x/span,edge.y/span},pixels.data(),0,1,0);
    std::array<float,n*n> y{};
    for(int i=0;i<n*n;i++)
        y[i]=.299f*pixels[3*i]+.587f*pixels[3*i+1]+.114f*pixels[3*i+2];
    auto ranks=y;
    std::nth_element(ranks.begin(),ranks.begin()+n*n*4/5,ranks.end());
    float bright=ranks[n*n*4/5];
    if(bright<26) return;
    float sum=0,dark=bright;
    for(int row=3;row<25;row++) for(int col=7;col<21;col++) {
        float light=y[row*n+col];
        dark=std::min(dark,light);
        sum+=unit((.535f-light/bright)/.225f);
    }
    diag.inner_band=sum/(22*14);
    diag.band_quality=unit((1-dark/bright-.29f)/.31f)*unit((span-12)/9);
}

constexpr int tongue_side=64;
inline bool mouth_input(const Frame& f,const Square& roi,float* data) {
    if(!(roi.side>=42 && std::isfinite(roi.cx+roi.cy+roi.side))) return false;
    for(float v:{.14f,.86f}) for(float u:{.14f,.86f}) {
        auto p=roi.pixel(u,v);
        if(!(p.x>=0 && p.x<f.w && p.y>=0 && p.y<f.h)) return false;
    }
    sample<tongue_side,true>(f,roi,data,110,1,0);
    constexpr int plane=tongue_side*tongue_side;
    float luma=0;
    double variance=0;
    for(int c=0;c<3;c++) {
        float* ptr=data+c*plane;
        float sum=0;
        for(int i=0;i<plane;i++) sum+=ptr[i];
        float mean=sum/plane;
        luma+=mean*(c==0?.299f:c==1?.587f:.114f);
        for(int i=0;i<plane;i++) {
            ptr[i]-=mean;
            variance+=ptr[i]*ptr[i];
        }
    }
    variance/=(3*plane);
    // In a dim patch, distinguish coherent low-frequency structure from
    // shot noise before normalizing it. The 8x8 means and diagonal high-pass
    // are temporary quality measurements, never a cue for tongue presence.
    if(luma<11 || luma>236 || variance<24) return false;
    if(luma<31) {
        std::array<float,64> coarse{};
        auto light=[&](int i) { return .299f*data[i]+.587f*data[plane+i]+.114f*data[plane*2+i]; };
        float residual=0;
        for(int y=0;y<tongue_side;++y) for(int x=0;x<tongue_side;++x) {
            int i=y*tongue_side+x;
            float value=light(i);
            coarse[(y/8)*8+x/8]+=value/64;
            if(x && y) {
                float noise=.5f*(value+light(i-tongue_side-1)-light(i-1)-light(i-tongue_side));
                residual+=noise*noise;
            }
        }
        float structure=0;
        for(float m:coarse) structure+=m*m;
        if(structure/64<std::max(10.f,4*residual/(63*63))) return false;
    }
    float floor=std::clamp(.63f*luma,7.f,14.f);
    const float inv=1.f/std::sqrt(float(variance)+floor*floor);
    for(int i=0;i<3*plane;i++) data[i]=std::clamp(data[i]*inv,-3.f,3.f);
    return true;
}

inline yz_tongue tongue_prediction(const float* v,const Square& roi) {
    for(int i=0;i<16;++i) if(!std::isfinite(v[i])) return {};
    float maximum=*std::max_element(v,v+8),sum=0,visible=0;
    for(int i=0;i<8;i++) {
        const float p=std::exp(v[i]-maximum);
        sum+=p;
        if(i>=2 && i<=6) visible+=p;
    }
    // Visibility is a gate, never an amplitude source. Outputs 8..10 are
    // continuous regression heads; 11..15 are auxiliary geometric estimates.
    const auto root=roi.pixel(v[11],v[12]),tip=roi.pixel(v[13],v[14]);
    if(!(v[11]>.14f && v[11]<.86f && v[12]>.14f && v[12]<.86f &&
        v[13]>.025f && v[13]<.975f && v[14]>.025f && v[14]<.975f &&
        v[15]>.125f && v[15]<.88f && std::hypot(v[13]-v[11],v[14]-v[12])<=1.25f*v[15])) return {};
    const float d=std::max(1.f,std::hypot(v[9],v[10]));
    return {unit(visible/sum),unit(v[8]),v[9]/d,v[10]/d,root.x,root.y,tip.x,tip.y};
}

// A visibility veto for the full face path. Use the inner lip contour
// only to reject incompatible projections. A mouth opening, no matter
// how large, can never create a tongue or supply its length or direction.
inline yz_tongue visible_projection(const std::array<V3,478>& p,yz_tongue t) {
    if(!(t.score>0)) return {};
    const auto line=p[291]-p[61];
    const float span=std::hypot(line.x,line.y);
    if(!(span>20)) return {};
    const float dx=line.x/span, dy=line.y/span;
    const auto normal=[&](V3 v) { return v.y*dx-v.x*dy; };
    const float centre=std::abs(normal(p[14]-p[13]));
    const float left=std::abs(normal(p[317]-p[312]));
    const float right=std::abs(normal(p[87]-p[82]));
    if(!std::isfinite(centre+left+right)) return {};
    // A visible blade can push just one side apart. All three sites must
    // agree on a seal. An occluded lip can collapse to a line in
    // projection even when the landmarks are still separated in depth.
    // Suppress only when these two tests agree that the gap is small.
    const auto distance=[](V3 d) { return std::hypot(d.x,d.y,d.z); };
    const float gap=std::max({distance(p[14]-p[13]),distance(p[317]-p[312]),distance(p[87]-p[82])});
    const float opening=std::max({centre,left,right});
    const float length=std::hypot(t.tip_x-t.root_x,t.tip_y-t.root_y);
    if(!std::isfinite(gap+length)) return {};
    if(opening<.035f*span && gap<.055f*span) {
        // A clearly protruding blade may overlap the lower lip in the
        // face mesh. Reject an apparent seal, but in the near-closed
        // transition retain a resolved tip with a stricter visual test.
        // Divide odds by a factor from 1 to 3. This cannot create or
        // strengthen a prediction, or supply its amplitude or direction.
        if(opening<.01f*span || length<.14f*span || t.extension<.38f) return {};
        const float penalty=1.f+2.f*unit((.035f-opening/span)/.025f);
        t.score=t.score/(t.score+penalty*(1.f-t.score));
    }
    // With a clear aperture, a prediction deep inside the oral cavity may
    // be tongue behind the teeth during speech. Require only a small,
    // conservative central region. Keep a tip at either lip or corner.
    // A blade spanning much of the mouth can cross the centre while
    // moving from one edge to the other. Never erase that trajectory.
    if(length<.12f*span && centre>.30f*span && std::min(left,right)>.12f*span) {
        const auto delta=V3{t.tip_x,t.tip_y,0}-(p[13]+p[14])*.5f;
        const float u=(delta.x*dx+delta.y*dy)/(.23f*span);
        const float v=normal(delta)/(.26f*centre);
        if(u*u+v*v<1.f) return {};
    }
    return t;
}

inline void mirror_input(float* data) {
    for(int i=0;i<3*tongue_side;++i) {
        float* row=data+i*tongue_side;
        std::reverse(row,row+tongue_side);
    }
}

// Test-time reflection of a single exposure. Undo it in crop coordinates
// before applying roll. Low agreement can suppress, never create, visibility.
inline yz_tongue reflect_prediction(const float* v,const Square& roi) {
    std::array<float,16> m{};
    std::copy_n(v,m.size(),m.data());
    m[9]=-m[9];
    m[11]=1-m[11];
    m[13]=1-m[13];
    return tongue_prediction(m.data(),roi);
}

inline yz_tongue consistent(const yz_tongue& a,const yz_tongue& b) {
    if(std::min(a.score,b.score)<.55f) return {};
    float confidence=std::sqrt(a.score*b.score);
    return {confidence,.5f*(a.extension+b.extension),
            .5f*(a.horizontal+b.horizontal),.5f*(a.vertical+b.vertical),
            .5f*(a.root_x+b.root_x),.5f*(a.root_y+b.root_y),
            .5f*(a.tip_x+b.tip_x),.5f*(a.tip_y+b.tip_y)};
}

// Full model image XY are in the rotated 224px crop, z is relative to wrist.
// World XYZ are metric estimates in crop axes. Undo only the in-plane
// rotation for them, without translating or scaling by image size.
inline yz_hand hand_prediction(const float* im,const float* world,float score,float handedness,
                               const Square& box,const Frame& frame) {
    if(!(score>=.52f && score<=1 && handedness>=0 && handedness<=1 && box.side>0)) return {};
    yz_hand h{};
    h.score=score;
    // For the pinned float16/1 raw tensor and unflipped camera pixels a
    // high score is anatomical right. Paired palm/back and horizontal-flip
    // checks guard this convention independently of preview mirroring.
    h.subject_left=1.f-handedness;
    int inside=0;
    for(int i=0;i<21;i++) {
        float x=im[i*3],y=im[i*3+1],z=im[i*3+2];
        float a=world[i*3],b=world[i*3+1],c=world[i*3+2];
        if(!(std::isfinite(x+y+z+a+b+c) && x>-32 && x<256 && y>-32 && y<256 &&
            std::abs(z)<250 && std::abs(a)+std::abs(b)+std::abs(c)<.6f)) return {};
        auto p=box.pixel(x/224,y/224,z/224);
        h.image[i]={p.x,p.y,p.z};
        h.world[i]={a*box.cosine-b*box.sine,a*box.sine+b*box.cosine,c};
        if(p.x>=0 && p.x<frame.w && p.y>=0 && p.y<frame.h) ++inside;
    }
    auto distance=[&](int i,int j) {
        auto u=h.world[i],v=h.world[j];
        return std::hypot(u.x-v.x,u.y-v.y,u.z-v.z);
    };
    const float wide=distance(5,17),longitudinal=distance(0,9);
    if(inside<17 || wide<.014f || wide>.145f || longitudinal<.025f || longitudinal>.18f) return {};
    for(int i=1;i<21;i++) {
        float length=distance(i,(i%4==1)?0:i-1);
        if(length<.002f || length>.18f) return {};
    }
    return h;
}

inline bool corroborate(const yz_point& wrist,const yz_palm_shape& shape,const yz_hand& hand,float side) {
    if(!(hand.score>=.86f && wrist.score>=.67f && shape.middle.score>0 &&
         shape.size>=side*.105f && shape.size<=side*.62f)) return false;
    // Independent keypoints must agree in the original, unpadded coordinates.
    auto close=[&](yz_point p,yz_xyz q) {
        return std::hypot(p.x-q.x,p.y-q.y)<=.44f*shape.size;
    };
    return close(wrist,hand.image[0]) && close(shape.middle,hand.image[9]);
}
} // namespace yz
