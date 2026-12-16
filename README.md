# Yuzu · 通用 Windows 3D 桌宠

用普通摄像头带动一个贴在桌面上的半身角色。支持头部转动、左右眨眼、连续说话口型、基础笑容、肩膀起伏、抬手和屈肘。**一次跟踪一人，所有视频处理都在本机完成。** 独立的 C# / WPF 程序，C++ 使用 OpenVINO。无需安装 Unity、Warudo、VRChat、Python 或 .NET SDK。

## 开始使用

1. 登录有权访问本仓库的 GitHub 账号，打开 [Windows 构建记录](https://github.com/wangling-miao/anime-desktop-pet/actions/workflows/windows.yml)，选一次绿色的成功构建。在 Artifacts 中下载 **Yuzu-win-x64.zip**。另一个 verification 文件仅供查看合成测试记录。
2. 将整个 ZIP 解压到新的本地目录，保留 DLL、models、Characters 等目录，双击 **Yuzu.exe**。程序未签名，不要求管理员权限。请核对构建来源、制品摘要及压缩包里的 SHA256SUMS.txt。不要关闭系统安全防护。
3. 首次启动可先选两个内置原创测试角色之一，或导入自己有权使用的 GLB / VRM 1.0。点“离线演示”可播放 8 秒的挥手、眨眼、转头和口型预览。屏幕会标明演示状态，不会启动摄像头或下载模型。也可运行 `Yuzu.exe --demo` 离线体验。
4. 点“同意并检测”后选择普通彩色摄像头。确认看到本机预览。只在授权后访问视频设备，不申请麦克风。
5. 向导会检查架构、.NET、OpenVINO、CPU、显示适配器和 NPU。面部与上半身的模型都通过校验才能开始。默认使用 CPU，建议首次保持 30 / 15 帧上限。
6. 阅读模型许可并确认。首次使用上半身跟踪需要从 [Ultralytics 官方地址](https://github.com/ultralytics/assets/releases/download/v8.4.0/yolo11n-pose.onnx) 下载约 11.9 MB 的 YOLO11n-Pose，或在向导中导入相同文件。若面部模型损坏，向导也可从 [Google 官方地址](https://storage.googleapis.com/mediapipe-models/face_landmarker/face_landmarker/float16/1/face_landmarker.task) 修复。只获取缺失或校验不符的文件。详见[许可和使用限制](THIRD_PARTY.md)。
7. 点“启动本地推理”。向导确认两条管线各自返回首帧结果后，才进入校准。正视镜头，睁眼闭嘴、放松双肩、双臂自然下垂，向后坐一点，让双肩和手肘都入镜。等待 10 组独立样本。手肘不可见时会说明采用默认手臂中立角。可以在预览里看清双肘后点“上一步”，再点“开始校准”。
8. 试着转头、眨眼、说话和逐侧抬手。用“啊、喔、乌、咿、抿唇”试试开合、圆唇、噘嘴、横拉和闭合，查看实时口型信号。确认动作符合预期后点“进入桌宠”。成功设置会保存在本机，再次启动跳过向导。只有勾选“以后打开程序时自动启动这台摄像头”才会在下次启动自动打开设备。

## 常用操作

| 目标 | 操作 |
|---|---|
| 移动、缩放 | 左键拖动角色，滚轮调整大小 |
| 置顶、穿透 | 右键角色或托盘图标。穿透不会跨重启保留 |
| 找回角色 | 双击托盘图标，解除穿透并停靠到主屏工作区右下角 |
| 暂停或恢复 | 托盘菜单点“暂停并释放摄像头”或“启动摄像头” |
| 更换设备、重新校准 | 托盘中选择“重新运行设置向导” |
| 不开摄像头试动作 | 停止跟踪后右键点“播放离线演示”。用同一段预设动作核对不同角色 |
| 切换角色 | 右键菜单选择示例或“导入本地角色”。有问题的文件不会替换当前角色 |
| 完全退出 | 托盘菜单点“退出 Yuzu”，释放摄像头、推理请求及托盘图标 |

### 摄像头视觉口型

以睁眼、闭嘴、放松的面部作为基准。Face Landmarker 的表情系数与嘴角宽度、内唇间距一起控制口型，各通道连续变化。信号来自视频，无需麦克风或语音识别。程序不根据音频猜测字词，也不保证逐音素还原。摄像头看不清嘴唇或有遮挡时效果会受影响。看不到人时回到自然闭嘴。

两个内置示例都支持整套口型。只带 jawOpen 的兼容角色仍然可以张合。请在欢迎页查看所选角色具体支持的形态键。若从旧的基础试用包升级，建议在托盘中重新运行向导，采集自然嘴宽和压唇信号的基线。

### 左右和镜像

摄像头帧始终以原方向进入模型。“仅镜像摄像头预览”只翻转预览图像。“镜像角色动作”独立控制身体与脸部的左右交换，默认关闭。关闭时，举起自己的左手会驱动角色自身左手，出现在屏幕右边。打开后出现在屏幕左边。转头和歪头方向一起调整，俯仰不变。

### 数据与设备

- 摄像头仅通过 Windows MediaCapture 采集视频。每帧一次拷贝，在预览与两路推理之间共享。每条队列只保留最新一帧，最后一个使用者清空并归还缓冲区。无录像、遥测、远程推理或上传帧的实现。
- `%LOCALAPPDATA%\YuzuDesktopPet` 中存放校验过的模型、摄像头标识、设备选择、窗口位置、角色文件路径及校准数值。不会保存关键点序列或摄像头图片。导入的外部角色留在原位置，请勿移动。清空本地设置前先退出程序并自行备份。
- CPU 和 NPU 可以分别配置，OpenVINO 只接受明确的 CPU 或 NPU。成功启动后显示编译模型报告的实际执行设备。缺设备、坏驱动、图编译失败均不偷偷改用 CPU。请在向导中手动改选 CPU，或参考 [Intel 官方驱动](https://www.intel.com/content/www/us/en/download/794734/intel-npu-driver-windows.html)。安装或更新驱动可能需要管理员权限和重启，本程序不会替你改驱动。
- 显示适配器和 WPF 渲染级别来自操作系统。WPF 是否使用硬件加速取决于系统与驱动。跟踪不使用 GPU 插件。可先将上半身上限调到 10 帧以降低负载。
- 目标为 x64 Windows 10 2004 及以上或 Windows 11。优先使用仍受支持的 Windows 11。NPU 额外依赖兼容的 Intel 硬件、系统和驱动。模型能导出或设备能被枚举，都不能证明可以在 NPU 上执行。

### 排错与能力范围

- 找不到摄像头时检查设备连接、系统相机隐私设置和“允许桌面应用访问摄像头”，关闭独占它的程序，再点“重新检测”。发生断连时会暂停，重新连接后从托盘恢复。程序不会擅自改用另一台设备。
- 若提示“推理运行库不可用”，请重新完整解压同一份构建。校验失败的模型不会载入。网络不可用时可从其他联网设备保存上述官方文件，复制到本机后在向导选择“导入官方文件”。
- 面部根据 478 个关键点、表情系数和内唇间距估计。使用普通单目镜头，眨眼和微笑是估计值，可能受眼镜、逆光和侧脸影响。未实现手指、下半身或多人追踪。
- 上半身使用 YOLO11n-Pose 的鼻、肩、肘和腕关键点。二维投影无法确定前后深度，程序只做有限的前伸近似。遮挡或置信度不足时，对应关节缓慢回到中立。人物离开时不会保留最后一个动作。
- [角色制作与兼容说明](docs/AVATAR.md)列出了 GLB 2.0 和 VRM 1.0 支持范围。自定义着色器、透明叠层和超高面数模型会有差异。两个原创示例由 `tools/make_examples.py` 离线生成，采用 [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/)。查看[示例信息](docs/EXAMPLES.md)，或在欢迎页及托盘的“示例角色”中点“示例与许可”。

## 构建与测试

Windows 构建需要 PowerShell 7、VS 2022 / 2026 的 x64 C++ 工具、CMake（VS 2026 需要 4.2 或更新版本）、Python 3.12 和 .NET 10 SDK。执行 `pwsh -File tools/build.ps1`。脚本只在工程中创建输出，不改系统驱动。OpenVINO SDK 从官方 PyPI wheel 解包并验证 SHA-256。YOLO 权重仅用于测试，不进应用 ZIP。

私有 Actions 使用标准 Windows runner。可在 [工作流页面](https://github.com/wangling-miao/anime-desktop-pet/actions/workflows/windows.yml)手动触发，或在 main 提交信息中包含 `[windows]`。运行前请确认账户剩余包含额度。每次最多 15 分钟，制品保留 7 天，不创建公开 Release。

构建会直接检查生成的 ZIP。也可从同一提交的源码目录执行 `python tools/verify_package.py Yuzu-win-x64.zip --sha256 <GitHub 给出的摘要>`，使用 Python 3.12 即可。检查项目包括每个文件的摘要、x64 标头、运行库、模型清单、限定的两个角色及其口型、来源与授权。应用运行时不需要 Python。

原生与托管测试分别验证协议、真实 CPU 推理、坐标、人物左右、失踪归位、设备故障及下载校验。随后将 ZIP 解压到独立路径。GitHub 官方 Windows runner 会先不加参数启动程序，核对向导窗口能响应，关闭后无设置残留并正常退出。接着以打包后的 `Yuzu.exe --self-test` 注入程序化合成视频，验证向导、渲染和托盘退出。测试模式使用临时数据目录和合成相机，不能用来证明真实摄像头或 NPU 已验收。详见[验收记录与真机检查表](docs/VERIFICATION.md)。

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

在相同环境中，可把最后一条命令的两个参数替换为 `--verify-downloads` 来验证官方来源和安装路径，或替换为 `"$PWD/build/models" --soak 600` 进行十分钟连续合成回放。
