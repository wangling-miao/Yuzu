#include "detail.hpp"
#include "amd.hpp"
#include "landmarks.hpp"
#include <iostream>
#include <string>
#include <vector>
#include <stdexcept>
#include <limits>
using namespace yz;
#define REQUIRE(x) do { if (!(x)) throw std::runtime_error("failed: " #x); } while(false)
static bool near(float a, float b) { return std::abs(a-b)<.01f; }
static void placement_contract() {
    REQUIRE(amd_device(amd_ep,true,0x1022) && amd_device(amd_ep,true,0x1002));
    REQUIRE(!amd_device(amd_ep,false,0x1002) && !amd_device(amd_ep,true,0x8086));
    REQUIRE(!amd_device("DmlExecutionProvider",true,0x1022));
    REQUIRE(require_exclusive_amd({{amd_ep,23},{amd_ep,7}})==30);
    auto reject=[](std::vector<Partition> graph) {
        try { require_exclusive_amd(graph); } catch(const std::exception&) { return true; }
        return false;
    };
    REQUIRE(reject({}) && reject({{amd_ep,0}}));
    REQUIRE(reject({{amd_ep,23},{"CPUExecutionProvider",1}}) && reject({{"DmlExecutionProvider",32}}));
    char msg[256]{};
    yz_amd* provider=nullptr;
    yz_engine* engine=nullptr;
    REQUIRE(yz_amd_open(1,nullptr,".",&provider,msg,sizeof(msg))!=0 && !provider);
    REQUIRE(yz_amd_create(1,provider,YUZU_POSE,".",&engine,msg,sizeof(msg))!=0 && !engine);
    yz_amd_close(nullptr);
}
static void detail_contract() {
    REQUIRE(yz_live_bytes()==1288 && sizeof(yz_live_sample)==1288);
    REQUIRE(offsetof(yz_live_sample,diagnostics)==1256 && sizeof(yz_diagnostics)==32);
    REQUIRE(offsetof(yz_live_sample,tongue)==200 && offsetof(yz_live_sample,second)==744);
    yz_live_sample sample{};
    sample.first.score=.8f;
    char msg[128]{};
    REQUIRE(yz_run_live(nullptr,nullptr,nullptr,0,2,2,8,&sample,200,msg,sizeof(msg))!=0);
    REQUIRE(near(sample.first.score,.8f));
    REQUIRE(yz_run_live(nullptr,nullptr,nullptr,0,2,2,8,&sample,sizeof(sample),msg,sizeof(msg))!=0);
    REQUIRE(sample.first.score==0 && sample.tongue.score==0);
    std::array<V3,478> p{};
    p[33]={100,100,0}; p[263]={200,100,0}; p[61]={127,187,0}; p[291]={173,187,0};
    yz_result f{};
    auto crop=mouth_box(p,f,152);
    REQUIRE(near(crop.cx,150) && near(crop.cy,187) && near(crop.cosine,1));
    f.yaw=60;
    REQUIRE(mouth_box(p,f,152).side==0);
    float v[16]={-4,-4,-4,-4,5,-4,-4,-4,.35f,.50f,.32f,.5f,.5f,.68f,.39f,.37f};
    auto a=tongue_prediction(v,crop);
    REQUIRE(a.score>.99f && near(a.extension,.35f) && near(a.horizontal,.5f) && near(a.vertical,.32f));
    REQUIRE(a.tip_x>a.root_x && a.tip_y<a.root_y);
    auto reversed=reflect_prediction(v,crop);
    REQUIRE(near(reversed.horizontal,-a.horizontal) && near(reversed.vertical,a.vertical));
    REQUIRE(near(reversed.tip_x+ a.tip_x,crop.cx*2) && near(reversed.tip_y,a.tip_y));
    Square rotated{30,90,80,0,1};
    auto side=reflect_prediction(v,rotated);
    REQUIRE(side.tip_x>side.root_x && side.tip_y<side.root_y);
    auto both=consistent(a,reversed);
    REQUIRE(near(both.horizontal,0) && near(both.score,a.score) && near(both.extension,a.extension));
    REQUIRE(!consistent(a,{}).score);
    // Controlled examples keep exactly the same tongue estimate while
    // varying lip geometry. Test closure, a lateral bite, open speech,
    // a tip crossing the edge, and the same coordinates after rotation.
    for(float angle:{0.f,.74f,-.65f}) {
        const float x=std::cos(angle),y=std::sin(angle);
        auto pt=[=](float u,float v)->V3 { return {150+x*u-y*v,187+y*u+x*v,0}; };
        auto proposal=[&](float u,float v)->yz_tongue {
            auto q=pt(u,v);
            return {.99f,.71f,.43f,-.53f,150,187,q.x,q.y};
        };
        p[61]=pt(-30,0); p[291]=pt(30,0);
        p[13]=p[14]=pt(0,0);
        p[312]=p[317]=pt(12,0);
        p[82]=p[87]=pt(-12,0);
        REQUIRE(!visible_projection(p,proposal(2,20)).score);
        p[317]=pt(12,.45f);
        REQUIRE(!visible_projection(p,proposal(2,20)).score);
        p[317]=pt(12,.9f);
        REQUIRE(!visible_projection(p,proposal(1,1)).score);
        auto weak=proposal(2,20); weak.score=.94f;
        auto strong=proposal(2,20);
        auto partial=visible_projection(p,strong);
        REQUIRE(partial.score<strong.score && partial.score>.94f);
        REQUIRE(near(partial.extension,strong.extension) && near(partial.vertical,strong.vertical));
        REQUIRE(visible_projection(p,weak).score<.94f);
        weak.extension=.17f;
        REQUIRE(!visible_projection(p,weak).score);
        p[317]=pt(12,1.8f);
        REQUIRE(visible_projection(p,strong).score>partial.score);
        p[317]=pt(12,0);
        p[317].z=5;
        REQUIRE(near(visible_projection(p,proposal(18,5)).score,.99f));
        p[317]=pt(12,6);
        REQUIRE(near(visible_projection(p,proposal(18,5)).extension,.71f));
        p[13]=pt(0,-13); p[14]=pt(0,13);
        p[312]=pt(12,-10); p[317]=pt(12,10);
        p[82]=pt(-12,-10); p[87]=pt(-12,10);
        REQUIRE(!visible_projection(p,proposal(2,2)).score);
        auto crossing=proposal(2,2);
        crossing.root_x=p[82].x; crossing.root_y=p[82].y;
        REQUIRE(near(visible_projection(p,crossing).score,.99f));
        REQUIRE(!visible_projection(p,{}).score);
        auto q=visible_projection(p,proposal(0,-12));
        REQUIRE(near(q.score,.99f) && near(q.vertical,-.53f));
        REQUIRE(near(visible_projection(p,proposal(-23,0)).horizontal,.43f));
    }
    v[8]=.88f;
    auto b=tongue_prediction(v,crop);
    REQUIRE(near(b.score,a.score) && b.extension>a.extension);
    v[8]=std::numeric_limits<float>::quiet_NaN();
    REQUIRE(!tongue_prediction(v,crop).score);
    std::vector<uint8_t> data(96*96*4,100);
    Frame frame{data.data(),96,96,384};
    std::array<float,64*64*3> normalized{};
    REQUIRE(!mouth_input(frame,Square::fit(frame),normalized.data()));
    for(size_t i=0;i<data.size();i+=8) data[i+2]=230;
    REQUIRE(mouth_input(frame,Square::fit(frame),normalized.data()));
    auto copy=normalized;
    mirror_input(copy.data());
    REQUIRE(near(copy[0],normalized[63]) && near(copy[64*64],normalized[64*64+63]));
    mirror_input(copy.data());
    REQUIRE(copy==normalized);
    REQUIRE(!mouth_input(frame,Square{9,9,88},normalized.data()));
    // Same mean and similar contrast. A dim spatial structure may go to
    // the model, whereas a high-frequency pattern should not be amplified.
    for(int y=0;y<96;y++) for(int x=0;x<96;x++)
        for(int c=0;c<3;c++) data[(y*96+x)*4+c]=x<48?7:23;
    REQUIRE(mouth_input(frame,Square::fit(frame),normalized.data()));
    for(int y=0;y<96;y++) for(int x=0;x<96;x++)
        for(int c=0;c<3;c++) data[(y*96+x)*4+c]=(x/2+y/2)%2?0:30;
    REQUIRE(!mouth_input(frame,Square::fit(frame),normalized.data()));
    for(int y=0;y<96;y++) for(int x=0;x<96;x++)
        for(int c=0;c<3;c++) data[(y*96+x)*4+c]=x<48?1:16;
    REQUIRE(!mouth_input(frame,Square::fit(frame),normalized.data()));
    float im[63]{},world[63]{};
    for(int i=1;i<21;i++) {
        im[i*3]=112; im[i*3+1]=100;
        world[i*3]=float((i-1)/4)*.017f-.034f;
        world[i*3+1]=-.06f-.018f*float((i-1)%4);
    }
    im[0]=im[1]=112;
    auto hand=hand_prediction(im,world,.95f,.12f,Square{48,48,90,0,1},frame);
    REQUIRE(near(hand.score,.95f) && near(hand.subject_left,.88f));
    REQUIRE(near(hand.world[9].x,.06f) && near(hand.world[9].y,0) && hand.image[9].x>48);
    REQUIRE(hand_prediction(im,world,.1f,.12f,Square::fit(frame),frame).score==0);
    world[25]=std::numeric_limits<float>::quiet_NaN();
    REQUIRE(hand_prediction(im,world,.92f,.12f,Square::fit(frame),frame).score==0);
}
static void geometry() {
    uint8_t pixels[] = {1,2,3,255,4,5,6,255,0,0,0,0,7,8,9,255,10,11,12,255};
    Frame f{pixels,2,2,12};
    float rgb[12]{};
    sample<2,true>(f,Square::fit(f),rgb,114,1,0);
    REQUIRE(rgb[0]==3 && rgb[3]==12 && rgb[4]==2 && rgb[8]==1 && rgb[10]==7);
    sample<2,false>(f,Square::fit(f),rgb,0,1,0);
    REQUIRE(rgb[0]==3 && rgb[1]==2 && rgb[8]==7);
    Frame wide{nullptr,1280,720,5120};
    auto image=Square::fit(wide);
    REQUIRE(image.pixel(.5f,.5f).x==640 && image.pixel(.5f,0).y==-280);
    float logits[box_count]{},boxes[box_count*16]{};
    REQUIRE(face_box(boxes,logits,image).side==0);
    logits[512]=8; boxes[512*16+2]=32; boxes[512*16+6]=1;
    auto crop=face_box(boxes,logits,image);
    REQUIRE(near(crop.cx,80) && near(crop.cy,-200) && near(crop.side,480));
    REQUIRE(near(crop.cosine,1) && near(crop.sine,0));
    std::array<V3,478> mesh{};
    mesh[263]={100,0,0}; mesh[152]={0,100,0};
    yz_result r{};
    REQUIRE(head(mesh,r) && near(r.yaw,0) && near(r.roll,0) && near(r.pitch,0));
    mesh[263]={100,0,100}; REQUIRE(head(mesh,r) && near(r.yaw,45));
    mesh[263]={100,0,0}; mesh[152]={0,100,100}; REQUIRE(head(mesh,r) && near(r.pitch,45));
    mesh[263]={100,100,0}; mesh[152]={-100,100,0}; REQUIRE(head(mesh,r) && near(r.roll,45));
    mesh[263]={10,0,100}; REQUIRE(head(mesh,r) && r.yaw>84 && r.yaw<90);
    mesh[263]={4,100,0}; REQUIRE(head(mesh,r) && r.roll>85 && r.roll<90);
    mesh[263]={-100,0,0}; REQUIRE(!head(mesh,r));
    mesh[263]={0,0,100}; REQUIRE(!head(mesh,r));
    mesh[263]={std::numeric_limits<float>::quiet_NaN(),0,0}; REQUIRE(!head(mesh,r));
    float b[52]{};
    b[9]=.9f; b[10]=.12f; b[25]=.67f; b[44]=.5f; b[45]=.7f;
    expression(b,r);
    REQUIRE(near(r.blink_left,.9f) && near(r.blink_right,.12f) && near(r.jaw,.67f) && near(r.smile,.6f));
    b[27]=.33f; b[32]=.44f; b[38]=.55f; b[46]=.66f; b[47]=.77f; b[36]=.5f; b[37]=.7f;
    mesh[263]={100,0,0}; mesh[291]={50,0,0}; mesh[14]={0,24,0};
    auto lips=lip_signals(b,mesh);
    REQUIRE(near(lips.close,.33f) && near(lips.funnel,.44f) && near(lips.pucker,.55f));
    REQUIRE(near(lips.stretch_left,.66f) && near(lips.stretch_right,.77f) && near(lips.press,.6f));
    REQUIRE(near(lips.width,.5f) && near(lips.gap,.24f));
    REQUIRE(blend_input[0]==0 && blend_input.back()==477);
    std::vector<float> y(56*yolo_count);
    auto kp=[&](int k,float x,float v,float score) {
        y[(5+3*k)*yolo_count]=x; y[(6+3*k)*yolo_count]=v; y[(7+3*k)*yolo_count]=score;
    };
    y[4*yolo_count]=.87f;
    kp(5,400,320,.95f); kp(6,240,320,.8f); kp(7,410,400,.89f); kp(9,430,200,.77f);
    kp(10,20,50,.8f); // letterbox padding
    r={}; pose(y.data(),wide,r);
    REQUIRE(r.present==1 && near(r.shoulder_l.x,800) && near(r.shoulder_r.y,360));
    REQUIRE(near(r.wrist_l.y,120) && r.wrist_r.score==0 && near(r.elbow_l.x,820));
    kp(5,400,320,.1f); r={}; pose(y.data(),wide,r); REQUIRE(!r.present);
    std::vector<float> coords(2016*18),presence(2016);
    auto palm=[&](int i,float x,float w,float logit) {
        float* entry=coords.data()+18*i;
        float u=(i/2+.5f)*8;
        entry[0]=x-u; entry[1]=96-4;
        entry[2]=entry[3]=w;
        entry[4]=entry[8]=entry[0]+1;
        entry[5]=96-4+w*.40f;
        entry[9]=96-4-w*.40f;
        presence[i]=logit;
    };
    palm(0,82,27,3); palm(1,81,25,2.8f); palm(2,110,26,2);
    yz_features extra{};
    r={}; palms(coords.data(),presence.data(),wide,r,extra);
    REQUIRE(r.present && near(r.wrist_l.x,83.f*1280/192) && near(r.wrist_r.x,111.f*1280/192));
    REQUIRE(near(extra.first.middle.y,288) && near(extra.first.size,180));
    REQUIRE(near(extra.second.middle.x,r.wrist_r.x) && extra.second.middle.y<r.wrist_r.y);
    REQUIRE(near_candidate(coords.data(),presence.data()));
    std::fill(presence.begin(),presence.end(),-3.f);
    REQUIRE(!near_candidate(coords.data(),presence.data()));
    palm(0,82,10,-1);
    REQUIRE(!near_candidate(coords.data(),presence.data()));
    palm(0,82,27,-1);
    REQUIRE(near_candidate(coords.data(),presence.data()));
    r={}; extra={};
    Square crops[2]{};
    palms(coords.data(),presence.data(),wide,r,extra,crops,1.66f);
    REQUIRE(!r.present); // a weak cue on its own cannot raise a hand
    palm(0,82,27,2);
    palms(coords.data(),presence.data(),wide,r,extra,crops,1.66f);
    REQUIRE(r.present && near(r.wrist_l.x,640+(83-96)*1280*1.66f/192) && near(extra.first.size,180*1.66f));
    REQUIRE(near(crops[0].side,180*1.66f*2.6f));
    yz_hand support{};
    support.image[0]={r.wrist_l.x,r.wrist_l.y,0};
    support.image[9]={extra.first.middle.x,extra.first.middle.y,0};
    REQUIRE(!corroborate(r.wrist_l,extra.first,support,1280));
    support.score=.96f;
    REQUIRE(corroborate(r.wrist_l,extra.first,support,1280));
    support.image[9].x+=extra.first.size;
    REQUIRE(!corroborate(r.wrist_l,extra.first,support,1280));
    REQUIRE(unit(std::numeric_limits<float>::quiet_NaN())==0);
}
int main(int argc,char** argv) {
    try {
        placement_contract();
        REQUIRE(yz_abi()==1 && sizeof(yz_result)==120);
        char msg[4096]{};
        yz_engine* handle=nullptr;
        REQUIRE(yz_create(2,YUZU_FACE,"CPU",".",&handle,msg,sizeof(msg))!=0 && !handle);
        REQUIRE(yz_create(1,0,"CPU",".",&handle,msg,sizeof(msg))!=0);
        REQUIRE(yz_create(1,1,"AUTO",".",&handle,msg,sizeof(msg))!=0);
        yz_result r{};
        REQUIRE(yz_run(nullptr,nullptr,0,2,2,8,&r,119,msg,sizeof(msg))!=0);
        REQUIRE(yz_sample_bytes()==sizeof(yz_sample) && sizeof(yz_sample)==152);
        yz_sample sample_result{};
        sample_result.lips.width=1;
        REQUIRE(yz_run_with_lips(nullptr,nullptr,0,2,2,8,&sample_result,120,msg,sizeof(msg))!=0);
        REQUIRE(sample_result.lips.width==1); // no overwrite of a short output buffer
        yz_motion_sample m{};
        REQUIRE(yz_motion_bytes()==200 && sizeof(m)==200 && offsetof(yz_motion_sample,geometry)==152);
        m.geometry.face_width=99;
        REQUIRE(yz_run_motion(nullptr,nullptr,0,2,2,8,&m,152,msg,sizeof(msg))!=0);
        REQUIRE(m.geometry.face_width==99);
        yz_destroy(nullptr);
        geometry();
        detail_contract();
        std::cout<<"PASS ABI, geometry, anchors, expressions and keypoints\n";
        if (argc<2) return 0;
        std::string path=argv[1];
        REQUIRE(!yz_probe(msg,sizeof(msg)));
        std::cout<<msg<<'\n';
        bool has_npu=std::string(msg).find("\nNPU")!=std::string::npos;
        REQUIRE(yz_create(1,1,"CPU","missing-directory",&handle,msg,sizeof(msg))!=0 && !handle);
        if (!has_npu) {
            REQUIRE(yz_create(1,1,"NPU",path.c_str(),&handle,msg,sizeof(msg))!=0 && !handle && *msg);
            std::cout<<"PASS missing NPU rejected without fallback\n";
        }
        for (int type:{YUZU_FACE,YUZU_POSE,YUZU_PALM}) {
            auto file=(type==YUZU_FACE)?path:path+(type==YUZU_POSE?"/yolo11n-pose.onnx":"/palm_detection_lite.tflite");
            if (yz_create(1,type,"CPU",file.c_str(),&handle,msg,sizeof(msg))) throw std::runtime_error(msg);
            REQUIRE(handle && std::string(msg).rfind("CPU",0)==0);
            std::vector<uint8_t> blank(644*480*4,120);
            const auto n=uint32_t(blank.size());
            REQUIRE(yz_run(handle,blank.data(),n,640,480,1280,&r,sizeof(r),msg,sizeof(msg))!=0);
            REQUIRE(yz_run(handle,blank.data(),n-4000,640,480,2576,&r,sizeof(r),msg,sizeof(msg))!=0);
            for (int i=0;i<3;++i) {
                r.present=1;
                REQUIRE(!yz_run(handle,blank.data(),n,640,480,2576,&r,sizeof(r),msg,sizeof(msg)));
                REQUIRE(r.present==0 && r.confidence==0);
            }
            REQUIRE(!yz_run_with_lips(handle,blank.data(),n,640,480,2576,&sample_result,sizeof(sample_result),msg,sizeof(msg)));
            REQUIRE(!sample_result.tracking.present && sample_result.lips.width==0 && sample_result.lips.pucker==0);
            REQUIRE(!yz_run_motion(handle,blank.data(),n,640,480,2576,&m,sizeof(m),msg,sizeof(msg)));
            REQUIRE(!m.input.tracking.present && m.geometry.face_width==0 && m.geometry.first.size==0);
            yz_live_sample live{};
            REQUIRE(!yz_run_live(handle,nullptr,blank.data(),n,640,480,2576,&live,sizeof(live),msg,sizeof(msg)));
            REQUIRE(!live.tongue.score && !live.first.score && !live.second.score);
            REQUIRE(yz_run_live(handle,handle,blank.data(),n,640,480,2576,&live,sizeof(live),msg,sizeof(msg))!=0);
            yz_destroy(handle); handle=nullptr;
            std::cout<<"PASS real CPU blank video pipeline "<<type<<"\n";
        }
        return 0;
    } catch (const std::exception& e) {
        std::cerr<<e.what()<<'\n';
        return 1;
    }
}
