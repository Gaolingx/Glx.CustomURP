# 29-Pipeline_Improve 实施记录

> 当前源码基线：`8fb65d4`；本轮六项实施提交：`3eaecef`，后续 SSR miss/上采样/async 调度提交：`8fb65d4`。完整 difference / bug 状态与证据边界见 [TODO.md](./TODO.md)，本页保留实施过程和分提交测试记录。
> `0027314` 为两次提交之间的文档重整，不改变运行时代码。
> 本轮完成六项差距及两处 DRS 一致性收尾；随后 `8fb65d4` 移除 PBR 中心 miss 邻域补洞、对齐 HDRP 双边上采样并加入能力门控的 opaque SSR async 调度。async 实际执行尚未验证。

## 0. 结论摘要

- 六项差距全部实施；上一轮 P1-01..P1-05 与 P2-01 关闭。
- URP 与 HDRP 在 SSGI / 不透明 SSR / 透明 SSR / Denoiser 主路径上已无已知 P0；剩余风险集中在**设备级证据、半分辨率命中坐标（P1-06）与 P2 健壮性清单**。
- 本轮新增的“每相机渲染 serial”使共享深度金字塔在相机静止、物体移动时也会重建；代价是静态场景每帧一次金字塔构建（正确性优先，尚无 GPU 耗时数据）。
- 透明 SSR 使用 8×8 tile mask 早退，属于粗粒度剔除，不是 HDRP 的 stencil/HTile 级剔除。
- DRS 尺寸契约统一为“光栅目标用名义尺寸 + `useDynamicScale`，计算目标用物理视口尺寸”，并在 D3D12 下以 0.5×0.75 非等比缩放实测（D3D11 后端忽略硬件 DRS，用例主动 Skip）。
- `8fb65d4` 后，opaque SSR 的零覆盖 miss 保留材质已有环境反射；半分辨率上采样复用 HDRP 14 双边模式，且增加非 RT/XR 路径的能力门控 async 调度。async GPU 队列实际执行尚无设备证据。

## 1. 本轮实施清单

| # | 项目 | 状态 | 关键落点 | 验证 |
|---|---|---|---|---|
| 1 | Clear Coat SSR | ✅ 实施 | [LitDepthNormalsPass.hlsl:124](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/LitDepthNormalsPass.hlsl#L124)、[DepthNormalsOnlyPass.hlsl:48](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Editor/ShaderGraph/Includes/DepthNormalsOnlyPass.hlsl#L48)、[UniversalLitSubTarget.cs:352](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Editor/ShaderGraph/Targets/UniversalLitSubTarget.cs#L352)、[DepthNormalOnlyPass.cs:25](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/Passes/DepthNormalOnlyPass.cs#L25) | EditMode 材质契约测试；PlayMode DRS 场景含 Complex Lit + `_CLEARCOAT` 接收器 |
| 2 | 动态物体 Hi-Z 失效 | ✅ 实施 | [ScriptableRenderer.cs:1373](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/ScriptableRenderer.cs#L1373)、[ScreenSpaceDepthPyramid.cs:93](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceCommon/ScreenSpaceDepthPyramid.cs#L93)、[ScreenSpaceDepthPyramidSystem.cs:82](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceCommon/ScreenSpaceDepthPyramidSystem.cs#L82) | EditMode 共享测试 + PlayMode `SameFrameGeometryChangeRebuildsDepth`（Forward/ForwardPlus/Deferred） |
| 3 | 透明 SSR 粗粒度剔除 | ✅ 实施 | [ScreenSpaceReflections.compute:22](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/ScreenSpaceLighting/ScreenSpaceReflections.compute#L22)、[TransparentSsrPass.cs:218](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/Passes/TransparentSsrPass.cs#L218)、[ScreenSpaceLightingHistory.cs:416](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/ScreenSpaceLightingHistory.cs#L416) | EditMode 真实 compute 回读（17×9 期望 `{1,0,0,0,0,1}`，清空后全 0） |
| 4 | SSR hit motion 双线性 | ✅ 实施 | [ScreenSpaceReflections.compute:235](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/ScreenSpaceLighting/ScreenSpaceReflections.compute#L235)、[RayTracingSsr.raytrace](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/ScreenSpaceLighting/RayTracingSsr.raytrace)、[SsrPass.cs:559](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/Passes/SsrPass.cs#L559) | DRS PlayMode 覆盖 `_SsrMotionScale` 绑定；无运动画面 A/B |
| 5 | 动态分辨率支持 | ✅ 实施 | [ScreenSpaceLightingRenderUtils.cs:9](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/ScreenSpaceLightingRenderUtils.cs#L9)、[PackedMipChainInfo.cs:30](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceCommon/PackedMipChainInfo.cs#L30)、[ScreenSpaceLightingHistory.cs:427](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/ScreenSpaceLightingHistory.cs#L427)、[ClusteredDeferredPass.cs:120](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/ClusteredDeferred/ClusteredDeferredPass.cs#L120) | EditMode 6 项尺寸/缩放测试；PlayMode `DynamicResolutionChangesTheWholeLightingViewport`（D3D12，0.5×0.75 与 1.0 往返） |
| 6 | SSR trace epsilon 对齐 | ✅ 实施 | [RayMarching.hlsl:14](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/ScreenSpaceLighting/RayMarching.hlsl#L14)、[:25](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/ScreenSpaceLighting/RayMarching.hlsl#L25)、[ScreenSpaceReflections.compute:59](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/ScreenSpaceLighting/ScreenSpaceReflections.compute#L59) | 源码级对齐；SSR `2^-11`、SSGI 保持 `2^-12`；无 4K 命中 A/B |
| 7 | GTAO 视空间宽高比（收尾） | ✅ 实施 | [GroundTruthAmbientOcclusionPass.cs:427](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/GroundTruthAmbientOcclusion/GroundTruthAmbientOcclusionPass.cs#L427) | 新增 `GroundTruthAmbientOcclusionViewSpaceTests`（非等比光栅下仍随投影） |
| 8 | Contact Shadows 物理视口（收尾） | ✅ 实施 | [ScreenSpaceContactShadowsRendererFeature.cs:79](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ContactShadows/ScreenSpaceContactShadowsRendererFeature.cs#L79) | 新增 `ContactShadowDynamicResolutionTests`；端到端渲染测试保持通过 |

## 2. 关键实现说明

### 2.1 Clear Coat SSR

URP 只有一条共享的屏幕空间 trace，因此 coat 的正确性落在**接收器粗糙度**与**材质端双 hierarchy**两处：

1. **DepthNormals 通道编码 coat 粗糙度**：coat mask > 0 的像素把 smoothness 写成 `1 - CLEAR_COAT_SSR_PERCEPTUAL_ROUGHNESS`，与 HDRP 在深度 prepass 写入同名常量的做法一致；无 coat 的像素保留 base smoothness（[LitDepthNormalsPass.hlsl:124](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/LitDepthNormalsPass.hlsl#L124)、[DepthNormalsOnlyPass.hlsl:48](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Editor/ShaderGraph/Includes/DepthNormalsOnlyPass.hlsl#L48)）。
2. **Deferred GBuffer2 编码区分**：Deferred 的 DepthNormals 可能直接写 GBuffer2 的 smoothness 附件（原始值），而独立法线纹理使用 `0.5 + 0.5*s` 编码。`DepthNormalOnlyPass` 仅在“渲染目标确实是 GBuffer2 smoothness”时置 `_GlxDepthNormalsGbufferSmoothness=1`，shader 据此选择编码（[DepthNormalOnlyPass.cs:133](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/Passes/DepthNormalOnlyPass.cs#L133)）。
3. **Complex Lit 的 Deferred 路径保留 coat roughness**：Shader Graph Complex Lit 保持 ForwardOnly，避免 GBuffer 覆盖 DepthNormalsOnly 写入的数据（[UniversalLitSubTarget.cs:352](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Editor/ShaderGraph/Targets/UniversalLitSubTarget.cs#L352)）；内置 ComplexLit 的 GBuffer pass 增加 `_CLEARCOAT` / `_CLEARCOATMAP` 变体，并在 coat mask 有效时将 GBuffer2 smoothness 写为 `1 - CLEAR_COAT_SSR_PERCEPTUAL_ROUGHNESS`（[ComplexLit.shader:290](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/ComplexLit.shader#L290)、[LitGBufferPass.hlsl:239](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/LitGBufferPass.hlsl#L239)）。
4. **材质端双 hierarchy**：`ScreenSpaceLightingEvaluateIndirectSpecularClearCoat` 让 coat lobe 全额消费 trace、base lobe 仅在“不比 coat 粗糙太多”时消费，miss 时两层都回退探针（[ScreenSpaceLightingBlend.hlsl:95](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/ShaderLibrary/ScreenSpaceLighting/ScreenSpaceLightingBlend.hlsl#L95)）。

与 HDRP 的残余差异：HDRP 额外采样 `_SsrClearCoatMaskTexture` 做逐像素门控；URP 用 `coatMask > 0` 的门控编码近似，没有额外 mask 纹理。

### 2.2 动态物体 Hi-Z 失效

- `ScriptableRenderer` 增加进程级递增的 `cameraRenderSerial`，每次 `AddRenderPasses` 更新（[ScriptableRenderer.cs:1373](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/ScriptableRenderer.cs#L1373)）。
- `ScreenSpaceDepthPyramid.ShouldBuild(frame, viewProjection, serial)` 把 serial 纳入 key（[ScreenSpaceDepthPyramid.cs:93](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceCommon/ScreenSpaceDepthPyramid.cs#L93)）。
- 效果：同一帧内多个消费者（SSL/GTAO/Contact Shadows）只构建一次；**每次相机渲染都会重建**，因此“相机静止、物体移动”不再复用旧链。代价是静态场景也按相机渲染次数重建金字塔。

### 2.3 透明 SSR 粗粒度剔除

- 新增 `ClassifyTransparentTiles` kernel：8×8 tile，按“非背景深度 + 可解码材质 + `roughness <= _SsrRoughnessFadeEnd`”聚合，`groupshared` + `InterlockedOr` 写 `uint` tile buffer（[ScreenSpaceReflections.compute:304](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/ScreenSpaceLighting/ScreenSpaceReflections.compute#L304)）。
- trace / reproject kernel 在组首读取 mask，整组为空时直接 return（[compute:338](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/ScreenSpaceLighting/ScreenSpaceReflections.compute#L338)、[:488](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/ScreenSpaceLighting/ScreenSpaceReflections.compute#L488)）。
- tile buffer 按 compact 计算尺寸 × viewCount 分配，随 history 释放（[ScreenSpaceLightingHistory.cs:520](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/ScreenSpaceLightingHistory.cs#L520)）。
- 仍保留每帧 hit/output clear 与 classify 的全屏（8×8 线程组）dispatch；没有 stencil/HTile 级别的硬件剔除。

### 2.4 SSR hit motion 双线性

- compute 与 DXR 共用 `SsrSampleMotion`：半纹素 clamp + 双线性采样（[compute:235](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/ScreenSpaceLighting/ScreenSpaceReflections.compute#L235)）。
- 新增 `_SsrMotionScale`：把归一化 viewport UV 映射到 motion RT 当前有效区域；当 viewport 与纹理有效尺寸一致时为单位缩放。DXR 纯光追分支绑定黑色占位 motion 纹理且不会采样，因此使用单位变换；仅 ScreenSpaceFirst 路径需要 viewport 映射（[SsrPass.cs:851](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/Passes/SsrPass.cs#L851)）。
- ScreenSpaceFirst 路径已同时绑定 motion 与 color pyramid（原“未绑定 motion”的脆弱耦合已消除）。

### 2.5 动态分辨率（DRS）

尺寸契约：

| 资源类别 | 分配尺寸 | 依据 |
|---|---|---|
| 光栅目标（透明 depth/normal） | 名义尺寸 + `useDynamicScale` | `EnsureTransparentSsrResources(..., descriptor.width, descriptor.height, descriptor.useDynamicScale && camera.allowDynamicResolution)` |
| compact 计算目标（SSR/SSGI/透明 hit/output/tile buffer） | 物理视口 `Ceil(nominal × ScalableBufferManager.scale)` | `ScreenSpaceLightingRenderUtils.GetViewportSize` |
| 打包深度 atlas | 物理视口，**不再**二次套用 DRS | `ComputePackedMipChainInfo(..., applyDynamicResolution: false)` |
| motion / 金字塔采样 | `GetViewportScale` / `GetRenderTargetSize` | RTHandle 缩放与 compact 尺寸差异 |

- 消费链覆盖 SSL、GTAO、Contact Shadows、ClusteredDeferred（[ClusteredDeferredPass.cs:120](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/ClusteredDeferred/ClusteredDeferredPass.cs#L120)）。
- DRS 变化时先 Reset 再 `BeginFrame`，避免暴露旧尺寸的可读 handle（[ScreenSpaceLightingRendererFeature.cs:177](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/ScreenSpaceLightingRendererFeature.cs#L177)）。
- 收尾：GTAO 视空间横向尺度改由投影矩阵推导，非等比缩放下不再剪切重建位置；Contact Shadows history/掩码按物理视口分配，与材质端 `_ScaledScreenParams` 的像素索引一致。

### 2.6 SSR trace epsilon

`SslRayMarch` 改为显式接收 `traceEpsilon`。SSR 使用 `2^-11 = 0.00048828125`（HDRP SSR 对齐值），SSGI 保持 `2^-12 = 0.00024414`，两者参数分离、互不污染（[RayMarching.hlsl:14](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/ScreenSpaceLighting/RayMarching.hlsl#L14)、[:152](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/ScreenSpaceLighting/RayMarching.hlsl#L152)）。

### 2.7 DRS 收尾两处

- **GTAO**：原 `aspect = aoHeight / aoWidth` 取自 AO 光栅；非等比 DRS 下光栅比例不再等于投影比例，视空间重建被剪切。现改为由投影矩阵 `m11/m00` 推导，回退 `camera.aspect`（[GroundTruthAmbientOcclusionPass.cs:427](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/GroundTruthAmbientOcclusion/GroundTruthAmbientOcclusionPass.cs#L427)）。
- **Contact Shadows**：history 与打包掩码原按 `cameraTargetDescriptor`（名义尺寸）分配，与 compact 深度 atlas 及材质 `Load(pixel)` 的物理像素错位。现改用 `GetViewportSize`（[ScreenSpaceContactShadowsRendererFeature.cs:79](file:///E:/GitHub/Glx.CustomURP/URPSample01/Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ContactShadows/ScreenSpaceContactShadowsRendererFeature.cs#L79)）。

### 2.8 最新 SSR 同步与整理

- `8fb65d4` 删除 PBR 中心 miss 的邻域 radiance 补洞。无有效 SSR 覆盖时 alpha 保持为 0，材质 blend 保留原 reflection probe / sky 分量；避免借用邻居反射填满本应由环境反射负责的 miss。
- 半分辨率 SSGI 与 opaque SSR 复用双边上采样 kernel：每组缓存 6×6 个低分辨率照明/深度样本，每个输出像素取 4 个深度加权 tap；SSR 的 alpha coverage 同权过滤，HDRP 的辐射正则项不会在 miss 处制造覆盖。
- opaque SSR async 仅在请求开启、支持 async compute 与 graphics fence、且非 RT / 非 XR 时提交背景队列；`SsrBindPass` 等待 fence 后才绑定/消费输出。提交记录指出当前编辑器不支持相应队列能力，真实 async 执行和性能仍未验证。
- `_SsrMotionScale` 注释统一为归一化 viewport UV 到 RT 有效区域的映射；RT-only DXR 分支绑定黑色占位 motion 纹理并用 identity，`SsrReadNdcHit` 仅由 ScreenSpaceFirst 分支调用。
- TemporalFilter 在 `_HistoryValidity < 1` 时已提前返回；移除了后续不可达的重复 validity 条件，不改变累积行为。

## 3. 逐 pass / feature 当前状态

| 模块 | 当前 URP 状态 | 与 HDRP 差异 |
|---|---|---|
| SSGI Trace | 余弦半球、BND/蓝噪声、normal bias、Hi-Z、thickness、16 帧序列同源 | miss 链 DDGI→Probe→Sky vs APV→Probe→Ambient |
| SSGI Reproject | 命中点 motion、previous depth、颜色 pyramid、radiance clamp | 输出 `radiance + weight`；HDRP 主要输出 RGB |
| SSGI Temporal | validation、位置/法线拒绝、8 样本累计、HF/LF 双历史；冷启动按当前帧直出 | URP 关闭 HDRP exposure control |
| SSGI Diffuse Denoise | 64 点、16/4 tap、jitter、双边滤波、半分辨率 gather | 零法线近似 unlit stencil |
| SSGI / SSR Upsample | 共享 HDRP 14 风格双边 kernel：6×6 groupshared cache、每像素 4 tap 深度权重；SSR alpha coverage 使用同一权重过滤 | 结构已对齐；HDRP 的 6×6 是缓存覆盖范围，不是每输出 36 tap；边缘画质仍待 A/B |
| Opaque SSR Trace | Hi-Z march、GGX/VNDF、PBR 3×3 gather；**coat 粗糙度已编码**；epsilon `2^-11` | 无 stencil/HTile 剔除；无独立 coat mask 纹理 |
| Opaque SSR Reproject | **hit motion 双线性 + `_SsrMotionScale`**；零覆盖 miss 不再借邻居补洞，由材质保留环境反射；PBR gather 用 mip 0，Approximation 用 roughness mip | motion 与 miss 权重契约已明确；linear/trilinear sampler 的后端状态与视觉差异仍待验证 |
| SSR Async 调度 | 设置、async compute 与 graphics fence 均支持，且非 RT、非 XR 时才提交背景队列；`SsrBindPass` 等待 fence | 当前编辑器不支持该队列能力，未验证实际异步执行、资源排序或 GPU 收益 |
| SSR Accumulate | 18 内核、速度拒绝、PBR 累积、color-pyramid 有效性检查 | 基本对齐 |
| ReflectionDenoiser | running average/AABB clamp/bilateral H/V，仅 RT 分支 | URP 额外屏幕空间法线历史拒绝；RT 下也执行 |
| Transparent prepass | 私有 depth/normal + opt-in clip | HDRP 原地写主深度 + stencil |
| Transparent Trace/Reproject | **8×8 tile mask 早退**；全分辨率、Approximation、无 sky | 仍非 stencil/HTile 级剔除 |
| 材质消费 | 全局纹理 + keyword；base/coat 独立 hierarchy | HDRP lighting buffer + 层级权重 |
| 共享深度金字塔 | **每次相机渲染重建**（serial token） | HDRP 在 prepass 构建一次并复用 |
| 颜色/深度金字塔 | 队列 pre-refraction 2650–2850 已对齐；颜色金字塔随相机 graphicsFormat，保留双槽历史 | 不再固定 RGBA16F；按消费者分配仍可优化，显存/带宽差异须实测；DRS 尺寸契约已统一 |
| 动态分辨率 | **已接入**，物理视口 + nominal 光栅分离 | HDRP 由 RenderGraph/BufferedRTHandle 自动管理 |

## 4. 差异 / 缺陷表（更新后）

### 本轮关闭

| ID | 上轮问题 | 处理 |
|---|---|---|
| P1-01 | SSR 无 clear coat 分支 | 深度法线编码 coat 粗糙度 + GBuffer 编码区分 + SG Complex Lit ForwardOnly + 材质双 hierarchy |
| P1-02 | 相机静止、物体移动时复用旧 Hi-Z | serial token；每次相机渲染重建 |
| P1-03 | 透明 SSR 无粗粒度剔除 | 8×8 tile mask，trace/reproject 早退 |
| P1-04 | hit motion 最近邻 | 半纹素 clamp + 双线性，compute/DXR 一致 |
| P1-05 | SSR trace epsilon 与 HDRP 不同 | `2^-11`，与 SSGI `2^-12` 参数分离 |
| P2-01 | DRS 未支持 | 尺寸契约统一；SSL/GTAO/Contact/ClusteredDeferred 覆盖 |
| P3-04 | ScreenSpaceFirst 未绑定 motion | 已绑定 motion + `_SsrMotionScale` |

### 仍开放

| ID | 问题 | 影响 | 建议 |
|---|---|---|---|
| P1-06 | 半分辨率 SSR 命中 UV 与 2c 映射一致性未验证 | 半分辨率下命中点/几何坐标可能错位 | full/half 同场景 hit UV、depth、材质输出对比 |
| P1-07 | 本轮全部改动仍只有 EditMode/PlayMode 证据 | GPU 格式、UAV、清理与真实像素行为未验证 | Player + RenderDoc 抓帧：1080p、4K、透明运动、PBR、coat、DRS |
| P2-02 | 颜色金字塔恒双链 + 全 mip | 显存/带宽高于按需 | 按消费者决定是否单链 |
| P2-03 | denoiser 用零法线代替 unlit stencil | 自发光参与空间滤波/历史 | 增加 unlit/stencil 标记 |
| P2-04 | camera cut 启发式固定阈值 | 高速相机可能每帧 reset | 保留显式 NotifyCameraCut 为主，自动检测可配置 |
| P2-05 | 能力检测结果静态缓存 | 设备/模拟器切换不重评 | 设备上下文变化时清理 |
| P2-06 | 不支持平台/相机路径多为静默 return | 排查困难 | 一次性 warning 带 capability 原因 |
| P2-07 | 共享 pyramid 生命周期阈值由调用顺序决定 | SSL/GTAO/Contact 各自传阈值 | 统一共享系统策略 |
| P2-08 | RT denoiser 的法线历史拒绝在 RT 路径也执行 | 多余采样 | 按路径拆分 kernel variant |
| P2-09 | SSGI 用全局 `Time.frameCount % 16` | 多相机/跳帧时序不稳 | per-camera/per-history 帧索引 |
| P2-10 | SSGI 曝光控制关闭 | 当前无 HDRP pre-exposure，此适配不是已确认缺陷 | 若未来金字塔进入跨帧预曝光域，再补历史曝光转换 |
| P3-01/02/03/05/06 | 相机缓存增长、Prune 顺序、未用 sample-count 资源、全局深度绑定恢复、每帧资源 reload | 维护性/开销 | 按需清理 |

## 5. 验证记录

### 5.1 本轮实测

| 套件 | 后端 | 结果 | 产物 |
|---|---|---|---|
| EditMode（全量，`3eaecef` 基线） | D3D11 | **646 / 646 通过**，0 编译错误 | `Temp/GtaoContactDrsEditD3D11.xml` |
| EditMode（全量，`3eaecef` 基线） | D3D12 | **645 / 646**；唯一失败为已知开放项 `RayTracingT2Tests.ManualSceneKnownVectors`（`expected=(4,71,254) gpu=(0,0,0)`，T2 门禁仍 OPEN） | `Temp/GtaoContactDrsEditD3D12.xml` |
| PlayMode（全量，`3eaecef` 基线） | D3D12 | **85 / 85 通过**；含 Hi-Z 重建与 DRS 往返用例，各 3 种渲染模式 | `TestResults/PlayModeD3D12.xml` |
| EditMode（全量，`8fb65d4` HEAD） | D3D12 | **651 / 652**；唯一失败仍为上述 T2 开放项，0 C# 编译错误；含最新 SSR 回归测试 | `Temp/HeadReviewEditD3D12.xml` |

`8fb65d4` 后未重跑 PlayMode。async queue 实际执行未获得设备证据；提交记录说明当前编辑器未报告可用的队列能力。上述文件名记录历史产物，不保证仍保留在工作区。

### 5.2 本轮新增/更新的测试

- `ScreenSpaceDepthPyramidSharingTests`：`ShouldBuild` serial token（同帧第二次调用返回 false，新 serial 返回 true）。
- `ScreenSpaceLightingTransparentSsrTests`：yflip/缩放断言改用 `GetRenderTargetSize`；新增真实 compute tile 分类回读（17×9，`{1,0,0,0,0,1}`，清空后全 0）。
- `ScreenSpaceLightingHistoryTests`：DRS viewport/scaling、compact 尺寸、透明光栅与 compact 分离等 6 项。
- `ScreenSpaceLightingMaterialTests`：SG pass 生成契约、GBuffer smoothness 全局开关、coat 编码、include 链。
- `GroundTruthAmbientOcclusionViewSpaceTests`（新增）：非等比光栅下 `_GtaoDepthToViewParams` 仍随投影。
- `ContactShadowDynamicResolutionTests`（新增）：Contact Shadows history 按物理视口分配。
- PlayMode（`3eaecef` 基线）：`SameFrameGeometryChangeRebuildsDepth`（3 模式）、`DynamicResolutionChangesTheWholeLightingViewport`（0.5×0.75 与 1.0 往返，校验 history/ssr/transparent/ssgiTrace 尺寸）。
- `8fb65d4`：`PbrMissKeepsZeroCoverageEvenWhenItsNeighboursHit`、`BilateralUpsampleMatchesHdrpTapsAcrossTileEdges`、`AsyncComputeRequiresSupportedQueuesAndScreenSpaceMono`；HEAD EditMode 本次复核 651/652，T2 失败保持 OPEN。

### 5.3 证据边界

1. 无本轮独立 Player / RenderDoc / GPU ms 证据；已有编辑器 compute 回读和 PlayMode 渲染/像素检查，不能称为完全没有 GPU 执行或像素证据，但不等于 HDRP 画质与性能签收。`8fb65d4` 的 async 调度尚未在支持队列的设备上验证。
2. D3D11 后端忽略硬件 DRS，DRS 用例在该后端主动 Skip；非等比缩放的实测只在 D3D12 取得。PlayMode 85/85 是 `3eaecef` 基线记录，未在 `8fb65d4` 后重跑。
3. T2 `ManualSceneKnownVectors` 是先前记录的 OPEN 门禁（实例进入 TLAS 但射线全 miss），本轮未改变其状态；任何 probe/SSR 的 Player A/B 结论仍需带此标注。
4. Clear coat 用编码深度法线粗糙度近似 HDRP 的独立 coat mask 纹理；未见真实 GPU 下的 coat 边界 A/B。
5. 每帧重建金字塔、tile 早退、双线性 motion 的实际 GPU 收益/代价均未测量。

## 6. 后续优先级

1. **P1-07**：为本轮六项及 `8fb65d4` 的 miss 回退/双边上采样取 Player + RenderDoc 证据（coat 反射、动态物体 Hi-Z、透明 SSR tile 收益、motion 边界、DRS 非等比、4K epsilon、SSR miss 环境反射及半分辨率边界）；async 另需支持队列的设备验收。
2. **P1-06**：补半分辨率命中坐标验证。
3. **P2**：GPU 成本（金字塔每帧重建、tile classify、双链颜色金字塔）、unlit stencil、camera-cut 启发式、共享金字塔生命周期。
4. **T2 门禁**：在 `f916303..HEAD` 的 RT 提交上 bisect 实例级 miss，解除对 probe/SSR 结论的阻塞。
