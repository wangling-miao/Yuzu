#include "amd.hpp"
#ifdef YUZU_ORT
#define ORT_API_MANUAL_INIT
#include <onnxruntime_cxx_api.h>
#include <algorithm>
#include <cmath>
#include <mutex>
#include <numeric>
#include <unordered_map>

namespace yz {
namespace fs=std::filesystem;

namespace {
void load_api(void* fn) {
    // The host pins a checked, application-private ORT module for the process.
    // One API table for all sessions, never bind to PATH or to a newer module.
    if(!fn) throw std::runtime_error("Windows ML 缺少 ONNX Runtime");
    static std::once_flag once;
    static void* bound=nullptr;
    std::call_once(once,[fn] {
        auto base=reinterpret_cast<decltype(&OrtGetApiBase)>(fn)();
        auto api=base ? base->GetApi(ORT_API_VERSION) : nullptr;
        if(!api) throw std::runtime_error("Windows ML 的推理库版本不兼容");
        Ort::InitApi(api);
        bound=fn;
    });
    if(fn!=bound) throw std::runtime_error("推理库已更新，请重启应用");
}

std::vector<Partition> partitions(Ort::Session& session) {
    std::vector<Partition> graph;
    for(const auto& p:session.GetEpGraphAssignmentInfo())
        graph.push_back({p.GetEpName(),p.GetNodes().size()});
    return graph;
}
}

struct AmdRuntime {
    Ort::Env env{ORT_LOGGING_LEVEL_ERROR,"Yuzu"};
    std::vector<Ort::ConstEpDevice> npu;
    std::mutex compile;
    explicit AmdRuntime(const fs::path& provider) {
        env.DisableTelemetryEvents();
        env.RegisterExecutionProviderLibrary(amd_ep,provider.native());
        for(auto& d:env.GetEpDevices()) {
            const auto hw=d.Device();
            const auto name=d.EpName();
            if(name && amd_device(name,hw.Type()==OrtHardwareDeviceType_NPU,hw.VendorId())) {
                npu.push_back(d);
                break;
            }
        }
        if(npu.empty()) throw std::runtime_error("找不到带有 Vitis AI 的 AMD NPU");
    }
};

std::shared_ptr<AmdRuntime> open_amd(void* fn,const fs::path& provider) {
    if(!provider.is_absolute() || !fs::is_regular_file(provider))
        throw std::runtime_error("找不到 Windows ML 提供的 Vitis AI");
    load_api(fn);
    return std::make_shared<AmdRuntime>(provider);
}

class Model final : public AmdModel {
    std::shared_ptr<AmdRuntime> owner;
    Ort::Session session{nullptr};
    Ort::MemoryInfo cpu=Ort::MemoryInfo::CreateCpu(OrtArenaAllocator,OrtMemTypeDefault);
    Ort::Value source{nullptr};
    std::vector<Ort::Value> results;
    std::string input_name;
    std::vector<std::string> names;
    std::vector<const char*> output_names;

    static size_t check(const Ort::TypeInfo& type,const std::vector<int64_t>& shape) {
        auto tensor=type.GetTensorTypeAndShapeInfo();
        if(tensor.GetElementType()!=ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT || tensor.GetShape()!=shape)
            throw std::runtime_error("AMD NPU 输入或输出格式不匹配");
        return tensor.GetElementCount();
    }
public:
    Model(std::shared_ptr<AmdRuntime> runtime,const fs::path& file,
          const std::vector<int64_t>& in,const Layouts& out):owner(std::move(runtime)) {
        std::lock_guard<std::mutex> lock(owner->compile);
        Ort::SessionOptions options;
        options.AddConfigEntry("session.disable_cpu_ep_fallback","1");
        options.AddConfigEntry("session.record_ep_graph_assignment_info","1");
        options.AppendExecutionProvider_V2(owner->env,owner->npu,std::unordered_map<std::string,std::string>{});
        session=Ort::Session(owner->env,file.c_str(),options);
        if(session.GetInputCount()!=1 || session.GetOutputCount()!=out.size() || out.empty())
            throw std::runtime_error("模型输入或输出数量不匹配");
        data.resize(check(session.GetInputTypeInfo(0),in));
        if(data.empty()) throw std::runtime_error("模型张量为空");
        probe_input(data.data(),data.size());
        Ort::AllocatorWithDefaultOptions allocator;
        input_name=session.GetInputNameAllocated(0,allocator).get();
        source=Ort::Value::CreateTensor<float>(cpu,data.data(),data.size(),in.data(),in.size());
        outputs.resize(out.size());
        for(size_t i=0;i<out.size();++i) {
            names.emplace_back(session.GetOutputNameAllocated(i,allocator).get());
            auto& output=outputs[i];
            output.resize(check(session.GetOutputTypeInfo(i),out[i]));
            if(output.empty()) throw std::runtime_error("模型输出为空");
            results.push_back(Ort::Value::CreateTensor<float>(cpu,output.data(),output.size(),out[i].data(),out[i].size()));
        }
        for(const auto& name:names) output_names.push_back(name.c_str());
        auto count=require_exclusive_amd(partitions(session));
        infer();
        for(const auto& output:outputs)
            if(!std::all_of(output.begin(),output.end(),[](float v){return std::isfinite(v);}))
                throw std::runtime_error("AMD NPU 测试输出无效");
        actual="AMD NPU (Vitis AI · "+std::to_string(count)+" nodes)";
    }

    void infer() override {
        const char* a=input_name.c_str();
        session.Run(Ort::RunOptions{nullptr},&a,&source,1,output_names.data(),results.data(),results.size());
    }
};

std::unique_ptr<AmdModel> compile_amd(std::shared_ptr<AmdRuntime> runtime,const fs::path& file,
                                     const std::vector<int64_t>& in,const Layouts& out) {
    if(!runtime) throw std::runtime_error("AMD NPU 未连接");
    return std::make_unique<Model>(std::move(runtime),file,in,out);
}
}
#else
namespace yz {
std::shared_ptr<AmdRuntime> open_amd(void*,const std::filesystem::path&) {
    throw std::runtime_error("此构建未启用 Windows ML");
}
std::unique_ptr<AmdModel> compile_amd(std::shared_ptr<AmdRuntime>,const std::filesystem::path&,
                                     const std::vector<int64_t>&,const Layouts&) {
    throw std::runtime_error("此构建未启用 Windows ML");
}
}
#endif
