# P4 platform regression: D3D11 player + RenderDoc

Player: `PostProcessingPlatformPlayer.exe`, 1280x720, Direct3D11, built from
`PostProcessingBloomPlayerSetup.BuildPlatformPlayer` (scene copied from the
DoF player, `PostProcessingVerificationMode.Platform`). RenderDoc 1.7.0,
NVIDIA RTX 5060 Ti.

## Report.json

`passed=true`, `completed=true`, no issues.

| Case | Capture | Delta vs default | Notes |
|---|---|---|---|
| Default | `PP_P4_Default_frame16427.rdc` | - | `useHDRPEffects` default True; HDRP Bloom + HDRP DoF |
| MSAA (4x) | `PP_P4_MSAA_frame16445.rdc` | 0.00700 | HDRP Bloom; DoF falls back to URP Bokeh |
| Orthographic | `PP_P4_Ortho_frame16463.rdc` | 0.18158 | HDRP Bloom; DoF falls back to URP Bokeh |
| Camera stack | `PP_P4_Stack_frame16481.rdc` | - | overlay sample 1.000 vs baseline 0.265 |
| UI overlay | `PP_P4_UI_frame16499.rdc` | - | UI pixel (230, 28, 28) |
| URP rollback | `PP_P4_URP_frame16517.rdc` | 0.02099 | `useHDRPEffects=false` still renders the URP path |

All six screenshots have `nonFinitePixels=0`. 120-frame leak smoke:
render textures 32 -> 32, managed +296 B.

## RenderDoc dispatch census

| Capture | Bloom marker | BokehDepthOfField marker |
|---|---|---|
| Default | 12 dispatches, 0 draws | 6 dispatches + 1 blit |
| MSAA | 12 dispatches, 0 draws | 0 dispatches + 5 draws (URP) |
| Ortho | 12 dispatches, 0 draws | 0 dispatches + 5 draws (URP) |
| URP rollback | 0 dispatches + 16 draws | 0 dispatches + 5 draws |

The stack capture contains `UniversalRenderPipeline.RenderSingleCameraInternal:
P4 Overlay Camera` with a child `DrawOpaqueObjects` marker; the UI capture
contains `UGUI.Rendering.RenderOverlays` and `Canvas.RenderOverlays`.

## Platform gate

`UniversalRenderer.Setup` skips the whole post stack (final blit only) and
logs one warning when `useHDRPEffects` is enabled but the device lacks
compute shaders or shader level 45. There is no GLES3/no-compute device on
this machine, so the code path is covered by inspection only; a real
GLES3 run remains PENDING.

## Still open

Android Vulkan/GLES3 device, XR device, HDR display, art sign-off, GPU pass
counters and G1 frame-time regression.
