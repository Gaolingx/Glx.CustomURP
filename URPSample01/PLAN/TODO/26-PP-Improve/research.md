# 26-PP-Improve 范围研究（2026-11-29）

本文件记录计划形成前的只读调研结论，作为 `plan.md` 的依据。三路结论分别来自：HDRP 源文件兼容性盘点、URP 集成点核对、仓库验收门禁核对。

## 1. 来源与一致性

来源：`PLAN/TODO/26-PP-Improve/vendor/HDRP14Post/`（初次提交位于 `Packages/.../Shaders/TODO/`，因 Unity 会编译其中的 `.cs`，已整体移出包）
参考：`E:\workspace\GitHub\HDRPSample01\Library\PackageCache\com.unity.render-pipelines.high-definition@14.0.12`

- 39 个 `.compute`、7 个 `.shader`、15 个 `.hlsl`、17 个 `Components/*.cs`、`HDRenderPipeline.PostProcess.cs`（5,342 行）。
- 逐字节对比：`HDRenderPipeline.PostProcess.cs` 与 HDRP 包一致；所有 shader/compute/hlsl 与 HDRP `Runtime/PostProcessing/Shaders/` 一致，无本地修改。
- 因此后续所有差异都应来自我们自己的移植提交，便于 `git diff` 审阅。

## 2. 兼容性盘点

### 2.1 Volume 组件

| 组 | HDRP 专属依赖 | 复杂度 | 处理 |
|---|---|---|---|
| 13 个（ChannelMixer、ColorAdjustments、ColorCurves、Exposure、FilmGrain、LensDistortion、LiftGammaGain、PaniniProjection、ShadowsMidtonesHighlights、SplitToning、Tonemapping、Vignette、WhiteBalance） | 命名空间、`VolumeComponentMenuForRenderPipeline(typeof(HDRenderPipeline))`、`HDRPHelpURLAttribute` | S | 改菜单类型/前缀；把 `HDRPHelpURLAttribute` 复制到 URP 程序集或删除 |
| Bloom、ChromaticAberration、DepthOfField、MotionBlur | 额外依赖 `VolumeComponentWithQuality`、`ScalableSettingLevelParameter`、`GetPostProcessingQualitySettings()`、`(HDRenderPipeline)RenderPipelineManager.currentPipeline` | S/M | 去掉 `VolumeComponentWithQuality`，`quality` 保留为普通参数；`UsesQualitySettings()` 恒 false，使用本地 override |

注意：URP `Runtime/Overrides/` 已有 17 个同名组件。迁移期必须把 HDRP 组件菜单改为 `Post-processing (HDRP)/...`，否则 Add Override 列表出现重名；P6 删除 URP 组件后再恢复原名。

### 2.2 `HDRenderPipeline.PostProcess.cs`

外部引用计数：`HDShaderIDs` ×361（163 个名字）、`HDCamera` ×66（40 个成员）、`HDProfileId` ×50、`FrameSettingsField` ×22、`HDUtils` ×18、`HDAdditionalCameraData` ×14、`DLSSPass` ×9、`BlueNoise` ×4、`PrepassOutput` ×1。

- **可删除且不影响核心观感**：DLSS 块（约 660–762 行）、Path Tracing 累积（`m_SubFrameManager`）、HDRP CustomPostProcess、Debug HDR xy/直方图可视化、LensFlare 云遮挡。
- **必须保留**：StopNaN、DynamicExposure（含 Fixed/Curve/Physical/Histogram）、TAA、SMAA、DoF、MotionBlur、Panini、Bloom、ColorGrading、Uber、FXAA、FinalPass、AlphaCopy（按需）。
- **机械替换**：`HDProfileId` → 静态 `ProfilingSampler` 表；`HDShaderIDs` → 生成一个 `HDShaderIDs` 兼容类；`HDUtils.DrawFullScreen` → `CoreUtils.SetRenderTarget` + `DrawProcedural`；`defaultResources.shaders.*` → `HDRPPostProcessData`。
- **结构性缺口**：`FrameSettings`（20 个字段）与 `HDCamera`（40 个成员）没有 URP 等价物，必须写兼容层；`RenderPostProcess` 还接收 `in PrepassOutput`。

### 2.3 Shader

| 组 | HDRP 专属依赖 | 结论 |
|---|---|---|
| `LutBuilder3D.compute` | 仅 core（ACES/Color/HDROutput） | 可直接移植 |
| UberPost、Bloom 三件套、Panini、NaNKiller、AlphaCopy、ClearBlack、CAS、EASU | 仅 `ShaderVariables` 的屏幕尺寸/RTHandle scale + `BloomCommon`/`PostProcessDefines` | shim 可解决 |
| FinalPass、FXAA、RTUpscale、SMAA | 同上；SMAA 需要 `_CameraDepthTexture` | shim 可解决；SMAA 与 URP 版同源（去注释仅 18 行差异） |
| Exposure/Histogram 系列 | `ExposureCommon`/`HistogramExposureCommon`、`_XRViewCount` | shim + C# 直方图缓冲 |
| DoF 12 个 compute + DoFGatherUtils | `DepthOfFieldCommon`、`RaytracingSampling`（独立头）、`_TaaFrameInfo`、`_CameraMotionVectorsTexture` | shim 可解决 |
| MotionBlur 5 个 compute | `BuiltinData.hlsl` 只用 `DecodeMotionVector/EncodeMotionVector/PixelSetAsNoMotionVectors` | 20 行替代头 |
| TAA | `_StencilTexture`、`_TaaFrameInfo`、MV、屏幕尺寸/RTHandle scale | 需要深度附件 stencil + history |
| LensFlareDataDriven + MergeOcclusion | core LensFlareCommon + HDRP ScreenSpaceLighting/DebugDisplay/GBuffer2，target 5.0 | 遮挡计算延后，flare 本体保留 |
| DLSSBiasColorMask | `_StencilRef` | 删除 |

所有 46 个文件带 `#pragma only_renderers d3d11 playstation xboxone xboxseries vulkan metal switch`，**不包含 GLES/GLES3/WebGL**；D3D12 由 d3d11 token 覆盖。`B10G11R11` UAV 在 D3D11.1+ 可用，GLES3 不保证。

### 2.4 需要的 shim 头

`HDRPPostProcessShim.hlsl` 需要提供：

- TextureXR 全家桶（HDRP `TextureXR.hlsl` 在 core 14 无等价物，整份拷贝）；
- 全局：`_ScreenSize`、`_PostProcessScreenSize`、`_RTHandleScale`、`_RTHandlePostProcessScale`、`_ZBufferParams`、`_ProjectionParams`、`_TaaFrameInfo`、`_TaaJitterStrength`、相机/上一帧矩阵、`_TimeParameters`、`_DeltaTime`、`_XRViewCount`；
- 辅助：`ClampAndScaleUV*`、`FromOutputPosSSToPreupsample*`、`SCREEN_COORD_*`（core 已有）、`DecodeMotionVector/EncodeMotionVector/PixelSetAsNoMotionVectors`；
- 小文件：`PostProcessDefines.hlsl`、`BloomCommon.hlsl`、HDRP 版 `ScreenCoordOverride.hlsl`、`RaytracingSampling.hlsl`。

## 3. URP 集成点

### 3.1 RenderGraph 不可用

- 所有 URP 资产 `m_EnableRenderGraph: 0`（`Assets/Settings/URP-*.asset:71`）。
- `UniversalRenderPipeline.cs:305` 只有在 `RENDER_GRAPH_ENABLED` 下才读取 `asset.enableRenderGraph`。
- 自定义 feature（ScreenSpaceLighting、ScreenSpaceCommon、ContactShadows、GTAO、ClusteredDeferred、RayTracing）没有 `RecordRenderGraph` 实现。
- 结论：HDRP 的 RenderGraph pass 必须通过线性 shim 或逐 pass 直写落到 CommandBuffer；不能开 URP RG。

### 3.2 接管点

| 文件:行 | 改动 |
|---|---|
| `Runtime/PostProcessPasses.cs:41-43,52-56,108-111` | `ColorGradingLutPass` 移除；`PostProcessPass` → `HDRPPostProcessPass`；final pass → `HDRPPostProcessFinalPass`；`m_AfterPostProcessColor` 保留 |
| `Runtime/UniversalRenderer.cs:241-245` | accessor 类型 |
| `UniversalRenderer.cs:411,443,471` | 创建/销毁/释放 history |
| `UniversalRenderer.cs:735-744` | post 开关；`isCreated` 语义改为 HDRP data 存在 |
| `UniversalRenderer.cs:765` | `cameraHasPostProcessingWithDepth` 需包含 HDRP DoF/MB/TAA |
| `UniversalRenderer.cs:1141-1145` | 删除 URP LUT 生成/enqueue |
| `UniversalRenderer.cs:1255,1594-1597` | 为 TAA/DoF/MB 请求 motion vectors |
| `UniversalRenderer.cs:1322-1336` | after-post 目标与 final 条件 |
| `UniversalRenderer.cs:1347-1348,1403-1407` | 主链 Setup/Enqueue |
| `UniversalRenderer.cs:1356-1357` | final pass 替代 `setupFinalPass` |
| `UniversalRenderer.cs:1367-1380` | 无 post 时保留 `FinalBlitPass` |
| `UniversalRenderPipeline.cs:1021-1048` | `CheckPostProcessForDepth` 改为查询 HDRP 组件 |
| `UniversalRenderPipeline.cs:1471-1482` | `InitializePostProcessingData` 的 LUT 尺寸/格式改用 HDRP 设置 |
| `UniversalRenderPipeline.cs:1000,1321-1322` | Volume 栈继续复用 |

### 3.3 资源来源

| HDRP 输入 | URP 来源 | 缺口 |
|---|---|---|
| scene color | `cameraColorTargetHandle` | 无 |
| depth + stencil | `m_ActiveCameraDepthAttachment`（D24S8/D32S8） | 不能用 R32 `m_DepthTexture` |
| motion vectors | `m_MotionVectorColor` | 需主动请求 |
| depth pyramid | `ScreenSpaceDepthPyramidSystem`/`PackedMipChainInfo` | 后处理开启时需常开或自建 |
| history | `CameraHistoryStore<T>`（已按相机/XR eye/resize/reset 管理） | 新增 HDRP 历史类型 |
| blue noise/film grain/SMAA LUT | `PostProcessData.textures` | HDRP 需要 RGB blue noise，需补 |
| lens flare | core `LensFlareCommonSRP` | 遮挡 compute 延后 |
| 物理相机 | `Camera.aperture/shutterSpeed/iso` | anamorphism 需新增字段 |
| post size/scale | `DynamicResolutionHandler` | 需重建 `postProcessScreenSize/postProcessRTScales` |

### 3.4 必须新建

`Runtime/HDRPPostProcess/`：`HDRPPostProcessPass`、`HDRPPostProcessFinalPass`、`Compat/HDCamera`（40 成员子集）、`Compat/FrameSettings`、`HDRPPostHistory`（复用 `CameraHistoryStore`）、`RenderGraphShim/`、`HDRPPostProcessData`、`Compat/HDShaderIDs`（可从 HDRP 源生成）、`Editor/HDRPPostVolumeMigration`。

## 4. 验收环境

- Unity `2022.3.62f1`，exe `D:\Program Files\Unity\Hub\Editor\2022.3.62f1\Editor\Unity.exe`。
- EditMode/PlayMode 命令与 wrapper：`PLAN/Done/01-ScreenSpaceLighting/validation/T1/Invoke-T1Unity.ps1`（快照/恢复 4 个 ProjectSettings 文件；不要与 `-runTests` 同用 `-quit`）。
- T12 图像矩阵：`ScreenSpaceLightingT12Verification.RunT12Verification`（34/34/35 用例，含 PostProcessingOn/TemporalAA/MotionBlur/MSAA4x/CameraStack 等）。
- RenderDoc MCP：`capture_frame`、`open_capture`、`list_events/passes/draws`、`get_pass_info`、`goto_event`、`export_buffer`、`pick_pixel`；工作客户端 `PLAN/Done/05-ScreenSpaceRefractionImprove/tools/rdmcp.py`。
- 本机 PlaybackEngines 只有 windowsstandalonesupport：**Android Vulkan/GLES3 与真实 HMD 无法在本机自动验证**，只能标 PENDING 或 owner 设备签收。
- 证据格式沿用 `PLAN/ACCEPTANCE.md`：`Freeze.json`、`Comparison.json`、`Player.json`、hash、PNG、gate 表 + `已知限制`。

## 5. 需要 P0 验证的假设

1. 线性 RenderGraph shim 的 transient 纹理/ComputeBuffer 生命周期与屏障在 D3D11/Vulkan 上可用，120 帧无泄漏。
2. `HDCamera` 兼容层能从 `CameraData` 取得 HDRP 所需的 postprocess viewport、RT scale、history 尺寸与物理相机参数。
3. URP 深度附件 stencil 可被 TAA 采样，且不触发格式/解析问题。
4. URP `_MotionVectorTexture.xy` 与 HDRP `DecodeMotionVector` 语义一致（已核对源码，需运行验证）。
5. 3D LUT + Uber compute 在 URP RTHandle 上可写（`B10G11R11` UAV 或回退 `R16G16B16A16`）。

## 6. 决策记录

见 `plan.md` §2。关键决策：D1 完整 Exposure、D2 GLES3 关闭后处理、D3 CommandBuffer + 线性 RG shim、D4 保留 HDRP 命名空间/迁移期菜单前缀、D5 quality 扁平化、D7 保留 URP UI/final blit/after-post、D8 删除 DLSS/PT/CustomPostProcess/Debug。
