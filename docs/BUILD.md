# 构建 Yuzu

## Windows x64

Windows 构建需要 PowerShell 7、VS 2022 / 2026 的 x64 C++ 工具、CMake（VS 2026 需要 4.2 或更新版本）、Python 3.12 和 .NET 10 SDK。执行 `pwsh -File tools/build.ps1`。本地构建脚本只在工程中创建输出，不执行安装或卸载，不改系统驱动。安装包、ZIP 和下载校验值均在 artifacts 目录。固定的 NSIS 3.13 只解包在临时构建目录，版本、许可和校验方法见 [第三方说明](../THIRD_PARTY.md)。OpenVINO SDK 从官方 PyPI wheel 解包并验证 SHA-256。YOLO 权重仅用于测试，安装程序和 ZIP 均不含此权重。

官方仓库在 [Windows 工作流](https://github.com/wangling-miao/Yuzu/actions/workflows/windows.yml)中使用标准 Windows 托管实例。运行入口为 main 上的手动触发，或 main 的提交信息包含 `[windows]`。构建只读仓库，限时 15 分钟，保留记录包和下载文件 7 天。构建流程不会自动发布版本。安装测试额外核对仓库编号和运行环境，开发机本地构建不运行安装测试。

构建会直接检查生成的 ZIP。也可从同一提交的源码目录执行 `python tools/verify_package.py Yuzu-win-x64.zip --sha256 <GitHub 给出的摘要>`，使用 Python 3.12 即可。检查项目包括每个文件的摘要、x64 标头、运行库、模型清单、限定的两个角色及其口型、来源与授权。应用运行时不需要 Python。

原生与托管测试分别验证协议、真实 CPU 推理、坐标、人物左右、失踪归位、设备故障及下载校验。随后将 ZIP 解压到独立路径。GitHub 官方 Windows runner 会先不加参数启动程序，核对向导窗口能响应，关闭后无设置残留并正常退出。接着以打包后的 `Yuzu.exe --self-test` 注入程序化合成视频，验证向导、渲染和托盘退出。测试模式使用临时数据目录和合成相机，不能用来证明真实摄像头或 NPU 已验收。详见[验收记录与真机检查表](VERIFICATION.md)。

- 本机用 `pwsh -File tools/build.ps1`。使用 `-SkipUiTests` 会跳过打包应用的界面检查。分发前请复验完整流程。脚本在 `build` 子目录保留构建依赖，产物位于 `artifacts`。
- 桌面端使用 .NET 10 / WPF，系统摄像头通过 Windows MediaCapture 读取。跟踪核心是 C++17，共享内存缓冲区通过 [C ABI](../native/include/yuzu.h) 传给 OpenVINO。CPU 与 NPU 各自显式编译，图形显示交给 WPF。
- 原创图标由 [yuzu.svg](../assets/yuzu.svg) 定义。更新图标后执行 `python tools/make_icon.py --write`，生成 PNG 与 ICO。构建时会核对九种尺寸以及 ICO 内容。示例角色由 [make_examples.py](../tools/make_examples.py) 确定性生成。两者均无需外部图片。
- 官方构建将完整源码提交号写入 `SOURCE.txt`，以同一棵源码树生成安装程序、便携包与校验清单。私有驱动和系统 SDK 不在仓库中。离线许可见 Windows 包的 `LICENSE`、`NOTICE` 和 `docs`。
- 使用相同版本的 Microsoft 工具链、Windows SDK、.NET SDK 和运行库可减少输出差异。编译器、资源时间戳或工具链补丁可能影响二进制摘要。直接验证发布物时请用**同次构建**的 `SHA256SUMS.txt`。

## 核心复现

在带 Python 3.12、CMake、编译器和 .NET 10 SDK 的环境中执行。以下为 Linux Bash 示例。下载上半身模型前请先阅读[模型许可](../THIRD_PARTY.md)。

```bash
python -m pip install openvino==2026.5.1 cmake ninja
python tools/fetch_models.py build/models --test-pose
export OpenVINO_DIR="$(python -c 'import pathlib, openvino; print(pathlib.Path(openvino.__file__).parent / "cmake")')"
cmake -S native -B build -G Ninja -DCMAKE_BUILD_TYPE=Release -DYUZU_TEST_MODELS="$PWD/build/models"
cmake --build build
python tools/make_examples.py build/Characters
ctest --test-dir build -V
LD_LIBRARY_PATH="$PWD/build:$OpenVINO_DIR/../libs" dotnet run -c Release --project tests/Yuzu.Tests -- "$PWD/build/models" "$PWD/build/Characters"
```

在相同环境中，可把最后一条命令的两个参数替换为 `--verify-downloads` 来验证官方来源和安装路径，或替换为 `"$PWD/build/models" --soak 600` 进行十分钟连续合成回放。用 `"$PWD/build/models" --soak-near 600` 可复现近景手掌、姿态和面部三路并发测试，各阶段每 1.5 秒切换一次。用 `"$PWD/build/models" --soak-wrist 600 CPU` 可运行十分钟手腕移动、遮脸、托腮、跨中线和双手回放。在支持的机器上可把最后一项改为 `NPU`，面部和上半身将请求 NPU，手掌仍请求 CPU。不可用时明确失败，不会切换设备。
