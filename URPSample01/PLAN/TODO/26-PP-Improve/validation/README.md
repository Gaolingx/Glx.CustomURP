# 26-PP-Improve validation

## P0b local checkpoint (2026-11-29)

Status: D3D11 editor + player checkpoint. The HDRP path is opt-in
(`UniversalRendererData.useHDRPEffects`, default off); the URP path still
needs a parent-revision pixel comparison before the 1e-6 parity gate closes.

Taken:

- `compile/p0b-import-gate.txt`: Unity 2022.3.62f1 batchmode import, exit 0,
  0 shader errors, 0 C# errors (D3D11 editor only).
- `runtime/EditMode-2026-11-29.xml`: full EditMode suite, 613 total,
  612 passed, 1 failed.
- `p0b/Player/`: D3D11 development player built from
  `PostProcessingBloomPlayerSetup.BuildPlayer`.
  - `Report.json`: both RenderDoc captures succeeded. Screen-space metrics
    at 1280x720: URP center 0.98985 / halo 0.50123; HDRP center 0.98051 /
    halo 0.49857; image mean luminance delta 0.01070, halo mean delta
    0.00239, 4946 changed halo pixels out of 45248.
  - `PP_Bloom_HDRP.png` / `PP_Bloom_URP.png`: visual A/B.
  - `RenderDoc_HDRP_pass-stats.json` / `RenderDoc_URP_pass-stats.json`:
    HDRP pass reports 12 dispatches / 6 draws; URP pass reports 0 dispatches
    / 22 draws.
  - `RenderDoc_BloomDispatchSummary.md`: Bloom marker EID 147 has 12
    dispatches (prefilter 1 + blur 1 + downsample 5 + upsample 5) with five
    distinct compute shader resources; the URP marker has 16 blit draws and
    0 dispatches.
  - 120-frame HDRP smoke: render textures 23 -> 23, managed allocation
    delta 1284 bytes.
- `p0b/Player/PostProcessingBloomBuildSummary.json`: D3D11 build succeeded,
  0 errors.

The one EditMode failure is
`AccurateGbufferNormalsTests.ReflectionRoughnessDecodersHonorTheDeferredGbufferSmoothness`.
It asserts that `Runtime/RendererFeatures/ScreenSpaceLighting/Passes/SsrPass.cs`
contains `_SsrGbufferSmoothness`; that file is untouched by P0b and uploads
the flag through `ScreenSpaceLightingShaderIDs.SsrGbufferSmoothnessFlag`, so
the failure is a stale source-text assertion and predates this change.

Not taken (open gates):

- Parent-revision comparison with `useHDRPEffects=false` for the 1e-6 Uber-off
  parity gate.
- D3D12 and Vulkan format/binding checks; GLES3 no-compute fallback.
- Human art sign-off on the Bloom look.

Player build artifacts (`*.exe`, `*_Data`, DLLs) are local and ignored; the
`.rdc`, PNG, JSON and Markdown evidence are committed.
