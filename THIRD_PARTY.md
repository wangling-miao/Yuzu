# 来源和使用边界

这是个人私有的本地试用工程。没有发布到公共仓库，没有购买商业许可证。项目本身的外部分发授权由权利人决定。下列第三方许可独立适用。请勿把私有仓库、格式转换或单独下载权重理解为可以任意闭源销售的授权。

## 面部模型与索引

从 Google 的 [Face Landmarker float16/1](https://storage.googleapis.com/mediapipe-models/face_landmarker/face_landmarker/float16/1/face_landmarker.task) 只取以下三个未修改的模型。模型卡列出 Apache License 2.0。包内不分发几何元数据或整个 task 包。

- [BlazeFace Short Range](https://storage.googleapis.com/mediapipe-assets/MediaPipe%20BlazeFace%20Model%20Card%20%28Short%20Range%29.pdf) 用于定位脸。
- [MediaPipe FaceMesh V2](https://storage.googleapis.com/mediapipe-assets/Model%20Card%20MediaPipe%20Face%20Mesh%20V2.pdf) 输出 478 个面部关键点。
- [MediaPipe Blendshape V2](https://storage.googleapis.com/mediapipe-assets/Model%20Card%20Blendshape%20V2.pdf) 输出 52 个表情系数。

输入点顺序取自 [MediaPipe 的模型接口](https://github.com/google-ai-edge/mediapipe/blob/master/mediapipe/tasks/cc/vision/face_landmarker/face_blendshapes_graph.cc)，Copyright 2023 The MediaPipe Authors。保留的部分仅为模型输入索引表，已独立实现采样、推理和映射。视觉口型与眨眼的系数顺序按 [Face Landmarker 官方 Blendshapes 枚举](https://github.com/google-ai-edge/mediapipe/blob/master/mediapipe/tasks/python/vision/face_landmarker.py) 核对。见 [Apache 2.0 全文](docs/Apache-2.0.txt)。

## 近景手掌检测

随应用提供 Google MediaPipe [Palm Detection Lite](https://storage.googleapis.com/mediapipe-assets/palm_detection_lite.tflite)，未修改的模型为 1,985,440 字节，SHA-256 为 `e9a4aaddf90dda56a87235303cf00e4c2d3fb28725f68fd88772997dac905c18`。许可依据为 Google [Hand Tracking Lite / Full 模型卡](https://storage.googleapis.com/mediapipe-assets/Model%20Card%20Hand%20Tracking%20%28Lite_Full%29%20with%20Fairness%20Oct%202021.pdf)，适用 [Apache 2.0](docs/Apache-2.0.txt)。参照 [Google 检测接口](https://github.com/google-ai-edge/mediapipe/blob/master/mediapipe/modules/palm_detection/palm_detection_cpu.pbtxt) 独立实现 OpenVINO 输入、锚框与腕点解码。未打包手指关键点网络。使用原模型返回的腕点、指根方向和框大小，手臂归属由应用结合其他观测与时间连续性判定。未使用或再分发其他手部权重。

## 上半身模型

采用 [Ultralytics 官方 v8.4.0](https://github.com/ultralytics/assets/releases/tag/v8.4.0) 的 [YOLO11n-Pose ONNX](https://github.com/ultralytics/assets/releases/download/v8.4.0/yolo11n-pose.onnx)。[许可说明](https://www.ultralytics.com/license)与 [AGPL-3.0 文本](https://www.gnu.org/licenses/agpl-3.0.html)适用。仓库和程序压缩包不包含此权重，也未复制 Ultralytics 的推理实现。个人试用时自行在向导中阅读并确认许可，由程序直接向官方源获取模型，或导入同一份官方文件。测试只在临时目录使用官方权重。

在对外提供程序、网络服务、商业部署或集成进另一个项目之前，请评估整个组合的 AGPL 源码提供、许可和通知义务。不能满足这些条件又要闭源使用时，先联系权利人确认企业授权，或更换为已单独取得相应许可的模型。本项目未购买也不会自动购买许可证。

所有模型地址、大小上限和 SHA-256 见 [模型清单](https://github.com/wangling-miao/anime-desktop-pet/blob/main/src/Yuzu.Core/models.json)。用户摄像头帧从不参与下载、测试或打包。

## 运行库

- [OpenVINO](https://github.com/openvinotoolkit/openvino) 来自 Intel 发布的 openvino 2026.5.1 Windows x64 wheel，保留其 Apache 2.0 和随附的第三方声明。运行时直接使用原生动态库，不需要安装 Python。
- [.NET](https://github.com/dotnet/runtime) 和 [WPF](https://github.com/dotnet/wpf) 使用 Microsoft 自包含发布运行库，保留其许可与第三方通知。Visual C++ 运行时依据 [Microsoft 可再发行文件说明](https://learn.microsoft.com/cpp/windows/redistributing-visual-cpp-files) 处理。

## Windows 安装程序

构建器固定使用 [NSIS 3.13 官方 ZIP](https://sourceforge.net/projects/nsis/files/NSIS%203/3.13/nsis-3.13.zip/download)，SHA-256 为 `ba63dffc4410ee89193e1cb5a41989991bd77c61068da17e3156d136b7b0b3d8`。只在构建目录解包。使用 Modern UI 2、简体中文、Unicode 和 zlib 压缩。核心与 zlib 模块采用 [zlib/libpng 许可](https://nsis.sourceforge.io/License)，保留官方发行包中的完整 COPYING 文件，随安装版和 ZIP 放在 `docs/NSIS.txt`。文件 SHA-256 为 `388357c1215ff403c5ebde3a5ecd273e68f8b79a579996775245d1ee65442aba`。引导程序图案由本项目图标绘制代码生成。没有购买证书，安装程序和应用未进行代码签名。

## 原创资源

Mint 和 Orbit 是本工程独立创作的两个测试角色。[示例信息](docs/EXAMPLES.md)和 [CC0 1.0 正文](docs/CC0-1.0.txt)随包提供。它们由 tools/make_examples.py 的程序几何生成，没有使用第三方角色网格或贴图。生成的两份示例角色采用 [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/)。此条仅适用于示例角色。应用图标来自本工程独立绘制的柑橘图案。用户通过本地文件选择器导入的其他模型均遵照其各自的授权。
