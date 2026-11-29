# 26-PP-Improve 范围研究（修订，2026-11-29）

本文件记录修订后的只读调研结论。原“整套 HDRP PostProcessing 栈 + HDRP 兼容层”方案已被否决；本轮只迁移效果算法，宿主仍是 URP `PostProcessPass`。

## 1. 来源与基线

- Vendor 参考：`PLAN/Done/26-PP-Improve/vendor/HDRP14Post/`，与 HDRP 14.0.12 逐字节一致。
- 已提交：`47f7c82` 计划、`448a7f3` vendor 基线、`9e81686` vendor 移出包、`cba2517` P0a shader 切片。
- 初次把 `.cs` 放在 `Packages/.../Shaders/TODO` 时 Unity 直接编译并报 CS0246；因此 vendor 整体移到 `PLAN`，包内只放已适配的 shader/compute。该事实决定了本轮**不能再引入 HDRP C# 兼容层**。

## 2. 为什么放弃 HDRP 兼容层

原方案需要：

- 伪造/适配 `HDCamera`（40 个成员）、`FrameSettings`（20 个字段）、`HDShaderIDs`（163 个名字）、`HDProfileId`、`HDUtils`、`defaultResources`；
- 把 HDRP 的 RenderGraph 录制层落到 URP CommandBuffer（或写线性 shim）；
- 移植 17 个 HDRP Volume 组件与 `VolumeComponentWithQuality`；
- 处理 HDRP Exposure 纹理/历史/直方图、3D LUT、FinalPass UI 合成、TAAU。

这些工作量大且与用户要的“效果迁移”无关。修订后只保留 HDRP shader/compute 的算法，C# 侧全部使用 URP 现有数据与资源。

## 3. 保留的 URP 语义

| 项 | 保留 |
|---|---|
| 曝光 | `ColorAdjustments.postExposure`（`_Lut_Params.w`） |
| 颜色分级 | URP `ColorGradingLutPass` + 2D LUT（LDR/HDR 模式） |
| Tonemapping | URP `Tonemapping` 组件与 `LutBuilderHdr/Ldr` |
| Final/UI/HDR | URP `FinalPost.shader`、`DrawScreenSpaceUIPass`、`HDROutputUtils` |
| Volume | URP `Runtime/Overrides/*` 组件 |
| AA 编排 | URP `TemporalAA.cs`、SMAA、FXAA |
| 其他效果 | MotionBlur、Panini、LensFlare 保持 URP |

## 4. 效果迁移可行性

### 4.1 Bloom

- HDRP：`BloomPrefilter.compute`、`BloomBlur.compute`（blur + downsample）、`BloomUpsample.compute`，最多 16 mip，half/quarter 分辨率，bicubic upsample；合成在 Uber 内用 `QuadraticThreshold + lerp`。
- URP：`Bloom.shader` 用 4 个 fragment pass 做金字塔；`SetupBloom` 在 `PostProcessPass.cs:1064`；Uber 加法合成。
- 迁移：保留 URP `Bloom` Volume 参数；用 HDRP 三个 compute 替换金字塔；`PostProcessPass` 内 `cmd.DispatchCompute`；RTHandle mip 沿用现有 `m_BloomMipDown/Up`，补 `enableRandomWrite`；Uber 合成改 HDRP 公式。排除 anamorphic/HDRP quality。
- 参数：URP threshold/intensity/scatter/clamp/tint/dirt/highQualityFiltering/downscale/maxIterations 均可映射；不做 `2^x-1` 语义转换。

### 4.2 UberPost

- HDRP：`UberPost.compute`（RWTexture 输出），包含 spectral chroma、vignette（procedural/masked）、lens distortion、bloom composite、3D LogC LUT、ENABLE_ALPHA。
- URP：`UberPost.shader` 全屏 fragment，2D LUT + analytic tonemap + URP final encoding。
- 迁移：保持 URP fragment 入口，把 HDRP 的合成数学（bloom 能量守恒、chroma、vignette、distortion）移植进 fragment；LUT 仍用 URP 2D LUT，`postExposure` 仍按 URP 位置；不启用 3D LUT/ENABLE_ALPHA/UI 合成。`UberPost.compute` 只作为数学参考，不进入运行路径。

### 4.3 DoF

- HDRP：17 个 compute（CoC、Reproject、Dilate、Prefilter、TileMax、Mip/MipSafe、PreCombineFar、Gather、Combine、ClearIndirectArgs），物理/Bokeh，CoC 历史与 tile。
- URP：`BokehDepthOfField.shader`（5 pass，HDRP 的简化移植）+ Gaussian；`PostProcessPass.DoDepthOfField`。
- 迁移：只替换 `mode=Bokeh`；Gaussian 保留。需要深度金字塔、motion vectors、CoC 历史、间接参数 ComputeBuffer。参数用 URP `DepthOfField`（focus distance/aperture/focal length/blade count），不引入 HDRP physical camera 扩展。深度金字塔可在 post 内按需构建或复用 `ScreenSpaceDepthPyramidSystem`，不能强制开启 SSL。

### 4.4 TAA

- HDRP：`TemporalAntialiasing.hlsl`（740 行），MV rejection、anti-ringing、history contrast、stencil、quality levels、TAAU、POST_DOF。
- URP：`TemporalAA.hlsl`（380 行），jitter/history 由 `TemporalAA.cs` 驱动，DoF 之后执行。
- 迁移：保留 URP 编排/history/jitter/AA 枚举；替换累积核，移植 MV rejection/anti-ringing/history contrast；`_StencilTexture` 取 URP 深度附件（D24S8）；不实现 TAAU/POST_DOF/quality levels（或只保留一个质量）。HDRP 是 TAA→DoF，URP 是 DoF→TAA，保留 URP 顺序并记录差异。

## 5. URP 集成点

| 文件:行 | 用途 |
|---|---|
| `Runtime/Passes/PostProcessPass.cs:344` | 主编排；Bloom/DoF/TAA/Uber 都从这里调用 |
| `PostProcessPass.cs:1064` | `SetupBloom`，改 HDRP compute |
| `PostProcessPass.cs:695` | `DoDepthOfField`，替换 Bokeh 分支 |
| `PostProcessPass.cs:1260` | `SetupColorGrading`，保留 URP LUT/postExposure |
| `PostProcessPass.cs:1348` | `RenderFinalPass`，保留 |
| `Runtime/PostProcessPasses.cs:41-43,52-56,108-111` | 结构不变；只增加新资源引用 |
| `Runtime/Data/PostProcessData.cs` | `ShaderResources` 增加 Bloom compute / 新 Uber shader |
| `Runtime/PostProcessUtils.cs` | 可复用的 RT 分配/参数工具 |
| `Runtime/RendererFeatures/ScreenSpaceCommon/CameraHistoryStore.cs` | DoF/TAA 历史可复用 |
| `Runtime/RendererFeatures/ScreenSpaceCommon/ScreenSpaceDepthPyramidSystem.cs` | 深度金字塔可选复用 |

RenderGraph：URP 资产 `m_EnableRenderGraph: 0`，自定义 feature 无 `RecordRenderGraph`；本轮全部走 compatibility `CommandBuffer`，不启用 RG。

## 6. 平台与格式

- Bloom/DoF compute 需要 RW 纹理；`B10G11R11` UAV 在部分移动 GPU 不可用，C# 需 capability gate 与替代格式（`R16G16B16A16`）。
- `#pragma only_renderers d3d11 ... vulkan metal switch` 保持；GLES/GLES3/WebGL 不参与，后处理在这些平台关闭。
- D3D12 由 HDRP 现有 `d3d11` token 覆盖（HDRP 本身在 D3D12 运行）。
- TAA 需要 stencil：URP 深度附件为 D24S8/D32S8；不要使用 R32 的 `m_DepthTexture`。
- 运动向量：URP `_MotionVectorTexture.xy` 为 UV 空间速度，与 HDRP `DecodeMotionVector` 一致；`PixelSetAsNoMotionVectors` 逻辑需补齐。

## 7. 验收

- 环境：Unity 2022.3.62f1，exe `D:\Program Files\Unity\Hub\Editor\2022.3.62f1\Editor\Unity.exe`。
- 编辑器门禁：batchmode 导入 + BuildPlayer；`^Shader error` 0；EditMode/PlayMode/T12（T12 已有 PostProcessingOn/TemporalAA/MotionBlur/MSAA4x/CameraStack 用例）。
- RenderDoc：`capture_frame`、`list_events/passes/draws`、`get_pass_info`、`goto_event`、`export_buffer`、`pick_pixel`；客户端 `PLAN/Done/05-ScreenSpaceRefractionImprove/tools/rdmcp.py`。
- 新效果全关（T0）必须与父版 1e-6 内一致，证明 URP 曝光/LUT/final/UI 未被改变。
- 本机 PlaybackEngines 只有 windowsstandalonesupport：Android Vulkan/GLES3 与真实 HMD 只能 PENDING/owner 签收。

## 8. P0a 现状与 P0b 裁剪

`cba2517` 包内现有：`HDRPPostProcessShim.hlsl`、`TextureXR.hlsl`、`PostProcessDefines.hlsl`、`BloomCommon.hlsl`、Bloom 三个 compute、`LutBuilder3D.compute`、`UberPost.compute`/`UberPostFeatures`、`NaNKiller.compute`、`FinalPass.shader`、`FXAA.hlsl`、`RTUpscale.hlsl`。

修订后运行路径只需要：shim、TextureXR、PostProcessDefines、BloomCommon、Bloom 三个 compute（P0b）；DoF/TAA shader 在 P2/P3 再加入。其余文件在 P0b 移回 vendor/删除，避免无用导入与变体。

## 9. 决策记录

见 `plan.md` §2：D1 只迁移效果、D2 保留 URP Exposure/ColorGrading/Final、D3 不新增 pass、D4 Bloom/DoF compute + Uber fragment、D5 不做 TAAU、D6 只替换 Bokeh、D7 GLES3 关闭后处理、D8 裁剪 P0a 多余 shader。
