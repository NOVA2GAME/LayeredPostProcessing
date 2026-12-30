# LayeredPostProcessing 架构设计规格书

**设计结论**　使用一台 Base Camera 和一个 `ScriptableRendererFeature`，由原生 URP `Volume` 中的 4 个独立组件驱动。场景照常执行自身的 Volume 后处理，特效颜色离屏捕获并经私有 `SeedDepth` 硬件深度保留 3D 遮挡，独立计算 Bloom、调色与固定色调映射后再合回主画面；热扭曲作为可选通道仅记录 UV 偏移。无需修改 URP 源码，无需替换项目既有特效母 Shader。

| 项目 | 约定 |
| :--- | :--- |
| 版本基准 | Unity 2022.3 LTS（`2022.3.53f1c1`）、C# 9.0、URP `14.0.11` |
| 已验证环境 | Universal Renderer（Forward 及真实项目 Deferred + 第三方 Feature 管线）、Linear 工作空间、HDR 中间颜色、SDR 显示输出、Windows D3D11 |
| 包与程序集 | `cn.nova2.layeredpostprocessing`，运行时 `Nova.LayeredPostProcessing`，编辑器 `Nova.LayeredPostProcessing.Editor` |
| 工程边界 | `Assets/LayeredPostProcessing/` 为纯净可分发 UPM 包；`Assets/LayeredPostProcessingLab/` 存放本规格、对照场景、测试资产与自动化测试 |
| 当前状态 | 单相机离屏分层核心架构、原生 Volume 驱动、私有 `SeedDepth` 深度、`AdditiveOnly` 兼容模式、`LayeredVFXColorAdjustments` 及 10 组 35 项 Lab 验证与 EditMode/PlayMode 自动化测试均已落地并通过 |

---

## 1. 背景问题与设计目标

### 1.1 跨场景特效表现不一致的根因

URP 默认将场景物体与透明特效绘入同一颜色缓冲。进入主后处理时，Bloom 只能按像素亮度提取高光，Color Grading / LUT / Tonemapping 则作用于整帧合成结果，无法从混合后的 RGB 还原每个特效的原始能量。因此同一颗火球在冷色高泛光的夜景里可能发蓝、光晕过曝，在强曝光暖调场景里又可能丢失火芯层次。修改相机 `Volume Layer Mask` 只会改变整台相机采用的 Volume，无法将特效与场景分离。

本架构在场景后处理之前将特效分离至独立离屏 RT，在场景主后处理完成后再对特效独立执行 Bloom、调色与固定色调映射并合回主画面：
- 场景继续享有各自独立的 Volume（Bloom、曝光、白平衡、LUT、Tonemapping）；
- 特效仅读取挂在场景/全局 Volume 上的 `Nova / Layered VFX` 独立组件，彻底不受场景后处理差异污染，同时允许按需针对特定关卡或区域用局部 Volume 微调特效参数。

### 1.2 核心设计目标与适用边界

- **跨场景一致性**　固定相机、分辨率、材质输入、动画时间、遮挡与特效 Volume 参数，只切换场景 Volume 的 Bloom、曝光、色滤、LUT 或 Tonemapping 时，特效的预乘颜色、覆盖率、独立光晕与映射贡献保持像素级一致。
- **开箱兼容既有特效管线**　默认同时捕获 `VFXColor` 与标准 URP 透明 `LightMode`（`UniversalForward`、`UniversalForwardOnly`、`SRPDefaultUnlit`）；提供 `Coverage` 与 `AdditiveOnly` 两种合成模式，兼容未分离 Alpha 混合的老式粒子，免改母 Shader 即可零黑边接入。
- **稳定 3D 遮挡（Forward / Deferred 统一）**　通道 2（颜色）与通道 3（扭曲）均采用从 `_CameraDepthTexture` 还原的私有单采样硬件深度（`SeedDepth`），避免直接借用 `cameraDepthTargetHandle` 在 Deferred、第三方后处理 Feature（如体积云/自定义后处理）或降分辨率下的失效与污染。
- **按需扩展与自动回收**　4 个 Volume 组件（`Bloom`、`ColorAdjustments`、`ToneMapping`、`Distortion`）相互独立、默认休眠；热扭曲首次激活时才惰性分配相关 RT，停用或旁路连续空闲 60 帧后自动释放显存；调色直接合并进合成 Pass（0 额外 RT、0 额外 DrawCall）；提供 `LayeredPostProcessingFeature.GlobalEnabled` 供对象池在 0 活跃特效或纯 UI 界面一键旁路 Game 相机（不影响 Scene View 预览）。
- **已知边界**　背景、遮挡、材质受光、雾、后续全屏处理与显示截断仍会影响最终观感；整层合成无法重建跨层透明前后穿插排序（需与玻璃精确穿插的粒子留在通道 1）；带像素几何位移的场景后处理（如 Lens Distortion）可能造成场景与深度错位，须统一坐标变换后再验收。

---

## 2. 三路分流与帧内调度

### 2.1 特效三路分流

| 通道 | 典型内容 | 过滤与输出 | 参与的后处理 |
| :--- | :--- | :--- | :--- |
| 1 · 场景直绘 | 正片叠底（`Multiply`）、反向减法（`RevSub`）、普通非发光烟尘、须与玻璃穿插排序的粒子 | 保留在主 Renderer 的 `Transparent Layer Mask` 内，按原队列绘入场景颜色 | 场景 Volume |
| 2 · 独立颜色 | HDR 火焰、火星、刀光、激光、能量球、常规透明发光粒子 | `LayeredVFX` 层；`LightMode` 为 `VFXColor` / `UniversalForward` / `UniversalForwardOnly` / `SRPDefaultUnlit`；写入 `VFXColorRT` | `LayeredVFXBloom`、`LayeredVFXColorAdjustments`、`LayeredVFXToneMapping` |
| 3 · 热扭曲（可选） | 热浪、冲击波、空气折射 | 同一 `LayeredVFX` 层；`LightMode = VFXDistortion`；写入低分辨率 `DistortionRT` | `LayeredVFXDistortion`（仅提供 UV 偏移，不提取亮度） |

一个 Prefab 或单材质可同时承载多个通道：例如火球落地阴影留在场景层（通道 1），火焰与热浪可放在同一材质的 `VFXColor` 与 `VFXDistortion` 两个 Pass 中，在捕获阶段分别由两次 `DrawRenderers` 捕获。

### 2.2 渲染时序

```mermaid
flowchart TD
    Scene["URP 不透明物体、天空盒、透明物体与通道 1"] --> Capture["CaptureEvent (默认 500)\nSeedDepth -> 捕获 VFXColorRT\n(可选) SeedDepth -> 捕获 DistortionRT"]
    Capture --> Post["550 · URP 场景主后处理（关闭时沿用当前颜色）"]
    Post --> Bloom["CompositeEvent (默认 600)\n按需计算独立 Bloom"]
    Bloom --> Mode{"CompositeEvent (默认 600)\n当前相机的合成与扭曲路径"}
    Mode -->|仅颜色| Direct["ColorAdjust + ToneMap\n直接硬件混合回 Camera\n(Coverage / AdditiveOnly)"]
    Mode -->|仅扭曲| Warp["复制 Camera 至 SourceColorRT\n再扭曲写回 Camera"]
    Mode -->|SceneAndVFX| Both["先合成至 SourceColorRT\n再统一扭曲写回 Camera"]
    Mode -->|SceneOnly| Background["先扭曲 Camera 至 SourceColorRT\n再将特效合成写回 Camera"]
    Mode -->|GlobalEnabled=false 或无可见特效层| Final["600+ · URP FinalPost (FXAA/升频) 或 FinalBlit"]
    Direct --> Final
    Warp --> Final
    Both --> Final
    Background --> Final
```

**事件号决定阶段，同一阶段的先后由入队顺序决定。**

1. **前置深度请求（`BeforeRenderingTransparents = 450`）**：当 `CaptureEvent >= 450` 时，先入队零绘制的 `LayeredVFXDepthRequestPass` 声明 `ScriptableRenderPassInput.Depth`，促使 URP 将 `CopyDepth` 排在 `449`（不透明与天空盒合并之后、主场景透明物体与常规软粒子 `450` 之前），避免主场景软粒子读到过期深度。
2. **`CaptureEvent`（默认 `AfterRenderingTransparents = 500`）**：先通过 `SeedDepth` 从 `_CameraDepthTexture` 还原私有单采样深度 `VFXDepthRT`，降分辨率时同步 `_ScreenParams`/`_ScaledScreenParams`/`_ScreenSize` 后绘制通道 2 至 `VFXColorRT`（绘制后立即恢复相机值）；若当帧 `LayeredVFXDistortion` 激活，同样通过 `SeedDepth` 还原 `DistortionDepthRT` 并绘制通道 3 至 `DistortionRT`。
3. **场景主后处理（`BeforeRenderingPostProcessing = 550`）**：URP 原生 `PostProcessPass` 仅处理主场景与通道 1，输出场景色 `S`。
4. **`CompositeEvent`（默认 `AfterRenderingPostProcessing = 600`）**：依次按需执行 `BloomPass`、`CompositePass` 与 `DistortionApplyPass`。若 `CompositeEvent > 600` 或 `CaptureEvent > CompositeEvent`，编辑器报错且运行时自动回退为安全值（`CompositeEvent` 钳位不晚于 `600`），避免开启 FXAA 时错过 `FinalPost` 输出。
5. **URP `FinalPost` / `FinalBlit`（`600+`）**：负责 FXAA、升频与最终输出；插件入队早于内置 `FinalPost`，因此特效天然享受 FXAA 且不做二次显示编码。

> **URP 14.0.11 的 Event `600` 约束**　`UniversalRenderer.Setup` 依赖 `pass.renderPassEvent == RenderPassEvent.AfterRenderingPostProcessing`（`600`）决定是否保留主后处理缓冲结果。切勿将后半段默认事件推到 `601`，否则可能破坏主后处理留存并晚于 `FinalPost`（FXAA / 升频）。

### 2.3 通道路径与全屏绘制矩阵

下表以 `Camera` 表示当前相机颜色，`Temp` 表示全屏单采样临时颜色纹理 `SourceColorRT`（独立 Bloom Mip 链与 `SeedDepth` 另计）。

| 有颜色 | 有扭曲 | 扭曲范围 | 第一次全屏绘制 | 第二次全屏绘制 |
| :--- | :--- | :--- | :--- | :--- |
| 否 | 否 | 无 | 旁路（跳过全部插件 Pass） | 无 |
| 是 | 否 | 无 | 输出特效贡献（含调色与映射），硬件混合回 `Camera` | 无 |
| 否 | 是 | 任意 | （内部/Lab 校验路径）复制（MSAA 时同步 Resolve）`Camera` 至 `Temp` | 扭曲 `Temp` 写回 `Camera` |

> 说明：业务运行时默认始终开启颜色通道（`hasColor = true`）；“仅扭曲”分支为内部及 Lab 单独校验扭曲链路时保留的调度路径。
| 是 | 是 | `SceneAndVFX` | 读 `Camera`（MSAA 时先 Resolve 至 `SecondaryColorRT`）合成至 `Temp` | 扭曲 `Temp` 写回 `Camera` |
| 是 | 是 | `SceneOnly` | 读 `Camera`（MSAA 时先 Resolve 至 `SecondaryColorRT`）扭曲至 `Temp` | 读 `Temp` 合成写回 `Camera` |

---

## 3. 渲染数学与 Shader 规范

### 3.1 颜色、覆盖率与双合成模式

`VFXColorRT` 采用线性 `R16G16B16A16_SFloat`（不支持时回退 `R32G32B32A32_SFloat`），每帧清零为 `(0, 0, 0, 0)`。RGB 累积预乘颜色贡献 `V`，Alpha 累积覆盖率 `A ∈ [0, 1]`。

```text
普通透明    V' = c × a + V × (1 − a)    A' = a + A × (1 − a)
预乘透明    V' = ca    + V × (1 − a)    A' = a + A × (1 − a)
纯加法      V' = e     + V              A' = A
```

`LayeredPostProcessingFeature.CompositeBlendMode` 提供两种合成策略：

| 模式 | 合成公式 | 硬件直混 Pass | 适用场景 |
| :--- | :--- | :--- | :--- |
| `Coverage`（默认） | `C = F + S × (1 − A)` | `Blend One OneMinusSrcAlpha, Zero One` | 同时包含半透明遮挡粒子与已分离 Alpha 的加法粒子 |
| `AdditiveOnly` | `C = F + S`（忽略 `A`） | `Blend One One, Zero One` | 兼容未分离 Alpha 的老式 Additive 粒子，零改 Shader、彻底无黑边 |

在 `Coverage` 模式下，透明队列材质应遵循以下 `Blend` 约定（均保持 `ZWrite Off`）：

| 材质类型 | 必需 `Blend` 指令 | 说明 |
| :--- | :--- | :--- |
| 标准 Alpha | `Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha` | 输出 `(c, a)` |
| 预乘 Alpha | `Blend One OneMinusSrcAlpha, One OneMinusSrcAlpha` | 输出 `(c × a, a)`，避免二次预乘 |
| Alpha 控制强度的加法 | `Blend SrcAlpha One, Zero One` | 禁止提高覆盖率 `A`，防止压黑背景 |
| 已含强度的加法 | `Blend One One, Zero One` | 累加发光量，目标覆盖率不变 |
| 完全覆盖或镂空 | `Blend One Zero` | 先 `clip`，保留片元输出 `A = 1` |

### 3.2 独立 Bloom（`LayeredVFXBloom`）

输入仅取 `VFXColorRT.rgb`，不读场景色或场景 Volume 参数。输出 `B` 为纯发光贡献，不改变覆盖率 `A`。

1. **非有限值清洗与预过滤**：使用 URP Core 位级 `SanitizePositiveFinite` 清洗 `NaN`/`Inf`/负值（避免 D3D11 FXC 优化掉 `isnan`/`isinf`），再按 `ClampMax` 截断。面板 `Threshold` 经 `Mathf.GammaToLinearSpace` 转线性 `t`，软膝宽度固定 `SoftKnee = 0.5`（`k = 0.5 × t`，与 URP 原生一致）。`HighQualityFiltering = true` 时启用 4-tap Karis 加权预过滤。
2. **多级滤波链**：Bloom Mip 链优先采用 `B10G11R11_UFloatPack32`（4 B/px，不支持时回退 `R16G16B16A16_SFloat`）。起始分辨率可选 `Half` / `Quarter`，级数受 `MaxIterations` 与“下级任一边不小于 2 像素”双重钳位；仅 1 级时直接使用预过滤输出。`Scatter` 映射到 `[0.05, 0.95]`。
   - `HighQualityFiltering = true`：13-tap 降采样 + 9-tap Tent 升采样；
   - `HighQualityFiltering = false`：Dual Kawase 5-tap 降采样 + 8-tap 升采样。
3. **强度与染色**：合成入口将最终升采样结果乘以 `Intensity × Tint.linear`。`Intensity <= 0` 或未激活时跳过整条 Bloom 链并置 `B = 0`。

### 3.3 独立调色（`LayeredVFXColorAdjustments`）

直接合并于 `LayeredVFXComposite.shader`，**0 额外 RT、0 额外 DrawCall**，在独立色调映射之前作用于 `H = min(V + B, HALF_MAX)`。未添加或全部为默认值时走零开销跳过分支。

所有运算均严格满足 **`0 -> 0` 连续不抬灰**（防止空离屏像素在合成时给整屏蒙灰，也避免光晕边缘硬截断）：
1. **曝光（`PostExposure`）**：`color *= exp2(clamp(PostExposure, -16, 16))`。
2. **零点锚定对比度（`Contrast ∈ [-100, 100]`）**：以线性中灰 `0.18` 为枢轴，指数 `e = pow(2, Contrast / 100)`（范围 `[0.5, 2.0]`），`color = PositivePow(max(color, 0) / 0.18, e.xxx) * 0.18`。
3. **线性滤色（`ColorFilter`，HDR）**：`color *= max(ColorFilter.linear, 0)`。
4. **饱和度（`Saturation ∈ [-100, 100]`）**：`luma = Luminance(color)`，`s = Saturation / 100 + 1`，`color = max(luma + (color - luma) * s, 0)`。

### 3.4 独立固定色调映射（`LayeredVFXToneMapping`）

对调色后的特效能量执行固定映射 `F(p) = T(Adjust(V(p) + B(p)))`，全部模式严格满足 `T(0) = 0`，完全独立于场景曝光与 LUT：

| 模式 | 行为 |
| :--- | :--- |
| `None`（默认） | 线性直出，适合已控亮度的素材或纯线性叠加 |
| `Neutral` | URP `NeutralTonemap` 中性压缩曲线（白点 `5.3 -> 1.0`） |
| `ACES` | `unity_to_ACES` + `AcesTonemap` 电影曲线（渐近上限 `1.0`） |
| `SoftClip` | 按最大 RGB 分量 `x` 平滑压缩：`x <= h` 保持原色，`x > h` 映射为 `y = h + (1 − h) × (1 − exp(−(x − h)/(1 − h)))`，RGB 同比例缩放 `y / x`（拐点 `SoftClipKnee = h ∈ [0.05, 0.99]`，默认 `0.8`） |

### 3.5 屏幕空间热扭曲（`LayeredVFXDistortion`）

可选通道，默认休眠（0 RT、0 DrawCall）。仅对外暴露 4 项精简参数：`Scale`、`Target`（`SceneAndVFX` / `SceneOnly`）、`MaxDistortionUV` 与 `DepthReject`（联动控制双边深度重建与平滑前景拒绝）。

1. **向量捕获**：半分辨率单采样 `R16G16_SFloat`（不支持时回退 `R16G16B16A16_SFloat`），清零后由 `LightMode = VFXDistortion`、`Blend One One`、`ZWrite Off`、`ZTest LEqual` 累加有符号 UV 偏移 `normalXY × strengthUV × mask`。
2. **私有 `SeedDepth` 硬件遮挡**：捕获前先将 `_CameraDepthTexture` 经 4-tap Closest 还原至同尺寸 `DistortionDepthRT`，因此热扭曲 Shader 无需手写深度 `clip` 即可自动被前景不透明物体遮挡。
3. **重建、软限幅与深度保护**：
   - 双边深度加权重建抑制半分辨率向量跨立柱轮廓渗漏；
   - `offset = limit * tanh((rawOffset * Scale) / max(limit, 1e-6))` 保证小偏移线性、大偏移平滑限幅；
   - 屏幕边缘衰减（固定 5% 宽度）+ 向内收半个有效纹素的安全钳位边界；
   - `DepthReject` 开启时比较正值线性眼深 `frontDelta = z(p) − z(q)`，按 `smoothstep(0.05, 0.25, frontDelta)` 平滑回退 `q' = lerp(p, q, weight)`，避免硬跳变锯齿。

---

## 4. 私有 `SeedDepth` 深度架构与 URP 14 工程边界

### 4.1 为什么统一采用私有 `SeedDepth`

早期在真实项目（URP 14 **Deferred + 体积云 + 自定义后处理**）实测中，直接借用 `cameraDepthTargetHandle` 存在两类高危问题：
1. Deferred 或第三方全屏 Feature 之后，`cameraDepthTargetHandle` 可能已失效、与离屏颜色 MSAA/尺寸不匹配，或导致全分辨率渲染被错误剔除而不可见；
2. 降分辨率（如 `ThreeQuarter` / `Half`）无法绑定全分辨率主深度附件，导致失去硬件 `ZTest LEqual`，标准 URP 与自定义粒子穿帮渲染到前景物体上方。

因此插件在颜色捕获（`VFXDepthRT`）与扭曲捕获（`DistortionDepthRT`）中**统一采用私有单采样 `SeedDepth`**：
- 捕获流程通过 `LayeredVFXDepthRequestPass`（Event `450`）及捕获 Pass 声明 `ConfigureInput(ScriptableRenderPassInput.Depth)`，确保主透明物与离屏捕获前 `_CameraDepthTexture` 均已就绪；
- 分配与离屏颜色同尺寸的单采样深度缓冲，通过 `LayeredVFXSeedDepth.shader`（`ColorMask 0`、`ZWrite On`、`ZTest Always`、`SV_Depth` 输出）将场景深度写入私有深度 RT：
  - `Full` 分辨率：Pass 0（1:1 Point 采样，无损还原）；
  - `< Full` 分辨率：Pass 1（按目标像素精确映射对应的全部源像素区间做保守最近深度归约：Half 完整 2×2、ThreeQuarter/奇数尺寸精确覆盖、Quarter 完整 4×4+；Reversed-Z 取 `max`，常规 Z 取 `min`，确保 1 像素宽细前景零漏检）；
- 降分辨率绘制期间临时同步 `_ScreenParams` / `_ScaledScreenParams` / `_ScreenSize` 为实际离屏尺寸并在绘制后恢复相机值，保证依赖 `GetNormalizedScreenSpaceUV` 的自定义/Shader Graph 粒子坐标准确；
- 随后在 `DrawRenderers` 期间开启硬件 `ZTest LEqual`、并置 `_LayeredUseSampledDepth = 0`，既 100% 兼容 Forward/Deferred、MSAA 1×~4×、任意缩放档位与标准/自定义粒子 Shader，又绝不污染主场景深度。

> **关于 Forward 深度复制事件**：在 Forward 管线关闭 SSAO 且无前置深度预通道时，URP 14 按 `min(AfterRenderingTransparents, earliestEvent - 1)` 决定 `CopyDepth` 时机。本插件通过在 `BeforeRenderingTransparents`（`450`）前置声明深度输入，使 `CopyDepth` 稳定落在 `449`（位于不透明+天空盒合并之后、主透明物 `450` 之前），从而既保护主场景普通软粒子，又为 `500` 的 `SeedDepth` 提供有效深度。若移动端 Renderer 原为 `CopyDepthMode = AfterTransparents`，此项提前复制需计入性能基线。

### 4.2 RTHandle、MSAA、命令缓冲与零 GC 约束

- **命令缓冲规范**：URP 14 中 `RenderingData.commandBuffer` 为 `internal`，全部 Pass 统一采用 `CommandBufferPool.Get()` 与 `try-finally CommandBufferPool.Release(cmd)`。
- **同一 CommandBuffer 多重绘制**：Bloom Mip 链、SeedDepth、Distortion 复制/扭曲、Composite MSAA Resolve 均使用可复用的 `MaterialPropertyBlock` + `CoreUtils.DrawFullScreen`，杜绝共享 `Material.SetTexture` 互相覆盖。
- **6 参数 `CoreUtils.SetRenderTarget`**：显式使用带 `ClearFlag` 的 `RTHandle` 重载，确保 URP 正确更新 Viewport。
- **每纹理独立 `_ScaleBias`**：由于 URP RTHandle 池在分辨率缩小时“只增不减”，所有多纹理全屏采样均分别绑定各自的 `GetViewportScaleBias(handle)`。
- **实时获取相机目标与可读性检查**：在 `Execute` 内读取 `cameraData.renderer.cameraColorTargetHandle`；无 FinalPost 的 MSAA 相机下 `600` 处可能为 `rtMSAA`，显式采样前自动经单采样 Resolve；若背景退化为不可采样的 `CameraTarget`（如 `Intermediate Texture = Auto` 且关闭相机后处理），自动安全降级为仅颜色硬件直混并跳过扭曲，绝不黑屏或读未写入纹理。
- **零每帧 GC 与资源生命周期**：Bloom Mip 名称静态预缓存，`MaterialPropertyBlock` 实例复用，运行时热路径 0 堆字符串分配；所有 `RTHandle` 惰性按需分配，热扭曲相关 RT（`DistortionRT`/`DistortionDepthRT`/`SourceColorRT`/`SecondaryColorRT`）在连续 60 帧未激活或旁路后自动释放回收显存；格式探测同时校验 `FormatUsage.Linear` 确保双线性采样合法；按相机帧初重置有效标记防止跨相机串帧，`Create()` / `Dispose()` 统一安全释放全部 RT 与材质。

---

## 5. 工程结构与模块职责

```text
LayeredPostProcessing/
├── README.md
├── LICENSE
└── Assets/
    ├── LayeredPostProcessing/                       # 纯净可分发 UPM 包 (cn.nova2.layeredpostprocessing)
    │   ├── package.json
    │   ├── CHANGELOG.md
    │   ├── LICENSE.md
    │   ├── Documentation/
    │   │   └── LayeredVFXPostProcessing.md          # 接入与使用指南
    │   ├── Resources/Shaders/
    │   │   ├── Capture/                             # SeedDepth / VFXColorTemplate / VFXDualPassTemplate
    │   │   ├── Bloom/                               # LayeredVFXBloom
    │   │   ├── Composite/                           # LayeredVFXComposite (含 ColorAdjustments + ToneMapping + Coverage/AdditiveOnly)
    │   │   └── Distortion/                          # LayeredVFXDistortion / VFXDistortionTemplate
    │   ├── Runtime/
    │   │   ├── Nova.LayeredPostProcessing.asmdef
    │   │   ├── AssemblyInfo.cs
    │   │   ├── Core/                                # Feature / Context / FrameSettings / Enums / ShaderNames
    │   │   ├── Volume/                              # 4 个独立 VolumeComponent (Bloom / ColorAdjustments / ToneMapping / Distortion)
    │   │   ├── Passes/                              # 5 个核心 ScriptableRenderPass
    │   │   └── Utility/                             # LayeredRTUtility
    │   └── Editor/
    │       ├── Nova.LayeredPostProcessing.Editor.asmdef
    │       ├── AssemblyInfo.cs
    │       ├── Inspectors/                          # Feature 与 4 个 VolumeComponent 的自定义 Editor
    │       ├── Diagnostics/                         # LayeredPostProcessingConfigurationCheck
    │       └── Utility/                             # LayeredMaterialBlendUtility
    └── LayeredPostProcessingLab/                    # 验证工程与自动化测试（不随 UPM 包分发）
        ├── Content/                                 # 对照 Volume、测试材质、标准 Prefab
        ├── Docs/                                    # 本架构设计规格书
        ├── Editor/                                  # 验证场景构建器
        ├── Runtime/                                 # 10 组 35 项对照矩阵、HUD 控制器、像素探针
        ├── Scenes/                                  # LayeredVFXValidation.unity
        ├── Tests/                                   # EditMode & PlayMode 自动化测试套件
        └── Tools/                                   # Scan-LayeredSources.ps1 源码与包隔离静态扫描器
```

### 核心运行时模块

| 模块 | 位置 | 职责 |
| :--- | :--- | :--- |
| `LayeredPostProcessingFeature` | `Runtime/Core` | 管线入口；配置 `VfxLayerMask`、`VfxColorResolution`、`CompositeBlendMode`、`CaptureEvent`/`CompositeEvent` 及 `GlobalEnabled` 总开关 |
| `LayeredFrameSettings` | `Runtime/Core` | 帧级只读参数快照，从当前相机 `VolumeManager.instance.stack` 汇总 4 个独立特效组件 |
| `LayeredPostProcessingContext` | `Runtime/Core` | 持有帧状态、诊断快照、运行时材质及全部 `RTHandle`（`VfxColorRT`、`VfxDepthRT`、Bloom Mip 链、`DistortionRT`、`DistortionDepthRT`、`SourceColorRT`、`SecondaryColorRT`） |
| `LayeredVFXBloom` / `LayeredVFXColorAdjustments` / `LayeredVFXToneMapping` / `LayeredVFXDistortion` | `Runtime/Volume` | 4 个原生 URP `VolumeComponent`，彼此独立、默认休眠，支持全局与局部 Volume 混合 |
| `LayeredVFXCapturePass` | `Runtime/Passes` | `SeedDepth` 还原 `VFXDepthRT` 并捕获通道 2 颜色与覆盖率 |
| `LayeredVFXDistortionCapturePass` | `Runtime/Passes` | `SeedDepth` 还原 `DistortionDepthRT` 并捕获通道 3 有符号 UV 偏移 |
| `LayeredVFXBloomPass` | `Runtime/Passes` | 独立 Bloom（Karis 预过滤、13-tap/Tent 与 Dual Kawase 双路径） |
| `LayeredVFXCompositePass` | `Runtime/Passes` | 合并执行独立调色、固定色调映射与 `Coverage` / `AdditiveOnly` 合成 |
| `LayeredVFXDistortionApplyPass` | `Runtime/Passes` | 双边深度重建、软限幅、边缘保护与平滑 Depth Reject 扭曲应用 |
| `LayeredRTUtility` | `Runtime/Utility` | 硬件格式探测、缩放尺寸、Mip 级数、视口 ScaleBias、安全边界与 `RTHandle` 释放 |
| `LayeredPostProcessingConfigurationCheck` | `Editor/Diagnostics` | 审计 Layer 冲突（防双画）、事件顺序、`IntermediateTextureMode`、内置 Shader、浮点格式及材质混合规范 |

---

## 6. 显存与性能参考

以 `1920×1080` 单采样为例（所有离屏 RT 均惰性分配）：

| 资源 | 格式 | 默认分辨率 | 估算显存 | 分配条件 |
| :--- | :--- | :--- | :--- | :--- |
| `VFXColorRT` | `RGBA16F`（8 B/px） | Full（可调 `ThreeQuarter` / `Half`） | ~15.8 MiB（3/4 约 8.9 MiB，Half 约 4.0 MiB） | 始终（启用时） |
| `VFXDepthRT` | `D24S8`（4 B/px） | 与 `VFXColorRT` 相同 | ~7.9 MiB（3/4 约 4.4 MiB，Half 约 2.0 MiB） | 始终（启用时） |
| Bloom Mip 链 | `B10G11R11`（4 B/px） | Half 起步 5 级（Down + Up） | ~5.3 MiB | 仅 `LayeredVFXBloom` 激活时 |
| `DistortionRT` + `DistortionDepthRT` | `RG16F` + `D24S8` | Half | ~4.0 MiB | 仅 `LayeredVFXDistortion` 激活时 |
| `SourceColorRT` | 与相机一致 | Full | ~7.9~15.8 MiB | 仅 `LayeredVFXDistortion` 激活时 |

- **仅独立 Bloom + 调色 + 色调映射（不含热扭曲）**：0 临时背景拷贝，全屏仅 1 次 `SeedDepth` + Bloom 链 + 1 次硬件直混回 `Camera`。
- **空特效阶段或纯 UI 界面**：业务调用 `LayeredPostProcessingFeature.GlobalEnabled = false`（仅 PlayMode 生效），当帧 0 捕获、0 SeedDepth、0 Bloom、0 全屏绘制。

---

## 7. Lab 对照场景与自动化回归

打开 [LayeredVFXValidation.unity](../Scenes/LayeredVFXValidation.unity) 并进入 Play，HUD 提供 **10 组 35 项完整预设**，支持一键切换与“下一项”循环，所有覆盖仅作用于验证相机局部快照，不污染共享 Volume 资产：

| 组别 | 一键对照 | 验证重点 |
| :--- | :--- | :--- |
| 01 跨场景一致性 | A 冷夜、B 暖昼、C 中性 | 左普通场景后处理 vs 右独立特效后处理，切换极端场景 Volume 后右侧保持一致 |
| 02 独立 Bloom | 关闭、标准、增强、Kawase | 关 Bloom 保留本体；标准（HQ）与 Kawase 快速路径对比 |
| 03 热扭曲范围 | 无扭曲、仅背景、一起扭曲 | `SceneOnly` 保持光束笔直、`SceneAndVFX` 同时弯曲光束与背景 |
| 04 前景保护 | 关闭、重建、拒绝、两者 | 四分之一分辨率热浪贴近立柱时的深度重建与 Depth Reject 保护 |
| 05 覆盖率与加法 | 单层 50%、双层 75%、加火星 | 半透明覆盖率累积与加法粒子零覆盖率不压黑背景 |
| 06 遮挡与软交界 | 柱在后、柱在前、软交界 | 私有 `SeedDepth` 硬件遮挡与软粒子淡出 |
| 07 固定色调映射 | 直出、中性、ACES、软压缩 | 4 种特效独立映射曲线与高光层次对比 |
| 08 独立调色 | 原色、压暗、去饱和、冷滤色 | `LayeredVFXColorAdjustments` 曝光/饱和度/滤色，纯黑空底不抬灰 |
| 09 通道与旁路 | 空帧、仅颜色、仅扭曲、两路 | 动态切换通道与空帧旁路无残留 |
| 10 相机后处理 | 关闭、开启、加 FXAA | 相机后处理全状态下热扭曲均正常且早于 FXAA |

### 自动化测试套件

- **EditMode**（[LayeredPostProcessingEditModeTests.cs](../Tests/EditMode/LayeredPostProcessingEditModeTests.cs)）：内置/模板 Shader 解析与 Pass 索引顺序（含 Pass 3 `DirectAdditive`）、事件时序与深度输入、4 个 Volume 组件默认休眠与独立激活、跨相机上下文重置、Mip 级数钳位、材质审计（含 `Coverage` vs `AdditiveOnly` 差异）、Renderer 事件逆序检测与修复、全部 Quality 档位资产防双画检查、`RTHandle`（含 `DistortionDepthRT`）重建与释放。
- **PlayMode 像素回归**（[LayeredPostProcessingPlayModeTests.cs](../Tests/PlayMode/LayeredPostProcessingPlayModeTests.cs)）：跨场景 MAE `< 1/255` 一致性、原生 Volume 驱动、覆盖率与预乘/镂空数学、Bloom Clamp 与 Kawase/Quarter 分支、标准 URP 粒子在 `Full`/`ThreeQuarter` 下的 `SeedDepth` 捕获与遮挡、`AdditiveOnly` 消除老式加法黑边、`DistortionCapture` 私有 `SeedDepth` 硬件遮挡、`GlobalEnabled` PlayMode 旁路、`LayeredVFXColorAdjustments` 四项参数与纯黑保护、4 种 ToneMapping 模式单调压缩与 `T(0)=0`、`SceneOnly` vs `SceneAndVFX` 像素位移校验、多相机连续渲染无串帧。
- **PlayMode 场景回归**（[LayeredValidationSceneTests.cs](../Tests/PlayMode/LayeredValidationSceneTests.cs)）：自动遍历全部 35 项场景预设、验证 MSAA 1×/2×/4×、非 16:9 尺寸与状态恢复。
- **静态源码扫描**（[Scan-LayeredSources.ps1](../Tools/Scan-LayeredSources.ps1)）：校验 JSON/asmdef 语法、核心包零 Lab 依赖、无 `#region`、无 `RenderingData.commandBuffer`、类名与文件名一致及 HLSL D3D11 FXC 兼容性。
