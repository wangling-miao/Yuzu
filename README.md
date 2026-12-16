# Yuzu

<img src="assets/yuzu.svg" align="right" width="92" alt="Yuzu 柚子图标">

Yuzu 是一款 Windows 3D 桌宠。对着普通摄像头转头、眨眼、说话或挥手，桌面上的角色会跟着动。视频留在本机，不录制、不上传，也不使用麦克风。

[下载 Windows x64 版](https://github.com/wangling-miao/Yuzu/releases/latest) · [使用指南](docs/START.md) · [角色制作与导入](docs/AVATAR.md)

> **开发分支**　这里介绍正在验证的 0.5.0。上方下载链接仍指向已发布的 0.4.2。逐指、翻掌、舌部、分组切换设备和模型选择需使用开发版。

## 能做什么

- **表情和说话口型**　左右眼可单独眨动，嘴型会随嘴唇开合、拉宽、噘起和微笑连续变化。
- **近景手腕跟随**　手肘在画面外也可以试着挥手、托腮、遮脸。看得清肩、肘和手腕时，可切到“完整手臂”跟随屈肘和耸肩。
- **透明桌宠**　拖动角色换位置，滚轮调整大小，右键切换置顶和鼠标穿透。双击托盘图标就能找回角色。
- **手指和翻掌**　手指能跟随弯曲和伸直，手腕可以从掌心翻向手背。让五指和手腕都入镜，侧手或握拳时，被挡住的关节容易丢失。
- **舌部跟踪（试验）**　用摄像头估计看得见的伸出量和方向，支持收回。正对镜头与向下容易混淆。详见[模型与验证](docs/TONGUE.md)。
- **本地推理**　首次设置默认逐项试跑可用的 NPU。自动模式会将无法运行的模型交给 CPU。右键“计算设备”可单独切换面部、上半身和手部，“跟踪设置”还能为手指和舌部分别选设备。手动指定的设备无法运行时保留原设置。

> **AMD Ryzen AI NPU：尚未经实机测试。** 当前发布版不保证能用 AMD NPU，建议先使用 CPU。

## 下载、安装与首次使用

适用于 x64 Windows 10 2004 及以上版本，建议使用 Windows 11。运行库已随包提供，无需安装游戏引擎或开发工具。

1. 在 [Releases](https://github.com/wangling-miao/Yuzu/releases/latest) 下载 `Yuzu-Setup-版本号-win-x64.exe`，双击为当前用户安装。想用便携版，可将 `Yuzu-win-x64.zip` 完整解压后打开 `Yuzu.exe`。**程序未签名**，Windows 可能提示未知发布者。请核对下载来源和同页的 `SHA256SUMS.txt`。
2. 选择角色。先点“离线演示”就能看动作，无需摄像头或联网。准备好后点“打开摄像头”，选择设备，检查取景。
3. 笔记本近景建议选“手腕跟随”。首次跟踪手臂需要你确认许可，向导会从 [Ultralytics](https://github.com/ultralytics/assets/releases/download/v8.4.0/yolo11n-pose.onnx) 下载并校验约 11.9 MB 的 YOLO11n-Pose。也可以导入相同的官方文件。“只跟踪脸”可直接用随包模型。
4. 正视镜头，睁眼闭嘴，放松肩膀。完成校准后，先在脸旁举起一只手，露出手腕，再试着左右移动。确认方向后点“进入桌面”。

开发版可选 YOLO11n、s、m 三个姿态模型，约 11.9、40.0、84.0 MB。只需准备所选文件，建议先从轻量版开始。大模型可能让动作延迟增加。重新调姿势时可直接在托盘点“重新校准”。检查新版本可点“检查更新”，前往 GitHub 手动安装。

从 0.3.0 升级前，请在托盘退出 Yuzu。升级会保留设置和外部角色路径。原来选了“举手模式”的用户，请在托盘里点“改用手腕跟随”。[安装、升级和卸载说明](docs/START.md#安装更新与卸载)

## 界面与动作预览

<p align="center">
  <img src="docs/images/welcome.png" width="82%" alt="Yuzu 首次启动时的选角、隐私和离线演示入口">
</p>

<p align="center">
  <img src="docs/images/both.png" width="30%" alt="Mint 跟随合成相机里的双手">
  <img src="docs/images/chin.png" width="30%" alt="将手移到下巴时，Mint 的腕部向内转动">
  <img src="docs/images/cover.png" width="30%" alt="Orbit 的手掌从脸前遮住一只眼睛">
</p>

截图来自 Windows 版。Mint 的双手和托腮动作由合成画面驱动，Orbit 遮脸时使用离线检查姿势。右键点“检查角色…”，可以用同一组姿势对照不同角色。

## 导入角色

Yuzu 自带两个原创角色 [Mint 和 Orbit](docs/EXAMPLES.md)。也可以右键选择“导入角色”，打开自己有权使用、资源已内嵌的 glTF 2.0 `.glb` 或 VRM 1.0 文件。文件留在原位置。角色能做哪些动作，取决于骨骼、蒙皮和表情键。

[角色规范](docs/AVATAR.md)列出了坐标、骨骼别名、口型映射、纹理和材质限制。带 `jawOpen` 的旧角色可以继续张合嘴巴。

## 常见问题

**手为什么只会抬起？**  
“举手模式”会触发固定的弯肘动作。请选“手腕跟随”，先从脸侧举手，掌心朝向摄像头。单个镜头通过手掌大小、位置和轨迹估计前后距离。手指随手掌一起移动。双手长时间重叠、袖子较厚或角色手臂较短时，托腮和遮脸可能有偏差。

**动作方向反了怎么办？**  
想让角色像镜中人一样动，在托盘开启“像镜子一样跟随”。“镜像预览”单独控制摄像头画面。

**偏头时跟丢，或眼睛闭不紧？**  
短暂丢脸时会先保持姿势，再平滑回正。侧脸角度很大时可能看不清五官。试着把摄像头放到接近眼睛的高度，减少镜片反光，重新校准并试试“校准闭眼”。

**找不到 NPU 或摄像头？**  
NPU 加载失败时可明确选择“用 CPU 继续”。请检查 Windows 的摄像头隐私设置，关闭正在占用相机的应用后重试。[更多排错办法](docs/START.md#排错与能力范围)

## 构建

准备 Windows x64、Visual Studio C++ 工具、CMake、.NET 10 SDK、Python 3.12 和 PowerShell 7，在源码目录运行 `pwsh -File tools/build.ps1`。安装程序、便携包和校验清单位于 `artifacts`。

[构建说明](docs/BUILD.md) · [Windows 构建记录](https://github.com/wangling-miao/Yuzu/actions/workflows/windows.yml) · [自动化覆盖与真机检查表](docs/VERIFICATION.md)

## 许可

Yuzu 源码、构建脚本和图标采用 [GNU AGPL 第 3 版](LICENSE)（AGPL-3.0-only）。Mint 和 Orbit 采用 [CC0 1.0](docs/CC0-1.0.txt)。程序不附带 YOLO 权重。Google 模型、Ultralytics 权重、运行库和安装组件各自适用其许可，详见 [NOTICE](NOTICE) 和 [第三方说明](THIRD_PARTY.md)。自行导入的角色仍归其权利人所有。
