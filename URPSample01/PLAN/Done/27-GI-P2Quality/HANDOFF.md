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

证据：[Tests-Assembly.xml](validation/G1/Win64-Editor/Tests-Assembly.xml)（SHA-1 `af356cf7…`）。原始 Unity 日志留本地，不入库。

## 一、射线随机化（已提交）

`GlxProbeUpdate.compute` 原来只把 Fibonacci 方向集**绕 Y 轴**按黄金角旋转（`GlxRotateY`），极向（上下）texel 每次访问看到的都是同一组近极方向，收敛到有偏均值。现在改为**随机轴 + 随机角**（Rodrigues），由 `_GlxProbeFrame` 做种子、`_GlxProbeRotate` 做开关：

- 方向随机化与冻结语义解耦：`_GlxProbeFrame` 只做种子，`freezeDirections` 通过新的 `_GlxProbeRotate=0` 关闭旋转（G2/G5 验证播放器依赖"冻结即每批同方向"，语义不变）。
- 每个批次一个旋转，批次内所有 probe 共用；固定 32 条维护射线仍然不旋转。
- 删除 `GlxRotateY`（死代码）。

## 二、卷积共享缓存（待做）

## 三、查询 bias 与体积淡出（待做）

## 四、探针图集调试视图（待做）

## 已知影响

- 射线方向集改变后，P0/P1 轮记录的距离图/辐照图**绝对字节值不能与旧证据逐位比较**；固定点（常量场）与 G1 CPU 数学不变。
- 玩家侧 A/B（天空能量、薄墙遮挡、灯光阶跃）与 GPU ms 仍未取。
