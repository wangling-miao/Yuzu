#pragma once
#include "yuzu.h"
#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>

namespace yz {
constexpr float degrees=57.2957795131f;
constexpr int yolo_side=640, yolo_count=8400, box_count=896;
inline float sigmoid(float x) { return 1.f/(1.f+std::exp(-std::clamp(x,-80.f,80.f))); }
inline float unit(float x) { return std::isfinite(x) ? std::clamp(x,0.f,1.f) : 0.f; }

struct Frame { const uint8_t* data; int w,h,stride; };
struct V3 {
    float x,y,z;
    V3 operator-(V3 b) const { return {x-b.x,y-b.y,z-b.z}; }
    V3 operator+(V3 b) const { return {x+b.x,y+b.y,z+b.z}; }
    V3 operator*(float s) const { return {x*s,y*s,z*s}; }
    V3 cross(V3 b) const { return {y*b.z-z*b.y,z*b.x-x*b.z,x*b.y-y*b.x}; }
};
struct Square {
    float cx,cy,side,cosine=1,sine=0;
    V3 pixel(float u,float v,float z=0) const {
        const float x=u-.5f,y=v-.5f;
        return {cx+side*(x*cosine-y*sine),cy+side*(x*sine+y*cosine),z*side};
    }
    static Square fit(const Frame& f) { return {f.w*.5f,f.h*.5f,float(std::max(f.w,f.h))}; }
};

// Bilinear BGRA -> RGB. TFLite accepts NHWC, YOLO expects NCHW.
// The transform preserves the camera aspect ratio and accounts for pixel centres.
template<int N,bool planar>
inline void sample(const Frame& f,const Square& box,float* dst,float pad,float scale,float bias) {
    for (int y=0;y<N;++y) {
        for (int x=0;x<N;++x) {
            auto p=box.pixel((x+.5f)/N,(y+.5f)/N);
            float rgb[3]={pad,pad,pad};
            if (p.x>=0 && p.y>=0 && p.x<f.w && p.y<f.h) {
                float fx=std::max(0.f,p.x-.5f),fy=std::max(0.f,p.y-.5f);
                int ix=int(fx),iy=int(fy);
                float dx=fx-ix,dy=fy-iy;
                const auto* a=f.data+size_t(iy)*f.stride+ix*4;
                const auto* b=(iy+1<f.h)?a+f.stride:a;
                const int step=(ix+1<f.w)?4:0;
                for (int c=0;c<3;++c) {
                    int i=2-c;
                    float top=a[i]+dx*(a[i+step]-a[i]);
                    float bottom=b[i]+dx*(b[i+step]-b[i]);
                    rgb[c]=top+dy*(bottom-top);
                }
            }
            for (int c=0;c<3;++c) dst[planar?(c*N+y)*N+x:(y*N+x)*3+c]=rgb[c]*scale+bias;
        }
    }
}

inline yz_point point(V3 p,float score,const Frame& f) {
    if (!(p.x>=0 && p.x<f.w && p.y>=0 && p.y<f.h)) return {};
    return {p.x,p.y,unit(score)};
}

// BlazeFace short range: fixed anchors, stride 8 x 2 then stride 16 x 6.
// Merge overlapping votes around the highest scoring face for less crop jitter.
inline Square face_box(const float* boxes,const float* logits,const Square& image) {
    int best=0;
    for (int i=1;i<box_count;++i) if (logits[i]>logits[best]) best=i;
    if (!(sigmoid(logits[best])>=.62f)) return {};
    auto decode=[&](int i) {
        const int grid=i<512?16:8, cell=i<512?i/2:(i-512)/6;
        const auto* p=boxes+i*16;
        return V3{(cell%grid+.5f)/grid+p[0]/128,(cell/grid+.5f)/grid+p[1]/128,
                  std::max(p[2],p[3])/128};
    };
    V3 winner=decode(best),total{};
    float weight=0,eye_x=0,eye_y=0;
    if (!(winner.z>.035f && winner.z<1.4f)) return {};
    for (int i=0;i<box_count;++i) {
        if (!(logits[i]>=0)) continue;
        V3 b=decode(i);
        if (!(b.z>.035f && b.z<1.4f)) continue;
        float half=(winner.z+b.z)*.5f;
        auto overlap=[&](float d){return std::clamp(half-std::abs(d),0.f,std::min(winner.z,b.z));};
        float inter=overlap(winner.x-b.x)*overlap(winner.y-b.y);
        if (inter<.32f*(winner.z*winner.z+b.z*b.z-inter)) continue;
        float w=sigmoid(logits[i]);
        const auto* p=boxes+i*16;
        total=total+b*w; weight+=w;
        eye_x+=w*(p[6]-p[4]); eye_y+=w*(p[7]-p[5]);
    }
    if (weight<=0) return {};
    V3 c=total*(1/weight);
    auto centre=image.pixel(c.x,c.y);
    float a=std::atan2(eye_y,eye_x);
    return {centre.x,centre.y,1.5f*c.z*image.side,std::cos(a),std::sin(a)};
}

// Mesh +Z points away from the observer. Wide baselines avoid motion from lips.
// Neutral pitch bias is removed by user calibration.
inline bool head(const std::array<V3,478>& p,yz_result& o) {
    V3 right=(p[263]-p[33])+(p[454]-p[234])*.5f;
    V3 down=p[152]-p[10];
    V3 front=down.cross(right);
    float xy=std::hypot(front.x,front.z);
    if (!(xy>1 && std::hypot(right.x,right.y)>6)) return false;
    o.yaw=std::atan2(front.x,-front.z)*degrees;
    o.pitch=std::atan2(front.y,xy)*degrees;
    o.roll=std::atan2(right.y,right.x)*degrees;
    // Keep well-conditioned side views. Saturation is a display decision.
    // A reversed normal, upside-down mesh or near-vertical normal cannot
    // distinguish a real turn from the discontinuity at +/-180 degrees.
    return std::abs(o.yaw)<105 && std::abs(o.pitch)<84 && std::abs(o.roll)<115;
}
inline void expression(const float* b,yz_result& o) {
    o.blink_left=unit(b[9]); o.blink_right=unit(b[10]);
    o.jaw=unit(b[25]); o.smile=unit((b[44]+b[45])*.5f);
}

// The 52 MediaPipe blendshape labels have fixed, anatomical L/R semantics.
// Width and opening stay comparable when the face moves closer to the lens.
inline yz_lips lip_signals(const float* b,const std::array<V3,478>& mesh) {
    auto distance=[&](int i,int j) {
        auto d=mesh[i]-mesh[j];
        return std::hypot(d.x,d.y,d.z);
    };
    float span=distance(33,263);
    yz_lips out{unit(b[32]),unit(b[38]),unit(b[46]),unit(b[47]),unit(b[27]),
                unit(.5f*(b[36]+b[37])),0,0};
    if (span>=8) {
        out.width=unit(distance(61,291)/span);
        out.gap=unit(distance(13,14)/span);
    }
    return out;
}

// YOLO11n/s/m-Pose [1,56,8400]. Decoded coordinates, no embedded NMS.
// One subject only. Prefer high confidence shoulders close to the centre.
inline void pose(const float* out,const Frame& frame,yz_result& o) {
    auto value=[out](int i,int k){return out[k*yolo_count+i];};
    const auto box=Square::fit(frame);
    auto read=[&](int i,int k){
        int c=5+k*3;
        return point(box.pixel(value(i,c)/yolo_side,value(i,c+1)/yolo_side),value(i,c+2),frame);
    };
    int best=-1;
    float best_score=0;
    for (int i=0;i<yolo_count;++i) {
        float score=unit(value(i,4));
        if (score<.45f) continue;
        auto left=read(i,5),right=read(i,6);
        if (std::min(left.score,right.score)<.4f || std::hypot(left.x-right.x,left.y-right.y)<frame.w*.055f) continue;
        float deviation=std::abs((left.x+right.x)*.5f/frame.w-.5f);
        float rank=score*(1-.45f*deviation)*std::sqrt(left.score*right.score);
        if (rank>best_score) { best_score=rank; best=i; }
    }
    if (best<0) return;
    o.present=1; o.confidence=unit(value(best,4)); o.nose=read(best,0);
    o.shoulder_l=read(best,5); o.shoulder_r=read(best,6);
    o.elbow_l=read(best,7); o.elbow_r=read(best,8);
    o.wrist_l=read(best,9); o.wrist_r=read(best,10);
}

// MediaPipe Palm Detection Lite, 192 px square, 2 x 24^2 + 6 x 12^2
// fixed anchors. Pick two separated detections. No hand identity is inferred
// here. The motion extension also reports landmark 2 and pixel scale.
inline bool near_candidate(const float* boxes,const float* logits) {
    // A large, ambiguous anchor is a reason to re-detect, not an observation.
    // Do not double the cost for empty images or tiny, distant hands.
    for(int i=0;i<2016;i++) {
        if(!std::isfinite(logits[i]) || logits[i]<-1.55f) continue;
        auto b=boxes+18*i;
        float ratio=std::max(b[2],b[3])/192;
        if(ratio>=.12f && ratio<=.88f) return true;
    }
    return false;
}
inline void palms(const float* boxes,const float* logits,const Frame& frame,yz_result& o,yz_features& extra,
                  Square* rois=nullptr,float context=1) {
    auto image=Square::fit(frame);
    image.side*=context;
    V3 prior{};
    float priorSize=0;
    for(int slot=0;slot<2;slot++) {
        yz_point best{},middle{};
        V3 centre{};
        float radius=0;
        for(int i=0;i<2016;i++) {
            if(!std::isfinite(logits[i]) || logits[i]<.66f) continue;
            float score=sigmoid(logits[i]);
            if(score<=best.score) continue;
            int grid=i<1152?24:12;
            int cell=i<1152?i/2:(i-1152)/6;
            float ax=(cell%grid+.5f)/grid,ay=(cell/grid+.5f)/grid;
            const float* b=boxes+18*i;
            auto p=image.pixel(ax+b[0]/192,ay+b[1]/192);
            float size=std::max(b[2],b[3])*image.side/192;
            if(!(size>image.side*.035f && size<image.side*.48f &&
                 p.x>=0 && p.y>=0 && p.x<frame.w && p.y<frame.h)) continue;
            if(slot && std::hypot(p.x-prior.x,p.y-prior.y)<.43f*(priorSize+size)) continue;
            auto wrist=point(image.pixel(ax+b[4]/192,ay+b[5]/192),score,frame);
            if(wrist.score==0 || std::hypot(wrist.x-p.x,wrist.y-p.y)>1.2f*size) continue;
            auto m=point(image.pixel(ax+b[8]/192,ay+b[9]/192),score,frame);
            float axis=std::hypot(m.x-wrist.x,m.y-wrist.y);
            middle=(m.score>0 && axis>.16f*size && axis<1.65f*size) ? m : yz_point{};
            best=wrist; centre=p; radius=size;
        }
        if(best.score==0) break;
        (slot ? extra.second : extra.first)={middle,radius};
        if (rois && middle.score>.4f) {
            float length=std::hypot(middle.x-best.x,middle.y-best.y);
            const float c=(best.y-middle.y)/length,s=(middle.x-best.x)/length;
            // Transform the wrist -> middle MCP axis to screen up, then
            // shift half a box toward the fingers before enlarging the ROI.
            rois[slot]={centre.x+.5f*radius*s,centre.y-.5f*radius*c,2.6f*radius,c,s};
        }
        if(!slot) {
            o.wrist_l=best;
            o.confidence=best.score;
            o.present=1; prior=centre; priorSize=radius;
        } else o.wrist_r=best;
    }
}
} // namespace yz
