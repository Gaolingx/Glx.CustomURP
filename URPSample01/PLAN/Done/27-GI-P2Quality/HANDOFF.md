# GI 探针 P2：射线随机化、卷积共享缓存、查询 bias/体积淡出、探针图集调试视图

**状态：** 进行中（每点一个提交）。**这不是签收。**
**范围：** 对照 `E:/workspace/GitHub/RTXGI-DDGI-URP` 的四项借鉴，不含多 volume/滚动体积、收敛冻结与探针数上限调整。
**基线：** `25-GI-P1Quality`（`c69b394`）之后的 HEAD。

## 门禁（每点重跑）

| 门禁 | 命令 | 结果 |
|---|---|---|
| C# 运行时 | `dotnet build Unity.RenderPipelines.Universal.Runtime.csproj` | 0 error |
| C# 编辑器 | `dotnet build Unity.RenderPipelines.Universal.Editor.csproj` | 0 error |
| EditMode + HLSL 导入 | `Unity.exe -batchmode -nographics -projectPath . -runTests -testPlatform EditMode -assemblyNames Unity.RayTracing.Tests.Editor` | 34 passed / 1 failed（`RayTracingT2Tests.ManualSceneKnownVectors`，既有失败）；`Shader error` = 0 |

证据：[G1](validation/G1/Win64-Editor/Tests-Assembly.xml)（SHA-1 `af356cf7…`）、[G2](validation/G2/Win64-Editor/Tests-Assembly.xml)（SHA-1 `dcdbfc1c…`）、[G3](validation/G3/Win64-Editor/Tests-Assembly.xml)（SHA-1 `30944ef1…`）、[G4](validation/G4/Win64-Editor/Tests-Assembly.xml)（SHA-1 `80428e10…`）、[G5](validation/G5/Win64-Editor/Tests-Assembly.xml)（SHA-1 `7d544fa4…`，bias 符号修正）、[G6](validation/G6/Win64-Editor/Tests-Assembly.xml)（SHA-1 `771f9bee…`，batch 上限开放）。原始 Unity 日志留本地，不入库。

## 一、射线随机化（已提交）

`GlxProbeUpdate.compute` 原来只把 Fibonacci 方向集**绕 Y 轴**按黄金角旋转（`GlxRotateY`），极向（上下）texel 每次访问看到的都是同一组近极方向，收敛到有偏均值。现在改为**随机轴 + 随机角**（Rodrigues），由 `_GlxProbeFrame` 做种子、`_GlxProbeRotate` 做开关：

- 方向随机化与冻结语义解耦：`_GlxProbeFrame` 只做种子，`freezeDirections` 通过新的 `_GlxProbeRotate=0` 关闭旋转（G2/G5 验证播放器依赖"冻结即每批同方向"，语义不变）。
- 每个批次一个旋转，批次内所有 probe 共用；固定 32 条维护射线仍然不旋转。
- 删除 `GlxRotateY`（死代码）。

## 二、卷积共享缓存（已提交）

`ProbeIrradiance` / `ProbeDistance` 原来让**每个内区 texel 各自**重读整条射线集：辐照度 36 texel × 96 射线、距离图 196 texel × 96 射线，全部是全局内存读。现在每组（一个 probe）先按 chunk 把射线载荷与方向暂存进 groupshared，再让所有 texel 复用：

- 辐照度 chunk = 128（8×8=64 线程，每线程 2 条），距离图 chunk = 256（16×16=256 线程）。
- 累积顺序仍是射线升序，**数值逐位不变**；过滤条件（flags / 非有限 / 负值 / `w<=0`）原样保留。
- 屏障全部放在组一致的位置：chunk 装载后一次、覆盖前一次。不活跃或非内区线程照样参与装载与屏障。
- groupshared 容量与 `raysPerProbe` 上限（1024）解耦，chunk 化后占用约 4 KB / 8 KB。

**未取：** GPU ms。共享缓存只减少全局读，收益需在实机帧时间上量，本轮没有量。

## 三、查询 bias 与体积淡出（已提交）

`GlxProbeQuery` 原来直接用着色点查网格，接收点滑过 cell 边界时三线性权重会跳；网格之外则继续用最后几个在界内的角点外推，跨边界时整块突变。现在按 RTXGI 补两项：

- **bias**：`(normal * probeNormalBias + viewDirection * probeViewBias) * spacing`，默认 0.2 / 0.8（RTXGI 默认值）。按 spacing 缩放而不是世界单位，间距改小时不会跨 3 个 cell。可见性测试用偏移后的点，wrap 项仍用未偏移点（RTXGI 同样两者都保留）。
  - **符号修正（后续提交）**：`viewDirection` 必须是**着色点→相机**。参考实现链为 `SampleDDGIIrradiance(P, N, -viewDirectionWS)` → `ComputeBias(direction, -Wo)` → `normal*nb + viewDirection*vb`，抵消两次负号后 `viewDirection = viewDirectionWS`（URP 里是着色点→相机），两项都把查询点推向自由空间。初版四个调用点全传反了，等于把查询点推进表面内部（spacing 2.25 时 1.8 单位），选到墙体背后的探针 → 画面偏暗 + 漏光。
- **体积淡出**：`GlxProbeVolumeWeight` 与 `DDGIGetVolumeBlendWeight` 同式：网格内为 1，越界后每个轴各自在一个 spacing 内线性降到 0；<= 0 直接返回 false。
- 权重由调用方自己折进混合系数，而不是乘在辐照度上（乘在辐照度上会在边界把接收点压黑）：
  - 材质侧 `lerp(bakedGI, E/pi, c * volumeWeight)`；
  - SSGI miss 层 `coverage = ddgiCoverage * volumeWeight`，且 `coverage <= 0` 时**不**占位，让反射探针/天空尾部接手（否则边界外会用外推值饿死尾部）；
  - SSR A2 `lerp(sky, probeRadiance, coverage * volumeWeight)`；
  - 生产者命中侧 feedback 与 `GlxHitLowFrequencyIrradiance` 乘 `volumeWeight`。
- 两个 bias 是 Feature 设置（`probeNormalBias` / `probeViewBias`），绑为全局量，**不进 `RayTracingProbeConfig`**，改它们不会冷重启图集；`BindDummyPublishedGlobals` 也写 0。
- 签名变为 `GlxProbeQuery(position, normal, viewDirection, out irradiance, out volumeWeight)`，5 处调用点全部更新（材质 3 处、SSGI compute、SSR A2、生产者命中 2 处）。
- 新增 CPU 参考 `ProbeMathReference.VolumeWeight` + 用例 `VolumeWeightFadesOneSpacingOutsideTheGrid`。

**未取：** 玩家侧 A/B（边界淡出是否消除了接缝、bias 是否引入漏光）。

## 四、探针图集调试视图（已提交）
原先只能通过 `SaveAtlas` 落盘或 `ReadProbe` 同步回读来看图集，没有屏幕视图。新增两个 debug 模式：

- `ProbeIrradianceAtlas = 17`（rgb）、`ProbeDistanceAtlas = 18`（rg = 距离一阶/二阶矩）。
- 新 shader pass `SSLProbeAtlasView`（materialPass 2）用 **point** 采样，避免在每个 probe tile 的 1 texel 边距之间插值；输出模式新增 4 = `rg`。它复用 HLSLINCLUDE 里已有的 `TEXTURE2D_X(_SslDebugTexture)` 声明（探针生产者只在非 XR 相机上跑，这里就是普通 2D）。
- 生产者暴露 `publishedIrradiance` / `publishedDistance`（读 `m_Publish` 那一侧，不是批次的写目标）；回退层按 `ready`（已分配且至少发布过一代）决定是否给出，调试视图看的是材质真正采样的那一代。
- 探针回退未运行或尚未发布时 `TryGetDebugSource` 返回 false，调试 pass 不画任何东西，相机颜色保持正常画面。

**未取：** 屏幕截图证据。本轮只验证了 shader 导入与 C# 编译，没有在编辑器里实际打开过这两个视图。

## 五、batch 上限开放（已提交）

`probeBatchSize` 的 `[Range(1, 1024)]` 改成 `[Min(1)]`，Inspector 里可以直接键入数字。原因：生产者自己的上限是探针总数（`RayTracingProbeUpdate.cs` 里 `Mathf.Clamp(budget, 1, count)`），而 `16 × 8 × 16 = 2048` 的网格用 1024 永远是"半个体积先更新"，屏幕上就是一个滚动的 slab。等于探针总数时每帧全量更新，滚动波消失（`m_Rotation` 在 `budget == count` 时自动回到原值）。

**未取：** `budget = count` 时的帧时间。`2048 × 512` 是每帧 1,048,576 条射线、射线/结果缓冲约 72 MiB；建议配 `probeRaysPerProbe = 128`（`2048 × 128` = 262k 射线/帧，滞回 0.75 的 4 帧窗口内每探针仍累积约 512 条有效射线），但这组数字没有实测。

## 已知影响

- 射线方向集改变后，P0/P1 轮记录的距离图/辐照图**绝对字节值不能与旧证据逐位比较**；固定点（常量场）与 G1 CPU 数学不变。
- 玩家侧 A/B（天空能量、薄墙遮挡、灯光阶跃）与 GPU ms 仍未取。
