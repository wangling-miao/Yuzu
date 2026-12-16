// Negative control using a real, separately installed ORT CPU runtime.
// Never linked into the application or loaded from the Windows distribution.
#include "amd.hpp"
#include <onnxruntime_cxx_api.h>
#include <algorithm>
#include <cmath>
#include <iostream>

int main(int argc,char** argv) {
    try {
        if(argc!=2) throw std::runtime_error("Specify the test ONNX path");
        Ort::Env env(ORT_LOGGING_LEVEL_ERROR,"cpu-placement");
        env.DisableTelemetryEvents();
        for(const auto& d:env.GetEpDevices()) {
            auto hw=d.Device();
            if(yz::amd_device(d.EpName(),hw.Type()==OrtHardwareDeviceType_NPU,hw.VendorId()))
                throw std::runtime_error("Unexpected Vitis AI provider in CPU test");
        }
        Ort::SessionOptions settings;
        settings.SetIntraOpNumThreads(2).AddConfigEntry("session.record_ep_graph_assignment_info","1");
        Ort::Session session(env,std::filesystem::u8path(argv[1]).c_str(),settings);
        auto layout=session.GetInputTypeInfo(0).GetTensorTypeAndShapeInfo().GetShape();
        if(layout!=std::vector<int64_t>{1,3,640,640}) throw std::runtime_error("Unexpected YOLO input");
        std::vector<float> pixels(3*640*640,.125f);
        auto cpu=Ort::MemoryInfo::CreateCpu(OrtArenaAllocator,OrtMemTypeDefault);
        auto x=Ort::Value::CreateTensor<float>(cpu,pixels.data(),pixels.size(),layout.data(),layout.size());
        Ort::AllocatorWithDefaultOptions allocator;
        auto input=session.GetInputNameAllocated(0,allocator);
        auto output=session.GetOutputNameAllocated(0,allocator);
        const char* a=input.get();
        const char* b=output.get();
        auto result=session.Run(Ort::RunOptions{nullptr},&a,&x,1,&b,1);
        auto values=result[0].GetTensorData<float>();
        size_t count=result[0].GetTensorTypeAndShapeInfo().GetElementCount();
        if(count!=56*8400 || !std::all_of(values,values+count,[](float v){return std::isfinite(v);}))
            throw std::runtime_error("Inference did not produce valid output");
        std::vector<yz::Partition> graph;
        for(const auto& p:session.GetEpGraphAssignmentInfo())
            graph.push_back({p.GetEpName(),p.GetNodes().size()});
        if(graph.empty() || std::any_of(graph.begin(),graph.end(),[](auto& p) {
            return p.provider!="CPUExecutionProvider" || p.nodes==0;
        })) throw std::runtime_error("Expected CPU node assignments");
        try { yz::require_exclusive_amd(graph); }
        catch(const std::runtime_error&) {
            std::cout<<"PASS actual ORT CPU model, "<<count<<" finite outputs and "
                     <<graph.size()<<" CPU partitions, refused as AMD NPU\n";
            return 0;
        }
        throw std::runtime_error("CPU was incorrectly reported as AMD NPU");
    } catch(const std::exception& e) {
        std::cerr<<e.what()<<'\n';
        return 1;
    }
}
