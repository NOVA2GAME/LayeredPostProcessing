# Nova LayeredPostProcessing 使用与接入指南

本文面向业务程序与特效美术，说明 `Nova LayeredPostProcessing` 的接入步骤、Feature 配置、Volume 组件参数、`AdditiveOnly` 兼容模式及可选热扭曲 Shader 规范。完整架构推导与验证矩阵见 [LayeredPostProcessing_DesignSpec.md](../../LayeredPostProcessingLab/Docs/LayeredPostProcessing_DesignSpec.md)。

---

## 1. 工作原理速览

1. **隔离捕获（默认 `AfterRenderingTransparents = 500`）**：将 `LayeredVFX` 图层从主 Renderer 的 `Transparent Layer Mask` 中剔除。插件通过私有 `SeedDepth` 从 `_CameraDepthTexture` 还原硬件深度，将 `LayeredVFX` 层上的特效捕获到离屏 `VFXColorRT`（RGBA16F），兼容 Forward 与 Deferred 管线，保留 3D 前景遮挡。
2. **场景独立后处理（`550`）**：URP 原生主后处理只作用于场景与普通透明物体，不同美术场景的 Bloom、曝光、LUT 与 Tonemapping 互不干扰特效。
3. **特效独立后处理与合成（默认 `AfterRenderingPostProcessing = 600`）**：按当前相机生效的 URP `Volume` 中的 `Nova / Layered VFX` 组件，依次执行独立 Bloom、独立调色、固定色调映射，并按 `Coverage` 或 `AdditiveOnly` 合回主画面（早于 URP 内置 `FinalPost` / FXAA）。若启用了 `LayeredVFXDistortion`，则同步应用屏幕空间热扭曲。

---

## 2. 快速接入（四步完成）

### 第一步：创建专用 Layer
- 打开 `Project Settings -> Tags and Layers`，新建图层 `LayeredVFX`。
- 将需要独立后处理的特效节点（含子粒子）放到 `LayeredVFX` 层。
- 确保主相机的 `Culling Mask` **包含** `LayeredVFX`（若相机剔除了该层，离屏捕获也无法看到特效）。

### 第二步：在 Renderer Data 上挂载 Feature 并防双画
在项目**所有画质档位**所使用的 `UniversalRendererData` 上完成以下设置（可在 Feature Inspector 中点击一键修复，或运行菜单 `Tools -> Nova -> LayeredPostProcessing -> 检查工程配置`）：
1. 在 `Filtering -> Transparent Layer Mask` 中**取消勾选 `LayeredVFX`**（防止特效既进场景主流程又进离屏 RT 造成双画过曝）。
2. 添加 **`LayeredPostProcessingFeature`**，将 `VfxLayerMask` 设为 `LayeredVFX`。
3. 如需启用屏幕空间热扭曲（`LayeredVFXDistortion`）且存在关闭相机后处理的场景，将该 Renderer 的 `Intermediate Texture` 设为 `Always`。

### 第三步：在场景或全局 Volume 中添加特效后处理组件
无需额外 Profile 资产，直接复用项目现有的 Global / Local `Volume`（`Add Override -> Nova -> Layered VFX`），按需添加任意组合：

| Volume 组件 | 作用 | 主要参数 | 默认状态 |
| :--- | :--- | :--- | :--- |
| **`LayeredVFXBloom`** | 特效独立辉光（参数对齐 URP Bloom） | `Threshold`、`Intensity`、`Scatter`、`Tint`、`ClampMax`、`HighQualityFiltering`、`Downscale`、`MaxIterations` | `Intensity = 0`（休眠） |
| **`LayeredVFXColorAdjustments`** | 特效独立调色（0 额外 RT/DrawCall，严格保持纯黑为 0） | `PostExposure`、`Contrast`、`ColorFilter`、`Saturation` | 全默认（休眠） |
| **`LayeredVFXToneMapping`** | 特效固定色调映射（不受场景曝光/LUT 影响） | `Mode`（`None`/`Neutral`/`ACES`/`SoftClip`）、`SoftClipKnee`（仅 `SoftClip` 显示） | `Mode = None`（休眠） |
| **`LayeredVFXDistortion`** | 可选屏幕空间热扭曲 | `Scale`、`Target`（`SceneAndVFX`/`SceneOnly`）、`MaxDistortionUV`、`DepthReject` | `Scale = 0`（休眠；从未激活时 0 分配，停用后空闲 60 帧自动回收显存） |

> **灵活粒度**：多个美术场景共用同一个全局特效 `VolumeProfile` 即可实现完全一致的跨场景表现；若个别暗场景或过场需要微调特效亮度/氛围，只需在该场景的局部或独立 Volume 中覆写对应组件（例如 `LayeredVFXColorAdjustments.PostExposure = -0.3`）。

### 第四步：选择合成模式（重点：适配现有项目 Shader）

在 `LayeredPostProcessingFeature` Inspector 上根据项目特效材质规范选择 `CompositeBlendMode`：

- **`Coverage`（默认，精确覆盖率合成）**：
  - 合成公式：`C = F + S * (1 - A)`。
  - 同时支持半透明遮挡粒子（烟雾/光盾）与**正确分离 Alpha 混合**的加法粒子（`Blend SrcAlpha One, Zero One` 或 `Blend One One, Zero One`）。
- **`AdditiveOnly`（纯加法发光兼容模式）**：
  - 合成公式：`C = F + S`（忽略离屏 Alpha）。
  - **推荐接入已有项目或第三方粒子 Shader 时开启**：许多既有特效 Shader 的加法混合写为未分离 Alpha 的 `Blend SrcAlpha One`（等价于 `Blend SrcAlpha One, SrcAlpha One`），在 `Coverage` 模式下会把离屏 Alpha 抬高从而压黑背景产生黑边；切至 `AdditiveOnly` 后**无需修改任何既有特效 Shader**，彻底零黑边。
  - 注意：`AdditiveOnly` 下 `LayeredVFX` 层仅放加法发光类特效；半透明遮挡类/烟尘/`Multiply`/`RevSub` 特效保持留在默认透明层（通道 1）即可。

---

## 3. Feature 配置与运行时 API

### `LayeredPostProcessingFeature` Inspector 参数

| 参数 | 说明 |
| :--- | :--- |
| `VfxLayerMask` | 离屏捕获的专用特效层（默认 `LayeredVFX`）。 |
| `VfxColorResolution` | 离屏特效颜色与私有 `SeedDepth` 的分辨率缩放（`Full` / `ThreeQuarter` / `Half` / `Quarter`），可按画质 Renderer 分别配置。 |
| `CompositeBlendMode` | `Coverage`（精确覆盖率）或 `AdditiveOnly`（纯加法兼容模式）。 |
| `CaptureEvent` | 颜色与扭曲的捕获时机，默认 `AfterRenderingTransparents`（`500`）。 |
| `CompositeEvent` | 独立 Bloom、调色、色调映射、合成与热扭曲应用时机，默认 `AfterRenderingPostProcessing`（`600`，早于 URP `FinalPost` / FXAA）；偏离 `600` 将在检视器告警，晚于 `600` 时报错并在运行时回退至 `600`。 |

> 插件自动支持 Game View 与 Scene View（便于特效美术在编辑期实时预览），并自动跳过 Preview、Reflection 与 Overlay 相机。

### 运行时按需跳过开关（`GlobalEnabled`）

当场景中当前没有活跃离屏特效、或处于纯全屏 UI 界面时，业务特效管理器/对象池可一行代码跳过插件全链路（仅 PlayMode 的 Game 相机生效，不影响编辑器 Scene View 预览）：

```csharp
using Nova.LayeredPostProcessing;

// 0 活跃特效或打开全屏 UI 时关闭（当帧 0 捕获、0 SeedDepth、0 Bloom、0 全屏绘制）
LayeredPostProcessingFeature.GlobalEnabled = false;

// 播放离屏特效时重新开启
LayeredPostProcessingFeature.GlobalEnabled = true;
```

---

## 4. 特效材质与 Shader 规范

### 4.1 颜色通道（通道 2）
- 默认捕获 `RenderQueue` 在透明区间 `[2501, 5000]` 内、且 `LightMode` 为 `VFXColor`、`UniversalForward`、`UniversalForwardOnly` 或 `SRPDefaultUnlit`（无标签）的透明材质——标准 URP 粒子、Shader Graph 与自定义特效 Shader 均可直接捕获。
- `Coverage` 模式下的推荐混合指令（均保持 `ZWrite Off`）：

| 材质类型 | 必需 `Blend` 指令 |
| :--- | :--- |
| 标准 Alpha 透明 | `Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha` |
| 预乘 Alpha 透明 | `Blend One OneMinusSrcAlpha, One OneMinusSrcAlpha` |
| Alpha 控制强度的加法 | `Blend SrcAlpha One, Zero One` |
| 已含强度的加法 | `Blend One One, Zero One` |
| 完全覆盖或镂空 | `Blend One Zero`（先 `clip`，保留片元输出 `A = 1`） |

- 不需要独立后处理的特效（`Multiply`、`RevSub`、普通非发光烟尘、须与玻璃精确穿插排序的透明物）保留在主流程默认透明层（通道 1），无需改动。

### 4.2 可选热扭曲通道（通道 3：`LightMode = VFXDistortion`）
若未来项目希望消除 `_CameraOpaqueTexture` 抓屏热扭曲的色差断层，可按以下规范接入（不启用 `LayeredVFXDistortion` 时本通道完全休眠、0 开销）：
1. 材质挂在 `LayeredVFX` 层、位于透明队列 `[2501, 5000]`。
2. Shader 中声明 `Tags { "LightMode" = "VFXDistortion" }`（可作为独立 Shader，或与 `VFXColor` 共存于同一 Shader 的两个 Pass 中）。
3. 渲染状态设为：`Blend One One`、`ZWrite Off`、`ZTest LEqual`。
4. 片元直接输出有符号屏幕空间 UV 偏移 `float4(normalXY * strengthUV * mask, 0, 0)`。
5. **无需手写深度遮挡代码**：捕获 Pass 已通过私有 `SeedDepth` 还原同尺寸硬件深度缓冲，前景不透明物体会自动通过 `ZTest LEqual` 遮挡后方热浪；如需参考实现，可查看内置模板 `Nova/LayeredPostProcessing/VFXDistortionTemplate` 与 `VFXDualPassTemplate`。

---

## 5. 已知边界与注意事项

| 项目 | 说明 |
| :--- | :--- |
| 支持环境 | Unity `2022.3 LTS` + URP `14.0.11`、Linear 工作空间、HDR 中间颜色、SDR 输出；已验证 Forward 与真实项目 Deferred 管线 |
| 跨层透明排序 | 离屏 `LayeredVFX` 作为整层合成在通道 1 透明物体之上；需精确穿插在玻璃前后的粒子请留在通道 1 |
| 第三方后处理顺序 | 如项目有自定义全屏后处理 Feature（如自定义雾、体积云或后处理），可通过 `CaptureEvent` / `CompositeEvent` 与其对齐插入时机 |
| 暂不宣称支持 | 后续带全屏调色的叠加 Overlay 相机、带像素几何位移的场景后处理（如 Lens Distortion）、XR 与 HDR 显示输出（需另行专项验收） |
