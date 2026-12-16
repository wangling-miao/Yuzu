# 角色接入规范 v1

**推荐直接交付一个自包含的 glTF 2.0 二进制文件（.glb）。** 支持具有下列能力的 VRM 1.0 子集（.vrm）。不读取 .blend、FBX、Live2D 工程或外部资源。只在本地手动打开用户有权使用的模型。

## 坐标与休止姿势

- 米制，右手系，Y 向上，角色正脸朝 +Z，从 +Z 看向原点。左、右以人物自身为准，人物左手在画面右边。Blender 中建议角色朝向 −Y，导出时开启 +Y Up，再检查 GLB。
- 休止姿势用直立的 T、A 或自然垂臂，双臂不要交叉。头、上臂、前臂、手节点原点分别位于颈根、肩关节、肘、腕。眼睛睁开，嘴自然合上，形态键默认值为 0。导出前应用非均匀缩放。
- 以默认场景为准。支持标准蒙皮和分段父子节点。手臂按上臂 → 前臂 → 手逐级绑定。皮肤只用 JOINTS_0、WEIGHTS_0，每顶点 1 至 4 个非零权重，权重归一。单套蒙皮最多 512 个关节。支持 inverseBindMatrices。

## 命名

英文大小写不敏感，忽略空格、点、下划线与短横线。下表左侧示例对右侧同样适用，将 Left 或 L 换成 Right 或 R。无需专用配置。VRM 1.0 优先读取 VRMC_vrm.humanoid.humanBones 和 expressions.preset 的 morphTargetBinds。

| 含义 | 推荐名 | 兼容别名 | 缺失处理 |
|---|---|---|---|
| 头 | Head | head | 必需 |
| 颈 | Neck | 任意普通父节点 | 可省略，不单独驱动 |
| 左肩 | LeftShoulder | clavicle.L、LeftClavicle | 可省略，上臂根直接抬升 |
| 左上臂 | LeftUpperArm | upper_arm.L、LeftArm | 必需 |
| 左前臂 | LeftLowerArm | forearm.L、LeftForeArm、LeftElbow | 必需 |
| 左腕 | LeftHand | hand.L、wrist.L、LeftWrist | 必需，手指跟随手腕 |
| 左眼闭合 | blinkLeft | eyeBlinkLeft、blink.L、eyeBlink_L | 可用合并 blink 代替双眼 |
| 右眼闭合 | blinkRight | eyeBlinkRight、blink.R、eyeBlink_R | 同上 |
| 张嘴 | jawOpen | mouthOpen、aa、A | 必需 |
| 圆唇 | mouthFunnel | funnel | 可省略 |
| 噘嘴 | mouthPucker | pucker | 可省略 |
| 左侧嘴角横拉 | mouthStretchLeft | mouthStretch.L、mouthStretch_L | 可用单一 mouthStretch 代替两侧 |
| 右侧嘴角横拉 | mouthStretchRight | mouthStretch.R、mouthStretch_R | 同上 |
| 闭唇 | mouthClose | lipClose | 可省略 |
| 微笑 | happy | smile、joy、mouthSmile、mouthSmileLeft / Right | 可省略，忽略笑容信号 |

眼嘴使用 0 到 1 的 POSITION morph targets。GLB 请在 mesh.extras.targetNames 中保留与 targets 下标对应的名称，支持 sparse。骨骼和形态键必须确实作用于可见网格。单独的眼睑骨骼不能替代眨眼形态键。缺少必需项时会提示并保留当前角色。

## 手腕和脸部接触

- 保持上臂、前臂和腕节点处于实际关节中心。让手掌顶点主要跟随 Hand 或其后代，手指可以有独立骨骼。当前按掌面整体旋转，保留手指的静态姿势。手腕节点若没有对应网格，手臂会动，但手掌无法独立转向。
- 角色加载时根据静息网格和形态键估计眼、嘴、下巴和面部前沿。腕到指尖的朝向、掌面宽度与厚度来自手节点及后代控制的顶点。用几何和骨架比例回退，不依赖特定节点编号、材质名或角色名。不要把大件手持道具焊入用于估计掌面的手部网格。
- 腕点目标在角色空间中受两段实际骨长和肩肘活动范围约束。上臂和前臂过短、头部很大时，角色的手可能只够到下半张脸。托下巴使用掌面与脸部边界的近似接触，不能保证每一组模型、视角、发型或衣物都零穿插。面部和手掌建议用 OPAQUE 或 MASK。
- 在托盘中选“检查角色…”，对比“手掌移到脸前”和“手掌托住下巴”，再用“离线演示”看连续动作。检查手臂长度、腕部接缝、手掌正侧和前后遮挡。这些操作不打开摄像头。

## 视觉口型接口

以下为扩展口型约定。提交 9d9915f 的首个基础试用包仅驱动开合与微笑，新增键需使用扩展口型构建。所有键以**自然闭嘴、嘴角放松**的 Basis 为参照。形态键相对 Basis 相加，每项权重 0 到 1，静息时全部为 0。

- jawOpen 负责下颌与嘴部的垂直开合。仅支持此键的旧角色仍可张合。
- mouthFunnel 使唇缘外翻、嘴角内收，形成圆形轮廓。保留中间可见的口腔，让 jawOpen 控制张开的主要幅度。
- mouthPucker 向内收拢并沿 +Z 微微前突。尽量保持接近闭合。与 mouthFunnel 同时存在时会限制两者总量。
- mouthStretchLeft 和 mouthStretchRight 分别向角色自身的左、右拉伸相应半侧嘴角，朝上偏移主要由 smile 或 happy 负责。也可只交 mouthStretch 对称拉伸，双侧键优先。避免同时雕刻两套相同的位移。
- mouthClose 只作唇缘压合或收紧的微调。无需在闭合基础上将上下唇互相穿过。静息闭嘴时此键可以保持 0。闭唇动作会抑制张口，允许轻微噘嘴及微笑。

建议预览 Basis、jawOpen 0.7、jawOpen 0.35 + mouthFunnel 0.7、mouthPucker 0.8、jawOpen 0.15 + 双侧横拉 0.7、mouthClose 0.7，以及分别与 blinkLeft 和 blinkRight 混合。口型来源为摄像头的 Face Landmarker 系数和脸部关键点，不读取麦克风，不进行语音转写或单字音素判定。

## 几何、颜色与透明

单一内嵌 BIN、未压缩三角形、UV0、内嵌 PNG/JPEG，推荐贴图不超过 2048²。使用 baseColorFactor 或 baseColorTexture。平涂颜色和高光请烘焙进贴图或网格色块。优先实色或硬边透明，半透明叠层的顺序不保证准确。首版不复现 MToon、PBR 反射、节点着色器、布料、弹簧骨骼、物理碰撞或动画片段。不支持外链、Draco、Meshopt、KTX2、VRM 0.x。文件最多 64 MiB、22 万顶点、36 万三角形、1024 个图元、32 张图片且压缩图片合计最多 24 MiB。桌宠建议少于 3 万顶点。

### 颜色约定和回退

支持 COLOR_0 的 VEC3 与 VEC4，包括归一化整数。按 glTF 在**线性空间**逐通道计算 baseColorFactor × COLOR_0 × 解码后的 baseColorTexture。无纹理或无顶点色的因子视为 1。支持 KHR_materials_unlit，其他应用可以忽略该可选扩展，使用标准 PBR 基础色。支持 OPAQUE、MASK 与基础 BLEND，桌面叠加使用逐像素透明窗口。透明面交叉不保证绘制顺序。UV0 采用 glTF 左上原点，V 向下，建议限定在 0 到 1。图集分块沿用原始 UV 坐标，纯白 baseColorFactor 不覆盖内嵌纹理。选择“检查角色…”可用 Mint 对照自然睁眼、闭眼、低头、抬手、遮脸和托腮。

逐顶点变色使用每三角形采样的图集近似，纹理与渐变顶点色并用时细节可能损失。稳妥的回退是将颜色乘积烘焙为一张内嵌的 sRGB PNG，去掉 COLOR_0，把 baseColorFactor 设为白色并使用第一套 UV。硬边透明优先 MASK 或几何裁边。图片最长边 4096，解码总量不超过 2400 万像素。

## Blender 导出核对

选择 glTF Binary，导出蒙皮、形态键、材质与贴图，关闭额外骨骼影响和网格压缩。不要导出摄像头或测试辅助几何。重新打开 GLB 检查角色方向、闭眼、张嘴、微笑和双臂，再在应用中分别测试左右眨眼、抬手、屈肘和居中。若导入时缺少名称，先在 Blender 改名并重导出。

从零构造的[独立 Blender 参考脚本](https://github.com/wangling-miao/anime-desktop-pet/blob/main/tests/blender_fixture.py)展示了完整的 T 姿势骨架、四个基础形态键和五个扩展口型键。复现命令见[验收记录](VERIFICATION.md)。也可以在向导导入模型后点击“离线演示”，在不开摄像头的情况下检查单侧挥手、眨眼和各个嘴型。
