# 内置示例角色

这两份 3D 角色是 Yuzu 项目委托 OpenAI Codex 生成的原创样例。作者标注为 Yuzu 项目（OpenAI Codex 辅助创作）。角色版本 1.2.0。它们不使用第三方角色设计、网格、骨架、照片、外部贴图或声音。

| 资源 | 网格、绑定与贴图来源 | 1.2.0 改动 |
|---|---|---|
| Mint.glb | 铜色丸子头和薄荷色运动服。几何曲面、分段关节、纯色材质、面部形态键均由项目生成，无图片贴图 | 增加独立舌部形态键，双手各有 15 节可动指骨，采用分段绑定 |
| Orbit.glb | 黄色机器人。几何曲面、上半身蒙皮、关节、表情、顶点色及内嵌 2×2 PNG 均由项目生成 | 增加独立舌部形态键，双手各有 15 节指骨，所有指节都绑定到蒙皮 |

两者均始于本项目 v1.0 的程序几何。1.1.0 在独立眨眼、张合与微笑上增加了圆唇、噘嘴、左右横拉及压唇。源文件和生成方法见项目仓库的 [tools/make_examples.py](https://github.com/wangling-miao/Yuzu/blob/main/tools/make_examples.py)，亦可在对应构建的提交中查看。生成无需下载素材。版本、来源和许可还写在每个 GLB 的 asset 元数据中。

## 仅适用于这两个示例的许可

Mint.glb、Orbit.glb 的网格、骨架、形态键、材质和内嵌贴图均按 [CC0 1.0 Universal](https://creativecommons.org/publicdomain/zero/1.0/) 提供。在法律允许范围内，可免费复制、修改、再分发及商业使用，无需署名。完整法律文本见随包的 [CC0-1.0.txt](CC0-1.0.txt)，另有 [Creative Commons 官方原文](https://creativecommons.org/publicdomain/zero/1.0/legalcode.txt)。CC0 不授予商标权或专利权，不作担保。

本说明不扩展到程序源码、品牌、推理权重、运行库或用户自行导入的任何文件。其他组件的许可请查看 [THIRD_PARTY.md](../THIRD_PARTY.md)。
