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
| 微笑 | happy | smile、joy、mouthSmile、mouthSmileLeft / Right | 可省略，忽略笑容信号 |

眼嘴使用 0 到 1 的 POSITION morph targets。GLB 请在 mesh.extras.targetNames 中保留与 targets 下标对应的名称，支持 sparse。骨骼和形态键必须确实作用于可见网格。单独的眼睑骨骼不能替代眨眼形态键。缺少必需项时会提示并保留当前角色。

## 几何、颜色与透明

单一内嵌 BIN、未压缩三角形、UV0、内嵌 PNG/JPEG，推荐贴图不超过 2048²。使用 baseColorFactor 或 baseColorTexture。平涂颜色和高光请烘焙进贴图或网格色块。优先实色或硬边透明，半透明叠层的顺序不保证准确。首版不复现 MToon、PBR 反射、节点着色器、布料、弹簧骨骼、物理碰撞或动画片段。不支持外链、Draco、Meshopt、KTX2、VRM 0.x。文件最多 64 MiB、22 万顶点、36 万三角形、1024 个图元、32 张图片且压缩图片合计最多 24 MiB。桌宠建议少于 3 万顶点。

### 颜色约定和回退

支持 COLOR_0 的 VEC3 与 VEC4，包括归一化整数。按 glTF 在**线性空间**逐通道计算 baseColorFactor × COLOR_0 × 解码后的 baseColorTexture。无纹理或无顶点色的因子视为 1。支持 KHR_materials_unlit，其他应用可以忽略该可选扩展，使用标准 PBR 基础色。支持 OPAQUE、MASK 与基础 BLEND，桌面叠加使用逐像素透明窗口。透明面交叉不保证绘制顺序。UV 建议限定在 0 到 1。

逐顶点变色使用每三角形采样的图集近似，纹理与渐变顶点色并用时细节可能损失。稳妥的回退是将颜色乘积烘焙为一张内嵌的 sRGB PNG，去掉 COLOR_0，把 baseColorFactor 设为白色并使用第一套 UV。硬边透明优先 MASK 或几何裁边。图片最长边 4096，解码总量不超过 2400 万像素。

## Blender 导出核对

选择 glTF Binary，导出蒙皮、形态键、材质与贴图，关闭额外骨骼影响和网格压缩。不要导出摄像头或测试辅助几何。重新打开 GLB 检查角色方向、闭眼、张嘴、微笑和双臂，再在应用中分别测试左右眨眼、抬手、屈肘和居中。若导入时缺少名称，先在 Blender 改名并重导出。
