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

## P3 local checkpoint (2026-11-29)

Status: D3D11 player checkpoint for the HDRP physically based DoF chain.
Still open: D3D12/Vulkan, CoC history/TAA reprojection, blue noise, blade
aperture, MSAA/orthographic HDRP path and art sign-off.

Taken:

- `compile/p3-import-gate.log`: Unity 2022.3.62f1 batchmode import, exit 0,
  0 shader errors, 0 C# errors.
- `runtime/p3-EditMode-2026-11-29.xml`: full EditMode suite, 613 total,
  612 passed, 1 failed; the failure is the same pre-existing stale SSR
  source-text assertion.
- `p3/Player/`: one D3D11 development player (`PostProcessingDofPlayer.exe`)
  built from `PostProcessingBloomPlayerSetup.BuildDofPlayer`, three captures:
  - `PP_DoF_Off_frame18349.rdc` (DepthOfField mode Off).
  - `PP_DoF_URP_frame18367.rdc` (URP Bokeh).
  - `PP_DoF_HDRP_frame18385.rdc` (HDRP physically based DoF).
- `RenderDoc_P3_DoFSummary.md`: the `BokehDepthOfField` marker contains
  6 dispatches + 1 blit for HDRP (CoC, color pyramid, CoC min/max tiles,
  dilation, gather, combine) and 0 dispatches + 5 draws for URP. The camera
  depth attachment is a `CS_Resource` at the CoC dispatch; the CoC constant
  buffer decodes to `(10.667, 5.333, 447.73, 7.021)`.
- `Report.json`: DoF off vs HDRP mean luminance delta 0.00514; URP Bokeh vs
  HDRP 0.00846; non-finite pixels 0; 120-frame HDRP leak smoke RT 19 -> 19,
  managed delta +704 B.

Known cost (addressed by P3b): the P3 build used an RTHandle full mip
chain for `_HDRPDoFColorPyramid` (11 mips at 1280x720, about 4.9 MB)
although `FORCE_POINT_SAMPLING` only sampled the half-res level.

Out of scope for this round (intentional divergences, not gates): CoC
history/TAA reprojection, blade aperture, blue noise. P4 turns the effects
on by default without requiring them; P5 does not delete the old URP DoF
path until after acceptance.

## P3b local checkpoint (2026-11-29)

Status: memory wrap-up for the HDRP PB DoF color pyramid. No rendering
semantics change; all three P3b screenshots are byte-identical (same md5)
to their P3 counterparts, so the P3 visual metrics carry over.

Taken:

- `compile/p3b-import-gate.txt`: Unity 2022.3.62f1 batchmode import,
  exit 0, 0 shader errors, 0 C# errors.
- `runtime/p3b-EditMode-2026-11-29.xml`: full EditMode suite,
  614 total, 614 passed, 0 failed (the stale SSR source-text assertion
  from the P3 checkpoint was fixed by `c3c09f3`).
- `p3b/Player/`: rebuilt D3D11 development player
  (`PostProcessingDofPlayer.exe`), three captures.
  - RenderDoc resource table: `_HDRPDoFColorPyramid` is 640x360,
    R11G11B10, **2 mips, 1,152,000 B** (was 1280x720 / 11 mips /
    4,915,052 B), and the mip shader is `DepthOfFieldMip.KMainColorHalf`.
  - The `BokehDepthOfField` marker still has 6 dispatches + 1 blit.
  - `PP_DoF_Off.png`, `PP_DoF_URP.png`, `PP_DoF_HDRP.png` match the P3
    images byte for byte; `Report.json` keeps the same deltas (off vs
    HDRP 0.00514, URP vs HDRP 0.00846).
  - 120-frame HDRP leak smoke: RT 19 -> 19, managed delta +184 B.
- `p3b/Player/PostProcessingDofBuildSummary.json`: build succeeded,
  0 errors.

The half-res base stores the 2x2 average HDRP keeps at mip1 of its
full-res chain; `FORCE_POINT_SAMPLING` reads it at lod 0. The second mip
is the quarter-res average retained as the only further level.

## P4 local checkpoint (2026-11-29)

Status: platform/integration checkpoint. `useHDRPEffects` is on by default;
GL/GLES or no-compute skips the whole post stack (final blit + one warning);
MSAA, orthographic, camera stacking, UI overlay and the URP rollback pass
in a D3D11 player. G1 frame timing was added as a follow-up (see below).
Still open: Android Vulkan/GLES3 and XR devices, HDR display, art sign-off,
GPU pass counters.

Taken:

- `compile/p4-d3d12-import-gate.txt` and `compile/p4-vulkan-import-gate.txt`:
  Unity 2022.3.62f1 batchmode import with `-force-d3d12` / `-force-vulkan`,
  exit 0, 0 shader errors, 0 C# errors.
- `runtime/p4-EditMode-2026-11-29.xml`: full EditMode suite, 615 total,
  615 passed, 0 failed (includes the new default-on test).
- `runtime/p4-PlayMode-2026-11-29.xml`: full PlayMode suite, 79 total,
  78 passed, 1 skipped (ignored), 0 failed.
- `p4/Player/`: D3D11 platform player from
  `PostProcessingBloomPlayerSetup.BuildPlatformPlayer`, six captures:
  - `PP_P4_Default_frame16427.rdc`: no switch touched; default is true,
    Bloom 12 dispatches and DoF 6 dispatches + 1 blit.
  - `PP_P4_MSAA_frame16445.rdc`: 4x MSAA; Bloom still 12 dispatches, DoF
    falls back to URP Bokeh (0 dispatches + 5 draws).
  - `PP_P4_Ortho_frame16463.rdc`: same Bloom/DoF split for an orthographic
    camera.
  - `PP_P4_Stack_frame16481.rdc`: `P4 Overlay Camera` pass with
    `DrawOpaqueObjects`; overlay sample 1.000 vs baseline 0.265.
  - `PP_P4_UI_frame16499.rdc`: `UGUI.Rendering.RenderOverlays` /
    `Canvas.RenderOverlays`; UI pixel (230, 28, 28).
  - `PP_P4_URP_frame16517.rdc`: `useHDRPEffects=false`; Bloom 0 dispatches
    + 16 draws, DoF 0 dispatches + 5 draws.
- `Report.json`: all cases passed, no non-finite pixels; deltas 0.00700
  (MSAA), 0.18158 (ortho), 0.02099 (URP rollback); 120-frame leak smoke
  RT 32 -> 32, managed +296 B.
- `RenderDoc_P4_PlatformSummary.md`: case table and dispatch census.

P4 does not change shader sources, so the variant budget is unchanged
(parent baseline 6144/1280). The GLES3/no-compute branch is code-inspected
only; no such device is available here.

## P4 G1 frame timing (2026-11-29)

Status: G1 PASS on D3D11. The control is the same player and scene with
`useHDRPEffects` switched off (parent-equivalent control, not a parent-revision
binary). The new `FrameTiming` mode (`-pp-mode FrameTiming`) disables VSync,
runs three alternating rounds of 30 settle + 600 measured frames per path and
takes the median of the three leg medians.

- HDRP default median **0.890 ms**, URP rollback median **0.478 ms**,
  delta **+0.412 ms** (gate: <= +0.5 ms).
- `p4/FrameTiming/Report.json` has `frameTimingPassed = true` and exit code 0;
  `P4_FrameTimingSummary.md` records the per-round table and caveats.
- Uncapped 1280x720 wall clock is CPU-submission bound, so this measures the
  added submission cost rather than a GPU-bound budget. GPU per-pass hardware
  counters, Android/GLES3, XR, HDR display and art sign-off remain PENDING.

## P5 deletion checkpoint (2026-11-29)

Status: the URP Bloom/Bokeh implementations and the `useHDRPEffects` switch
are deleted; the automatable gates pass. See `p5/P5_AcceptanceSummary.md` for
the full table and `p5/T12-deleted/HashComparison.json` for the T12 cross-run note.

Taken:

- `compile/p5-*-import-gate.txt`: D3D11 before/after, D3D12 and Vulkan after
  the deletion, all exit 0 with 0 `Shader error`.
- `runtime/p5-EditMode-2026-11-29.xml` / `p5-PlayMode-2026-11-29.xml`:
  pre-deletion 615/615 and 78 passed / 1 ignored.
- `runtime/p5-deleted-EditMode-2026-11-29.xml` /
  `p5-deleted-PlayMode-2026-11-29.xml`: 602/602 (13 removed cases) and 78
  passed / 1 ignored.
- `T12/T12Verification.json` and `T12-deleted/T12Verification.json`:
  34/34/35 passed in both runs; the Pillow pixel diff of all 85 images is 0
  changed pixels (PNGs stay local).
- `Player/`: post-deletion D3D11 platform player, `Report.json` passed,
  5 captures (no rollback case). Default/Stack/UI are byte-identical to
  `p4/Player`; MSAA/Ortho differ only because the URP Bokeh fallback is gone.
- `Player/*.rdc`: RenderDoc counters, Default Bloom 12 dispatches + DoF 6
  dispatches + blit, MSAA Bloom 12 dispatches + DoF 0 dispatches + blit.

Still open: Android/GLES3, XR, HDR display, art sign-off, parent-revision
1e-6/T0/V1 parity, GPU hardware counters and the G2 parent memory baseline.
