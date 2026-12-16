# Yuzu · 通用 Windows 3D 桌宠

用普通摄像头带动一个贴在桌面上的半身角色。支持头部转动、左右眨眼、连续说话口型、基础笑容、肩膀起伏、抬手和屈肘。**一次跟踪一人，所有视频处理都在本机完成。** 独立的 C# / WPF 程序，C++ 使用 OpenVINO。无需安装 Unity、Warudo、VRChat、Python 或 .NET SDK。

## 开始使用

1. 登录能访问本仓库的 GitHub 账号，打开 [Windows 构建记录](https://github.com/wangling-miao/anime-desktop-pet/actions/workflows/windows.yml)，选择绿色的成功构建。下载 **Yuzu-Setup-0.3.0-win-x64.exe** 和 **SHA256SUMS.txt**。也可以选择同一构建的 **Yuzu-win-x64.zip** 便携版。verification 包含验收日志和合成测试截图。
2. 核对摘要后双击安装程序。安装在当前 Windows 账户下，通常无需管理员权限。完成时可直接打开 Yuzu，也可以从开始菜单打开“Yuzu 桌宠”。安装过程不会打开摄像头或设置开机启动。选择便携版时，请完整解压到新目录，再双击 **Yuzu.exe**。
3. 首次启动可先选两个内置原创测试角色之一，或导入自己有权使用的 GLB / VRM 1.0。点“离线演示”可播放 8 秒的挥手、眨眼、转头和口型预览。屏幕会标明演示状态，不会启动摄像头或下载模型。也可运行 `Yuzu.exe --demo` 离线体验。
4. 点“打开摄像头”后选择普通彩色摄像头。确认看到本机预览。只在授权后访问视频设备，不申请麦克风。
5. 向导会检查架构、.NET、OpenVINO、CPU、显示适配器和 NPU。选择“完整手臂”“举手模式”或“只跟踪脸”。向导会校验所选模式的模型。默认使用 CPU，建议首次保持面部 30、上半身 15 帧上限。
6. 只跟踪脸可直接使用包内面部模型。另两种模式请先阅读模型许可并确认。首次使用上半身跟踪需要从 [Ultralytics 官方地址](https://github.com/ultralytics/assets/releases/download/v8.4.0/yolo11n-pose.onnx) 下载约 11.9 MB 的 YOLO11n-Pose，或在向导中导入相同文件。若面部模型损坏，向导也可从 [Google 官方地址](https://storage.googleapis.com/mediapipe-models/face_landmarker/face_landmarker/float16/1/face_landmarker.task) 修复。举手模式使用随包提供的 [Google 手掌模型](https://storage.googleapis.com/mediapipe-assets/palm_detection_lite.tflite)，损坏时可从这个官方地址修复。只获取缺失或校验不符的文件。详见[许可和使用限制](THIRD_PARTY.md)。
7. 点“开始跟踪”。正视镜头，睁眼闭嘴。完整手臂模式需要两侧肩膀、肘和手腕一起入镜，双手自然放下。点“开始校准”，等待 10 组独立样本。坐得近、肘不入镜时，直接在校准页选择“举手模式”，用脸完成校准。
8. 试着转头、眨眼、说话和逐侧抬手。用“啊、喔、乌、咿、抿唇”试试开合、圆唇、噘嘴、横拉和闭合，查看实时口型信号。确认动作符合预期后点“进入桌面”。成功设置会保存在本机，再次启动跳过向导。只有勾选“下次打开 Yuzu 时自动开启摄像头”才会在下次启动自动打开设备。

## 安装、更新与卸载

- **安装程序和应用未签名**。Windows 可能显示未知发布者或 SmartScreen 提示。请核对私有仓库、提交与下载摘要。不要关闭安全防护。可在下载目录运行 `Get-FileHash .\Yuzu-Setup-0.3.0-win-x64.exe -Algorithm SHA256`，与同次构建的 SHA256SUMS.txt 和 Actions 记录比对。
- 安装目录固定为 `%LOCALAPPDATA%\Programs\YuzuDesktopPet`，注册当前用户的开始菜单和卸载入口。安装助手为 NSIS Unicode 引导程序，会检查原生 x64 Windows 和系统版本。应用和推理运行库均为 x64。安装助手本身不联网。
- **升级或修复**前先在系统托盘退出 Yuzu，再运行新的安装包。安装版和便携版共用 `%LOCALAPPDATA%\YuzuDesktopPet` 中的设置与模型缓存。保留原先选择的外部角色路径，若原文件已移动，请重新导入。首次安装后从完成页打开不会自动启动摄像头，即使已有自动开启偏好。以后正常启动仍按你的选择执行。
- **卸载**时，退出 Yuzu，到 Windows 的“设置 → 应用 → 已安装的应用”找到“Yuzu 桌宠”，选择“卸载”。也可以运行安装目录里的 Uninstall.exe。卸载移除本次应用清单内的程序、内置资源、开始菜单快捷方式和卸载项。个人设置、模型缓存、外部角色和另放的文件保留。便携版没有卸载入口。
- 如果目标目录已有其他文件且无法确认属于 Yuzu，安装将停止。请先备份并将个人文件移到自己的目录，特别是卸载后保留的内容。请勿将自有角色覆盖到内置文件上。
- 安装和卸载均可用大写 `/S` 静默运行。静默安装不打开应用。非零退出码表示需要检查，静默卸载时还需等待临时卸载进程完成。

## 常用操作

| 目标 | 操作 |
|---|---|
| 移动、缩放 | 左键拖动角色，滚轮调整大小 |
| 置顶、穿透 | 右键角色或托盘图标。穿透不会跨重启保留 |
| 找回角色 | 双击托盘图标，解除穿透并停靠到主屏工作区右下角 |
| 暂停或恢复 | 托盘菜单点“暂停并关闭摄像头”或“打开摄像头” |
| 更换设备、重新校准 | 托盘中选择“重新运行设置向导” |
| 不开摄像头试动作 | 停止跟踪后右键点“播放离线演示”。用同一段预设动作核对不同角色 |
| 切换角色 | 右键菜单选择示例或“导入角色”。有问题的文件不会替换当前角色 |
| 完全退出 | 托盘菜单点“退出 Yuzu”，释放摄像头、推理请求及托盘图标 |

### 摄像头视觉口型

以睁眼、闭嘴、放松的面部作为基准。Face Landmarker 的表情系数与嘴角宽度、内唇间距一起控制口型，各通道连续变化。信号来自视频，无需麦克风或语音识别。程序不根据音频猜测字词，也不保证逐音素还原。摄像头看不清嘴唇或有遮挡时效果会受影响。看不到人时回到自然闭嘴。

两个内置示例都支持整套口型。只带 jawOpen 的兼容角色仍然可以张合。请在欢迎页查看所选角色具体支持的形态键。若从旧的基础试用包升级，建议在托盘中重新运行向导，采集自然嘴宽和压唇信号的基线。

### 近景举手与眨眼

- 举手模式适合笔记本摄像头的近景。面对镜头，先把左手举到脸旁、手腕高过肩膀，停留片刻，再放下。也可同时举双手。手掌检测在 CPU 上独立运行，最高 15 帧/秒。面部与上半身仍分别使用所选设备。
- 程序用可靠的 YOLO 手腕或手掌检测到的腕点触发有限角度的弯肘动作。看不见的肘部没有精确角度。举手模式按身体两侧分配手掌，遮挡、双手交叉、跨中线、多人入镜时可能暂停动作。放下双手再分别从身体两侧举起可以重新确认。要跟随实际肘部弯曲，请让双臂完整入镜，选择“完整手臂”并重新校准。
- 眨眼偏浅时，在最后一步点“校准闭眼”，正视镜头并轻闭双眼约一秒。展开“眨眼详情”查看本人双眼原始值和角色闭合幅度。角色左右按其自身区分。实际效果还取决于角色的眼睑形态和视角。
- 右键点“检查角色…”可用 Mint 对照手动选取的角色，查看颜色和完整幅度的左右闭眼。也可在应用目录运行 `Yuzu.exe --check-avatar "角色.glb"`，命令行检查不会开启摄像头、读取或修改设置、上传文件或保存图像。

### 左右和镜像

摄像头帧始终以原方向进入模型。“镜像预览”只翻转预览图像。“像镜子一样跟随”独立控制身体与脸部的左右交换，新用户默认开启，升级保留原有选择。向导最后两步和托盘都可切换。关闭时，举起自己的左手会驱动角色自身左手，出现在屏幕右边。打开后出现在屏幕左边。转头和歪头方向一起调整，俯仰不变。

### 数据与设备

- 摄像头仅通过 Windows MediaCapture 采集视频。每帧一次拷贝，在预览与各条推理队列之间共享。每条队列只保留最新一帧，最后一个使用者清空并归还缓冲区。无录像、遥测、远程推理或上传帧的实现。
- `%LOCALAPPDATA%\YuzuDesktopPet` 中存放校验过的模型、摄像头标识、设备选择、窗口位置、角色文件路径及校准数值。不会保存关键点序列或摄像头图片。导入的外部角色留在原位置，请勿移动。清空本地设置前先退出程序并自行备份。
- 面部和上半身各自选择 CPU 或 NPU，OpenVINO 只接受明确的 CPU 或 NPU。成功启动后显示编译模型报告的实际执行设备。缺设备、坏驱动、图编译失败均不偷偷改用 CPU。请在向导中手动改选 CPU，或参考 [Intel 官方驱动](https://www.intel.com/content/www/us/en/download/794734/intel-npu-driver-windows.html)。安装或更新驱动可能需要管理员权限和重启，本程序不会替你改驱动。
- 显示适配器和 WPF 渲染级别来自操作系统。WPF 是否使用硬件加速取决于系统与驱动。跟踪不使用 GPU 插件。可先将上半身上限调到 10 帧以降低负载。
- 目标为 x64 Windows 10 2004 及以上或 Windows 11。优先使用仍受支持的 Windows 11。NPU 额外依赖兼容的 Intel 硬件、系统和驱动。模型能导出或设备能被枚举，都不能证明可以在 NPU 上执行。

### 排错与能力范围

- 找不到摄像头时检查设备连接、系统相机隐私设置和“允许桌面应用访问摄像头”，关闭独占它的程序，再点“重新检测”。发生断连时会暂停，重新连接后从托盘恢复。程序不会擅自改用另一台设备。
- 若跟踪组件加载失败，请重新安装或完整解压便携版。校验失败的模型不会载入。网络不可用时可从其他联网设备保存上述官方文件，复制到本机后在向导选择“导入官方文件”。
- 面部根据 478 个关键点、表情系数和内唇间距估计。使用普通单目镜头，眨眼和微笑是估计值，可能受眼镜、逆光和侧脸影响。未实现手指、下半身或多人追踪。
- 上半身使用 YOLO11n-Pose 的鼻、肩、肘和腕关键点。二维投影无法确定前后深度，程序只做有限的前伸近似。遮挡或置信度不足时，对应关节缓慢回到中立。人物离开时不会保留最后一个动作。
- [角色制作与兼容说明](docs/AVATAR.md)列出了 GLB 2.0 和 VRM 1.0 支持范围。自定义着色器、透明叠层和超高面数模型会有差异。两个原创示例由 `tools/make_examples.py` 离线生成，采用 [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/)。查看[示例信息](docs/EXAMPLES.md)，或在欢迎页及托盘的“内置角色”中点“示例与许可”。

## 构建与测试

Windows 构建需要 PowerShell 7、VS 2022 / 2026 的 x64 C++ 工具、CMake（VS 2026 需要 4.2 或更新版本）、Python 3.12 和 .NET 10 SDK。执行 `pwsh -File tools/build.ps1`。本地构建脚本只在工程中创建输出，不执行安装或卸载，不改系统驱动。安装包、ZIP 和下载校验值均在 artifacts 目录。固定的 NSIS 3.13 只解包在临时构建目录，版本、许可和校验方法见 [第三方说明](THIRD_PARTY.md)。OpenVINO SDK 从官方 PyPI wheel 解包并验证 SHA-256。YOLO 权重仅用于测试，安装程序和 ZIP 均不含此权重。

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

在相同环境中，可把最后一条命令的两个参数替换为 `--verify-downloads` 来验证官方来源和安装路径，或替换为 `"$PWD/build/models" --soak 600` 进行十分钟连续合成回放。用 `"$PWD/build/models" --soak-near 600` 可复现近景手掌、姿态和面部三路并发测试，各阶段每 1.5 秒切换一次。
