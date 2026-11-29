# 26-PP-Improve（修订）：把 HDRP 效果迁移进 URP 后处理，不引入 HDRP 兼容层

**状态：** P0b、P1、P3（DoF）、P3b（2-mip 颜色金字塔）、P4（默认开启 + 平台门禁 + G1 帧时间）与 P5（删除旧 URP Bloom/Bokeh/Uber 与开关）已实现并完成 D3D11 编辑器/Player 验证（2026-11-29）；P2（TAA）暂缓；Android/GLES3 真机、XR、HDR 显示端、观感签收、父版像素对比与 GPU pass 计数器未取。本文不是签收。
**基线：** `cba2517`（P0a 着色器切片）；计划/基线提交 `47f7c82`、`448a7f3`、`9e81686`。
**范围变更：** 放弃“整套替换 HDRP PostProcessing 栈 + HDRP 兼容层”的方案。**不移植** HDRP Exposure、HDRP Volume 组件、`HDCamera`/`FrameSettings`/`HDShaderIDs`/`HDUtils`、RenderGraph shim、3D LUT、TAAU 以及依赖 HDRP 相机/质量参数的选项。**主要迁移** Bloom、UberPost、DoF、TAA 等效果算法，宿主仍是 URP 的 `PostProcessPass`，曝光/颜色分级/Final/UI/HDR 输出继续使用 URP 语义。

---

## 0. 范围与保留项

### 0.1 迁移（in scope）

| 效果 | HDRP 参考 | URP 宿主 | 保留的 URP 语义 | 明确排除 |
|---|---|---|---|---|
| Bloom | `BloomPrefilter/Blur/Upsample.compute`、`BloomCommon.hlsl` | `PostProcessPass.SetupBloom` + `Bloom` Volume | threshold/intensity/scatter/clamp/tint/dirt/highQualityFiltering/downscale/maxIterations | anamorphic、HDRP quality 档位 |
| UberPost | `UberPost.compute` 的合成数学 | `Shaders/PostProcessing/UberPost.shader`（全屏 fragment） | URP 2D LUT、`ColorAdjustments.postExposure`、Tonemapping、最终色彩编码 | HDRP 3D LUT、ENABLE_ALPHA、HDRP UI 合成 |
| DoF | HDRP DoF compute 链（CoC/Gather/Combine 等） | `DepthOfField` Volume（Bokeh） + `PostProcessPass` | focus distance/aperture/focal length/blade count、现有 Gaussian 模式 | HDRP physical camera 扩展、HDRP quality/FrameSettings |
| TAA | `TemporalAntialiasing.hlsl` 的累积/拒绝/抗振铃 | `TemporalAA.cs` + `TemporalAA.hlsl` | URP jitter、history、`AntialiasingMode.TemporalAntiAliasing`、DoF 后执行顺序 | TAAU、POST_DOF、HDRP 动态分辨率档位 |
| 其他 | — | 保持 URP | MotionBlur、Panini、LensFlare、SMAA、FXAA、FinalPost | — |

### 0.2 明确不迁移

- HDRP `Exposure`（Fixed/Curve/Physical/Histogram）与曝光纹理/历史/直方图；继续使用 URP `ColorAdjustments.postExposure`。
- HDRP Volume 组件（17 个）与 `VolumeComponentWithQuality`；继续使用 URP `Runtime/Overrides/` 组件。
- HDRP `HDCamera`、`FrameSettings`、`HDShaderIDs`、`HDUtils`、`HDRenderPipelineRuntimeResources`。
- HDRP RenderGraph 录制层/线性 shim；继续使用 URP compatibility `CommandBuffer`。
- HDRP 3D LUT（`LutBuilder3D`）、HDRP `FinalPass`/`CompositeWithUIAndOETF`、DLSS、Path Tracing、Custom PostProcess、Debug HDR 可视化。
- HDRP 物理相机/anamorphism/FlipY 等相机参数扩展；需要时只用 URP `Camera`/`AdditionalCameraData` 已有字段。

### 0.3 已提交的 P0a 与本次修订的关系

`cba2517` 把 Bloom、LUT3D、Uber、Final、NaNKiller 等 shader 复制进了 `Shaders/HDRPPostProcess`，并通过 D3D11 导入。修订后：

- **保留**：`HDRPPostProcessShim.hlsl`、`TextureXR.hlsl`、`BloomCommon.hlsl`、`PostProcessDefines.hlsl`、Bloom 三个 compute。
- **P0b 裁剪**：`LutBuilder3D.compute`、`FinalPass.shader`、`FXAA.hlsl`、`RTUpscale.hlsl`、`NaNKiller.compute`、`UberPost.compute`/`UberPostFeatures` 不再作为运行路径（Uber 数学改为 URP fragment；LUT/Final/StopNaN 继续用 URP）。保留在 vendor 参考中，必要时再取用。
- 不再创建 `Runtime/HDRPPostProcess/Compat`、`RenderGraphShim`、`Components`；这些空目录在 P0b 清理。

## 1. 终态架构

```text
UniversalRenderer
  └─ PostProcessPasses（URP 现有结构不变）
       ├─ ColorGradingLutPass        // 保留：URP 2D LUT + postExposure + tonemap
       ├─ PostProcessPass            // 保留：编排 URP 顺序
       │    ├─ HDRP Bloom compute    // 替换 URP Bloom.shader 的金字塔
       │    ├─ HDRP DoF compute      // 替换 URP Bokeh DoF（Gaussian 保留）
       │    ├─ HDRP TAA              // 替换 URP TemporalAA.hlsl 的累积核
       │    └─ HDRP Uber fragment    // 替换 URP UberPost.shader 的内部数学
       └─ Final PostProcessPass      // 保留：FXAA/SMAA/HDR 输出/UI 合成
```

- **不新增 ScriptableRenderPass**，不改变 URP 的 pass 顺序、after-post、UI overlay、camera stacking、HDR 输出。
- Bloom/DoF 的 compute 通过现有 `CommandBuffer` 在 `PostProcessPass` 内 dispatch；RTHandle 沿用 URP 的分配方式。
- TAA 继续由 `TemporalAA.cs` 驱动 jitter/history；只替换 HLSL 累积核，不引入 TAAU。
- UberPost 继续是 URP 的全屏 fragment pass；把 HDRP 的 bloom 能量守恒合成、spectral chroma、masked vignette、lens distortion 等数学移植进来。**LUT 仍用 URP 2D LUT**，`postExposure`/tonemap/final encoding 仍按 URP 路径。
- `HDRPPostProcessShim.hlsl` 继续提供 `_ScreenSize`/`_PostProcessScreenSize`/`_RTHandle*`/sampler/UV clamp；C# 在每个相机的 command buffer 上设置这些全局，不使用 HDRP `HDCamera`。

### 1.1 文件落位

```text
Shaders/HDRPPostProcess/
  HDRPPostProcessShim.hlsl
  TextureXR.hlsl / PostProcessDefines.hlsl / BloomCommon.hlsl
  BloomPrefilter.compute / BloomBlur.compute / BloomUpsample.compute
  （P2/P3 再加入 DoF compute 与 TAA hlsl）
Runtime/PostProcessing/HDRP/
  HDRPBloom.cs          // RTHandle mip + compute dispatch
  HDRPDepthOfField.cs   // P3
  HDRPTemporalAA.cs     // P2：只做 URP 数据到 TAA 参数的映射
  HDRPUberCommon.cs     // 参数打包与 keyword
  HDRPPostProcessResources.cs // 或扩展 PostProcessData.ShaderResources
Assets/Tests/PostProcessing/  // 独立夹具/Profile/Renderer/PlayMode
```

### 1.2 参数与语义映射

- **Bloom**：URP `threshold`/`intensity`/`scatter`/`clamp`/`dirt`/`highQualityFiltering` 直接映射；`downscale`/`maxIterations` 映射 mip 数；不做 anamorphic。合成改成 HDRP 的 `QuadraticThreshold + lerp`（Bloom 能量守恒），`intensity` 仍按 URP 的 0–∞ 解释，不采用 HDRP 的 `2^x-1`。
- **Uber**：URP `ColorAdjustments.postExposure` → 在 LUT 前乘 `2^EV`；URP 2D LUT（`_InternalLut`/`_Lut_Params`）替代 HDRP `_LogLut3D`；URP `Tonemapping` 保持 LDR/analytic 路径；HDRP 的 `_BloomThreshold` 合成、spectral chroma、vignette masked 模式按需移植。`ENABLE_ALPHA` 不启用。
- **DoF**：URP `DepthOfField` Volume 的 `mode=Bokeh` 走 HDRP DoF compute；`Gaussian` 继续走 URP。焦点距离/光圈/焦距/叶片数直接映射；不使用 HDRP `HDCamera` 的 physical 扩展。深度金字塔在 `PostProcessPass` 内按需构建或复用现有 `ScreenSpaceDepthPyramidSystem`。
- **TAA**：URP `TemporalAA.cs` 继续提供 jitter、previous view-proj、history、reset；HDRP HLSL 提供 MV rejection/anti-ringing/history contrast。`_StencilTexture` 从 URP 深度附件（D24S8）取；不实现 TAAU、POST_DOF。TAA 仍在 DoF 之后执行（URP 顺序），与 HDRP 的 TAA→DoF 不同，作为有意分歧记录。

## 2. 设计决策

| 编号 | 决策 | 理由 / 影响 |
|---|---|---|
| D1 | **只迁移效果，不迁移 HDRP 后处理框架** | 避免 5.3k 行 HDCamera/FrameSettings/RG 兼容层；URP 的 pass/volume/final 继续工作 |
| D2 | **保留 URP Exposure/ColorGrading/Tonemapping/Final/UI/HDR** | 用户要求“这部分按原来的 URP 语义”；Exposure 不进入本轮 |
| D3 | **不新增 ScriptableRenderPass** | 不改变 pass 顺序、after-post、camera stacking；降低回归面 |
| D4 | **Bloom/DoF 用 compute，Uber 用 fragment** | Bloom/DoF 的 HDRP 算法是 compute；Uber 保持 URP 全屏 fragment，避免 UAV 与 3D LUT 依赖，移动端更稳 |
| D5 | **TAA 只替换累积核，不引入 TAAU** | 保留 URP jitter/history/AA 枚举；TAAU 依赖 HDRP 动态分辨率与 upscale，超出本轮 |
| D6 | **DoF 只替换 Bokeh，Gaussian 保留** | URP Gaussian 是低端兜底；HDRP DoF 是物理/Bokeh 链 |
| D7 | **GLES3/无 compute 平台关闭后处理** | HDRP compute 与 UAV 不保证；非 compute 平台只做最终 blit，输出一次警告 |
| D8 | **P0a 多余 shader 在 P0b 裁剪** | LUT3D/FinalPass/NaNKiller/Uber compute 不作为运行路径，vendor 保留参考 |

## 3. 阶段计划

> 每阶段结束必须可运行、可 A/B；证据写入 `PLAN/Done/26-PP-Improve/validation/<phase>/`。

### P0b 裁剪 + Bloom/Uber 接入（2–3 天）

交付：
- 删除 P0a 中不用的包内 shader（LUT3D/FinalPass/FXAA/RTUpscale/NaNKiller/Uber compute）；保留 Bloom 三件套 + shim。
- 扩展 `PostProcessData.ShaderResources`：Bloom 三个 compute；新增 `HDRPBloom.cs`。
- `PostProcessPass.SetupBloom` 改为 HDRP compute 金字塔；`UberPost.shader` 合入 HDRP bloom 能量守恒公式（先只做 bloom composite）。
- 每相机设置 `_PostProcessScreenSize`/`_RTHandlePostProcessScale`/`_RTHandleScale`；实现 URP 数据到 compute 的绑定。
- `useHDRPEffects` 开关（默认关）用于 A/B；默认路径仍走 URP。

完成判据：
- D3D11 导入 0 shader/C# error；Bloom on/off A/B；Uber off 路径与父版 1e-6 内；120 帧无 RTHandle 泄漏；RenderDoc 看到 Bloom prefilter/blur/upsample dispatch。
- 若 compute 在 Vulkan/D3D12 上失败，记录并调整格式/绑定。

**实施记录（2026-11-29）：**
- `PostProcessData.ShaderResources` 增加 `bloomPrefilterCS`/`bloomBlurCS`/`bloomUpsampleCS`，并在 `PostProcessData.asset` 写入 GUID。
- 新增 `Runtime/PostProcessing/HDRP/HDRPBloom.cs`：UAV mip 分配、HDRP mip 计数与尺寸、guard band dispatch、threshold/scatter/clamp 参数、shim 全局尺寸；格式按 `FormatUsage.LoadStore` 选择，失败回退 URP。
- `PostProcessPass.SetupBloom` 拆为 HDRP/URP 两条路径；`useHDRPEffects`（默认关）经 `PostProcessParams` 传入；仅在 Linear、非 RGBM、compute 与 UAV 可用时启用 HDRP。
- `UberPost.shader` 增加运行时 `_Bloom_HDRP` 分支与 `QuadraticThreshold` 能量守恒合成；关闭时保留原 URP 加法路径。
- `BloomPrefilter.compute` 增加 `_BloomClampMax`，保留 URP `Bloom.clamp` 语义（对 HDRP 原文件的唯一运行路径改动）。
- 已取证据：`validation/compile/p0b-import-gate.txt`（exit 0，0 shader/0 C# error）、`validation/runtime/EditMode-2026-11-29.xml`（613 项，612 通过；1 项为无关的既有 SSR 源文本断言）。
- D3D11 Player + RenderDoc：`validation/p0b/Player/`。Bloom marker 内 HDRP 为 12 个 dispatch（prefilter 1 + blur 1 + downsample 5 + upsample 5），URP 为 16 个 blit draw、0 dispatch；A/B 图与 `Report.json` 记录 URP/HDRP halo 亮度、图像差与 120 帧泄漏 smoke（RT 23→23）。
- 未取：父版 `useHDRPEffects=false` 的 1e-6 像素对比、D3D12/Vulkan 绑定、GLES3 回退、Bloom 观感签收。详见 `validation/README.md`。

### P1 UberPost 完整迁移（2–3 天）

交付：
- HDRP Uber 数学完整进 `UberPost.shader`：spectral chromatic aberration、masked vignette、lens distortion、bloom dirt、dither/grain（保留 URP 的 grain/dither 入口）、`postExposure` 位置与 URP LUT 顺序。
- 参数打包放入 `HDRPUberCommon.cs`；不引入 HDRP 3D LUT/ENABLE_ALPHA。
- 逐效果 keyword 与 URP 现有 variant 预算核对。

完成判据：
- 每项 Uber 功能 on/off A/B；URP LUT/tonemap 不变；HDR 输出/UI 不变；variant 数记录。

**实施记录（2026-11-29）：**
- URP Volume 增加 HDRP 参数：`ChromaticAberration.spectralLut/maxSamples`、`Vignette.mode/mask/opacity/roundness`（`VignetteMode` 枚举 + `VignetteModeParameter`）。旧 Profile 缺省仍为 procedural。
- 新增 `Runtime/PostProcessing/HDRP/HDRPUberCommon.cs`：内置 3x1 spectral LUT（无外部 LUT 时）、HDRP CA/vignette 参数打包与纹理绑定。
- `UberPost.shader`：在 `useHDRPEffects` 下用运行时 `_Chroma_HDRP`/`_Vignette_HDRP` 分支启用 HDRP spectral CA（最多 24 采样）和 HDRP vignette（procedural roundness + masked mask/opacity）；URP 路径保留固定 3 样本 CA 与 URP `ApplyVignette`。
- Lens distortion 在 URP 与 HDRP 的 C# 打包和 `DistortUV` 已一致，无需改动；LUT、tonemap、`postExposure`、grain/dither 保持 URP；bloom dirt 保持 URP 语义（`dirtIntensity` 不乘 bloom intensity）。
- 已取证据：`validation/p1/Player/`。三帧 D3D11 抓帧（URP / HDRP procedural / HDRP masked）；HDRP Uber draw 绑定 3x1 spectral LUT 与 64x64 mask（`get_resource_usage` = `PS_Resource`）；三帧共用像素 shader `ResourceId::8688`，未新增 `multi_compile` 变体；halo mean delta 0.00959、masked halo 0.276 vs procedural 0.499；120 帧 RT 23→23。
- 未取：HDR/UI 输出、D3D12/Vulkan、XR、父版 1e-6、观感签收。

### P2 TAA（3–4 天）— 暂缓

> **2026-11-29 用户决定暂缓本阶段，保留 URP 自带 TAA，先做 P3。** 前置研究结论：HDRP TAA 不能整套直搬（4 pass、prev/next 双 history、R16_SFloat velocity magnitude、stencil 排除、HDCamera 全局）；可行路线是只搬 POST_DOF 档算法核进 URP 单 pass。该研究不推翻本节范围，仅作为后续恢复 P2 的输入。恢复 P2 时优先按 P2a（累积核）→ P2b（权重打包）→ P2c（MV rejection）切分。

交付：
- 把 HDRP `TemporalAntialiasing.hlsl` 的累积、MV rejection、anti-ringing、history contrast 移植进 URP `TemporalAA.hlsl`；参数来自 `TemporalAA.cs`，不使用 HDCamera/TAAU/POST_DOF。
- 深度附件 stencil 绑定；history reset/resize；相机切换；DoF 之后的执行顺序保持 URP。
- 保留 URP 的 `TAA_LOW_PRECISION_SOURCE` 等现有入口。

完成判据：
- 静止方差、运动 ghosting、MV rejection 开/关 A/B；TAA off 与父版 1e-6 内；stencil 采样生效；无 NaN。

### P3 DoF（3–5 天）

交付：
- HDRP DoF compute 链（CoC、Reproject、Dilate、Prefilter、TileMax、Mip、Gather、Combine、ClearIndirectArgs）接入 `PostProcessPass`；`DepthOfField` Volume 的 Bokeh 模式映射。
- 深度金字塔、motion vectors、CoC 历史（复用 `CameraHistoryStore` 或 URP 现有历史）；Gaussian 模式不动。
- 间接参数 ComputeBuffer 与 `ClearIndirectArgs`；UAV 能力门禁。

完成判据：
- 近/远焦 Bokeh A/B；焦点/光圈/焦距/叶片数参数映射；DoF off 与父版一致；GPU 时间记录；GLES3 不执行。

**实施记录（2026-11-29）：**
- 采用 HDRP 14.0.12 的 physically based 链（不是 plan 里按旧版列出的 9 段手动链）：`DoFCircleOfConfusion`（只保留 `KMainCoCPhysical`）、`DepthOfFieldMip`（`KMainColorCopy`）、`DoFCoCMinMax`、`DoFMinMaxDilate`、`DoFGather`、`DoFCombine`；`DoFGatherUtils.hlsl`/`DepthOfFieldCommon.hlsl` 一并进包。HDRP include 改成 `HDRPPostProcessShim.hlsl`；`RaytracingSampling.hlsl` 去掉（`USE_BLUE_NOISE` 关闭，走 RNG 路径）；Mip 的 `_InputTexture` 改为只读，避免给相机颜色做 UAV 拷贝。vendor 原文件保持逐字节基线。
- `PostProcessData.ShaderResources` 增加 6 个 ComputeShader 引用并写入 `PostProcessData.asset` GUID。
- 新增 `Runtime/PostProcessing/HDRP/HDRPDepthOfField.cs`：URP `DepthOfField` 的 focusDistance/aperture/focalLength/highQualitySampling 映射到物理 CoC；半分辨率 gather；全部中间 RT 用 UAV；far/near blur cap 用 HDRP 默认 8/4，sample 7/5；CoC 用相机 sensorSize/gateFit。`PostProcessPass.DoDepthOfField` 在 `useHDRPEffects` + compute/UAV + 线性 + 非 MSAA/正交 + 深度附件可用时走 HDRP，否则回退 URP Bokeh。
- 证据：`validation/compile/p3-import-gate.log`（exit 0，0 shader/0 C# error）、`validation/runtime/p3-EditMode-2026-11-29.xml`（613/612，唯一失败同既有 SSR 断言）、`validation/p3/Player/`。Bokeh marker 内 HDRP 6 dispatch + 1 blit，URP 0 dispatch + 5 draw；CoC 常量缓冲 `(10.667, 5.333, 447.73, 7.021)`；DoF off vs HDRP Δ0.00514，URP vs HDRP Δ0.00846；120 帧 RT 19→19，托管 +704 B。
- 有意分歧（本轮验收不含，P4 默认开启也不要求补齐）：无 CoC 历史/TAA 复投影、无蓝噪声（走 RNG）、圆形物理孔径（URP 叶片参数不生效）、`ENABLE_ALPHA` 关闭、MSAA/正交整段回退 URP Bokeh。这些是刻意范围，不按缺陷处理；除 owner 新指令外，P5 删除旧实现前不翻案。
- 未取：Vulkan/D3D12、叶片孔径、CoC 历史、GPU 时间、观感签收。
- 初始成本：RTHandle 曾给 `_HDRPDoFColorPyramid` 分配完整 mip 链（1280x720 为 11 mip，约 4.9 MB）。已由 P3b 改为半分辨率 2-mip。

#### P3b 半分辨率 2-mip 颜色金字塔（2026-11-29）

- `FORCE_POINT_SAMPLING` 只读半分辨率一级（HDRP 全分辨率链的 mip1）；因此 `_HDRPDoFColorPyramid` 改为 **半分辨率基底 + 固定 2 mip**：mip0 = 2x2 平均（原 mip1 内容），mip1 = 4x4 平均（原 mip2 内容）。1280x720 下从 4,915,052 B（10 个 mip）降到 1,152,000 B（2 个 mip），-76.6%。
- RTHandle 的 `useMipMap` 分配路径会忽略 `RenderTextureDescriptor.mipCount` 并铺满整条链，所以金字塔改成手建 `RenderTexture(mipCount: 2)` 再用 `RTHandles.Alloc(RenderTexture)` 包装；分辨率/格式变化时自己重建。
- `DepthOfFieldMip.compute` 新增 `KMainColorHalf`（`TWO_MIPS`）变体：只写 mip0/mip1，mip kernel dispatch 也从全分辨率降到半分辨率。`DoFGatherUtils.hlsl` 的点采样 LOD 改为宏 `FORCE_POINT_LOD`，gather 传 0；`MaxColorMip` 收到 1。
- 证据：`validation/compile/p3b-import-gate.txt`（exit 0，0 shader error）、`validation/runtime/p3b-EditMode-2026-11-29.xml`、`validation/p3b/Player/`。RenderDoc 资源表显示 `_HDRPDoFColorPyramid` 640x360 / 2 mips / 1,152,000 B，shader 名为 `DepthOfFieldMip.KMainColorHalf`；Bokeh marker 仍是 6 dispatch + 1 blit；三张截图（Off/URP/HDRP）与 P3 逐字节一致（md5 相同），`Report.json` 指标不变；120 帧 RT 19→19。
- P3b 不改渲染语义：本次只裁掉从未被点采样路径读取的 mip 与全分辨率基底，DoF 像素结果与 P3 相同。

### P4 平台与集成收尾（2–3 天）

交付：
- `useHDRPEffects` 默认打开（保留开关与旧 URP Bloom/Bokeh/Uber 回退分支，供 A/B 与回滚）；P5 验收通过前不删除开关。
- GLES3/无 compute：后处理关闭 + 警告；Android 图形 API 策略由 owner 确认。
- HDR 输出、UI overlay、after-post、camera stacking、MSAA、动态分辨率回归；variant/内存/帧时间预算。
- 可选 stretch：MotionBlur/Panini/LensFlare；不在本轮验收阻塞。

完成判据：
- 全门禁矩阵（§4）D3D11 通过；Vulkan 编辑器通过；Android Vulkan/GLES3 标 PENDING 或 owner 设备签收。

**实施记录（2026-11-29）：**
- `UniversalRendererData.m_UseHDRPEffects` 默认改为 true；三个 URP 管线资产没有序列化该字段，因此现有 renderer 直接采用新默认。
- 新增平台 gate：`UniversalRenderer.Setup` 在 `useHDRPEffects && (IsGLDevice() || !supportsComputeShaders || graphicsShaderLevel < 45)` 时把 `applyPostProcessing`/`anyPostProcessing`/`generateColorGradingLUT` 全部置 false，只保留最终 blit，并用静态标志输出一次 warning（含 API/shader level/设备名）。对应 D7，不静默混用 HDRP 与 URP 路径；HDRP compute 的 `only_renderers` 本身不含 GL/GLES。
- DoF 的 MSAA/正交回退保持不变（`m_Descriptor.msaaSamples > 1` / `camera.orthographic` → URP Bokeh）；Bloom 在两种情况下仍走 HDRP compute。
- 新增 `PostProcessingVerificationMode.Platform` 与 `PostProcessingPlatformPlayer.unity`（从 DoF 场景复制），六用例：Default（不触碰开关，验证默认开启）、MSAA（asset 4x）、Ortho、Camera Stack（运行时 overlay camera + layer 31）、UI overlay（Canvas/Image）、URP rollback（开关 false）。
- 证据：`validation/p4/Player/`。`Report.json` 全部 passed：默认开启 True；MSAA/正交 delta 0.00700/0.18158；相机栈采样 1.000 vs 基线 0.265；UI 像素 (230,28,28)；rollback delta 0.02099；六张截图 non-finite 0；120 帧 RT 32→32，托管 +296 B。
- RenderDoc：Default 的 Bloom 12 dispatch、Bokeh 6 dispatch + 1 blit；MSAA/Ortho 的 Bloom 仍 12 dispatch，Bokeh 0 dispatch + 5 draw（URP 回退）；URP rollback 为 Bloom 0 dispatch + 16 draw、Bokeh 0 dispatch + 5 draw；Stack 抓帧有 `P4 Overlay Camera` 子 pass 与 `DrawOpaqueObjects`；UI 抓帧有 `UGUI.Rendering.RenderOverlays`/`Canvas.RenderOverlays`。
- 编译门禁：dotnet 0 error；D3D11/D3D12/Vulkan（`-force-vulkan`）编辑器导入 exit 0、0 shader error。运行时门禁：EditMode 615/615；PlayMode 79 总 / 78 passed / 1 ignored / 0 failed。P4 没有改 shader 源，变体预算不变（基准 6144/1280）。
- G1 帧时间（补充，2026-11-29）：新增 `FrameTiming` 模式，同 Player 内交替切换 `useHDRPEffects`（P4 前默认＝URP 路径，作为 parent-equivalent 控制，不是父版二进制），3 轮 × 每路径 600 帧取中位数；HDRP 0.890 ms vs URP 0.478 ms，delta +0.412 ms（≤ +0.5 ms，PASS），证据在 `validation/p4/FrameTiming/`。该测量关 VSync、1280x720 不封顶，属 CPU 提交受限的全帧对照。
- 未取：Android Vulkan/GLES3 真机、XR 设备、HDR 显示端、观感签收、GPU pass 计数器（标 PENDING）。
- 已知取舍：GLES3/无 compute 上后处理会整段消失（仅最终 blit），这是 D7 的显式决定；旧资产若未序列化该字段会跟随新默认。

### P5 验收与删除被替换实现（2–3 天）

交付：
- 完整验收：C1–C2、R1–R4、V1–V3、P1–P3、G1–G2；证据归档。
- 删除**被替换的 URP 效果实现**：`Bloom.shader` 金字塔路径、`BokehDepthOfField.shader`、`TemporalAA.hlsl` 旧累积、`UberPost.shader` 旧数学，以及对应未引用 material/keyword。
- 删除 `useHDRPEffects` 开关、`UniversalRendererData.useHDRPEffects` 字段及其所有回退分支（P5 验收通过后才做；P2 未恢复时 TAA 保持 URP）。
- **保留** URP Volume 组件、`ColorGradingLutPass`、`FinalPost`、SMAA/FXAA、MotionBlur/Panini/LensFlare、Exposure/postExposure、HDR/UI 路径。
- 清理 `Shaders/HDRPPostProcess` 中未使用的 P0a 文件；`PLAN/ACCEPTANCE.md` 追加 §27；计划移入 `PLAN/Done/26-PP-Improve/`。

完成判据：
- 删除后重新编译、EditMode/PlayMode/T12 全绿；无 Missing Script/Shader；GLES3 无后处理 smoke 通过；最终 A/B 与验收报告一致。

**实施记录（2026-11-29）：**
- 删除 `Bloom.shader`（URP gaussian 金字塔、`SetupURPBloom`、bloom 材质、`_USE_RGBM`/`_Bloom_RGBM`/`_SourceTexLowMip`）与 `BokehDepthOfField.shader`（kernel、常量、材质、回退分支；Gaussian 保留）。`PostProcessData` 字段/资产、stripper 与包测试同步删除。
- UberPost 只保留 HDRP 数学：spectral CA、HDRP bloom 合成、HDRP vignette 成为唯一路径（XR vignette 仍走 URP）；3 样本 CA、RGBM bloom、加法 bloom 分支和 `_Bloom_HDRP`/`_Chroma_HDRP`/`_Chroma_Params` 删除。
- 删除 `useHDRPEffects`（RendererData 字段/属性、Renderer 构造与参数、`PostProcessParams`、Inspector、包测试）与 harness 的 URP A/B、rollback、FrameTiming 模式；GL/无 compute 的“整段后处理关闭 + 一次 warning”保留，改名 `PostProcessingUnsupported`。
- Owner 决定：MSAA/正交的 Bokeh 不再回退 URP，直接跳过 DoF（一次 blit-through）；gamma/RGBM 下 HDRP Bloom 跳过并警告、DoF blit-through。
- 门禁：删除前 EditMode 615/615、PlayMode 78/1、T12 34/34/35、三 API 导入 0 shader error；删除后 EditMode 602/602（移除 13 个相关用例）、PlayMode 78/1、T12 34/34/35 且 85/85 图像像素一致、三 API 导入 0 shader error、dotnet 四程序集 0 error。
- 最终 D3D11 Player：`Report.json` passed，RT 32→32，`graphicsDriverBytes=88,707,575`；Default/Stack/UI 与 P4 逐字节一致，MSAA/Ortho 仅因删除 Bokeh 回退而按预期变化（mean 1.99/4.60，max 52/87）。RenderDoc：Default Bloom 12 dispatch + DoF 6 dispatch + blit；MSAA Bloom 12 dispatch + DoF 0 dispatch + blit。
- 证据：`validation/p5/`。未取：Android/GLES3、XR、HDR 显示端、观感签收、父版 1e-6/T0/V1、GPU 硬件计数器与 G2 父版显存对比（标 PENDING）。

## 4. 门禁矩阵

| # | 门禁 | 判据 | 证据 |
|---|---|---|---|
| C1 | C# 编译 | Unity batchmode 导入 + BuildPlayer exit 0，`totalErrors == 0` | `validation/compile/*.log` |
| C2 | Shader 导入/变体 | Bloom/DoF/TAA/Uber 在 D3D11/D3D12/Vulkan 编译；变体数不超预算 | `validation/compile/variants.json` |
| R1 | EditMode | 全量 ≥ 冻结基线，0 未解释失败 | `validation/runtime/EditMode-*.xml` |
| R2 | PlayMode | 46/46（相机栈/后处理用例） | `validation/runtime/PlayMode-*.xml` |
| R3 | T12 图像矩阵 | 34/34/35 全 passed；hash 变化有原因 | `validation/runtime/T12/` |
| R4 | 场景 smoke | `magentaPixels==0`、`nonFinitePixels==0`、设置恢复 | `validation/visual/smoke/` |
| T0 | URP 语义不变 | 新效果全关时，曝光/LUT/tonemap/final/UI 输出与父版 1e-6 内 | `validation/visual/urp-semantics/` |
| V1 | 逐效果 A/B | Bloom、Uber、TAA、DoF 各一对图；off 路径与父版 1e-6 内 | `validation/visual/<effect>/` |
| V2 | Pass/事件顺序 | Bloom dispatch、TAA、DoF、Uber 顺序与 URP 编排一致 | `validation/rdoc/CaptureAnalysis.json` |
| V3 | 像素断言 | Bloom/LUT/TAA/DoF 采样点通过 `pick_pixel` 或 buffer 导出 | `validation/rdoc/*.json` |
| P1 | D3D11 编辑器/Player | smoke + A/B 通过 | `validation/visual/d3d11/` |
| P2 | Vulkan 编辑器 | `-force-vulkan` 通过 | `validation/visual/vulkan/` |
| P3 | Android Vulkan / GLES3 / XR | 本机无 Android 模块/真实 HMD，标 PENDING 或 owner 设备签收；GLES3 只验证“无后处理不崩” | `validation/PENDING.md` |
| G1 | 帧时间 | 同机 3 轮中位数，回归 ≤ +0.5 ms 全帧 | `validation/perf/FrameTiming.csv` |
| G2 | 内存 | RT/ComputeBuffer 分配 ≤ 父版 + 预算；记录 graphicsDriverBytes | `validation/perf/Memory.json` |

不可自动化门禁（必须 PENDING/owner-signed）：Android Vulkan/GLES3 设备、真实 HMD、HDR 显示端、DoF/TAA/Bloom 美术观感、GPU 逐 pass 计数器。

## 5. 风险

1. **TAA 与 URP 顺序**：HDRP 是 TAA→DoF，URP 是 DoF→TAA；本轮保留 URP 顺序，可能在某些 DoF 边缘产生不同的历史污染，必须 A/B 记录。
2. **DoF 深度金字塔**：URP 只有 SSL feature 开启时才构建 pyramid；本轮需在 post 内按需构建/复用，避免强制开启 SSL。
3. **Uber LUT 语义**：HDRP Uber 的 3D LUT/tonemap 与 URP 2D LUT 不同；只迁移合成数学，LUT 仍 URP，需逐项 A/B。
4. **Bloom 参数语义**：HDRP 的 threshold 在 gamma 空间、intensity 是 `2^x-1`；本轮保留 URP 数值语义，只采用 HDRP 的合成结构，必须重调 Profile 并记录差异。
5. **UAV/格式**：Bloom/DoF compute 需要 RW 纹理；`B10G11R11` UAV 在部分移动 GPU 不可用，需 capability gate 与回退。
6. **Variant/构建时间**：HDRP compute 关键字可能增加变体；C2/G2 设预算。
7. **P0a 遗留**：包内 LUT3D/FinalPass/NaNKiller/Uber compute 在 P0b 裁剪，避免无用 shader 导入与变体。

## 6. 提交策略

- **C0（本修订）**：`docs(pp): scope HDRP effect migration without HDRP compatibility layer`。
- **P0b**：`feat(pp): wire HDRP bloom compute behind useHDRPEffects`。
- **P1**：`feat(pp): migrate HDRP uber composition into URP fragment pass`。
- **P2**：`feat(pp): port HDRP TAA accumulation into URP TAA`。
- **P3**：`feat(pp): port HDRP depth of field compute chain`。
- **P4**：`feat(pp): switch HDRP effects on and gate unsupported platforms`。
- **P5**：`refactor(pp): remove replaced URP effect implementations after acceptance`。
- 每阶段代码与证据分开提交；`.rdc`/二进制按仓库政策本地保留。

## 7. 验收后删除清单（修订）

删除**被替换的效果实现**：
1. `Shaders/PostProcessing/Bloom.shader` 及 `PostProcessPass` 中 URP bloom 金字塔 dispatch（改用 HDRP compute 后）。
2. `Shaders/PostProcessing/BokehDepthOfField.shader` 及 `PostProcessPass.DoDepthOfField` 的 Bokeh 分支（保留 Gaussian 分支）。
3. `Shaders/PostProcessing/TemporalAA.hlsl` 旧累积核与 `TemporalAA.cs` 中不再使用的参数（保留 jitter/history/AA 枚举）。
4. `Shaders/PostProcessing/UberPost.shader` 旧数学与旧 keyword（保留 pass 入口和 URP LUT/final 绑定）。
5. `Shaders/HDRPPostProcess` 中 P0a 遗留的未使用文件。

**保留**：URP Volume 组件（`Runtime/Overrides/*`）、`ColorGradingLutPass`、`FinalPost.shader`、`SMAA`/`FXAA`、`MotionBlur`/`Panini`/`LensFlare`、`ColorAdjustments.postExposure`、HDR 输出/UI/camera stacking。

## 8. 未决

- MotionBlur/Panini/LensFlare 是否纳入后续轮次（本轮列为 optional）。
- Android 是否改为 Vulkan-only（P4 owner 决定）；GLES3 后处理关闭。
- TAA 的 stencil 绑定是否会与 URP 现有 depth copy 冲突（P2 先 spike）。
- Uber 的 spectral chroma 是否保留多采样（成本 vs 观感，P1 量化）。
