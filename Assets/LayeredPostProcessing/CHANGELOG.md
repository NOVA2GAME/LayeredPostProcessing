# Changelog

All notable changes to this package will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.0.0] - 2026-12-30

### Added
- 新增 4 个独立原生 URP `VolumeComponent`（菜单 `Nova/Layered VFX/`）：
  - `LayeredVFXBloom`：对齐 URP 原生 Bloom 参数，支持 HighQuality（13-tap + 9-tap Tent + Karis 预过滤）与 Dual Kawase 快速路径。
  - `LayeredVFXColorAdjustments`：特效独立调色（`PostExposure`、`Contrast`、`ColorFilter`、`Saturation`），零额外 RT 与 DrawCall，采用 0.18 零点锚定对比度严格保持纯黑为 0。
  - `LayeredVFXToneMapping`：特效专属固定色调映射（`None` / `Neutral` / `ACES` / `SoftClip`），严格满足 `T(0) = 0`。
  - `LayeredVFXDistortion`：可选屏幕空间热扭曲（`Scale`、`Target`、`MaxDistortionUV`、`DepthReject`），未激活时零开销。
- 新增 `LayeredVFXSeedDepth.shader` 与私有单采样深度通道（`VFXDepthRT` / `DistortionDepthRT`），全分辨率 1:1 Point、降分辨率源像素精确区间最近深度归约，稳定兼容 Forward 与 Deferred 管线；新增 `LayeredVFXDepthRequestPass`（Event `450`）确保主场景常规软粒子在透明绘制前获取有效深度。
- 新增 `LayeredPostProcessingFeature.CompositeBlendMode`（`Coverage` / `AdditiveOnly`），兼容未分离 Alpha 的老式加法粒子零黑边接入。
- 新增 `LayeredPostProcessingFeature.CaptureEvent` / `CompositeEvent` 可配置注入时机（含编辑器告警/报错与运行时回退保护）及 `LayeredPostProcessingFeature.GlobalEnabled` 运行时快速旁路开关（仅拦截 PlayMode Game 相机，不影响 Scene View 预览）。
- 新增热扭曲临时纹理空闲帧自动回收（连续 60 帧未激活自动释放 `DistortionRT`/`DistortionDepthRT`/`SourceColorRT`/`SecondaryColorRT`），并在降分辨率离屏捕获期间同步/恢复 `_ScreenParams`/`_ScaledScreenParams`/`_ScreenSize`。
- 为 4 个 Volume 组件补充自定义 `VolumeComponentEditor` 检视器；完善配置审计（含禁用 Feature 检查与 URP `Particles/Unlit` `_SrcBlendAlpha`/`_DstBlendAlpha` 识别）及 Lab 10 组 35 项对照场景与 EditMode / PlayMode 自动化像素回归测试。

### Changed
- 架构重构为原生 URP Volume 驱动，移除独立 `LayeredPostProcessingProfile` 资产、`LayeredVFXVolumeOverride`、`LayeredVFXSource` / `LayeredVFXRegistry` 旁路注册表与冗余画质/场景视图开关。
- 颜色捕获默认兼容 `VFXColor`、`UniversalForward`、`UniversalForwardOnly` 与 `SRPDefaultUnlit`。
- 优化 `LayeredVFXBloomPass` 与 `LayeredVFXCompositePass`，消除每帧字符串 GC 分配并统一使用 `MaterialPropertyBlock` + `CoreUtils.DrawFullScreen`。

### Fixed
- 修复 URP 14 Deferred + 第三方 Feature 管线下借用主深度导致的 `Full` 分辨率不可见与降分辨率前景遮挡失效问题。
- 修复同一 `CommandBuffer` 多重绘制共享 `Material` 导致的纹理绑定互相覆盖问题，以及无 `FinalPost` 的 MSAA 相机在 Event `600` 处的 Resolve 兼容性问题。
- 修复 D3D11 FXC 下 `NaN`/`Inf` 清洗被优化导致的 Bloom 异常黑块问题。

## [0.1.0] - Initial Prototype

### Added
- 初始化 `Nova LayeredPostProcessing` UPM 纯净包与 `LayeredPostProcessingLab` 验证工程骨架。
- 完成单相机离屏特效分离渲染、独立 Bloom 与屏幕空间热扭曲初版实现与设计规格。
