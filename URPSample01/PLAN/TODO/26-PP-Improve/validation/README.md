# 26-PP-Improve validation

## P0b local checkpoint (2026-11-29)

Status: editor-level checkpoint, **not** acceptance. The HDRP path is opt-in
(`UniversalRendererData.useHDRPEffects`, default off), so the default URP path
still needs a pixel A/B against the parent revision.

Taken:

- `compile/p0b-import-gate.txt`: Unity 2022.3.62f1 batchmode import, exit 0,
  0 shader errors, 0 C# errors (D3D11 editor only).
- `runtime/EditMode-2026-11-29.xml`: full EditMode suite, 613 total,
  612 passed, 1 failed.

The one failure is
`AccurateGbufferNormalsTests.ReflectionRoughnessDecodersHonorTheDeferredGbufferSmoothness`.
It asserts that `Runtime/RendererFeatures/ScreenSpaceLighting/Passes/SsrPass.cs`
contains `_SsrGbufferSmoothness`; that file is untouched by P0b and currently
has zero occurrences, so the failure predates this change and is unrelated to
the Bloom migration.

Not taken (open gates):

- Bloom on/off image A/B, and `useHDRPEffects=false` parity with the parent
  revision (target 1e-6).
- RenderDoc capture showing the prefilter, blur/downsample, and upsample
  dispatches plus the bound mip textures.
- 120-frame render with `useHDRPEffects=true` checking for RTHandle leaks.
- D3D12 and Vulkan format/binding checks; GLES3 no-compute fallback.
