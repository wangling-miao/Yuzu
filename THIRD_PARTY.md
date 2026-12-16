# 来源和使用边界

Yuzu 本身使用 [AGPL-3.0-only](LICENSE)。应用、测试、原生推理代码、打包脚本、原创图标及文档与正式版本对应的源码均在 [Yuzu 项目](https://github.com/wangling-miao/Yuzu) 提供。二进制包的 SOURCE.txt 指向构建提交。下列独立组件保留自己的许可及声明，许可不延伸到用户选取的外部角色。

## 可选 Windows ML 后端

构建时从 [ONNX Runtime v1.26.0](https://github.com/microsoft/onnxruntime/tree/v1.26.0/include/onnxruntime/core/session) 获取五个经 SHA-256 校验的接口头文件。Copyright (c) Microsoft Corporation，见 [MIT 许可](docs/ONNX-Runtime-MIT.txt)。Windows ML 运行库、AMD 执行提供程序和系统驱动均不随应用分发。

可选的 [Microsoft.Windows.AI.MachineLearning 2.5.96](https://www.nuget.org/packages/Microsoft.Windows.AI.MachineLearning/2.5.96) 由使用者按需从微软 NuGet 获取。下载前请阅读[微软许可](https://www.nuget.org/packages/Microsoft.Windows.AI.MachineLearning/2.5.96/License)与 [Windows ML 第三方声明及 AMD 条款](https://learn.microsoft.com/windows/ai/new-windows-ml/third-party-notices)。校验包长度 52,171,134 字节、SHA-256 `35d6e84feb4142e8cecaf36704fa3ab0fc8251d892850fb80e8341f7d09653a3` 和所需文件摘要。微软许可和声明与可选组件存放在同一缓存目录。Vitis AI 执行提供程序由 Windows ML 目录服务提供，可能另需网络流量及系统诊断信息。Yuzu 不从第三方镜像获取驱动或组件。

## 面部模型与索引

从 Google 的 [Face Landmarker float16/1](https://storage.googleapis.com/mediapipe-models/face_landmarker/face_landmarker/float16/1/face_landmarker.task) 只取以下三个未修改的模型。模型卡列出 Apache License 2.0。包内不分发几何元数据或整个 task 包。

- [BlazeFace Short Range](https://storage.googleapis.com/mediapipe-assets/MediaPipe%20BlazeFace%20Model%20Card%20%28Short%20Range%29.pdf) 用于定位脸。
- [MediaPipe FaceMesh V2](https://storage.googleapis.com/mediapipe-assets/Model%20Card%20MediaPipe%20Face%20Mesh%20V2.pdf) 输出 478 个面部关键点。
- [MediaPipe Blendshape V2](https://storage.googleapis.com/mediapipe-assets/Model%20Card%20Blendshape%20V2.pdf) 输出 52 个表情系数。

输入点顺序取自 [MediaPipe 的模型接口](https://github.com/google-ai-edge/mediapipe/blob/master/mediapipe/tasks/cc/vision/face_landmarker/face_blendshapes_graph.cc)，Copyright 2023 The MediaPipe Authors。保留的部分仅为模型输入索引表，已独立实现采样、推理和映射。视觉口型与眨眼的系数顺序按 [Face Landmarker 官方 Blendshapes 枚举](https://github.com/google-ai-edge/mediapipe/blob/master/mediapipe/tasks/python/vision/face_landmarker.py) 核对。见 [Apache 2.0 全文](docs/Apache-2.0.txt)。

## 舌部模型

独立口部网络由 Yuzu 训练。随源码提供 `assets/tongue-v1.onnx` 和 `tools/tongue/`，按 AGPL-3.0-only 许可。训练采用 Stefan Murga（2019）[RGB-D Tongue State Classification Dataset](https://doi.org/10.5683/SP2/5T2RD9) 的 [CC0 1.0](docs/CC0-1.0.txt) RGB 裁剪与程序生成样本。原始图像不随应用或源码分发。详见[模型说明和复现步骤](docs/TONGUE.md)。

## 手掌检测与手部关键点

随应用提供 Google MediaPipe [Palm Detection Lite](https://storage.googleapis.com/mediapipe-assets/palm_detection_lite.tflite)，未修改的模型为 1,985,440 字节，SHA-256 为 `e9a4aaddf90dda56a87235303cf00e4c2d3fb28725f68fd88772997dac905c18`。许可依据为 Google [Hand Tracking Lite / Full 模型卡](https://storage.googleapis.com/mediapipe-assets/Model%20Card%20Hand%20Tracking%20%28Lite_Full%29%20with%20Fairness%20Oct%202021.pdf)，适用 [Apache 2.0](docs/Apache-2.0.txt)。参照 [Google 检测接口](https://github.com/google-ai-edge/mediapipe/blob/master/mediapipe/modules/palm_detection/palm_detection_cpu.pbtxt) 独立实现 OpenVINO 输入、锚框与腕点解码。使用检测模型返回的腕点、指根方向和框大小建立局部区域，手臂归属由应用结合其他观测与时间连续性判定。

从 Google [Hand Landmarker float16/1](https://storage.googleapis.com/mediapipe-models/hand_landmarker/hand_landmarker/float16/1/hand_landmarker.task) 提取原始 hand_landmarks_detector.tflite（5,478,949 字节，SHA-256 为 `6acda74af3fbf40e68265c20c7394b2bad81a16a481dcd79ad7a081887c3d6b9`）。用途为 21 个图像点、21 个相对三维点、可见置信度和左右手分数，许可同上。完整 task 包 SHA-256 为 `fbc2a30080c3c557093b5ddfc334698132eb341044ccee322ccf8bcf3607cde1`，未分发其中的第二份掌检测模型。

Yuzu 通过 tools/amd_models.py 将上述五个 Apache 2.0 模型另行转换为固定形状 ONNX，供可选 Windows ML 后端试运行。转换修改了计算图格式和形状表达，保留原权重和输出顺序。转换副本包含原文件摘要和改动说明，沿用 Google / MediaPipe 各自的 Apache 2.0 条款。

## 上半身模型

用户可以从 [Ultralytics 官方 v8.4.0](https://github.com/ultralytics/assets/releases/tag/v8.4.0) 选择未改动的 [YOLO11n](https://github.com/ultralytics/assets/releases/download/v8.4.0/yolo11n-pose.onnx)、[YOLO11s](https://github.com/ultralytics/assets/releases/download/v8.4.0/yolo11s-pose.onnx) 或 [YOLO11m](https://github.com/ultralytics/assets/releases/download/v8.4.0/yolo11m-pose.onnx) 姿态 ONNX。[许可说明](https://www.ultralytics.com/license)与 [AGPL-3.0 文本](https://www.gnu.org/licenses/agpl-3.0.html)适用。仓库和程序压缩包不包含这些姿态权重，也未复制 Ultralytics 的推理实现。使用手臂功能时先在向导中阅读并确认许可，由程序直接向官方源获取模型，或导入同一份官方文件。测试只在临时目录使用官方权重。

这三种姿态权重均未重新训练或微调。上游的[源码和训练工具](https://github.com/ultralytics/ultralytics)、[YOLO11 姿态模型说明](https://docs.ultralytics.com/tasks/pose/)及[上游授权](https://www.ultralytics.com/license)可供核对。向导按固定地址与 SHA-256 取回权重。训练用的第三方数据集及原始标注不随应用提供。

AGPL 允许商用。分发程序或修改版时请按许可保留通知并提供完整对应源码，包括构建与安装脚本。若修改版支持用户通过网络交互，请按第 13 条向这些用户提供相应源码的获取方式。计划将 Ultralytics 模型用于无法履行 AGPL 要求的闭源项目时，请事先向权利人确认企业授权。Yuzu 不购买授权，也不包含订阅。

所有模型地址、大小上限和 SHA-256 见 [模型清单](https://github.com/wangling-miao/Yuzu/blob/main/src/Yuzu.Core/models.json)。用户摄像头帧从不参与下载、测试或打包。

## 运行库

- [OpenVINO](https://github.com/openvinotoolkit/openvino) 来自 Intel 发布的 openvino 2026.5.1 Windows x64 wheel，保留其 Apache 2.0 和随附的第三方声明。运行时直接使用原生动态库，不需要安装 Python。官方 [Windows wheel](https://pypi.org/project/openvino/2026.5.1/#files) 的 SHA-256 为 `4820625a8b4e1070738ada559b0007200e6942fd73694102cef897397a1aa969`。oneDNN、oneTBB 和 Runtime 的上游通知一并保留在包中 `docs/OpenVINO/licensing`。
- [.NET](https://github.com/dotnet/runtime) 和 [WPF](https://github.com/dotnet/wpf) 使用 Microsoft 自包含发布运行库，保留其许可与第三方通知。Visual C++ 运行时依据 [Microsoft 可再发行文件说明](https://learn.microsoft.com/cpp/windows/redistributing-visual-cpp-files) 处理。两个 WinRT 文件直接使用 Microsoft.Windows.SDK.NET.Ref 运行组件。构建时核对 SDK 文件摘要与发布依赖实际版本。详见 [Windows 运行组件许可](docs/WINDOWS-RUNTIME.md)。

## Windows 安装程序

构建器固定使用 [NSIS 3.13 官方 ZIP](https://sourceforge.net/projects/nsis/files/NSIS%203/3.13/nsis-3.13.zip/download)，SHA-256 为 `ba63dffc4410ee89193e1cb5a41989991bd77c61068da17e3156d136b7b0b3d8`。只在构建目录解包。使用 Modern UI 2、简体中文、Unicode 和 zlib 压缩。核心与 zlib 模块采用 [zlib/libpng 许可](https://nsis.sourceforge.io/License)，保留官方发行包中的完整 COPYING 文件，随安装版和 ZIP 放在 `docs/NSIS.txt`。文件 SHA-256 为 `388357c1215ff403c5ebde3a5ecd273e68f8b79a579996775245d1ee65442aba`。引导程序图案由本项目图标绘制代码生成。没有购买证书，安装程序和应用未进行代码签名。

## 原创资源

Mint 和 Orbit 是本工程独立创作的两个测试角色。[示例信息](docs/EXAMPLES.md)和 [CC0 1.0 正文](docs/CC0-1.0.txt)随包提供。它们由 tools/make_examples.py 的程序几何生成，没有使用第三方角色网格或贴图。生成的两份示例角色采用 [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/)。此条仅适用于示例角色。应用图标来自[项目的原创 SVG 图案](https://github.com/wangling-miao/Yuzu/blob/main/assets/yuzu.svg)，适用应用许可。用户通过本地文件选择器导入的其他模型均遵照其各自的授权。
