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

## P1 local checkpoint (2026-11-29)

Status: D3D11 player checkpoint for the HDRP Uber math. Still open: HDR/UI
output, D3D12/Vulkan, XR, parent-revision pixel parity and art sign-off.

Taken:

- `compile/p1-import-gate.txt`: P1 batchmode import, exit 0, 0 shader
  errors, 0 C# errors.
- `runtime/p1-EditMode-2026-11-29.xml`: full EditMode suite, 613 total,
  612 passed, 1 failed; the failure is the same pre-existing stale SSR
  source-text assertion described above.
- `p1/Player/`: one D3D11 development player, three captures from the same
  scene:
  - `PP_Bloom_URP_frame161.rdc`: URP Uber path.
  - `PP_Bloom_HDRP_frame179.rdc`: HDRP Uber, procedural vignette.
  - `PP_Bloom_HDRP_Masked_frame197.rdc`: HDRP Uber, masked vignette.
- `RenderDoc_*_pass-stats.json`: HDRP passes report 12 Bloom dispatches /
  6 draws (unchanged from P0b); the URP pass reports 0 dispatches / 22 draws.
- `RenderDoc_P1_UberSummary.md`: HDRP Uber draw binds the 3x1 spectral LUT
  and the 64x64 vignette mask as `PS_Resource`; all three captures use the
  same pixel shader `ResourceId::8688`, so the migration adds uniforms and
  runtime branches rather than new `multi_compile` variants. The URP capture
  contains neither HDRP resource.
- `Report.json`: URP vs HDRP procedural halo mean delta 0.00959 over 38627
  changed halo pixels; masked vignette halo 0.276 vs procedural 0.499;
  center 0.912 vs 0.981. 120-frame HDRP leak smoke: 23 -> 23 render
  textures, managed delta 900 bytes.
- Images: `PP_Bloom_URP.png`, `PP_Bloom_HDRP.png`,
  `PP_Bloom_HDRP_Masked.png`.

The P1 harness extends `Assets/Tests/PostProcessing/`: the profile now adds
`ChromaticAberration` (intensity 0.5, 6 samples) and `Vignette`
(procedural + a generated 64x64 mask), and the verification script toggles
`useHDRPEffects` and the vignette mode at runtime.
