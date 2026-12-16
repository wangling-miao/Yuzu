# 视觉舌部跟踪

这是开发中的本地功能。打开“手指与舌部”可启用或关闭，旧角色没有对应表情也能眨眼和说话。使用 Mint 或 Orbit 可以检查角色的舌头是否能动。先对准镜头，尽量让嘴部清晰，再慢慢从中间伸舌、移向左右并收回。不需要麦克风。

## 输入和输出

面部网格只负责定位。每帧取同一张画面，按双眼方向校正旋转，从嘴角间距和脸宽计算口部区域。裁剪太小、转头幅度太大或区域超出画面时停止采样。局部网络独立估计可见性、伸出量、水平和垂直方向，还估计嘴部中心、舌尖和嘴宽。可见性分数只用于判断是否采信，三个连续值来自单独的回归输出。两个连续观测才开始驱动。手指遮住嘴部、画面过暗或跟踪中断时平滑收回。

方向与长度描述的是图像上的投影。舌头正对镜头时有透视缩短，向下与正面尤其容易混淆。模型不能知道牙齿后方的姿态，也不输出真实伸出距离。唇形、张嘴、牙齿和舌部的视觉线索有时会重叠。建议在自己的光照条件下试用。可用形态键和镜像约定见 [角色规范](AVATAR.md)。

## 数据来源与许可

训练采用 Stefan Murga 的 [RGB-D Tongue State Classification Dataset](https://doi.org/10.5683/SP2/5T2RD9)，2019，Borealis，[CC0 1.0](CC0-1.0.txt)。取文件 73732 的原始 ZIP，727,581,831 字节，SHA-256 为 `7ce643ec603146901c36b00b6d84593432ff9f6e63b55caf801f8c7ad2a7851f`。只用匿名 RGB 嘴部裁剪。原始数据和中间缓存都留在仓库外，运行程序或常规构建无需下载数据。没有使用用户相机素材或外部角色。

- 按参与者分组，共 30,231 帧。训练组 1、2、3、5、6、8、10、11、12、13、15、17 有 21,148 帧。验证组 4、14 有 3,589 帧。保留测试组 7、9、16 有 5,494 帧。
- 原始标注只有闭口、开口和五种舌部状态。训练脚本另有 74 个训练组几何标记和光流传播，结合随机方向、长度、牙齿、唇形和遮挡生成的样本。连续程度没有逐帧实测真值。
- Yuzu 自行实现网络与训练程序。代码、几何标记及导出的 `assets/tongue-v1.onnx` 按 AGPL-3.0-only 提供。原始 CC0 数据的许可不变。

## 重建与验证

使用 Python 3.12、PyTorch 2.8.0 CPU、NumPy 2.5.5、opencv-python-headless 4.13.0.92 和 ONNX 1.19.1。以下命令从仓库根目录运行，数据与训练输出使用仓库外的专用目录。不同编译环境、线程数和浮点顺序会影响训练结果。构建时会核对随源码提供的模型摘要，见 `src/Yuzu.Core/models.json`。

```sh
python tools/tongue/dataset.py ../tongue-data/source.zip ../tongue-data/cache
python tools/tongue/train.py ../tongue-data/cache ../tongue-data/model --spatial --epochs 50 --batch 96 --threads 4 --seed 482
python tools/tongue/export_model.py ../tongue-data/model/best.pt ../tongue-data/candidate.onnx
dotnet run -c Release --project tests/Yuzu.Tests -- --tongue-assay ../tongue-data/candidate.onnx ../tongue-data/cache validation CPU
```

最后一步需要已编译的 Yuzu 原生库以及 OpenVINO。可以把最后一个参数改为 NPU 强制测试 Intel NPU。没有设备或编译失败时会报错。此处重放的是公开的口部裁剪，不能验证从整张脸定位嘴部的准确率、摄像头延迟或 NPU 性能。

## 第一轮验证

开发机上的 50 轮候选模型使用 64 × 64 RGB 输入，训练参数共 267,611 个，固定形状 ONNX 导出只含卷积、线性层、展平和激活等基础算子。真实 CPU 通过 C# 和 C++ 接口按 33 ms 时间戳重放验证集，逐段清空状态。平滑后识别到 2,371 / 2,552 个有舌帧，方向匹配 1,935 帧。无舌的 1,037 帧有 8 帧误触。向下仅匹配 200 / 503 帧。额外 32 轮候选虽然检出 2,399 帧，误触也增至 21 帧，暂未采用。这里的数值只描述这两个验证组。
