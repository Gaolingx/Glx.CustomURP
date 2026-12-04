# 28 轮既有回归证据（T14）

本轮只提交机器可复核的 XML/JSON；原始 Unity 日志与 T12 的 PNG 抓图按证据政策留本地，不入库。

| 门禁 | 命令 | 结果 | 证据 |
|---|---|---|---|
| T14 EditMode | `PLAN/Done/01-ScreenSpaceLighting/validation/T14/Invoke-T14EditModeTests.ps1` | `total=188 passed=188 failed=0 skipped=0`，日志 0 `Shader error`、0 `error CS` | [UnityEditModeTests.xml](UnityEditModeTests.xml)、[设置恢复](UnityEditModeTestsSettingsRestoration.json) |
| T14 PlayMode | `Invoke-T14PlayModeTests.ps1` | `total=6 passed=6 failed=0 skipped=0`，日志 0 `Shader error`、0 `error CS` | [UnityPlayModeTests.xml](UnityPlayModeTests.xml)、[设置恢复](UnityPlayModeTestsSettingsRestoration.json) |
| T12 图形矩阵 | `Invoke-T14GraphicsRegression.ps1 -OutputRoot <temp>` | `completed=true passed=true`；Forward 34/34、ForwardPlus 34/34、Deferred 35/35（合计 103/103），`issues=[]` | [T12Verification.json](Graphics/T12Verification.json)、[设置恢复](Graphics/SettingsRestoration.json) |

- T12 运行环境：`unityVersion 2022.3.62f1`、`NVIDIA GeForce RTX 5060 Ti`、`Direct3D12`。
- 三项回归的 `ProjectSettings` 均由 wrapper 逐字节恢复（`allSettingsRestored=true`），本轮未改动仓库里的 `ProjectSettings` 或场景/Settings 资产。
- 与历史基线对照：20 轮记录为 EditMode 184/184、PlayMode 6/6、T12 34/34/35；本轮 EditMode 为 188/188（用例集增长），PlayMode 与 T12 计数一致且全绿。

## 口径与边界

- 探针回退默认关闭，T12 用例不打开 `rayTracingProbeFallback`，因此本轮 T12 **不能**证明 DDGIOnly、旋转体积或 Texture2DArray 采样的画面正确性；它只证明既有屏幕空间路径未被本轮改动破坏。
- G 系列 Player 夹具（`PLAN/Done/20-Ray_tracing/validation`）本轮**未重跑**：它们引用已删除的 `probeGridOrigin/Spacing/Counts` 并绑定 2D 快照纹理，需先改造为体积组件 + 数组。
