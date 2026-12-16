# Yuzu · 通用 Windows 3D 桌宠

支持用户手动导入兼容角色，面部与上半身由一台普通摄像头在本机驱动。当前为开发中的私有版本。未经实际测试的设备不作兼容承诺。

- C++ / OpenVINO 用独立的 CPU 或 Intel NPU 设备运行面部和 YOLO11n-Pose。输入是一帧 BGRA，输出为头姿、两眼闭合、嘴部开合、微笑和上半身关键点。
- C# 侧按帧独立调度，处理人物左右、镜像、掉帧归位和校准。没有上传帧或录制路径。
- 仅跟踪一人。肩、肘、腕按单目二维关键点驱动，不能还原真实前后深度。没有手指和下半身跟踪。

详见[第三方来源与许可](THIRD_PARTY.md)。模型文件和摄像头数据均不进入版本库。

## 核心复现

在带 Python 3.12、CMake、编译器和 .NET 10 SDK 的环境中执行。以下为 Linux Bash 示例。下载上半身模型前请先阅读上面的许可说明。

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
