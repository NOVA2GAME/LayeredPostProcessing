<div align="center">

# Nova LayeredPostProcessing

![Unity](https://img.shields.io/badge/Unity-2022.3%2B-000000?style=flat-square&logo=unity&logoColor=white)
![URP](https://img.shields.io/badge/URP-14.0.11-2563EB?style=flat-square)
![UPM](https://img.shields.io/badge/UPM-v1.0.0-16A34A?style=flat-square)
![License](https://img.shields.io/badge/License-MIT-F59E0B?style=flat-square)

**面向 Unity 2022.3 + URP 14 的单相机分层特效后处理插件**
<br />
通过单台 Base Camera、一个 `ScriptableRendererFeature` 与原生 URP `Volume` 组件，实现特效离屏独立 Bloom、独立调色、固定色调映射与可选屏幕空间热扭曲，确保同一特效在不同后处理配置的美术场景中表现一致，无需修改 URP 源码或替换项目母 Shader。

</div>

---

## 核心特性

- **原生 URP Volume 驱动**：提供 4 个独立 `VolumeComponent`（`LayeredVFXBloom`、`LayeredVFXColorAdjustments`、`LayeredVFXToneMapping`、`LayeredVFXDistortion`），默认休眠、按需叠加，无需额外维护独立 Profile 资产，支持全局统一或按关卡局部微调。
- **开箱兼容既有特效管线**：默认捕获 `VFXColor` 与标准 URP 透明 `LightMode`（`UniversalForward`、`UniversalForwardOnly`、`SRPDefaultUnlit`）；提供 `Coverage` 与 `AdditiveOnly` 双合成模式，老式未分离 Alpha 的加法粒子零改 Shader、无黑边。
- **私有 `SeedDepth` 硬件深度遮挡**：颜色与热扭曲捕获均由 `_CameraDepthTexture` 还原同尺寸私有单采样深度缓冲（全分辨率 1:1 Point / 降分辨率源像素精确区间归约），稳定兼容 Forward 与 Deferred（含第三方体积云/后处理 Feature）、MSAA 1×~4× 及任意分辨率缩放；内置 `BeforeRenderingTransparents` 前置深度请求，不干扰主场景普通软粒子。
- **零额外开销的独立调色与按需热扭曲**：`LayeredVFXColorAdjustments`（`PostExposure`/`Contrast`/`ColorFilter`/`Saturation`）直接合并至合成 Pass（0 额外 RT、0 额外 DrawCall，严格 `0 -> 0` 不抬灰）；热扭曲未激活时不分配 RT，关闭后连续空闲 60 帧自动释放显存；运行时提供 `LayeredPostProcessingFeature.GlobalEnabled` 供对象池一键旁路 Game 相机。
- **零每帧 GC 与纯净 UPM 隔离**：运行时热路径零字符串 GC 分配；纯净可分发包位于 `Assets/LayeredPostProcessing/`，验证场景（10 组 35 项预设）与 EditMode/PlayMode 自动化测试隔离于 `Assets/LayeredPostProcessingLab/`。

---

## 渲染管线速览

```mermaid
flowchart LR
    Scene["场景与通道 1 主流程特效"] --> Capture["CaptureEvent (默认 500)\nSeedDepth 捕获 VFXColorRT\n(可选) 捕获 DistortionRT"]
    Capture --> ScenePP["550 · URP 场景主后处理"]
    ScenePP --> VFXPP["CompositeEvent (默认 600)\n独立 Bloom -> 独立调色 -> 固定映射\nCoverage / AdditiveOnly 合成\n(可选) SceneAndVFX / SceneOnly 热扭曲"]
    VFXPP --> Final["600+ · URP FinalPost (FXAA) / FinalBlit"]
```

---

## 工程结构

```text
LayeredPostProcessing/
├── Assets/
│   ├── LayeredPostProcessing/          # 纯净可导出 UPM 插件包 (cn.nova2.layeredpostprocessing)
│   │   ├── Documentation/              # 使用与接入指南
│   │   ├── Editor/                     # Feature & 4 个 VolumeComponent 自定义检视器、配置审计（Nova.LayeredPostProcessing.Editor）
│   │   ├── Resources/Shaders/          # SeedDepth / Capture / Bloom / Composite / Distortion Shader
│   │   ├── Runtime/                    # Feature、5 个 RenderPass、4 个 VolumeComponent（Nova.LayeredPostProcessing）
│   │   ├── CHANGELOG.md
│   │   ├── LICENSE.md
│   │   └── package.json
│   └── LayeredPostProcessingLab/       # 验证工程与自动化回归（不随 UPM 包分发）
│       ├── Content/                    # 跨场景对照 Volume、测试材质与标准特效 Prefab
│       ├── Docs/                       # 架构设计规格书
│       ├── Editor/                     # 验证场景构建器
│       ├── Runtime/                    # 10 组 35 项对照矩阵、HUD 控制器与像素探针
│       ├── Scenes/                     # LayeredVFXValidation.unity 验证场景
│       ├── Tests/                      # EditMode / PlayMode 自动化测试套件
│       └── Tools/                      # Scan-LayeredSources.ps1 源码与包隔离扫描器
├── LICENSE
└── README.md
```

---

## 环境与依赖

| 项目 | 要求 / 验证基准 |
| :--- | :--- |
| Unity 版本 | `2022.3 LTS`（验证基准：`2022.3.53f1c1`，C# 9.0） |
| 渲染管线 | `com.unity.render-pipelines.universal` `14.0.11` |
| 已验证管线 | Universal Renderer（Forward 及真实项目 Deferred 管线）、Linear 工作空间、HDR 中间颜色、SDR 显示输出 |

---

## 文档导航

- **使用与接入指南（推荐首选）**：[LayeredVFXPostProcessing.md](Assets/LayeredPostProcessing/Documentation/LayeredVFXPostProcessing.md)
- **架构设计规格书（完整详设）**：[LayeredPostProcessing_DesignSpec.md](Assets/LayeredPostProcessingLab/Docs/LayeredPostProcessing_DesignSpec.md)
- **版本变更日志**：[CHANGELOG.md](Assets/LayeredPostProcessing/CHANGELOG.md)
