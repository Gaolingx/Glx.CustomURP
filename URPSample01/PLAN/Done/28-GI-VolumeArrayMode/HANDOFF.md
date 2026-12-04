# GI 探针：DDGIOnly 模式、Texture2DArray 图集、体积组件与四元数旋转

**状态：** 实现完成并通过 Editor 级门禁；**这不是签收**（无 Player/设备 A/B、无 GPU ms）。
**范围：** 对照 `E:/GitHub/RTXGI-DDGI-URP` 的四项对齐——feature 级 DDGIOnly 开关、探针图集改 `Texture2DArray`、BoxCollider 驱动的探针体积组件、四元数体积旋转并把每轴上限提到 25。
**基线：** `27-GI-P2Quality`（`c2d776f`）与随后的 `dbf36f5`/`347f602` 之后的 HEAD。
**所有者决定（本轮口径）：** DDGIOnly 跳过整条 SSGI 链；DDGIOnly 不要求场景挂 SSGI Volume；feature 上手填的 `probeGridOrigin/Spacing/Counts` 移除，网格完全由组件驱动；体积组件填每轴探针数、spacing 由 BoxCollider 尺寸推导。

## 一、改动

### 1. DDGIOnly（feature 设置 `giTracingMode`）

- `ScreenSpaceLightingSettings`：新增 `GiTracingMode { ScreenSpaceFirst, DDGIOnly }`，与 `ssrTracingMode` 同级；Inspector 归入 Probes 分组。
- `ScreenSpaceLightingSsgiPass.SetDdgiOnly(bool)`：DDGIOnly 时 `Execute` 在复位输出标志后直接返回，trace/reproject/temporal/denoise/upsample 全部不派发。
- `ScreenSpaceLightingRendererFeature`：
  - DDGIOnly 下不再要求 SSGI Volume（`RayTracingProbeFallback.Eligible` 只在 ScreenSpaceFirst 下检查 `ssgi.enabled`）；
  - `AddRenderPasses` 增加 `probeOnly` 分支，使“只有探针回退、没有任何 Volume override”的场景仍会入队；
  - 把模式传给 SSGI pass。
- 合成归属不变：DDGIOnly 时 SSGI 不产出，`ScreenSpaceLightingSetupPass` 走 `bindProbe` 分支，材质侧 `lerp(bakedGI, E/π, c·volumeWeight)` 独占漫反射，不会重复叠加。

### 2. 图集改 Texture2DArray（对齐 RTXGI）

- 辐照度/距离图集改为 `Texture2DArray`：每切片一个 Y 平面，切片内 X-major；探针线性索引改为 `x + countX·(z + countZ·y)`（`GlxProbeQuery.hlsl`、`GlxProbeUpdate.compute`）。
- 生产者按 `countX·tile × countZ·tile × countY` 分配；`residentBytes` 同步更新。
- 卷积 kernel 的 dispatch 仍是 `(1, 1, budget)`（一批一个 probe 一组线程），只把 tile 基址换成 `uint3(texelX, texelY, slice)`；gutter 拷贝、读回 kernel 同步改为数组写法。
- 占位绑定从 `Texture2D.blackTexture` 换成 1×1×1 数组（`RayTracingProbePlaceholders`），SSR raygen 与材质侧的未绑定声明不再会丢 dispatch。
- 图集调试视图新增 `debugProbeSlice`（Y 平面选择），调试 shader 的探针 pass 改为 `TEXTURE2D_ARRAY` + point 采样。
- `SaveAtlas` 改为按切片顺序拼接输出（验证用，字节布局与旧证据不可直接比较）。

### 3. 探针体积组件（`RayTracingProbeVolume`）

- 新增 `RequireComponent(BoxCollider)` 组件：填每轴探针数（2..25），`spacing = 盒子尺寸 / (count - 1)`，origin/旋转取自 transform，探针正好铺满盒子。
- 静态注册表 + 按场景过滤；同场景多个体积只取第一个并告警一次。
- `RayTracingProbeFallback` 每帧从组件推导 config，`Matches` 比较 origin/spacing/rotation/counts，体积移动、缩放、旋转或改探针数都会冷重启图集；没有体积时释放生产者并撤销 GI 订阅。
- feature 上的 `probeGridOrigin/Spacing/Counts` 与对应 Inspector 字段已删除。

### 4. 四元数旋转与每轴上限 25

- `RayTracingProbeConfig`：`spacing` 改为 `Vector3`，新增 `Quaternion rotation`；体积绕自身中心旋转，relocation offset 仍是世界空间。
- 查询端先逆旋转到体积空间再算 cell/三线性与体积淡出；探针世界位置由体积空间坐标旋转得到；距离矩与辐照度仍按世界方向索引（与射线方向一致）。
- 每轴上限 16 → 25（下限 2，避免零厚度退化轴）；relocation 限幅、moment cap、“cell 内正面命中”改用最小轴间距。
- CPU 参考同步：`ProbeMathReference.Index/Query` 改为 Y-up 并接受 counts，`VolumeWeight` 改为 `(center, extents, spacing, rotation)`；新增旋转体积权重与 Y-up 索引两个用例。

## 二、门禁

| 门禁 | 命令 | 结果 |
|---|---|---|
| C# 运行时 | `dotnet build Unity.RenderPipelines.Universal.Runtime.csproj` | 0 error |
| C# 编辑器 | `dotnet build Unity.RenderPipelines.Universal.Editor.csproj` | 0 error |
| C# 测试程序集 | `dotnet build Unity.RayTracing.Tests.Editor.csproj` | 0 error |
| RT EditMode 程序集 | `Unity.exe -batchmode -projectPath . -runTests -testPlatform EditMode -assemblyNames Unity.RayTracing.Tests.Editor`（D3D11） | 30/30 passed（探针数学 17/17，含新增 2 例）；日志 0 `Shader error`、0 `error CS` |
| 既有回归 T14 EditMode | `Invoke-T14EditModeTests.ps1` | 188/188 passed；日志 0 `Shader error`、0 `error CS` |
| 既有回归 T14 PlayMode | `Invoke-T14PlayModeTests.ps1` | 6/6 passed；日志 0 `Shader error`、0 `error CS` |
| 既有回归 T12 图形矩阵 | `Invoke-T14GraphicsRegression.ps1`（D3D12） | `completed=true passed=true`；Forward 34/34、ForwardPlus 34/34、Deferred 35/35 |
| Player / 设备 A/B、GPU ms | — | **未取** |

证据：[RT 程序集 XML](validation/G1/Win64-Editor/Tests-Assembly.xml)、[设置恢复](validation/G1/Win64-Editor/SettingsRestoration.json)、[T14 回归](validation/T14/)。原始 Unity 日志留本地，不入库。

## 三、既有回归（T14）

- T14 EditMode 188/188、T14 PlayMode 6/6、T12 图形矩阵 Forward 34/34 + ForwardPlus 34/34 + Deferred 35/35（合计 103/103，`issues=[]`），三项的 `ProjectSettings` 均逐字节恢复。
- 探针回退默认关闭，T12 用例不打开它，因此本轮回归**只**证明既有屏幕空间路径未被破坏，不证明 DDGIOnly / 旋转体积 / 数组采样的画面正确性。
- 详见 [validation/T14/README.md](validation/T14/README.md)。

## 四、破坏性变更

1. **必须挂 `RayTracingProbeVolume` + BoxCollider**，否则探针回退不工作（当前 Sponza 场景尚未添加）。
2. **归档夹具失效**：`PLAN/Done/20-Ray_tracing/validation` 下的 G3/G3c/I1/I2 引用已删除的 `probeGridOrigin/Spacing/Counts`；R3/R5/G5 绑定 2D 快照纹理并依赖旧探针索引，重跑前需改为组件 + 数组。
3. `Assets/Settings/URP-HighFidelity-Renderer.asset` 里序列化的 `probeGrid*` 字段本轮未被改动，但下次在编辑器保存该资产时会被 Unity 丢弃。
4. `SaveAtlas` 字节布局变为按切片拼接；旧证据的原始 half 字节不能直接逐位比较。
5. 探针数每轴下限由 1 变为 2。

## 五、已知影响与未覆盖

- **未做设备侧验证**：DDGIOnly 画面、旋转体积的漏光/偏移、数组采样的接缝都没有 D3D12 实测；GPU ms 未量。
- 非均匀缩放 + 旋转的 BoxCollider 会产生切变，当前按 `lossyScale` 近似（忽略切变）。
- 多体积只取第一个；体积组件没有 gizmo，摆放仍需靠图集调试视图确认。
- 既有 P0/P1/P2 质量轮的 Player A/B 仍未取（见 `24`/`25`/`27` 的 HANDOFF），本轮不改变该状态。
- 探针索引改为 Y-up 后，P0/P1/P2 轮记录的图集字节与索引都不能与新抓帧逐位比较。
