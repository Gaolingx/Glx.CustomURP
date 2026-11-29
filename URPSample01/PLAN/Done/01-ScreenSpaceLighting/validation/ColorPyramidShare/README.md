# SSL color pyramid: one chain shared with the history slot (2026-11-29)

## Change

The frame used to build the Gaussian chain twice: `SSL Current Color Pyramid` (pre-transparent,
refraction only) and `SSL Color History Capture` (post-transparent, next frame's SSR/SSGI color).
This round keeps exactly one chain and makes it history, matching HDRP's double-buffered
`ColorBufferMipChain`:

- `SSL Current Color Pyramid` (AfterRenderingSkybox) writes the chain into the history **write
  slot**.
- Refraction samples that fresh chain in the same frame.
- SSR/SSGI/Transparent SSR sample the **read slot** (the chain written last frame).
- `SSL Color History Capture` (AfterRenderingTransparents+1) only copies depth/normals and swaps
  the ping-pong: 27 -> 2 GPU dispatches, and `ConfigureInput` now asks for Depth only.
- `ScreenSpaceLightingHistory.currentColorPyramid` and its allocation are deleted; the write target
  is `writeColorPyramid => GetHistoryColorPyramid(writeSlot)`.

Deliberate semantic change (HDRP parity): the chain is opaque+sky, so reflections and SSGI no
longer see transparent surfaces. Recorded in `../../validation/T14/T14KnownDifferences.md`.

## Gates

| Gate | Result |
| --- | --- |
| `dotnet build` Runtime / Editor / Editor.Tests / Runtime.Tests / ScreenSpaceLighting.Tests.PlayMode | 0 errors |
| T14 EditMode suite (188 cases) | 188 passed / 0 failed, see `UnityEditModeTests.xml` |
| Shader import / compile errors in the run log | 0 |

The EditMode run also fixed a pre-existing red source-scan assert in
`AccurateGbufferNormalsTests` (it required the literal `_SsrGbufferSmoothness` in `SsrPass.cs`,
which uploads the flag through `ScreenSpaceLightingShaderIDs.SsrGbufferSmoothnessFlag`).

## GPU cost (owner Nsight capture, 2026-11-29, D3D11 player)

| Marker | Before | After |
| --- | --- | --- |
| SSL Current Color Pyramid | 0.23 ms | 0.21 ms |
| SSL Color History Capture | 0.35 ms (25 draws + depth/normal) | 0.06 ms (depth/normal only) |
| Total | ~0.58 ms | ~0.27 ms |

The after numbers come from the owner's `nvgpudtrace` capture; no dedicated Player A/B capture is
committed with this change.

## Not covered

- Player pixel A/B of the "reflections exclude transparents" difference.
- Vulkan / GLES / XR device runs.
