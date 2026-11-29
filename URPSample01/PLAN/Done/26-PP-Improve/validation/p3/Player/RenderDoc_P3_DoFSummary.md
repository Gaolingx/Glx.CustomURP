# P3 DoF RenderDoc summary (D3D11 player, 2026-11-29)

Captures were produced by `PostProcessingDofPlayer.exe` (built from
`PostProcessingBloomPlayerSetup.BuildDofPlayer`) launched through
`renderdoccmd capture -w --opt-hook-children`, 1280x720, D3D11.

## Captures

| Case | Capture | Frame |
|---|---|---|
| DoF off | `PP_DoF_Off_frame18349.rdc` | 18349 |
| URP Bokeh | `PP_DoF_URP_frame18367.rdc` | 18367 |
| HDRP PB DoF | `PP_DoF_HDRP_frame18385.rdc` | 18385 |

Screenshots: `PP_DoF_Off.png`, `PP_DoF_URP.png`, `PP_DoF_HDRP.png`.
Metrics and leak smoke: `Report.json`.

## Pass census

The `BokehDepthOfField` marker is event 173 in all three captures.

- HDRP capture: **6 dispatches + 1 blit draw**.
  EIDs 188, 203, 217, 231, 251, 273 are the CoC, color pyramid,
  CoC min/max tiles, tile dilation, gather and combine dispatches;
  EID 290 is the final blit to the post-process destination.
- URP capture: **0 dispatches + 5 draws** (the original Bokeh shader passes).

Kernel shaders observed in the HDRP capture:

- `DoFCircleOfConfusion.KMainCoCPhysical`
- `DepthOfFieldMip.KMainColorCopy`
- `DoFCoCMinMax.KMainCoCMinMax`
- `DoFMinMaxDilate.KMain`
- `DoFGather.KMain`
- `DoFCombine.KMain`

## Resources

- `_HDRPDoFFullCoC_1280x720_R16_SFloat_Tex2D`
- `_HDRPDoFTilesPing/Pong_160x90_R16G16B16A16_SFloat_Tex2D`
- `_HDRPDoFColorPyramid_1280x720_Mips_B10G11R11_UFloatPack32_Tex2D`
  (RTHandle allocates the full mip chain; only mips 0 and 1 are sampled
  with `FORCE_POINT_SAMPLING`.)
- `_HDRPDoFScaled_640x360_B10G11R11_UFloatPack32_Tex2D`
- `_HDRPDoFOutput_1280x720_B10G11R11_UFloatPack32_Tex2D`
- The camera depth attachment (`_CameraDepthAttachment_1280x720_Depth`)
  is bound as `CS_Resource` at the CoC dispatch (EID 188). URP's copy
  depth texture (`_CameraDepthTexture_..._R32_SFloat`) is not read by
  this path.

## Parameters

Decoded from the CoC constant buffer at EID 188:

```
_Params = (10.66667, 5.33333, 447.7311, 7.02148)
        = (farMaxBlur, nearMaxBlur, cocScale, cocBias)
```

`_HDRPDoFFullCoC` min/max on this frame: `-5.332 / 7.020`, i.e. the near
and far caps are both reached. The CoC texture export looks vertically
flipped relative to the backbuffer because UAV/RTHandle textures live in
the flipped render-texture space; decode it in texture space, not screen
space.

## Image metrics (1280x720)

- DoF off vs HDRP: mean luminance delta **0.00514**.
- URP Bokeh vs HDRP: mean luminance delta **0.00846**.
- Non-finite pixels: 0 in all three screenshots.
- 120-frame HDRP leak smoke: render textures **19 -> 19**, managed delta
  **+704 B**.

## Known limitations of this checkpoint

- No CoC history or TAA reprojection (`ReprojectCoCHistory` is not ported).
- No blue noise: `USE_BLUE_NOISE` stays disabled and the RNG path is used.
- Circular physical aperture only; URP's blade count/curvature/rotation
  volume fields do not affect this path.
- MSAA and orthographic cameras fall back to the URP Bokeh shader.
- Alpha output (`ENABLE_ALPHA`) is disabled.
