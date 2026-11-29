# P5 acceptance and deletion record (2026-11-29)

Scope: after the P0b/P1/P3/P3b/P4 D3D11 checkpoints and the G1 follow-up
(`3dfde63`), delete the replaced URP implementations and the
`useHDRPEffects` switch, then rerun the automatable gates. Owner decisions:
Bokeh users on MSAA/orthographic cameras skip DoF instead of keeping the URP
Bokeh fallback; parent-revision 1e-6/T0/V1 parity and device gates stay
PENDING and do not block the deletion.

## Deleted

- `Shaders/PostProcessing/Bloom.shader` and its URP gaussian pyramid path in
  `PostProcessPass.SetupURPBloom`, including `_USE_RGBM`, `_Bloom_RGBM`,
  `_SourceTexLowMip` and the bloom material.
- `Shaders/PostProcessing/BokehDepthOfField.shader` and the Bokeh kernel,
  constants, material and fallback branch; Gaussian DoF is unchanged.
- URP Uber branches: the 3-sample chromatic aberration, RGBM bloom decode and
  additive bloom composite; spectral CA, the HDRP bloom composite and the HDRP
  vignette are now unconditional (XR keeps the URP vignette path).
- `useHDRPEffects` from `UniversalRendererData`, `UniversalRenderer`,
  `PostProcessParams`, the renderer inspector and the tests. The GL/no-compute
  post-processing disable remains, now described as "post-processing requires
  a non-GL compute-capable device".
- Player harness URP A/B cases, the platform rollback case and the
  `FrameTiming` mode (the G1 same-player control no longer exists after the
  switch removal; the G1 evidence stays in `validation/p4/FrameTiming`).

## Behavior changes (known)

- Bokeh DoF on 4x MSAA or orthographic cameras is skipped (one blit-through);
  previously it fell back to the removed URP Bokeh.
- In gamma color space or when the post format falls back to RGBM, HDRP Bloom
  is skipped with one warning and HDRP DoF blits through; the rest of the post
  stack (LUT/tonemap/Uber) still runs. GL/no-compute devices still disable the
  whole post stack, as in P4.
- No rendering change on the default D3D11 path: Default/Stack/UI captures are
  byte-identical to P4.

## Gates

Pre-deletion HEAD (`3dfde63`):

- dotnet build of the URP runtime, editor, editor-test and game assemblies:
  0 errors.
- D3D11 import: exit 0, 0 `Shader error`.
- EditMode: 615/615. PlayMode: 78 passed / 1 ignored / 0 failed.
- T12: Forward 34/34, Forward+ 34/34, Deferred 35/35 passed.
- D3D12 and Vulkan import: exit 0, 0 `Shader error`.
- G1 frame timing: already committed in `3dfde63` (HDRP 0.890 ms vs URP
  0.478 ms, +0.412 ms, PASS).

Post-deletion:

- dotnet build: 0 errors. D3D11 import: exit 0, 0 `Shader error`.
- EditMode: 602/602 (the 13 removed Bloom/Bokeh/switch cases are gone, no
  failures). PlayMode: 78 passed / 1 ignored / 0 failed.
- T12: Forward 34/34, Forward+ 34/34, Deferred 35/35 passed. The Pillow RGBA
  pixel diff of all 85 post-deletion images against the pre-deletion images is
  0 changed pixels; `T12-deleted/HashComparison.json` records the byte hashes
  and notes why the raw-capture sha256 is not a stable cross-run gate.
- D3D12 and Vulkan import: exit 0, 0 `Shader error`.
- D3D11 platform player build: 0 errors. `Player/Report.json` passes: RT
  32 -> 32, managed leak delta within noise, `graphicsDriverBytes` 88,707,575,
  MSAA/ortho/stack/UI checks pass.
- RenderDoc (post-deletion captures in `Player/`):
  - Default: Bloom 12 dispatches + 0 draws; DoF 6 dispatches + 1 blit.
  - MSAA: Bloom 12 dispatches; DoF 0 dispatches + 1 blit (skip path).
- Final A/B against the P4 captures:
  - Default, Stack, UI: byte-identical.
  - MSAA: mean channel delta 1.99/2.03/2.05, max 52, 466,440/921,600 pixels.
  - Ortho: mean 4.60/4.05/3.00, max 87, 566,697/921,600 pixels.
  - The MSAA/ortho differences are the intended removal of the URP Bokeh DoF
    fallback, not a default-path regression.
- Variants: no shader keyword axis was added or changed; the Bloom/Bokeh
  shader blocks no longer compile. The C0 6144/1280 budget is unchanged; the
  stripped counts in this fixture's build log are fixture-specific and are not
  compared to the C0/T5 build.

## Still PENDING / not signed

- Android Vulkan/GLES3, XR and HDR display devices; GL/no-compute remains code
  inspection only.
- DisplayHDR/art sign-off for Bloom/DoF/Uber.
- Parent-revision 1e-6/T0/V1 parity and GPU hardware pass counters (the
  RenderDoc dispatch counts above are the available GPU-side evidence).
- G2 parent memory comparison: current RT counts and graphics-driver bytes are
  recorded, but no parent-revision baseline was rebuilt.
