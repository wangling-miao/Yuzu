#include "detail.hpp"
#include "amd.hpp"
#include "landmarks.hpp"
#include <openvino/openvino.hpp>
#include <chrono>
#include <filesystem>
#include <cstring>
#include <memory>
#include <sstream>
#include <stdexcept>
#include <string>

using namespace yz;
namespace fs=std::filesystem;
static_assert(sizeof(yz_hand)==512 && sizeof(yz_tongue)==32);
static_assert(sizeof(yz_live_sample)==1288 && offsetof(yz_live_sample,diagnostics)==1256 && offsetof(yz_live_sample,first)==232);
static_assert(sizeof(yz_motion_sample)==200 && offsetof(yz_motion_sample,geometry)==152);
static_assert(sizeof(yz_result)==120 && offsetof(yz_result,nose)==36);
static_assert(sizeof(yz_sample)==152 && offsetof(yz_sample,lips)==120);

namespace {
void write_text(char* dst,uint32_t cap,const std::string& s) {
    if (!dst || !cap) return;
    const size_t n=std::min<size_t>(cap-1,s.size());
    std::memcpy(dst,s.data(),n);
    dst[n]=0;
}
template<class F> int guarded(char* dst,uint32_t cap,F f) noexcept {
    if (dst && cap) dst[0]=0;
    try { f(); return 0; }
    catch (const std::exception& e) { write_text(dst,cap,e.what()); }
    catch (...) { write_text(dst,cap,"Unknown native inference error"); }
    return 1;
}
void check(bool ok,const char* why) { if (!ok) throw std::runtime_error(why); }
bool matches(const std::string& name,const std::string& family) {
    return name==family || name.rfind(family+".",0)==0;
}

struct Network {
    std::shared_ptr<AmdRuntime> runtime;
    std::unique_ptr<AmdModel> amd;
    explicit Network(std::shared_ptr<AmdRuntime> owner):runtime(std::move(owner)) {}
    ov::CompiledModel model;
    ov::InferRequest request;
    std::string actual;

    void init(ov::Core& core,const fs::path& file,const std::string& device,const ov::Shape& shape,
              std::initializer_list<ov::Shape> outputs) {
        try {
            if(runtime) {
                Layouts layouts;
                for(auto& layout:outputs) layouts.emplace_back(layout.begin(),layout.end());
                fs::path source=file;
                if(source.extension()==".tflite") source.replace_extension(".onnx");
                amd=compile_amd(runtime,source,{shape.begin(),shape.end()},layouts);
                actual=amd->actual;
                return;
            }
            auto graph=core.read_model(file);
            check(graph->inputs().size()==1 && graph->input().get_element_type()==ov::element::f32,
                  "expected one float32 input");
            check(graph->input().get_partial_shape().compatible(ov::PartialShape(shape)),"unexpected input shape");
            if (graph->input().get_partial_shape().is_dynamic()) graph->reshape(shape);
            check(outputs.size()==graph->outputs().size(),"unexpected number of outputs");
            size_t i=0;
            for (const auto& out:outputs) {
                auto port=graph->output(i++);
                check(port.get_shape()==out && port.get_element_type()==ov::element::f32,"unexpected output layout");
            }
            ov::AnyMap options;
            if (device=="CPU") {
                // The face and pose networks execute concurrently. Pinning each to
                // the same first two cores can starve the other on small CPUs.
                options.insert(ov::hint::enable_cpu_pinning(false));
                options.insert(ov::inference_num_threads(2));
                options.insert(ov::hint::performance_mode(ov::hint::PerformanceMode::LATENCY));
                options.insert(ov::hint::inference_precision(ov::element::f32));
            }
            model=core.compile_model(graph,device,options);
            const auto names=model.get_property(ov::execution_devices);
            check(!names.empty(),"backend did not report execution devices");
            for (const auto& name:names) {
                if (!matches(name,device)) throw std::runtime_error("requested "+device+", received "+name);
                if (!actual.empty()) actual+=",";
                actual+=name;
            }
            request=model.create_infer_request();
            // Device discovery alone does not prove that this graph runs.
            // Exercise every input, including subgraphs skipped on a blank frame.
            auto tensor=request.get_input_tensor();
            probe_input(tensor.data<float>(),tensor.get_size());
            request.infer();
            for(size_t j=0;j<outputs.size();++j) {
                auto t=request.get_output_tensor(j);
                const float* p=t.data<float>();
                check(std::all_of(p,p+t.get_size(),[](float x){return std::isfinite(x);}),
                      "non-finite values during device probe");
            }
        } catch (const std::exception& ex) {
            throw std::runtime_error(file.filename().u8string()+" ["+device+"]: "+ex.what());
        }
    }
    float* input() { return amd?amd->data.data():request.get_input_tensor().data<float>(); }
    const float* output(size_t i=0) {
        if(amd) return amd->outputs.at(i).data();
        return request.get_output_tensor(i).data<float>();
    }
    void infer() {
        if(amd) amd->infer();
        else request.infer();
    }
};
} // namespace

struct yz_amd { std::shared_ptr<AmdRuntime> owner; };

struct yz_engine {
    ov::Core core;
    int kind;
    Network primary,mesh,blend;
    std::string label;

    yz_engine(int type,const std::string& device,const fs::path& path,std::shared_ptr<AmdRuntime> runtime={}):
        kind(type),primary(runtime),mesh(runtime),blend(std::move(runtime)) {
        check(type>=YUZU_FACE && type<=YUZU_HAND,"invalid pipeline");
        if (kind==YUZU_FACE) {
            primary.init(core,path/"face_detector.tflite",device,{1,128,128,3},{{1,896,16},{1,896,1}});
            mesh.init(core,path/"face_landmarks_detector.tflite",device,{1,256,256,3},{{1,1,1,1434},{1,1,1,1},{1,1}});
            blend.init(core,path/"face_blendshapes.tflite",device,{1,146,2},{{52}});
            label=primary.actual;
            if (mesh.actual!=primary.actual || blend.actual!=primary.actual)
                label+=" / "+mesh.actual+" / "+blend.actual;
        } else if(kind==YUZU_TONGUE) {
            primary.init(core,path,device,{1,3,tongue_side,tongue_side},{{1,16}});
            label=primary.actual;
        } else if(kind==YUZU_HAND) {
            primary.init(core,path,device,{1,224,224,3},{{1,63},{1,1},{1,1},{1,63}});
            label=primary.actual;
        } else if(kind==YUZU_PALM) {
            primary.init(core,path,device,{1,192,192,3},{{1,2016,18},{1,2016,1}});
            label=primary.actual;
        } else {
            primary.init(core,path,device,{1,3,640,640},{{1,56,8400}});
            label=primary.actual;
        }
    }

    void detail_infer(yz_diagnostics& d) {
        auto start=std::chrono::steady_clock::now();
        primary.infer();
        d.detail_ms+=std::chrono::duration<float,std::milli>(std::chrono::steady_clock::now()-start).count();
        ++d.detail_count;
    }
    yz_tongue tongue(const Frame& f,const Square& roi,yz_diagnostics& d) {
        if(!mouth_input(f,roi,primary.input())) return {};
        detail_infer(d);
        const auto first=tongue_prediction(primary.output(),roi);
        if(first.score<.55f) return first;
        mirror_input(primary.input());
        detail_infer(d);
        return consistent(first,reflect_prediction(primary.output(),roi));
    }
    yz_hand hand(const Frame& f,const Square& roi,yz_diagnostics& d) {
        if(roi.side<36) return {};
        sample<224,false>(f,roi,primary.input(),0,1.f/255,0);
        detail_infer(d);
        return hand_prediction(primary.output(),primary.output(3),primary.output(1)[0],primary.output(2)[0],roi,f);
    }
    void run(const Frame& f,yz_live_sample& live,yz_engine* detail) {
        auto& diag=live.diagnostics;
        auto& o=live.motion.input.tracking;
        auto& lips=live.motion.input.lips;
        auto& extra=live.motion.geometry;
        const auto image=Square::fit(f);
        if(kind==YUZU_TONGUE || kind==YUZU_HAND) {
            check(f.w==f.h,"expected aligned square crop");
            if(kind==YUZU_TONGUE) live.tongue=tongue(f,image,diag);
            else live.first=hand(f,image,diag);
            return;
        }
        if (kind==YUZU_PALM) {
            sample<192,false>(f,image,primary.input(),0,1.f/255,0);
            primary.infer();
            Square rois[2]{};
            palms(primary.output(0),primary.output(1),f,o,extra,rois);
            if(!o.present && detail && near_candidate(primary.output(),primary.output(1))) {
                // Very close hands can exceed the detector's comfortable
                // scale. Retry once on the same exposure with more context.
                constexpr float context=1.66f;
                Square wide=image;
                wide.side*=context;
                sample<192,false>(f,wide,primary.input(),120,1.f/255,0);
                primary.infer();
                yz_result retry{};
                yz_features shape{};
                palms(primary.output(),primary.output(1),f,retry,shape,rois,context);
                for(int i=0;i<2;i++) {
                    const auto& wrist=i?retry.wrist_r:retry.wrist_l;
                    const auto& candidate=i?shape.second:shape.first;
                    if(!wrist.score || !rois[i].side) continue;
                    auto hand=detail->hand(f,rois[i],diag);
                    if(!corroborate(wrist,candidate,hand,image.side)) continue;
                    if(!o.present) {
                        o.present=1;
                        o.confidence=wrist.score;
                        o.wrist_l=wrist;
                        extra.first=candidate;
                        live.first=hand;
                    } else {
                        o.wrist_r=wrist;
                        extra.second=candidate;
                        live.second=hand;
                    }
                }
            } else if(detail) {
                live.first=detail->hand(f,rois[0],diag);
                live.second=detail->hand(f,rois[1],diag);
            }
            return;
        }
        if (kind==YUZU_POSE) {
            sample<yolo_side,true>(f,image,primary.input(),114,1.f/255,0);
            primary.infer();
            pose(primary.output(),f,o);
            return;
        }
        sample<128,false>(f,image,primary.input(),0,1.f/127.5f,-1);
        primary.infer();
        auto crop=face_box(primary.output(0),primary.output(1),image);
        if (!(crop.side>=24 && std::isfinite(crop.cx) && std::isfinite(crop.sine))) return;
        sample<256,false>(f,crop,mesh.input(),0,1.f/255,0);
        mesh.infer();
        float flag=sigmoid(mesh.output(1)[0]); // raw face presence; output 2 is not presence
        if (!(flag>=.65f)) return;
        std::array<V3,478> landmarks;
        const auto* points=mesh.output(0);
        for (size_t i=0;i<landmarks.size();++i) {
            landmarks[i]=crop.pixel(points[i*3]/256,points[i*3+1]/256,points[i*3+2]/256);
        }
        yz_result found{};
        found.nose=point(landmarks[1],flag,f);
        if (found.nose.score==0 || !head(landmarks,found)) return;
        auto* input=blend.input();
        for (size_t i=0;i<blend_input.size();++i) {
            const auto& p=landmarks[blend_input[i]];
            input[i*2]=p.x; input[i*2+1]=p.y;
        }
        blend.infer();
        expression(blend.output(),found);
        lips=lip_signals(blend.output(),landmarks);
        // A narrow speaking motion may have a weak jaw score. Combine it with
        // the measured inner-lip gap; normalize by lip width to cancel distance.
        auto length=[&](int a,int b) {
            auto d=landmarks[a]-landmarks[b];
            return std::hypot(d.x,d.y,d.z);
        };
        diag.raw_jaw=found.jaw;
        diag.eye_span_pixels=length(33,263);
        if(diag.eye_span_pixels>=8) {
            diag.left_gap=unit(length(312,317)/diag.eye_span_pixels);
            diag.right_gap=unit(length(82,87)/diag.eye_span_pixels);
        }
        inner_band(f,landmarks,diag);
        float opening=length(13,14)/std::max(1.f,length(61,291));
        found.jaw=std::max(found.jaw,unit((opening-.025f)*1.65f));
        extra.chin=point(landmarks[152],flag,f);
        float width=length(234,454);
        if(width>=8 && width<=std::max(f.w,f.h)*1.5f) extra.face_width=width;
        found.confidence=flag;
        found.present=1;
        o=found;
        if(detail) {
            auto estimate=detail->tongue(f,mouth_box(landmarks,o,extra.face_width),diag);
            live.tongue=visible_projection(landmarks,estimate);
        }
    }
};

uint32_t yz_abi() { return YUZU_ABI; }
int yz_probe(char* msg,uint32_t cap) {
    return guarded(msg,cap,[&]{
        ov::Core core;
        std::ostringstream text;
        text<<"OpenVINO "<<ov::get_openvino_version().buildNumber;
        for (const auto& d:core.get_available_devices()) {
            text<<"\n"<<d;
            try { text<<" "<<core.get_property(d,ov::device::full_name); }
            catch (const std::exception& e) { text<<" ("<<e.what()<<")"; }
        }
        write_text(msg,cap,text.str());
    });
}
int yz_create(uint32_t abi,int kind,const char* device,const char* path,yz_engine** out,char* msg,uint32_t cap) {
    if (out) *out=nullptr;
    return guarded(msg,cap,[&]{
        check(abi==YUZU_ABI,"ABI version mismatch");
        check(out && path && *path && device,"missing arguments");
        check(kind==YUZU_FACE || kind==YUZU_POSE || kind==YUZU_PALM || kind==YUZU_TONGUE || kind==YUZU_HAND,"invalid pipeline");
        check(std::strcmp(device,"CPU")==0 || std::strcmp(device,"NPU")==0,"only CPU or NPU is allowed");
        auto engine=std::make_unique<yz_engine>(kind,device,fs::u8path(path));
        write_text(msg,cap,engine->label);
        *out=engine.release();
    });
}
int yz_amd_open(uint32_t abi,void* get_api_base,const char* provider,yz_amd** out,char* msg,uint32_t cap) {
    if(out) *out=nullptr;
    return guarded(msg,cap,[&]{
        check(abi==YUZU_ABI && get_api_base && provider && *provider && out,"invalid Windows ML arguments");
        auto runtime=std::make_unique<yz_amd>();
        runtime->owner=open_amd(get_api_base,fs::u8path(provider));
        *out=runtime.release();
    });
}
int yz_amd_create(uint32_t abi,yz_amd* provider,int kind,const char* path,yz_engine** out,char* msg,uint32_t cap) {
    if(out) *out=nullptr;
    return guarded(msg,cap,[&]{
        check(abi==YUZU_ABI && provider && path && *path && out,"invalid AMD NPU arguments");
        auto engine=std::make_unique<yz_engine>(kind,"AMD NPU",fs::u8path(path),provider->owner);
        write_text(msg,cap,engine->label);
        *out=engine.release();
    });
}
void yz_amd_close(yz_amd* provider) { delete provider; }
uint32_t yz_sample_bytes() { return sizeof(yz_sample); }
uint32_t yz_motion_bytes() { return sizeof(yz_motion_sample); }
uint32_t yz_live_bytes() { return sizeof(yz_live_sample); }
int yz_run_live(yz_engine* handle,yz_engine* detail,const uint8_t* data,uint32_t bytes,int w,int h,int stride,
                yz_live_sample* result,uint32_t size,char* msg,uint32_t cap) {
    return guarded(msg,cap,[&]{
        check(result && size==sizeof(yz_live_sample),"live result layout mismatch");
        *result={};
        check(handle && data && w>0 && h>0 && w<=8192 && h<=8192 && stride>=4*w &&
              uint64_t(h-1)*stride+uint64_t(w)*4<=bytes,"invalid BGRA frame");
        check(!detail || (handle->kind==YUZU_FACE && detail->kind==YUZU_TONGUE) ||
              (handle->kind==YUZU_PALM && detail->kind==YUZU_HAND),"invalid paired pipeline");
        handle->run({data,w,h,stride},*result,detail);
    });
}
int yz_run_motion(yz_engine* handle,const uint8_t* data,uint32_t bytes,int w,int h,int stride,
                  yz_motion_sample* result,uint32_t size,char* msg,uint32_t cap) {
    if (!result || size!=sizeof(yz_motion_sample) || (handle && handle->kind>YUZU_PALM)) {
        write_text(msg,cap,"result layout or pipeline mismatch");
        return 1;
    }
    yz_live_sample live{};
    int status=yz_run_live(handle,nullptr,data,bytes,w,h,stride,&live,sizeof(live),msg,cap);
    *result=live.motion;
    return status;
}
int yz_run_with_lips(yz_engine* handle,const uint8_t* data,uint32_t bytes,int w,int h,int stride,
                     yz_sample* result,uint32_t size,char* msg,uint32_t cap) {
    if (!result || size!=sizeof(yz_sample)) {
        write_text(msg,cap,"result layout mismatch");
        return 1;
    }
    yz_motion_sample extended{};
    int status=yz_run_motion(handle,data,bytes,w,h,stride,&extended,sizeof(extended),msg,cap);
    *result=extended.input;
    return status;
}
int yz_run(yz_engine* handle,const uint8_t* data,uint32_t bytes,int w,int h,int stride,
           yz_result* result,uint32_t size,char* msg,uint32_t cap) {
    if (!result || size!=sizeof(yz_result)) {
        write_text(msg,cap,"result layout mismatch");
        return 1;
    }
    yz_sample extended{};
    int status=yz_run_with_lips(handle,data,bytes,w,h,stride,&extended,sizeof(extended),msg,cap);
    *result=extended.tracking;
    return status;
}
void yz_destroy(yz_engine* handle) { delete handle; }
