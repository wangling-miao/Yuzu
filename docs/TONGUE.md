# 舌部跟踪

在“跟踪设置”里打开“舌部”，先用 Mint 或 Orbit 试试。让光线从前方照到脸上，嘴和下巴留在画面内。慢慢伸舌、向两边移、试着向上或向下，再收回。角色有对应形态键时，舌部会随画面连续移动。说话时误动可以单独关闭舌部，其他口型仍能使用。

## 如何判断动作

- 从同一帧的面部网格取得眼睛方向、嘴角和脸宽，按双眼连线校正旋转，取出嘴部周围的区域。网络输入为 64 × 64 RGB。它与表情模型分开编译，可在“跟踪设置”中选择运行设备。
- 网络预测可见性、伸出量、左右和上下分量，并估计嘴部中心、舌尖和嘴宽。运动来自连续回归值。程序不会用张嘴、嘴唇颜色阈值或某个表情分数代替舌部检测。
- 第一遍有足够证据时，用同一帧的水平反射再检查一次，变回原坐标后融合。两次检查仍算一帧。嘴唇合拢、估计的舌尖位于口腔深处等情况会降低或取消置信度。独立的 RGB 复核网络在训练时学习舌面位置。它认为证据不足时，只降低舌部可见性的分数，保留原网络的伸出量和方向。
- 连续两帧分数达到 0.94 时开始跟随。分数达到 0.90 且已定位整脸时，还有一条较慢的确认路径。需要连续三个独立画面，舌尖位移足够大、方向和回归值吻合，且校正头部旋转和尺度后位置稳定。复用同一帧不会累积证据。维持阈值为 0.79。伸出和收回分别使用时间常数 44 和 55 毫秒。手部关键点覆盖嘴部、头部偏转过大、光线极暗或跟踪失效时回到中立。脸、手和上半身都在本地处理。
- `tongueOut`、`tongueLeft`、`tongueRight`、`tongueUp` 和 `tongueDown` 均为可选形态键。左右按角色自身定义，动作镜像与预览镜像分开。详见[角色接入规范](AVATAR.md)。

单个普通摄像头看到的是投影。正对镜头与轻微向下尤其容易混淆。舌尖遮住嘴唇、牙齿遮住舌尖、光线不均或画面模糊时，可能漏检或判错方向。模型不能量出伸舌的实际距离，也无法还原藏在牙齿后的动作。

## 数据与许可

Stefan Murga 于 2019 年发布的 [RGB-D Tongue State Classification Dataset](https://doi.org/10.5683/SP2/5T2RD9) 第 1.0 版采用 [CC0 1.0](CC0-1.0.txt)。使用 Borealis 文件 73732 的 RGB 裁剪，原始 ZIP 共 727,581,831 字节，SHA-256 为 `7ce643ec603146901c36b00b6d84593432ff9f6e63b55caf801f8c7ad2a7851f`。常规安装、运行和编译都无需获取训练集。

| 用途 | 参与者编号 | 帧数 |
|---|---|---:|
| 训练 | 1、2、3、5、6、8、10、11、12、13、15、17 | 21,148 |
| 调参与验证 | 4、14 | 3,589 |
| 保留评估 | 7、9、16 | 5,494 |

每位参与者只进入一组。原始标签有闭口、开口、正面伸舌、左右、上下七类，没有连续角度和长度真值。训练用 74 个人工几何标记，通过双向光流取得约 2,104 个位置样本，另有 24 个嘴唇参考点。补充的程序生成图像覆盖不同长度、方向、舌宽、牙齿、唇形和遮挡。所有可见性复核训练都遵守相同的分组。训练未使用用户相机画面。原始照片、缓存和训练检查点均在仓库外。

Yuzu 的训练脚本、标注和随包模型按 AGPL-3.0-only 提供。源数据和下文用于观察的独立图片各自保留原许可。

## 0.5.0 的测试结果

### 公开的真人口部裁剪

在云端 Linux x64 使用 OpenVINO CPU，走程序的 C# 调用和 C++ 推理，按帧号差乘 33 毫秒重放，间隔限制在 33 至 99 毫秒内。同一人同一动作的一段画面连续处理，换人、换标签或帧号差超出 1 至 3 时重新开始。原始画面只有嘴部，因此这项检验跳过整脸定位。下表用平滑后的伸出量 ≥ 0.10 判断是否有输出。方向取位移较大的轴，水平和垂直位移都不足伸出量的 32% 时归为正面。

| 保留评估组的标注 | 帧数 | 有输出 | 方向也匹配 |
|---|---:|---:|---:|
| 闭口 | 706 | 16 次误触 | — |
| 开口未伸舌 | 871 | 54 次误触 | — |
| 正面 | 742 | 686 | 573 |
| 画面左 | 704 | 627 | 533 |
| 画面右 | 757 | 672 | 538 |
| 向上 | 937 | 812 | 747 |
| 向下 | 777 | 756 | 319 |

3,917 帧可见动作中有 3,553 帧跟随，2,710 帧方向也匹配。未伸舌的 1,577 帧中出现 70 帧误触，集中在 11 段，持续帧数的中位数为 4，最长 14 帧。相邻帧相互关联，不能把帧数当成独立试验次数。口部网络单帧处理时间中位数为 0.68 毫秒，P95 为 1.15 毫秒。该数字不含整脸模型、摄像头和显示延迟。

保留组的三位参与者都没有进入训练。首次评估早期模型时，3,584 帧跟随，2,645 帧方向也匹配，另有 109 帧误触。看到这组汇总结果后，继续在训练和验证组改进口部复核及光照适应。上表是同组复测，不能视为一次新的盲测。

把同组输入分别水平反射、调暗或模糊时，使用同样的准则。反射后按左右对调计分。相邻两帧伸出量变化的中位数为 0.016，P95 为 0.112。

| 变换 | 跟随 / 3,917 | 方向匹配 / 3,917 | 误触 / 1,577 |
|---|---:|---:|---:|
| 水平反射 | 3,553 | 2,710 | 70 |
| 亮度降至 42% | 3,538 | 2,710 | 66 |
| 水平 5 像素均值模糊 | 3,423 | 2,541 | 71 |
| 遮挡中央区域 | 0 | 0 | 0 |
| 亮度降至 3.5% | 0 | 0 | 0 |

### 合成头部与动作

将验证组的口部区域放到同一张程序生成的脸上，加入脸部定位、网格、嘴唇检查和重新裁剪。调整背景亮度以匹配口部时，2,552 帧可见动作中有 1,884 帧跟随，1,489 帧方向匹配，1,037 帧无舌动作没有误触。使用固定的明亮背景，口部与周围形成强反差时，只有 696 帧跟随，511 帧方向匹配，出现 4 帧误触。直接处理这一组口部裁剪时有 2,346 帧跟随，2,009 帧方向匹配，误触 0 帧。可见整脸定位和光照差异会显著影响结果。

冻结模型后，保留评估组的 5,494 帧也用同样方式做了合成复测。匹配亮度时 2,077 / 3,917 帧跟随，1,360 帧方向匹配，134 / 1,577 帧误触，其中 133 帧来自开口。误触集中在 9 段，最长 41 帧。强反差时只跟随 539 帧，方向匹配 319 帧，误触 0 帧。两组都能找到合成脸。拼接边缘、口部位置和合成头型并不对应原参与者，因此这里衡量的是定位和光照压力下的退化，无法直接推算真实相机的准确率。

另一组完全由程序绘制的输入经过真实的面部和口部网络。483 帧阶梯与干扰测试中，向下动作在 0、0.2、0.4、0.6、0.8、1.0、0.7、0.4、0 各停留五帧，最后一帧施加的伸出权重分别为 0、0.482、0.729、0.880、0.997、1、0.971、0.741、0.037。初次跟随和收回耗时分别为模拟时钟的 33 和 99 毫秒。横向动作的伸出量没有逐级递增，正面动作会混入垂直分量。另测张嘴、闭唇、露牙、微笑、眨眼和遮挡。

用向导相同的像素和 65 毫秒帧间隔，从小幅说话直接切到四个方向，分别核对动作镜像开关。[早期向导回归](https://github.com/wangling-miao/Yuzu/actions/runs/49896362457)发现，向画面右侧伸舌在镜像后应显示在左侧，分数 0.9359 低于快速启动门槛。先伸一半再移到这个位置时，跟踪已经启动。修正后从说话直接进入时，第三帧通过几何和连续性检查，按模拟时钟耗时 130 毫秒。另三个方向为 65 毫秒。测试还覆盖持续低置信度、时间戳重复、间断、位置跳变和两个方向信号矛盾。匹配亮度的保留组合成复测中，新增确认路径多跟随 8 帧。误触段数仍为 9 段，但总误触帧数从 130 增至 134，最长一段从 37 增至 41 帧。

720 帧连续运动覆盖正面、偏转和调暗三组画面。每组 144 帧可见动作里有 143 帧跟随，72 帧未伸舌的说话动作没有误触。水平运动的相关性峰值分别滞后 33、66、33 毫秒。这是按合成帧的时间戳计算的响应，尚未测量真实镜头到屏幕的总延迟。

### 独立公开图片

以下只报告本地 CPU 单帧观察。没有将这些照片用于训练、打包或持续集成。一个静止画面不能验证连续多帧的进入条件或动作精度。

| 来源 | 观察 |
|---|---|
| DQweny 的 [Tongue out](https://commons.wikimedia.org/wiki/File:Tongue_out.jpg)，作者放入公有领域 | 模型锁定后，用原始 320 × 240 摄像头照片经过整脸和口部网络。有眼镜和侧光，可见性分数 0.997，伸出量 0.597，水平 −0.013，垂直 −0.126。方向略向下，幅度偏小 |
| Anthonylightening 的 [Ursula person](https://commons.wikimedia.org/wiki/File:Ursula_person.jpg)，[CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/) | 等比缩到长边 640 像素。可见性 0.986，垂直 +0.584，方向与画面不符。水平翻转后能定位脸，但没有输出舌部 |
| Lezlie Rewatch 的 [Woman Sticking Out Tongue](https://commons.wikimedia.org/wiki/File:Woman_Sticking_Out_Tongue.jpg)，[CC0 1.0](CC0-1.0.txt) | 无完整面部。人工选择口部区域时可见性 0.997，垂直 −0.377 |
| Genusfotografen / Tommas Gunnarsson，Wikimedia Sverige 的 [Person with tongue sticking out](https://commons.wikimedia.org/wiki/File:Person_with_tongue_sticking_out.jpg)，[CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/) | 无完整面部。人工选择口部区域时可见性 0.998，垂直 −0.500 |
| j bizzie 的 [Sticking out tongue on tongue etc](https://commons.wikimedia.org/wiki/File:Sticking_out_tongue_on_tongue_etc_(photo_by_j_bizzie).jpg)，[CC BY 2.0](https://creativecommons.org/licenses/by/2.0/) | 640 × 640 近景，没有完整的脸。正常流程未启动舌部跟踪 |

对 DQweny 的同一张静态图再做五种平面旋转和水平反射，每种条件共 10 个输入。原亮度时有 10 个输入达到首次分数门槛，亮度降至 42% 和水平模糊时各 9 个，尺寸缩至 70% 时 4 个，亮度降至 3.5% 时为 0 个。这些只是同一张图的变化，画面旋转也不能代替转头。

单帧分数不等于实际成功率。人工选择区域的两张照片都只通过了局部测试，正常程序需要先定位面部。当前记录不包含私人摄像头、Intel NPU 或 AMD NPU 实机验收。

## 从头训练与复现

已用 Linux x64 云端 CPU、Python 3.12.16、PyTorch 2.8.0+cpu、NumPy 2.5.5、opencv-python-headless 4.13.0.92 与 ONNX 1.19.1 验证。没有使用 CUDA 训练。下列命令在仓库根目录运行，`../tongue-data` 为单独的工作目录。只有自行训练需要手动获取上述 ZIP。不同 CPU、线程配置和版本可能造成数值差异。

```sh
t=tools/tongue
d=../tongue-data
python "$t/dataset.py" "$d/source.zip" "$d/cache"
python "$t/train.py" "$d/cache" "$d/spatial" --spatial --epochs 50 --batch 96 --threads 4 --seed 482
python "$t/train.py" "$d/cache" "$d/pairs28" --spatial --paired --initial "$d/spatial/best.pt" --epochs 28 --batch 96 --threads 3 --seed 683
python "$t/train.py" "$d/cache" "$d/control24" --spatial --paired --broad --initial "$d/spatial/best.pt" --epochs 24 --batch 96 --threads 3 --seed 281
python "$t/export_model.py" "$d/spatial/best.pt" "$d/base.onnx" --paired "$d/pairs28/best.pt" --broad "$d/control24/epoch16.pt" --save-base "$d/paired25.pt"
python "$t/train.py" "$d/cache" "$d/surround24" --spatial --paired --broad --surround --initial "$d/paired25.pt" --threads 3 --batch 96 --epochs 24 --seed 1201
python "$t/verifier.py" "$d/cache" "$d/shape-1" --focus --fold -1 --epochs 26 --batch 96 --threads 3 --seed 907
python "$t/export_model.py" "$d/paired25.pt" "$d/candidate.onnx" --paired "$d/surround24/epoch24.pt" --verifier "$d/shape-1/epoch26.pt"
```

训练日志按轮累加，基础网络 50 轮约 2,328 秒，两组微调分别为 974 和 829 秒，光照扰动微调约 894 秒，复核器约 996 秒。这些时间不包括数据准备、对照实验和导出，部分实验会同时运行。训练阶段没有使用显卡，部署的 NPU 性能需单独测量。

第一次导出时，以 0.33 和 0.25 的比例依次插入两个微调分支的权重。保留基础网络后，另做 24 轮周围亮度和阴影扰动。最后再以 0.33 的比例合并。已核对从已有检查点重复导出的 72 个基础张量。在同一环境内再次导出的文件逐字节一致。最终 ONNX 共 1,448,987 字节，SHA-256 为 `7bc72b7b6ce889436f5c24215faf4f9ebe3debd403ba4cab28c2e487fe0af0a8`。

重新跑按人分组的复核器实验时，用以下命令。每次用训练组中的 8 人训练，另外 4 人检验。此对照针对复核器本身，不能换算为桌宠实用准确率。

```sh
for i in 0 1 2
do
  python "$t/verifier.py" "$d/cache" "$d/cv$i" --fold "$i" --epochs 26 --batch 96 --threads 3 --seed 907
  python "$t/verifier.py" "$d/cache" "$d/shape$i" --fold "$i" --focus --epochs 26 --batch 96 --threads 3 --seed 907
done
python "$t/cross_validate.py" "$d/cache" "$d/cv"
python "$t/cross_validate.py" "$d/cache" "$d/shape"
```

下表在原始图与反射图的平均对数优势达到 ln(4) 时计一次通过。运行时两个视角分别复核，负对数优势才会降低主网络分数。

| 复核器 | 闭口通过 / 2,724 | 开口通过 / 3,466 | 可见动作通过 / 14,958 | ROC AUC |
|---|---:|---:|---:|---:|
| 普通分类 | 577 | 193 | 11,756 | 0.8981 |
| 加入舌面位置监督 | 393 | 107 | 11,976 | 0.9425 |

完成[本机构建](BUILD.md)并设置原生库路径后，可用以下入口复测。前两组用例来自程序生成的完整头部，不需要数据集。其余用例读取本地缓存。把 CPU 改成 NPU 可明确要求 Intel NPU，设备不可用时会失败。

```sh
run_yuzu_test() {
  dotnet tests/Yuzu.Tests/bin/Release/net10.0/Yuzu.Tests.dll "$@"
}
m=assets/tongue-v1.onnx
run_yuzu_test --tongue-path build/models "$m" CPU
run_yuzu_test --tongue-sweep build/models "$m" CPU
run_yuzu_test --tongue-assay "$m" "$d/cache" validation CPU
run_yuzu_test --tongue-assay "$m" "$d/cache" test CPU
run_yuzu_test --tongue-stress "$m" "$d/cache" test CPU
run_yuzu_test --tongue-lit build/models "$m" "$d/cache" validation CPU
run_yuzu_test --tongue-context build/models "$m" "$d/cache" validation CPU
run_yuzu_test --tongue-lit build/models "$m" "$d/cache" test CPU
run_yuzu_test --tongue-context build/models "$m" "$d/cache" test CPU
```
