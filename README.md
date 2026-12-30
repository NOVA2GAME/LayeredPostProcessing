<div align="center">

# Nova LayeredPostProcessing

![Unity](https://img.shields.io/badge/Unity-2022.3%2B-000000?style=flat-square&logo=unity&logoColor=white)
![URP](https://img.shields.io/badge/URP-14.0.11-2563EB?style=flat-square)
![UPM](https://img.shields.io/badge/UPM-v1.0.0-16A34A?style=flat-square)
![License](https://img.shields.io/badge/License-MIT-F59E0B?style=flat-square)

**面向 Unity 2022.3 + URP 14 的单相机分层特效后处理插件**
<br />
通过单台 Base Camera、一个 `ScriptableRendererFeature` 与原生 URP `Volume` 组件，实现特效离屏独立 Bloom、独立调色、固定色调映射与可选屏幕空间热扭曲；确保同一特效在不同后处理配置的美术场景中表现一致，无需修改 URP 源码或替换项目既有母 Shader。

<p>
  <a href="#核心特性">核心特性</a> ·
  <a href="#渲染管线与架构">渲染管线</a> ·
  <a href="#环境与依赖要求">环境要求</a> ·
  <a href="#安装方式upm-via-git">UPM 安装</a> ·
  <a href="#快速开始四步接入">快速开始</a> ·
  <a href="#feature-与-volume-组件速查">组件速查</a> ·
  <a href="#常用代码-api-速查">代码 API</a> ·
  <a href="#构建与打包配置player-checklist">打包清单</a> ·
  <a href="#已知边界与注意事项">已知边界</a> ·
  <a href="#详细文档">详细文档</a>
</p>

</div>

---

## 核心特性

- **原生 URP Volume 驱动，按需独立开关**：提供 4 个独立 `VolumeComponent`（`LayeredVFXBloom`、`LayeredVFXColorAdjustments`、`LayeredVFXToneMapping`、`LayeredVFXDistortion`），默认全休眠，支持多场景共用全局 Volume 保持严格一致，也支持局部 Volume 按关卡/剧情微调。
- **开箱兼容既有特效管线**：默认同时捕获 `VFXColor` 与标准 URP 透明 `LightMode`（`UniversalForward`、`UniversalForwardOnly`、`SRPDefaultUnlit`）；提供 `Coverage`（精确覆盖率）与 `AdditiveOnly`（纯加法兼容）双合成模式，老式未分离 Alpha 的加法粒子零改 Shader、无黑边。
- **私有 `SeedDepth` 硬件深度遮挡**：颜色与热扭曲捕获均由 `_CameraDepthTexture` 还原同尺寸私有单采样深度缓冲（全分辨率 1:1 Point / 降分辨率源像素精确区间归约），稳定兼容 Forward 与 Deferred、MSAA 1×~4× 及任意分辨率缩放；内置 `BeforeRenderingTransparents`（`450`）前置深度请求，确保主场景常规软粒子不受干扰。
- **零额外开销的独立调色与按需显存回收**：`LayeredVFXColorAdjustments`（`PostExposure` / `Contrast` / `ColorFilter` / `Saturation`）直接合并至合成 Pass（0 额外 RT、0 额外 DrawCall，0.18 零点锚定对比度严格保持 `0 -> 0` 不抬灰）；热扭曲未激活时不分配 RT，关闭后连续空闲 60 帧自动释放显存。
- **零每帧 GC 与纯净 UPM 隔离**：运行时热路径零堆字符串分配；提供 `LayeredPostProcessingFeature.GlobalEnabled` 供特效对象池在 0 活跃特效或纯 UI 界面一键旁路 Game 相机（不影响 Scene View 编辑预览）；纯净可分发包与 Lab 验证工程彻底解耦。

---

## 渲染管线与架构

```mermaid
flowchart LR
    Scene["场景与通道 1 主流程特效"] --> DepthReq["450 · DepthRequest\n确保 CopyDepth 先于主透明"]
    DepthReq --> Capture["CaptureEvent (默认 500)\nSeedDepth 捕获 VFXColorRT\n(可选) 捕获 DistortionRT"]
    Capture --> ScenePP["550 · URP 场景主后处理"]
    ScenePP --> VFXPP["CompositeEvent (默认 600)\n独立 Bloom -> 独立调色 -> 固定映射\nCoverage / AdditiveOnly 合成\n(可选) SceneAndVFX / SceneOnly 热扭曲"]
    VFXPP --> Final["600+ · URP FinalPost (FXAA) / FinalBlit"]
```

---

## 环境与依赖要求

| 项目 | 要求 / 验证基准 |
| --- | --- |
| Unity 版本 | `2022.3 LTS`（验证基准：`2022.3.53f1c1`，C# 9.0） |
| 渲染管线 | `com.unity.render-pipelines.universal` `14.0.11`（Universal Renderer） |
| 色彩空间与输出 | Linear 工作空间、HDR 中间颜色、SDR 显示输出 |
| 已验证渲染路径 | Forward 与 Deferred（含第三方自定义后处理 Feature 管线）、Windows D3D11 |

---

## 安装方式（UPM via Git）

本仓库以整个开发工程为根目录，纯净插件包位于子目录 `Assets/LayeredPostProcessing`，通过 UPM `?path=` 参数按包安装，**不会**将仓库内的对照场景与自动化测试工程（`Assets/LayeredPostProcessingLab`）引入业务项目。提供 **GitHub 主仓库** 与 **Gitee 镜像仓库**，可按网络环境任选其一。

### 方式一：通过 Unity Package Manager 界面安装

1. 打开 `Window > Package Manager`。
2. 点击左上角 `+` → `Add package from git URL...`。
3. 输入仓库地址并附带插件子目录路径（GitHub 主仓库与 Gitee 镜像二选一）：

```text
# GitHub
https://github.com/NOVA2GAME/LayeredPostProcessing.git?path=/Assets/LayeredPostProcessing

# Gitee 镜像（国内网络推荐）
https://gitee.com/NOVA2GAME/LayeredPostProcessing.git?path=/Assets/LayeredPostProcessing
```

如需锁定特定版本标签、分支或提交，在末尾追加 `#<tag-or-branch>`：

```text
# GitHub
https://github.com/NOVA2GAME/LayeredPostProcessing.git?path=/Assets/LayeredPostProcessing#v1.0.0

# Gitee 镜像
https://gitee.com/NOVA2GAME/LayeredPostProcessing.git?path=/Assets/LayeredPostProcessing#v1.0.0
```

### 方式二：编辑 `Packages/manifest.json`

在目标 Unity 工程的 `Packages/manifest.json` 的 `dependencies` 中添加（GitHub 与 Gitee 镜像二选一）：

**GitHub：**

```json
{
  "dependencies": {
    "cn.nova2.layeredpostprocessing": "https://github.com/NOVA2GAME/LayeredPostProcessing.git?path=/Assets/LayeredPostProcessing#v1.0.0"
  }
}
```

**Gitee 镜像：**

```json
{
  "dependencies": {
    "cn.nova2.layeredpostprocessing": "https://gitee.com/NOVA2GAME/LayeredPostProcessing.git?path=/Assets/LayeredPostProcessing#v1.0.0"
  }
}
```

### 程序集与命名空间

- 业务运行时程序集（`.asmdef`）按需引用 `Nova.LayeredPostProcessing`，代码命名空间为 `Nova.LayeredPostProcessing`。
- 编辑器扩展程序集按需引用 `Nova.LayeredPostProcessing.Editor`，代码命名空间为 `Nova.LayeredPostProcessing.Editor`。
- 未划分 `.asmdef` 的默认工程（`Assembly-CSharp`）会自动引用上述程序集。

---

## 快速开始：四步接入

1. **创建专用 Layer**：在 `Project Settings > Tags and Layers` 中新建 `LayeredVFX`，将需要独立后处理的特效节点置于该层；确保主相机 `Culling Mask` **保留** `LayeredVFX`。
2. **挂载 Feature 并防双画**：在项目**全部画质档位**的 `UniversalRendererData` 上：
   - 在 `Filtering > Transparent Layer Mask` 中**取消勾选 `LayeredVFX`**；
   - 添加 `LayeredPostProcessingFeature`，将 `VfxLayerMask` 设为 `LayeredVFX`（Feature Inspector 内置防呆检测与一键修复按钮）；
   - 若启用 `LayeredVFXDistortion` 且存在关闭相机后处理的场景，将该 Renderer 的 `Intermediate Texture` 设为 `Always`。
3. **在 Volume 中配置特效后处理**：在场景或全局 URP `Volume` 中点击 `Add Override > Nova > Layered VFX`，按需添加 `Bloom`、`Color Adjustments`、`Tone Mapping`、`Distortion`。
4. **选择合成模式（`CompositeBlendMode`）**：在 `LayeredPostProcessingFeature` 上选择 `Coverage` 或 `AdditiveOnly`。

> [!TIP]
> **既有项目零改 Shader 推荐配置**：若项目已有特效 Shader 的加法混合写为未分离 Alpha 的 `Blend SrcAlpha One`，直接将 Feature 的 `CompositeBlendMode` 切换为 **`AdditiveOnly`** 即可彻底消除黑边且无需修改任何特效 Shader（半透明烟尘与 `Multiply`/`RevSub` 粒子保留在默认透明层）。

---

## Feature 与 Volume 组件速查

### `LayeredPostProcessingFeature`（Renderer Data）

| 参数 | 说明 |
| --- | --- |
| `VfxLayerMask` | 离屏捕获的专用特效图层（默认 `LayeredVFX`） |
| `VfxColorResolution` | 离屏颜色与私有 `SeedDepth` 的分辨率缩放（`Full` / `ThreeQuarter` / `Half` / `Quarter`），可按画质 Renderer 分别设定 |
| `CompositeBlendMode` | `Coverage`（`C = F + S * (1 - A)`，支持半透明与分离 Alpha 的加法粒子）或 `AdditiveOnly`（`C = F + S`，兼容老式未分离 Alpha 的加法粒子） |
| `CaptureEvent` | 颜色与热扭曲捕获时机，默认 `AfterRenderingTransparents`（`500`） |
| `CompositeEvent` | 独立 Bloom、调色、映射、合成与扭曲应用时机，默认 `AfterRenderingPostProcessing`（`600`，早于 URP `FinalPost`/FXAA）；偏离 `600` 检视器告警，晚于 `600` 报错并运行时回退至 `600` |

### 独立 URP Volume 组件（`Nova / Layered VFX`）

| 组件 | 核心参数 | 默认状态与开销 |
| --- | --- | --- |
| `LayeredVFXBloom` | `Threshold`、`Intensity`、`Scatter`、`Tint`、`ClampMax`、`HighQualityFiltering`（13-tap/Tent 或 Dual Kawase）、`Downscale`（`Half`/`Quarter`）、`MaxIterations` | `Intensity = 0`（休眠，跳过整条 Bloom 链） |
| `LayeredVFXColorAdjustments` | `PostExposure`、`Contrast`、`ColorFilter`、`Saturation` | 全默认（休眠）；激活时并入合成 Pass，**0 额外 RT / 0 额外 DrawCall** |
| `LayeredVFXToneMapping` | `Mode`（`None` / `Neutral` / `ACES` / `SoftClip`）、`SoftClipKnee`（仅 `SoftClip` 显示） | `Mode = None`（休眠），严格满足 `T(0) = 0` |
| `LayeredVFXDistortion` | `Scale`、`Target`（`SceneAndVFX` / `SceneOnly`）、`MaxDistortionUV`、`DepthReject` | `Scale = 0`（休眠）；未激活不分配 RT，停用后空闲 60 帧自动回收显存 |

<details>
<summary><strong>展开查看：Coverage 模式混合指令与可选热扭曲 Shader 规范</strong></summary>

<br />

**通道 2（`Coverage` 模式）透明队列材质混合规范（均 `ZWrite Off`）：**

| 材质类型 | 必需 `Blend` 指令 |
| --- | --- |
| 标准 Alpha 透明 | `Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha` |
| 预乘 Alpha 透明 | `Blend One OneMinusSrcAlpha, One OneMinusSrcAlpha` |
| Alpha 控制强度的加法 | `Blend SrcAlpha One, Zero One` |
| 已含强度的加法 | `Blend One One, Zero One` |
| 完全覆盖或镂空 | `Blend One Zero`（先 `clip`，保留片元输出 `A = 1`） |

**通道 3（可选热扭曲 `LightMode = VFXDistortion`）：**
- 材质置于 `LayeredVFX` 层、透明队列 `[2501, 5000]`；
- Shader 声明 `Tags { "LightMode" = "VFXDistortion" }`，`Blend One One`、`ZWrite Off`、`ZTest LEqual`，片元输出有符号屏幕 UV 偏移 `float4(normalXY * strengthUV * mask, 0, 0)`；
- 深度遮挡由私有 `SeedDepth` 硬件缓冲自动处理，无需手写深度 `clip`（内置模板可参考 `Nova/LayeredPostProcessing/VFXDistortionTemplate` 与 `VFXDualPassTemplate`）。

</details>

---

## 常用代码 API 速查

<details open>
<summary><strong>展开 / 收起：对象池空帧旁路与运行期动态调整特效 Volume 示例</strong></summary>

```csharp
using Nova.LayeredPostProcessing;
using UnityEngine;
using UnityEngine.Rendering;

public class LayeredVFXRuntimeExample : MonoBehaviour
{
    [SerializeField] private Volume vfxVolume;

    // 1. 业务特效对象池空帧旁路（仅 PlayMode 的 Game 相机生效，不影响 Scene View 预览）
    public void OnActiveVFXCountChanged(int activeCount, bool isFullScreenUIOpen)
    {
        LayeredPostProcessingFeature.GlobalEnabled = activeCount > 0 && !isFullScreenUIOpen;
    }

    // 2. 运行期按需微调特效独立曝光/饱和度（例如进入夜景或慢动作黑白演出）
    public void SetNightMood(float exposureEV, float saturation)
    {
        if (vfxVolume != null && vfxVolume.profile.TryGet(out LayeredVFXColorAdjustments colorAdjust))
        {
            colorAdjust.PostExposure.Override(exposureEV);
            colorAdjust.Saturation.Override(saturation);
        }
    }
}
```

</details>

---

## 构建与打包配置（Player Checklist）

- **内置着色器打包**：4 个内部后处理 Shader（`Bloom`、`Composite`、`Distortion`、`SeedDepth`）均存放于包内 `Resources/Shaders/` 目录，Unity 构建时会自动打入包体，无需额外手动加入 `Always Included Shaders`。
- **全画质防呆检查**：出包前请运行菜单 **`Tools > Nova > LayeredPostProcessing > 检查工程配置`**，确保所有 Quality 档位的 `UniversalRendererData` 均已启用 `LayeredPostProcessingFeature`、已从 `Transparent Layer Mask` 剔除 `LayeredVFX` 层，且无 `CaptureEvent`/`CompositeEvent` 错配。
- **启用热扭曲时**：请确认对应 `UniversalRendererData` 的 `Intermediate Texture` 为 `Always`，避免关闭相机后处理时颜色目标退化为不可采样的 `CameraTarget`。

---

## 工程结构

```text
LayeredPostProcessing/
├── Assets/
│   ├── LayeredPostProcessing/          # 纯净可导出 UPM 插件包 (cn.nova2.layeredpostprocessing)
│   │   ├── Documentation/              # 使用与接入指南
│   │   ├── Editor/                     # Feature & 4 个 VolumeComponent 检视器、配置审计
│   │   ├── Resources/Shaders/          # SeedDepth / Capture / Bloom / Composite / Distortion Shader
│   │   ├── Runtime/                    # Feature、6 个 RenderPass、4 个 VolumeComponent
│   │   ├── CHANGELOG.md
│   │   ├── LICENSE.md
│   │   └── package.json
│   └── LayeredPostProcessingLab/       # 验证工程与自动化回归（不随 UPM 包分发）
│       ├── Content/                    # 跨场景对照 Volume、测试材质与标准特效 Prefab
│       ├── Docs/                       # 架构设计规格书
│       ├── Editor/                     # 验证场景构建器
│       ├── Resources/                  # 测试辅助 Shader
│       ├── Runtime/                    # 10 组 35 项对照矩阵、HUD 控制器与像素探针
│       ├── Scenes/                     # LayeredVFXValidation.unity 验证场景
│       ├── Tests/                      # EditMode / PlayMode 自动化测试套件
│       └── Tools/                      # Scan-LayeredSources.ps1 源码与包隔离扫描器
├── LICENSE
└── README.md
```

---

## 已知边界与注意事项

| 项目 | 说明与建议 |
| --- | --- |
| **跨层透明排序** | 离屏 `LayeredVFX` 作为整层合成在通道 1 透明物体之上；`Multiply`、`RevSub`、普通非发光烟尘及需与场景玻璃精确穿插排序的粒子请留在主流程默认透明层 |
| **第三方后处理顺序** | 若项目存在自定义全屏后处理 Feature（如自定义雾或体积云），可通过 `CaptureEvent` / `CompositeEvent` 对齐插入时机；`CompositeEvent` 建议保持 `AfterRenderingPostProcessing`（`600`）以兼容 `FinalPost`/FXAA |
| **显存回收策略** | 热扭曲相关 RT（`DistortionRT`/`DistortionDepthRT`/`SourceColorRT`/`SecondaryColorRT`）首次激活时惰性分配，停用或旁路连续空闲 60 帧后自动释放，兼顾切换流畅性与显存回收 |
| **暂不宣称支持** | 后续带全屏调色的叠加 Overlay 相机、带像素几何位移的场景后处理（如 Lens Distortion）、XR 与 HDR 显示输出（需按产品需求另行专项验收） |

---

## 详细文档

- **使用与接入指南**：[LayeredVFXPostProcessing.md](Assets/LayeredPostProcessing/Documentation/LayeredVFXPostProcessing.md) — 四步接入流程、参数详解、混合规范与运行期 API。
- **架构设计规格书**：[LayeredPostProcessing_DesignSpec.md](Assets/LayeredPostProcessingLab/Docs/LayeredPostProcessing_DesignSpec.md) — 完整渲染推导、私有 `SeedDepth` 机制、URP 14 调度细节、显存估算与 10 组 35 项 Lab 验证矩阵。
- **版本变更日志**：[CHANGELOG.md](Assets/LayeredPostProcessing/CHANGELOG.md) — 各版本新增特性与修复记录。
