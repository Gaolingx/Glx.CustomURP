# 29-Pipeline_Improve Difference / Bug 总表

> 当前源码基线：`8fb65d4`；对照：HDRPSample01 的 HDRP 14.0.12 包源码。
> 本文依据最近六个功能提交、当前源码与已有测试入口更新，替代旧的 D1–D28 / V1–V5 描述；`0027314` 为此前的文档重整提交。
> 本轮复核在 `8fb65d4` HEAD 运行了 D3D12 EditMode（651/652，既有 T2 用例失败）；之后仅改了文档/注释并删除 TemporalFilter 不可达条件，未重跑测试，也未取得 Player、RenderDoc、async 队列执行或 GPU 耗时证据。

## 结论与判定规则

核心路径已实现：SSGI trace/reproject/HF-LF denoise、不透明 SSR Approximation/PBR、透明 SSR、RT ReflectionDenoiser。最近五笔提交补齐了多项与 HDRP 的差距；旧表中的格式、边界、DRS、clear coat 和动态 Hi-Z 等问题不能继续按“未实现”列出。

当前没有在本次核对中确认的 P0 阻断问题；优先处理设备验收、半分辨率坐标验证及已记录的 RT T2 失败。实现完成不等于画质、性能和全部平台已签收。

- **P1**：优先验证的正确性或发布验收缺口。
- **P2**：特定条件风险、画质差异或需要测量的性能优化。
- **P3**：诊断、缓存和维护性事项。
- **已实现**：源码已处理旧问题；设备验收状态另见 V 项。
- **待验证**：证据不足，不直接认定为 bug。
- **保留差异**：有意适配或功能范围不同，不应机械照搬 HDRP。
- **撤销缺陷判定**：旧表推论不足，或本来就与 HDRP 等价。

## 最近 6 个功能 commit 的影响

1. `e7b4bfb`：恢复 18 个 SSR_ACCUMULATE kernel 与速度拒绝；屏幕空间 PBR 和 RT denoiser 分流，切换时 reset；删除 Approximation 补洞，PBR 中心 miss 补洞当时保留（后由 `8fb65d4` 移除）。
2. `12c6ada`：pre-refraction 队列从 2725–2775 扩展为 HDRP 的 2650–2850；这些透明物体进入当前颜色金字塔，供折射及下一帧 SSR/SSGI 使用。
3. `4d0a62e`：以单调 historyResetVersion、NotifyCameraCut 和姿态突变检测解耦 TAA 与 temporal history reset；各 store / XR eye 分别消费 reset 版本。
4. `13d4342`：SSR hit 优先 UNorm16、统一零 miss 哨兵与合法性谓词；修正 pyramid UV/limit、旧历史失效、PBR mip 0、透明目标 clear、相机颜色格式及过期文档/Tooltip。
5. `3eaecef`：coat 粗糙度编码与 Deferred/Shader Graph 契约、每次相机渲染的 Hi-Z serial、透明 8×8 tile mask、双线性 motion、DRS 尺寸与采样、SSR epsilon 分离；补 SSGI 冷历史绑定和当前帧直出，并处理 GTAO/Contact Shadows 的非等比 DRS。
6. `8fb65d4`：移除 PBR 中心 miss 邻域补洞，使零 coverage miss 回到材质环境反射；将半分辨率 SSGI/SSR 上采样改为 HDRP 14 风格的 6×6 groupshared cache + 4 tap 深度权重；增加非 RT/XR、要求 async compute 与 graphics fence 支持的 opaque SSR 背景队列调度。真实 async 执行仍未验证。

## 完整 difference / bug 表

按“仍需处理的优先级 → 保留差异 → 已实现/撤销”排列。保留旧 D/V 编号；N/R 为补充条目。证据列链接到当前源码，历史测试数字的来源单列为实施记录。

| 优先级 | ID | Pass / Feature / 算法 | 当前状态与 HDRP 差异 | 影响、下一步及证据 |
|---|---|---|---|---|
| P1 | V1 | SSR Accumulate / 速度拒绝 | **实现已对齐，设备收敛待验收**。18 个 kernel、参数组合、预乘 history 与输出反预乘已接入；RT 仍用 ReflectionDenoiser。 | 需要运动接收器/命中物体、cut、九种拒绝组合及 debug 的多帧 Player 对照。EditMode kernel 可用性不能证明阈值与收敛画质。[SSR pass]、[SSR compute]。 |
| P1 | D11 | 半分辨率 SSR trace / gather / upsample | **待验证，非已确认坐标 bug**。effectCoord 映射到 full-res 几何像素、hit UV 本来就应使用 full-res screenSize；仅此组合不能证明错位。 | 验证奇数尺寸、full/half、运动边界及 DRS 组合的 hit UV/depth/消费图；当前提交也明确未验收此项。[Common]、[SSR compute]、[SSR pass]。 |
| P1 | V5 | 命中精度、coat、pyramid、tile、motion、epsilon、miss 回退与上采样 | **已有实现和部分测试，缺针对性视觉签收**。旧“完全无回归测试”不成立。 | UNorm/回退格式、4K 边缘、coat mask 渐变、透明运动、mip 边界、PBR miss 环境回退及半分辨率上采样需 Player/RenderDoc A/B。材质契约、history、tile compute 回读、miss coverage 与 bilateral upsample readback 已有测试。[实施记录]、[透明测试]、[Upsample]。 |
| P1 | V3-RT | RT T2 已知向量门禁 | **既有失败仍 OPEN**，记录为 D3D12 的 ManualSceneKnownVectors 全 miss；本次未独立复现或定位根因。 | 与本轮 SS 主路径分开追踪；不能凭它宣称全部 RT 场景不可用，也不能宣称 RT 验收已闭环。[实施记录]。 |
| P2 | V4 | GPU 性能与显存验收 | **未闭环**。没有本轮可靠的分 pass GPU ms / 带宽 / peak memory 数据；8fb65d4 的 async 队列执行也未取得设备证据。 | 测量 tile classify+clear 是否抵消空 tile 收益、每相机重建 Hi-Z 的成本、full/half、DRS 与 async 收益；旧 DVFS 参考值不能代替新数据。[实施记录]、[SSR pass]。 |
| P2 | V2 | XR / DRS 与多眼组合 | **验证范围有限**。已有历史眼隔离测试和历史 T13 材料，不等于本次 DRS/tile/motion 改动全部有 XR 回归。 | 覆盖 multipass、single-pass array、foveation、分辨率与布局切换。旧“multipass 必定 z=2 串眼”已撤销：core multipass 每 pass 仅添加一个 view。[XR helper]、[XRSystem]。 |
| P2 | V3 | DRS / 混合光追降级 / 共享生命周期 | **DRS 已有新测试，其余覆盖仍需补齐**。不能再整体写成“无测试”。 | D3D12 PlayMode 覆盖三渲染模式 0.5×0.75→1.0；仍需 DRS×XR×half、TLAS 失败/模式降级、不同 feature 缓存阈值组合。[PlayMode]、[共享深度系统]。 |
| P2 | D7 | Camera cut 自动检测 | **解耦 TAA 已实现；固定阈值仍是策略限制**。位移>5 世界单位、旋转>90°、FOV 差>30°或投影模式变化触发 reset。 | 低帧率/高速移动或多帧未渲染后恢复可能触发误判；不是普遍可复现 bug。“300 m/s”只是在 60fps 下的示例。优先显式 NotifyCameraCut，并按项目尺度验证自动检测。[相机 cut]。 |
| P2 | D15 | SSL/GTAO/Contact 共享 Hi-Z 生命周期 | **协调风险，尚无已确认失效复现**。调用者各传 maxUnusedFrames/maxCachedCameras，Acquire 会裁剪同一个静态 store。 | 不同 feature 策略可能造成额外淘汰/重建；需要查同次渲染跨 Acquire 的引用是否安全，不能直接断言已经读释放纹理。[共享深度系统]。 |
| P2 | D19 | SSGI DiffuseDenoiser / unlit 拒绝 | **保留能力差异，影响待验证**。URP 通过背景/零法线近似过滤，缺少 HDRP 通用 unlit stencil。 | emission 材质不等于 unlit；不能由此直接推导“自发光必漏光”。用受支持/不受支持材质、邻接边界与历史做 A/B 后再决定是否补标记。[DiffuseDenoiser]、[BilateralFilter]。 |
| P2 | N1 | SSGI / SSR 半分辨率上采样 | **主采样结构已对齐，输出语义仍有 URP 适配**。`8fb65d4` 引入 HDRP 14 风格 6×6 groupshared cache 与每像素 4 tap 深度权重；SSR alpha coverage 同权过滤。 | 深度阶跃、薄物体及半分辨率边缘仍需视觉 A/B；确认 SSR miss 不被辐射正则项制造 coverage。[Upsample]。 |
| P2 | N2 | 颜色金字塔小数 mip 过滤 | **采样器差异待确认实际影响**。URP 使用命名为 linear 的 clamp sampler，HDRP SSR 使用 trilinear；Approximation 仍取粗糙度小数 mip。 | 核实 Unity 后端实际 sampler 的 mip 过滤状态并取粗糙度渐变 A/B；仅从名称不能判定已出现条带。PBR gather 已固定 mip 0。[SSR compute]。 |
| P2 | D10 | 颜色历史容量与格式 | **格式已修复；按消费者分配仍可优化**。已随 camera descriptor.graphicsFormat，不再固定 RGBA16F；history 仍保留两槽颜色/深度/法线及临时链。 | 删除旧“内存/带宽必然翻倍”结论。SSR/SSGI 需要前帧、折射可能需要同帧，双槽有用途；仅折射或部分消费者关闭时评估按需分配。[颜色 pass]、[History]。 |
| P3 | D20 | 相机缓存与 m_CameraViews | **局部维护问题保留**。viewCount 字典在 Create 清空，未见按销毁相机逐项清理；Trim 在 GetOrCreate 之前。 | 高频创建相机时小型 CPU 字典可能增长，条目数可在插入后暂超阈值 1；不要写成所有 history/GPU 资源泄漏。[Feature]。 |
| P3 | D23 | PBR 公用资源分配 | **可优化**。SS 与 RT 共用分配组，SS accumulator 不使用 RT sample-count 纹理及部分中间纹理。 | 这是驻留显存与分配成本，不能称“未写纹理导致每帧写带宽浪费”；按模式分配需兼顾切换 reset 和重分配成本。[History]。 |
| P3 | D24 | RT ReflectionDenoiser 法线历史拒绝 | **保留加固，撤销“必然多余”判定**。法线历史比较也会在 RT denoiser 运行。 | RT 仍可能遇到接收器旋转、法线变化；删除前应验证其拒绝价值，不能仅因 HDRP 没此分支就移除。[ReflectionDenoiser]。 |
| P3 | D16 | 能力拒绝诊断 | **诊断改善项**。Feature 在不支持的平台/相机直接返回。 | Preview/Overlay 等正常拒绝不宜逐帧 warning；可针对预期启用却失败的场景提供一次性原因或 debug 状态。[Feature]、[Capability]。 |
| P3 | D21 | 平台能力静态缓存 | **生命周期假设差异**，非普通运行时已证实 bug。 | 同一图形设备下缓存 SystemInfo 结果合理；模拟器/设备上下文变化需求明确后再补失效入口。[Capability]。 |
| P3 | D27 | 透明 prepass 的全局深度绑定 | **状态耦合待核实**。写 _CameraDepthAttachment，未在该 pass 本地恢复。 | 需检查后续消费者与实际绑定生命周期；不能仅凭未恢复就断言污染主深度。它设置纹理引用，没有把透明副本写回主深度。[透明 prepass]。 |
| P3 | D28 | 缺资源时默认资源重载 | **条件性编辑器开销**。isComplete 为 false 时每帧可能调用 TryReloadAllNullIn；调用本身仅编译于 UNITY_EDITOR。 | 只在资源持续缺失时考虑失败缓存/诊断；资源完整时不走该分支，不能描述成所有帧必做资产扫描。[资源]、[设置]。 |
| — | N3 | SSGI Trace / Reproject 主算法 | **高度同源，不声称全链逐行等价**。余弦方向、BND、normal bias、thickness、Hi-Z 与 HDRP 同源。URP 使用全局 Time.frameCount % 16。 | 多相机低频渲染可能跳过部分序列；这是与 per-camera 索引的时序差异，需观察收敛而非直接认定错误。[SSGI pass]、[SSGI compute]。 |
| — | N4 | SSGI miss 与材质合成 | **有意适配**。URP DDGI→Probe→Sky；HDRP APV→Probe→Ambient。URP 存 radiance+替代份额，材质 lerp 保留未覆盖的 bakedGI。 | 核对的是覆盖权重与能量所有权，不要求探针系统或 RGB/A 存储逐字节一致。[SSGI compute]、[材质混合]。 |
| — | N5 | SSGI temporal / exposure | **当前合理适配**。HF/LF、sample-count、位置/法线验证已接入；URP 此采样阶段无 HDRP pre-exposure，所以关闭 exposure control。 | 这不是当前“曝光链缺失 bug”；以后若把金字塔改为跨帧预曝光域，再补历史曝光转换。[SSGI pass]、[TemporalFilter]。 |
| — | N6 | Transparent prepass / SSR 功能范围 | **机制差异保留**。URP 私有 depth/normal+opt-in；HDRP 复用主 depth/normal+stencil。两边 screen-space 透明均用全分辨率 Approximation、关闭 sky、没有 PBR accumulation。 | URP 透明 SSR 没有对应透明 RT 分支、水专用 GBuffer 或 HDRP 全套透明 postpass；按需求列功能范围，不能称主路径未完成。[透明 prepass]、[透明 SSR]。 |
| — | N7 | Denoiser / 渲染调度 | **分工已明确，opaque SSR 增加能力门控 async 路径**。SSGI 用 TemporalFilter+DiffuseDenoiser；SS PBR 用 SSR_ACCUMULATE；RT 用 ReflectionDenoiser。URP 手动 pass/history；async 需设备支持且禁用于 RT/XR，HDRP 依靠 RenderGraph/HDCamera。 | 当前编辑器不支持 async 队列能力，实际执行、资源交叠与 GPU 收益未验证；算法与调度仍不可一一照搬。[SSR pass]、[SsrBindPass]、[SSGI pass]。 |
| — | N8 | Clear coat 残余差异 | **已实现 coat 接收能力，表示方式不同**。URP 编码 coat trace roughness，并区分 GBuffer2/独立 normals smoothness；SG Complex Lit 保持 ForwardOnly，内置 ComplexLit 的 Deferred GBuffer pass 也写入 coat trace smoothness。没有独立 _SsrClearCoatMaskTexture。RenderGraph + Deferred 的 normals 编码组合仍未处理。 | 不再写“完全无 coat”；连续 mask、法线和双 lobe 消费仍需对照 HDRP 实测。无独立纹理不等于无 coat 功能。[Coat shader]、[SG Lit]、[DepthNormals pass]、[材质混合]。 |
| — | D22 | SSR miss 与环境回退 | **miss 不再借邻居补洞**。Approximation / 透明 3×3 补洞已移除；`8fb65d4` 也移除 PBR 中心 miss 邻域借样。零 coverage 由材质保留原 reflection probe / sky。 | 验证 PBR、Approximation、透明 miss 边缘的环境反射连续性；这是由 alpha coverage 决定的回退，不是 miss 一律输出黑色。[SSR compute]、[材质混合]。 |
| — | D18 | SSGI 非有限 radiance | **撤销独立 bug 判定**。非有限数归零、命中权重为 1；HDRP 同样将无效信号归零。 | 没有输入异常复现时不能据此断言黑斑，也不能把合法黑色 GI 一律改为 baked fallback；若出现非有限值应先定位来源。[SSGI compute]、[Common]。 |
| — | D1 | SSR hit point 格式 / miss 哨兵 | **已实现，待设备质量验收**，`13d4342`。三条 SSR 优先 R16G16_UNorm，LoadStore 不支持时回退 SFloat；miss 改为 (0,0)，统一合法性判断。 | UNorm 支持设备上的旧格式差异关闭；回退平台仍保留 half-float 精度限制。SSGI 与 HDRP 本来都用 SFloat，不应联动改格式。[Capability]、[History]、[SSR compute]。 |
| — | D2 | SSR Volume 参数描述 | **已修正**，`13d4342`。SS PBR 是速度拒绝累积；半径、affectSmoothSurfaces、singleReflectionBounce 明确属于 RT denoiser。 | 旧“屏幕 PBR 开 denoise 必跑双边滤波”的描述关闭。[SSR Volume]。 |
| — | D3 | 历史 PLAN/HANDOFF 描述 | **已修正主要过期入口**，`13d4342`。记录 e7b4bfb supersession，旧证据保留为历史材料。 | 归档时的“移除了速度拒绝”是历史事实；应标被取代，而非改写旧测试结果。本文件此次也按新基线重整。[实施记录]。 |
| — | D4 | Clear coat SSR | **旧“无 coat 分支”关闭为已实现**，`3eaecef`；内置 ComplexLit Deferred GBuffer 覆盖缺口已补；残余表示差异见 N8。 | DepthNormals coat 粗糙度、内置 ComplexLit Deferred GBuffer 编码、SG pass 生成和材质消费均有落点；视觉门禁归 V5。[Coat shader]、[SG Lit]、[DepthNormals pass]。 |
| — | D5 | SSR color pyramid 过期 / 累积失效 | **已处理**，`13d4342`。IsColorPyramidValid 检查可读纹理与帧龄；缺 motion/历史冷时 reset SS PBR 并跳过输出。 | 原表“完全无有效性检查”删除。其有效性模型与 HDRP 多帧 warmup 计数不完全相同，cut/间歇相机仍需多帧验收。[SSR pass]、[History]。 |
| — | D6 | Transparent SSR 空区域成本 | **两步改善**：`13d4342` clear+无材质像素早退；`3eaecef` 新增 8×8 classify，空 tile 的 trace/reproject 整组早退。 | 仍是完整 dispatch+分类+clear，不是 indirect compaction；HDRP 14 的 SSR coarse-HTile 优化本来关闭，不能写成 HDRP 默认硬件 HTile 剔除。净收益归 V4。[透明 SSR]、[SSR compute]。 |
| — | D8 | Pyramid scale / half-texel limit / 坐标域 | **已修正**，`13d4342`+`3eaecef`。按 viewport/backing-size 生成 scale/limit，在 pyramid UV 域判界。 | 不再固定 (1,1,1,1)；采样与 DRS 尺寸契约联动，设备边缘质量归 V5。[RenderUtils]、[SSR compute]。 |
| — | D9 | PBR gather mip | **已对齐**，`13d4342`。SS PBR gather 用 mip 0，Approximation 保留 roughness mip。 | 旧“URP PBR 固定比 HDRP 更糊”的依据已移除。[SSR compute]。 |
| — | D12 | 透明 depth seed scale / Y flip | **已修正**，`3eaecef`。由物理 viewport / 实际 backing target 大小计算 scaleX/Y，并保留方向差异处理。 | 不再固定 scale=1；XR/DRS 组合仍须设备验收。[透明 prepass]、[RenderUtils]。 |
| — | D13 | DRS 未支持 | **已接入，不再列未实现**，`3eaecef`。光栅 nominal+useDynamicScale；compute/history compact physical viewport；packed atlas 不重复缩放。 | 覆盖 SSL/GTAO/Contact/ClusteredDeferred；D3D12 有非等比往返 PlayMode 测试，不能外推全部平台/XR 组合。[RenderUtils]、[History]、[PlayMode]。 |
| — | D14 | Hi-Z 动态失效 / 重复相机渲染 | **已修正同帧重复渲染情况**，`3eaecef`。cameraRenderSerial 纳入 build key；同次渲染共享，每次相机渲染重建。 | 旧代码已有 frameIndex，因此“跨帧相机静止就一直复用旧链”是旧表误判；真正补齐的是同帧同姿态、几何改变后的再次 Camera.Render。[深度资源]、[共享深度系统]、[PlayMode]。 |
| — | D17 | 透明 hit/output 无 clear | **已实现每帧清零**，`13d4342`；tile 早退建立在 clear 后再稀疏写的契约上。 | 原“可能残留旧 texel”的前提已移除；跨帧透明移入/移出图像验收归 V5。[透明 SSR]。 |
| — | D25 | PBR 邻居 hit 判定不完整 | **已统一**，`13d4342`。邻居、中心、accumulate 与 RT 消费使用完整 hit 合法性语义。 | 旧缺 y 边界/零 miss 过滤的具体判断已被替换。[SSR compute]。 |
| — | D26 | ScreenSpaceFirst trace motion 绑定 | **已绑定，撤销旧 bug 判定**，`3eaecef`。同时上传 motion scale 并绑定 motion/颜色金字塔。 | 原 trace 不读取 motion 时，不绑定它本来不是当前 bug；现在与新采样契约一并处理。[SSR pass]。 |
| — | R1 | Pre-refraction 颜色金字塔内容 | **已对齐队列 2650–2850**，`12c6ada`。颜色链含 opaque+sky+pre-refraction 透明，不含主透明。 | 旧“颜色链只有 opaque+sky”与“仍用2725–2775”均过期；主透明不入链是共同限制。[透明队列]、[颜色 pass]。 |
| — | R2 | TAA 关闭时 camera-cut reset | **已实现独立版本通知**，`4d0a62e`；不同 store 和眼分别观察版本。 | 解耦缺口关闭，固定启发式阈值风险单列 D7。[相机 cut]、[HistoryStore]。 |
| — | R3 | SSR trace epsilon | **已分离并对齐**，`3eaecef`。SSR 调用传 2^-11，SSGI 保留 2^-12。 | 参数不再共用导致 SSR 偏差；没有新增 4K 交点 A/B，归 V5。[RayMarching]、[SSR compute]。 |
| — | R4 | SSR hit motion 取样 | **已改双线性**，`3eaecef`。半纹素 clamp + `_SsrMotionScale` 将归一化 viewport UV 映射到 motion RT 有效区域；DXR 纯光追分支绑定黑色占位纹理并设 identity，ScreenSpaceFirst 才采 motion。 | 最近邻差距关闭；运动边界的视觉改善仍需多帧图像证据。[SSR compute]、[SSR pass]。 |
| — | R5 | SSGI 冷历史初始化 | **新增修复**，`3eaecef`。冷启动仍绑定有效 history 资源槽；_HistoryValidity 无效时直写 current 与 sample-count=1，不采旧数据。 | 避免首次/resize/reset 后绑定缺失资源或读取未初始化历史。[SSGI pass]、[TemporalFilter]。 |
| — | R6 | GTAO / Contact Shadows DRS 联动 | **新增修复**，`3eaecef`。GTAO 用投影矩阵推导 aspect；Contact mask/history 用物理 viewport；ClusteredDeferred 同步尺寸。 | 防止非等比 DRS 剪切视空间重建或造成 mask 像素索引错位；属于 SSL 依赖链一致性收尾。[实施记录]。 |

## 验证记录与使用边界

验证记录：`13d4342` EditMode 587/587；`3eaecef` EditMode D3D11 646/646、D3D12 645/646（唯一失败为既有 T2 `ManualSceneKnownVectors`）、D3D12 PlayMode 85/85；在 `8fb65d4` HEAD 重新运行的 D3D12 EditMode 为 651/652，唯一失败仍是同一 T2 用例。最后一次运行后只修改文档/注释并删除 TemporalFilter 不可达条件，未再运行 Unity。

测试入口包含真实 tile compute 回读、bilateral upsample GPU readback、SSR miss coverage 断言及 async 能力组合断言；它们不等于独立 Player、逐资源 RenderDoc 抓帧、HDRP 同场景画质对照或 GPU ms 性能签收。`8fb65d4` 后没有重跑 PlayMode，async 队列也未在支持设备上实测。

历史 EditMode XML 与 PlayMode XML 在后续盘点时曾缺失，当前保留的计数以运行记录为证据；后续应归档 XML、配置和运行基线。D3D11 会忽略硬件 DRS，非等比缩放实测仅限 D3D12；XR、透明 RT 和半分辨率坐标仍需按表内范围补验。

原表将文档提示、缓存优化和未复现假设统一升为 P0 并不合适。现在保留其追踪编号，但以实际触发条件、证据与验收缺口重新排序。

[实施记录]: ./docs.md
[Feature]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/ScreenSpaceLightingRendererFeature.cs
[SSR pass]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/Passes/SsrPass.cs
[SsrBindPass]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/Passes/SsrBindPass.cs
[SSGI pass]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/Passes/SsgiPass.cs
[透明 SSR]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/Passes/TransparentSsrPass.cs
[透明 prepass]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/Passes/TransparentDepthNormalRenderPass.cs
[颜色 pass]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/Passes/ColorPyramidPass.cs
[History]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/ScreenSpaceLightingHistory.cs
[HistoryStore]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceCommon/CameraHistoryStore.cs
[Capability]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceCommon/ScreenSpaceCapability.cs
[RenderUtils]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/ScreenSpaceLightingRenderUtils.cs
[共享深度系统]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceCommon/ScreenSpaceDepthPyramidSystem.cs
[深度资源]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceCommon/ScreenSpaceDepthPyramid.cs
[SSR compute]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/ScreenSpaceLighting/ScreenSpaceReflections.compute
[SSGI compute]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/ScreenSpaceLighting/ScreenSpaceGlobalIllumination.compute
[Common]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/ScreenSpaceLighting/ScreenSpaceLightingCommon.hlsl
[RayMarching]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/ScreenSpaceLighting/RayMarching.hlsl
[TemporalFilter]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/Denoising/TemporalFilter.compute
[DiffuseDenoiser]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/Denoising/DiffuseDenoiser.compute
[BilateralFilter]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/Denoising/BilateralFilter.hlsl
[ReflectionDenoiser]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/Denoising/ReflectionDenoiser.compute
[Upsample]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/Utils/ScreenSpaceCommon/BilateralUpsample.compute
[Coat shader]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Shaders/LitDepthNormalsPass.hlsl
[DepthNormals pass]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/Passes/DepthNormalOnlyPass.cs
[SG Lit]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Editor/ShaderGraph/Targets/UniversalLitSubTarget.cs
[材质混合]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/ShaderLibrary/ScreenSpaceLighting/ScreenSpaceLightingBlend.hlsl
[SSR Volume]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/ScreenSpaceReflection.cs
[透明队列]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/UniversalTransparentQueue.cs
[相机 cut]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/UniversalAdditionalCameraData.cs
[XR helper]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/ScreenSpaceLightingXr.cs
[XRSystem]: ../../../Library/PackageCache/com.unity.render-pipelines.core@14.0.12/Runtime/XR/XRSystem.cs
[资源]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/ScreenSpaceLightingResources.cs
[设置]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Runtime/RendererFeatures/ScreenSpaceLighting/ScreenSpaceLightingSettings.cs
[透明测试]: ../../../Packages/com.unity.render-pipelines.universal@14.0.12/Tests/Editor/RendererFeatures/ScreenSpaceLighting/ScreenSpaceLightingTransparentSsrTests.cs
[PlayMode]: ../../../Assets/Tests/ScreenSpaceLighting/Tests/PlayMode/ScreenSpaceLightingPlayModeTests.cs
