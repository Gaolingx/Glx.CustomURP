# 26-PP-Improve：用 HDRP 14.0.12 后处理整套替换 URP 14.0.12 内置后处理

**状态：** 计划已定，待提交后开始 P0。本文不是签收。
**基线：** HEAD `c69b394`；工作区另有未提交的 Settings/测试场景改动与 `Shaders/TODO/` 来源副本，见 §0。
**范围：** 用 HDRP 14.0.12 的 PostProcessing 栈替换 URP 14.0.12 的 `PostProcessPass` + `ColorGradingLutPass` + URP Volume 后处理组件；首版包含完整 Exposure（Fixed/Curve/Physical/Histogram）。不包含 DLSS、Path Tracing 累积、HDRP Custom PostProcess、Debug HDR xy 映射/直方图可视化。
**验收后：** 删除 URP 原有后处理组件、URP 后处理 shader 与 URP `PostProcessPass`/`ColorGradingLutPass`（§7）。GLES3 等不支持 compute/UAV 的平台关闭后处理，只保留最终 blit。

---

## 0. 范围确认（子代理核对结果）

来源副本位于 `PLAN/TODO/26-PP-Improve/vendor/HDRP14Post/`，与 HDRP 14.0.12 原文件逐字节一致。初次提交时放在 `Packages/.../Shaders/TODO/`，但 Unity 会把其中的 `.cs` 当作包内脚本编译（`HDRenderPipeline.PostProcess.cs` 与 Volume 组件直接报 CS0246），因此整份 vendor 基线已移出 Unity 包；包内只保留已适配并落位的文件。

| 组 | 数量 | 说明 |
|---|---:|---|
| `.compute` | 39 | bloom、DoF、motion blur、exposure、LUT、upscale 等 |
| `.shader` | 7 | FinalPass、SMAA、TAA、LensFlare、ClearBlack、CompositeWithUIAndOETF、DLSSBiasColorMask |
| `.hlsl` | 15 | BloomCommon、DepthOfFieldCommon、DoF*、MotionBlur*、ExposureCommon、Histogram*、FXAA、RTUpscale、PostProcessDefines、SMAA、TAA、UberPostFeatures.cs.hlsl |
| Volume 组件 | 17 | Bloom、ChromaticAberration、ColorAdjustments、ColorCurves、DepthOfField、Exposure、FilmGrain、LensDistortion、LiftGammaGain、MotionBlur、PaniniProjection、ShadowsMidtonesHighlights、SplitToning、Tonemapping、Vignette、WhiteBalance、ChannelMixer |
| C# | 1 | `HDRenderPipeline.PostProcess.cs`，5,342 行 |

关键事实（详见 `research.md`）：

- 17 个组件中只有 Bloom / ChromaticAberration / DepthOfField / MotionBlur 依赖 `VolumeComponentWithQuality` 与 HDRP quality 设置；其余 13 个只是命名空间/菜单/帮助链接差异。
- `HDRenderPipeline.PostProcess.cs` 的外部依赖：`HDShaderIDs` 361 处（163 个名字）、`HDCamera` 66 处（40 个成员）、`HDProfileId` 50 处、`FrameSettingsField` 22 处、`HDUtils` 18 处、`HDAdditionalCameraData` 14 处、DLSS 9 处。
- 所有 shader 都 include `high-definition/Runtime/ShaderLibrary/ShaderVariables.hlsl`；但后处理实际只用到屏幕尺寸、RTHandle scale、TAA 帧信息、矩阵和 clamp 辅助。`LutBuilder3D` 只依赖 core。
- 所有 shader 带 `#pragma only_renderers d3d11 playstation xboxone xboxseries vulkan metal switch`；GLES/GLES3/WebGL 会被跳过，且 compute/UAV 格式在 GLES3 上不保证。
- 本工程 URP 资产全部 `m_EnableRenderGraph: 0`，自定义 feature（ScreenSpaceLighting、ContactShadows、GTAO、ClusteredDeferred、RayTracing）均未实现 `RecordRenderGraph`。**因此不能启用 URP RenderGraph，HDRP 的 RenderGraph 代码必须落到 CommandBuffer 路径。**

## 1. 终态架构

```
UniversalRenderer
  └─ PostProcessPasses (改写)
       ├─ HDRPPostProcessPass        // 主链：stopNaN → exposure → TAA/SMAA → DoF → motion blur
       │                              // → Panini → lens flare → bloom → LUT → Uber
       └─ HDRPPostProcessFinalPass   // FXAA / grain / dither / RCAS / EASU / HDR 编码 / 最终 blit
```

- 不启用 URP RenderGraph。新增 `Runtime/HDRPPostProcess/RenderGraphShim/`：实现 HDRP 用到的 RenderGraph API 子集（`AddRenderPass`、`builder.Read/Write/ReadWrite/CreateTransientTexture`、`ImportTexture`、`CreateTexture`、`CreateTransientComputeBuffer`、`UseColorBuffer/UseDepthBuffer`、`SetRenderFunc`），按记录顺序立即执行（HDRP 后处理链严格线性）。若 P0 证明该 shim 在资源生命周期/屏障上不可行，退回“逐 pass 直写 CommandBuffer”的方案；效果顺序与 shader 不变（决策 D3）。
- 新增 `Runtime/HDRPPostProcess/Compat/`：`HDCamera`、`FrameSettings`/`FrameSettingsField`、`HDAdditionalCameraData`、`HDShaderIDs`、`HDProfileId`、`HDUtils`、`BlueNoise`、`defaultResources` 的最小兼容层，保持 HDRP 源文件的类型名不变，减少 5.3k 行改写。
- `HDRenderPipeline.PostProcess.cs` 以 `HDRPPostProcessSystem` 重新宿主（保留 pass 函数体），删除 DLSS/PathTracing/CustomPostProcess/调试直方图等无关块。
- Volume 组件保留 HDRP 命名空间与类名；迁移期菜单前缀改为 `Post-processing (HDRP)/...`，避免与 URP 同名单重复；P6 删除 URP 组件后恢复 `Post-processing/...`。
- 资源通过新的 `HDRPPostProcessData`（Shader/ComputeShader/Texture 引用）注入；不再使用 `HDRenderPipelineRuntimeResources`。

### 1.1 文件落位

```
Runtime/HDRPPostProcess/
  Compat/                    HDCamera / FrameSettings / HDShaderIDs / HDProfileId / HDUtils / BlueNoise / resources
  RenderGraphShim/           LinearRenderGraph / LinearPassBuilder / LinearContext / RTHandlePool / ComputeBufferPool
  Components/                17 个 Volume 组件（从 vendor/HDRP14Post/Components 移入并改菜单/quality）
  HDRPPostProcessSystem.cs   由 HDRenderPipeline.PostProcess.cs 适配
  HDRPPostProcessPass.cs     主链 ScriptableRenderPass
  HDRPPostProcessFinalPass.cs
  HDRPPostProcessData.cs     资源资产
  Editor/HDRPPostVolumeMigration.cs
Shaders/HDRPPostProcess/
  HDRPPostProcessShim.hlsl   全局 CBUFFER / TextureXR / clamp 辅助 / TAA 帧信息 / 运动向量辅助
  39 compute + 7 shader + 15 hlsl（从 vendor/HDRP14Post/Shaders 移入并改 include）
Assets/Tests/PostProcessing/ 独立夹具、Profile、Renderer、PlayMode 测试与金图
```

### 1.2 兼容层最小面

- 全局：`_ScreenSize`、`_ScreenParams`、`_PostProcessScreenSize`、`_RTHandleScale`、`_RTHandlePostProcessScale`、`_ZBufferParams`、`_ProjectionParams`、`_TaaFrameInfo`、`_TaaJitterStrength`、`_CameraViewProjMatrix/_NonJitteredViewProjMatrix/_PrevViewProjMatrix`、`_WorldSpaceCameraPos_Internal`、`_PrevCamPosRWS_Internal`、`_TimeParameters`、`_DeltaTime`、`_XRViewCount`。
- 宏/函数：`TEXTURE2D_X` 家族（HDRP `TextureXR.hlsl` 在 core 14 中无等价物，需整份拷贝）、`SCREEN_COORD_*`（core 已有）、`ClampAndScaleUV*`、`FromOutputPosSSToPreupsample*`、`s_linear_clamp_sampler`。
- 小程序拷贝：`PostProcessDefines.hlsl`、`BloomCommon.hlsl`、HDRP 版 `ScreenCoordOverride.hlsl`、`RaytracingSampling.hlsl`、`DecodeMotionVector/EncodeMotionVector/PixelSetAsNoMotionVectors`（替代 HDRP `BuiltinData.hlsl`）。

### 1.3 每相机数据

- `HDRPPostCamera`：由 `CameraData` 构造，提供 `actualWidth/Height`、`finalViewport`、`postProcessScreenSize`、`postProcessRTScales`、`postProcessRTHistoryMaxReference`、`msaaEnabled`、`volumeStack`、`xr.viewCount`、`resetPostProcessingHistory`、`didResetPostProcessingHistoryInLastFrame`、TAA jitter/previous matrices、physical camera（aperture/shutter/ISO）、anamorphism（新增到 `UniversalAdditionalCameraData` 或独立组件）。
- 历史：复用 `Runtime/RendererFeatures/ScreenSpaceCommon/CameraHistoryStore.cs`，新增 HDRP 历史类型：`ColorPyramidMipChain`、`Exposure`、`TemporalAntialiasing`、`TAAMotionVectorMagnitude`、`DepthOfFieldCoC`。按相机 + XR eye 键控，含 resize/reset/prune。
- 深度/模板：使用 `m_ActiveCameraDepthAttachment`（D24S8/D32S8），不能使用 R32 的 `m_DepthTexture`；TAA 的 `_StencilTexture` 必须从深度附件采样。
- 深度金字塔：复用 `ScreenSpaceDepthPyramidSystem`/`ScreenSpaceDepthPyramidPass`（HDRP 布局）；后处理开启时使其无条件可用，或在 post pass 内自建。
- 运动向量：URP `_MotionVectorTexture` 的 xy 即 UV 空间速度，与 HDRP `DecodeMotionVector` 语义一致；`PixelSetAsNoMotionVectors` 按 HDRP 逻辑补齐。

## 2. 设计决策

| 编号 | 决策 | 理由 / 影响 |
|---|---|---|
| D1 | **整套替换，首版含完整 Exposure** | 用户已确认；Fixed/Curve/Physical/Histogram 全部移植，含曝光纹理、历史、直方图 compute buffer |
| D2 | **GLES3 直接关闭后处理** | HDRP shader 排除 GLES 且依赖 compute/UAV；非 compute 平台 `HDRPPostProcessPass` 直接不执行，仅最终 blit，并输出一次警告；验收后删除 URP PP 组件（用户已确认） |
| D3 | **CommandBuffer + 线性 RenderGraph shim** | URP 自定义 feature 不支持 RG，不能开 `m_EnableRenderGraph`；线性 shim 让 HDRP 源文件少改写。P0 设 go/no-go：若资源生命周期/屏障不可靠，退回逐 pass 直写 CommandBuffer |
| D4 | **保留 HDRP 命名空间/类名；迁移期菜单加 `(HDRP)` 前缀** | 避免 5.3k 行与 17 个组件的批量重命名；迁移期与 URP 同名单并存，P6 删除 URP 组件后恢复原名 |
| D5 | **HDRP quality 扁平化** | `VolumeComponentWithQuality` 强依赖 `HDRenderPipeline`；改为普通 `VolumeComponent`，`quality` 字段保留但总是使用本地 override（`UsesQualitySettings() == false`），不引入 `GlobalPostProcessingQualitySettings` |
| D6 | **FrameSettings 兼容层** | 后处理相关字段默认 true；TAA/MotionVectors 等与 URP 相机设置联动；不移植 HDRP 完整 FrameSettings |
| D7 | **保留 URP 的 UI/最终 blit/after-post 流程** | URP 的 UI 在 post 之后由 `DrawScreenSpaceUIPass` 绘制；不移植 HDRP `CompositeWithUIAndOETF` 的 UI 合成；HDRP FinalPass 只移植 FXAA/grain/dither/RCAS/EASU/HDR 编码部分 |
| D8 | **不移植 DLSS/PathTracing/CustomPostProcess/Debug HDR xy/直方图可视化** | URP 无 NGX；项目无 PT；自定义后处理不是本轮目标；这些块删除后不影响核心观感 |
| D9 | **LensFlare 遮挡计算延后** | 数据驱动 flare 渲染保留；遮挡 compute 依赖 HDRP ScreenSpaceLighting/DebugDisplay/GBuffer2，作为 P4 的 stretch，失败则只保留 flare 本体 |
| D10 | **XR 仅保证 Mock HMD/单 pass 数组路径** | HDRP shader 用 `TEXTURE2D_X`；本机无真实 HMD 与 Android 模块，真实设备证据标记 PENDING |

## 3. 阶段计划

> 每个阶段结束都必须可运行、可 A/B；证据写入 `PLAN/TODO/26-PP-Improve/validation/<phase>/`。估算为净开发时间，不含设备排队。

### P0 兼容层 + 垂直切片（3–5 天）

交付：
- `Runtime/HDRPPostProcess/Compat/` 最小面；`LinearRenderGraph` shim；`HDRPPostProcessData`。
- `HDRPPostProcessPass` + `HDRPPostProcessFinalPass`，通过 `PostProcessPasses` 中一个 `useHDRPPost` 开关接入；URP 原 post 保留用于 A/B。
- 首条链：StopNaN → LutBuilder3D → Bloom（prefilter/blur/upsample）→ UberPost → FinalPass。
- shader include 改写：HDRP `ShaderVariables` → `HDRPPostProcessShim.hlsl`；`only_renderers` 保持 D3D11/Vulkan/Metal。

完成判据：
- D3D11 编辑器导入 0 shader error；`dotnet build` 0 error。
- 静态场景 A/B：HDRP post（LUT+Bloom+Uber+Final）与 URP post 均可出图；`magentaPixels==0`、`nonFinitePixels==0`。
- RenderDoc marker order：StopNaN → LUT → Bloom → Uber → Final；连续 120 帧无 RTHandle 泄漏。
- 若线性 shim 的资源生命周期/屏障在 Vulkan/D3D12 上失败，记录并切换 D3 的直写方案。

### P1 Exposure 完整移植（2–3 天）

交付：
- `Exposure.compute`、`HistogramExposure.compute`、`ApplyExposure.compute`、`ExposureCommon.hlsl`、`HistogramExposureCommon.hlsl`。
- Fixed/Curve/Physical/Histogram 四种模式；曝光纹理/历史；直方图 ComputeBuffer；adaptation speed、limits、weight mask、procedural metering。
- `HDRPPostCamera` 的物理相机字段与 pre-exposure 乘子；LUT/Uber 读取预曝光纹理。

完成判据：
- Fixed 模式与 `ColorAdjustments.postExposure` 的 `2^EV` 在 1e-3 内一致；Curve/Physical/Histogram 在固定夹具上收敛；切相机/改分辨率时历史正确 reset；无 NaN。

### P2 ColorGrading 3D LUT + Volume 迁移（3–4 天）

交付：
- `LutBuilder3D.compute` 全模式（None/Neutral/ACES Approx/ACES Full/Custom/External）、3D LUT 尺寸、HDR 输出 range reduction、`_LogLut3D` 绑定。
- 17 个 Volume 组件编译：命名空间/菜单/HelpURL/quality 扁平化；菜单前缀 `Post-processing (HDRP)/`。
- `HDRPPostVolumeMigration` 编辑器工具：URP → HDRP 组件类型与参数映射（尤其 Bloom intensity `2^x-1`/lerp、threshold、Tonemapping mode、postExposure → Exposure.fixedExposure）。
- 迁移 `Assets/Settings/SampleSceneProfile.asset` 与测试 Profile（先复制到新夹具，不动 SSL 基线）。

完成判据：
- 每种 tonemap 模式 A/B 图；LUT 采样点 `pick_pixel` 符合预期；Profile 迁移后无 Missing Script；旧 Profile 保留原件可回滚。

### P3 抗锯齿：SMAA / FXAA / TAA（3–5 天）

交付：
- HDRP SMAA（或复用 URP 同源 SMAA，按 D4 保留 HDRP 资产）、FXAA Pass。
- TAA：quality levels、motion vector rejection、anti-ringing、history contrast anti-flicker、POST_DOF、TAAU、stencil 采样、history reset、jitter/prev matrices。
- 相机切换、分辨率变化、透明/后处理对象边界。

完成判据：
- 静止场景 TAA 收敛方差低于阈值；运动场景 ghosting A/B（MV rejection 开/关）；TAAU 0.5/0.7 render scale 出图；stencil 确实来自深度附件；SMAA/FXAA 边缘 A/B。

### P4 DoF / MotionBlur / Panini / LensFlare（5–7 天）

交付：
- DoF 全链：CoC、CoC Reproject/Dilate、Prefilter、TileMax、Mip/MipSafe、PreCombineFar、Gather、Combine、ClearIndirectArgs；物理 DoF 与 Bokeh；间接参数 ComputeBuffer。
- MotionBlur：MotionVecPrep、GenTile、NeighborhoodTile、MergeTile、MotionBlur.compute；camera-only 与 object motion；Vulkan/Metal 原子限制的 fallback。
- PaniniProjection.compute。
- LensFlareDataDriven（含遮挡 compute 为 stretch；云遮挡不移植）。

完成判据：
- 每个效果 on/off A/B；DoF 近/远焦与物理模式；运动相机 motion blur；Panini 边缘；flare 位置/遮挡；RenderDoc pass 顺序与 dispatch 次数。

### P5 平台与集成收尾（3–5 天）

交付：
- `PostProcessPasses`/`UniversalRenderer` 切换到 HDRP 主链 + FinalPass；删除 URP LUT pass 的调用。
- after-post objects、UI overlay、HDR output、camera stacking、MSAA resolve、dynamic resolution、Mock HDR XR。
- GLES3/无 compute/UAV 平台：后处理关闭 + 一次性警告；Android 图形 API 策略（Vulkan-only 或保留 GLES3 无后处理）由 owner 在验收时确认。
- `HDRPPostProcessData` 资源资产接入 renderer；shader stripping/变体预算。

完成判据：
- 全门禁矩阵（§4）在 D3D11 编辑器通过；Vulkan 编辑器通过；Android Vulkan/GLES3 标记 PENDING 或 owner 设备通过；变体数、内存、帧时间记录。

### P6 验收与删除 URP 后处理（2–3 天）

交付：
- 完整验收：C1–C2、R1–R4、V1–V3、P1–P3、G1–G2；证据归档。
- 删除清单（§7）执行：URP Volume 后处理组件、URP 后处理 shader、`PostProcessPass`/`ColorGradingLutPass`、`PostProcessData` 旧引用；`Shaders/TODO` 清空并移除。
- Profile/场景迁移完成；`PLAN/ACCEPTANCE.md` 追加 §27；计划移入 `PLAN/Done/26-PP-Improve/`。

完成判据：
- 删除后重新编译、EditMode/PlayMode/T12 全绿；无 Missing Script/Missing Shader；GLES3 无后处理 smoke 通过；最终 A/B 与验收报告一致。

## 4. 门禁矩阵

| # | 门禁 | 判据 | 证据 |
|---|---|---|---|
| C1 | C# 编译 | Unity batchmode 导入 + BuildPlayer exit 0，`totalErrors == 0` | `validation/compile/*.log` |
| C2 | Shader 导入/变体 | 所有 HDRP post shader 在 D3D11/D3D12/Vulkan 编译；变体数不超预算 | `validation/compile/variants.json` |
| R1 | EditMode | 全量 ≥ 冻结基线，0 未解释失败 | `validation/runtime/EditMode-*.xml` |
| R2 | PlayMode | 46/46（含相机栈/后处理用例） | `validation/runtime/PlayMode-*.xml` |
| R3 | T12 图像矩阵 | 34/34/35 全 passed；每处 hash 变化有原因 | `validation/runtime/T12/` |
| R4 | 场景 smoke | `magentaPixels==0`、`nonFinitePixels==0`、设置恢复 | `validation/visual/smoke/` |
| V1 | 逐效果 A/B | exposure/bloom/LUT/TAA/DoF/MotionBlur/SMAA/FXAA/HDR/UI 各一对图；off 路径与父版在 1e-6 内（LUT/tonemap 漂移需登记） | `validation/visual/<effect>/` |
| V2 | Pass/事件顺序 | RenderDoc marker order 与 §1 一致；dispatch/draw 计数稳定 | `validation/rdoc/CaptureAnalysis.json` |
| V3 | 像素断言 | 曝光/LUT/Bloom 采样点通过 `pick_pixel` 或 buffer 导出；两进程 D3D11/D3D12 hash 稳定 | `validation/rdoc/*.json` |
| P1 | D3D11 编辑器/Player | smoke + A/B 通过 | `validation/visual/d3d11/` |
| P2 | Vulkan 编辑器 | `-force-vulkan` 通过 | `validation/visual/vulkan/` |
| P3 | Android Vulkan / GLES3 / XR | 本机无 Android 模块与真实 HMD，标 PENDING 或 owner 设备签收；GLES3 只验证“无后处理不崩” | `validation/PENDING.md` |
| G1 | 帧时间 | 同机 3 轮中位数，回归 ≤ +0.5 ms 全帧 | `validation/perf/FrameTiming.csv` |
| G2 | 内存 | RT/ComputeBuffer 分配 ≤ 父版 + 预算；记录 graphicsDriverBytes | `validation/perf/Memory.json` |

不可自动化的门禁（必须标 PENDING/owner-signed，不得写 PASS）：Android Vulkan/GLES3 设备、真实 HMD、HDR 显示端、DoF/MotionBlur/SMAA 的美术观感、GPU 逐 pass 计数器。

## 5. 风险

1. **线性 RenderGraph shim 的资源生命周期**：transient 纹理/ComputeBuffer 需要跨 pass 存活；若池化/释放策略错误会黑屏或泄漏。P0 设 go/no-go，失败则退回逐 pass 直写。
2. **HDCamera/FrameSettings 语义缺失**：HDRP 的 40 个 HDCamera 成员与 20 个 FrameSettings 字段没有 URP 等价物；兼容层必须逐项映射，不能默认为 true 的地方（TAA/MV/DoF）要显式接线。
3. **TAA 的模板与历史**：必须用深度附件（D24S8）的 stencil，不能用 R32 深度拷贝；history 的 reset/分辨率变化要复用 `CameraHistoryStore` 的 reset token。
4. **Motion Vector 编码/相机抖动**：URP `_MotionVectorTexture.xy` 语义已核对一致，但 TAA 的 jitter、previous view-proj、TAAU 需要与 URP 的动态分辨率/相机设置一致。
5. **GLES3 关闭后处理**：Android 同时启用 Vulkan+GLES3；最终是否改为 Vulkan-only 是产品决策，P5 由 owner 确认；GLES3 路径只保证不崩、无后处理。
6. **Profile/场景迁移**：URP 与 HDRP 组件同名，迁移前菜单重复、序列化引用会丢失；迁移工具必须在 P2 完成并保留原 Profile 回滚。
7. **变体/构建时间**：HDRP 后处理 multi_compile 多，可能显著增加 shader 变体与构建时间；C2/G2 设预算，必要时用 local keyword/stripping。
8. **删除 URP PP 的回归面**：`PostProcessPass` 被相机栈、UI、HDR、after-post、测试多处引用；P6 删除前必须先完成所有替代路径，再跑全量门禁。

## 6. 提交策略

- **C0（本计划）**：`docs(pp): add 26-PP-Improve plan and scope research`。
- **C1（基线）**：`chore(pp): vendor HDRP 14.0.12 post sources as baseline`，先提交逐字节副本；因 Unity 会编译包内 `.cs`，随后用 `fix(pp): keep vendored C# reference out of the package assembly` 把整份 vendor 移到 `PLAN/TODO/26-PP-Improve/vendor/HDRP14Post`。
- **P0–P6**：每个阶段至少一个可回滚提交；代码提交与证据提交分开；设备证据/`.rdc` 按仓库政策本地保留，只提交 JSON/日志/PNG。
- **P6 删除**：`refactor(pp): remove URP post-processing after HDRP post acceptance`，单独提交，便于回滚。

## 7. 验收后删除清单

1. `Runtime/Overrides/` 下的 URP 后处理 Volume 组件（Bloom、Tonemapping、Vignette、ColorAdjustments、ColorCurves、WhiteBalance、ChannelMixer、ShadowsMidtonesHighlights、SplitToning、LiftGammaGain、LensDistortion、ChromaticAberration、FilmGrain、MotionBlur、PaniniProjection、DepthOfField、ColorLookup）。
2. `Shaders/PostProcessing/` 下被 HDRP 版替代的 shader/compute（Bloom、Bokeh/Gaussian DoF、CameraMotionBlur、UberPost、FinalPost、LutBuilderLdr/Hdr、Panini、SMAA、TemporalAA、StopNaN、LensFlare 等），保留仍被最终 blit/UI/FSR 使用的部分。
3. `Runtime/Passes/PostProcessPass.cs`、`Runtime/Passes/ColorGradingLutPass.cs`、`Runtime/PostProcessPasses.cs` 中的 URP 后处理实现（改为 HDRP 主链的薄封装）。
4. `Runtime/Data/PostProcessData.cs` 中不再使用的 shader 引用；保留 blit/texture 资源。
5. `Packages/.../Shaders/TODO/`（已移除）与 `Shaders/HDRPPostProcess/` 中不再被引用的残留文件；vendor 参考副本随计划归档保留在 `PLAN/Done/26-PP-Improve/vendor/`。
6. 所有引用旧组件的场景/Profile/测试资产（由迁移工具处理并保留回滚副本）。

## 8. 已知未决

- Android Vulkan/GLES3 实机证据（本机无 Android 模块）；是否把 Android 切为 Vulkan-only，P5 由 owner 决定。
- LensFlare 遮挡 compute 是否纳入首版（D9 stretch）。
- HDR 显示端与真实 HMD 证据；DoF/MotionBlur/SMAA 美术观感由 owner 签收。
- HDRP quality 扁平化后是否需要新增 URP 质量档位（当前按组件本地值，P5 评估性能档位）。
