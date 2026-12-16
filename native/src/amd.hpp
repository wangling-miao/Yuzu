#pragma once
#include <cstdint>
#include <filesystem>
#include <memory>
#include <stdexcept>
#include <string>
#include <vector>

namespace yz {
inline constexpr char amd_ep[]="VitisAIExecutionProvider";

// An EP name alone also matches some GPU paths. Require the NPU hardware
// type and AMD PCI vendor ID, then inspect graph placement after compiling.
inline bool amd_device(const std::string& name,bool npu,uint32_t vendor) {
    return name==amd_ep && npu && (vendor==0x1022 || vendor==0x1002);
}
struct Partition {
    std::string provider;
    size_t nodes;
};
inline size_t require_exclusive_amd(const std::vector<Partition>& graph) {
    size_t count=0;
    for(const auto& p:graph) {
        if(p.provider!=amd_ep)
            throw std::runtime_error("模型包含其他执行分区 "+p.provider);
        if(p.nodes==0) throw std::runtime_error("无法确定 NPU 分区的节点");
        count+=p.nodes;
    }
    if(count==0) throw std::runtime_error("无法验证 NPU 上的执行分区");
    return count;
}

// A single point repeated 146 times makes the blendshape normalization
// scale zero. Exercise that graph with a non-degenerate face-sized grid.
inline void probe_input(float* data,size_t count) {
    for(size_t i=0;i<count;++i)
        data[i]=count==292 ? (i%2==0 ? float(i/2%19)*10.f : float(i/2/19)*23.75f) : .125f;
}
using Layouts=std::vector<std::vector<int64_t>>;
struct AmdRuntime;
struct AmdModel {
    std::string actual;
    std::vector<float> data;
    std::vector<std::vector<float>> outputs;
    virtual ~AmdModel()=default;
    virtual void infer()=0;
};
std::shared_ptr<AmdRuntime> open_amd(void* get_api_base,const std::filesystem::path& provider);
std::unique_ptr<AmdModel> compile_amd(std::shared_ptr<AmdRuntime> runtime,const std::filesystem::path& model,
                                     const std::vector<int64_t>& input,const Layouts& outputs);
}
