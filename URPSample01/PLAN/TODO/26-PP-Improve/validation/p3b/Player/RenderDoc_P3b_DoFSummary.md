# P3b DoF color pyramid: RenderDoc summary (D3D11, 1280x720)

Capture: `PP_DoF_HDRP_frame16766.rdc` (RenderDoc 1.7.0, NVIDIA RTX 5060 Ti,
Direct3D11). Player built from `PostProcessingBloomPlayerSetup.BuildDofPlayer`
with `-pp-dof-out` pointing at this folder.

## Color pyramid allocation

`list_resources(name="ColorPyramid")`
(`PP_DoF_HDRP_frame16766.rdc`):

| | P3 (frame18385) | P3b (frame16766) |
|---|---|---|
| name | `_HDRPDoFColorPyramid_1280x720_Mips_...` | `_HDRPDoFColorPyramid` |
| size | 1280x720 | 640x360 |
| format | R11G11B10 | R11G11B10 |
| mips | 11 | 2 |
| bytes | 4,915,052 | 1,152,000 |

Delta: -3,763,052 B (-76.6%).

The mip dispatch now binds UAV mips 0 and 1 of the half-res texture
(`RenderTexture-UAV-152-color-640x360-MIP-0/1`) and runs as
`DepthOfFieldMip.KMainColorHalf` (`TWO_MIPS`), instead of
`DepthOfFieldMip.KMainColorCopy` writing five mips of a full-res chain.

## DoF pass

`get_pass_info(eventId=173)` for the `BokehDepthOfField` marker:

- 6 dispatches: CoC, color pyramid, CoC min/max, dilate, gather, combine.
- 1 blit draw.

Same dispatch census as P3; only the pyramid workload (dispatch footprint
and write count) shrinks.

## Pixel equivalence

The three P3b screenshots are byte-identical to the P3 screenshots:

```
c19adfd786f759b762b59a1a3aa07fef  PP_DoF_HDRP.png
79fb4c410711ab6e1255d300034db534  PP_DoF_Off.png
0017797204a75830b8b7c3d27f384327  PP_DoF_URP.png
```

`Report.json` deltas are unchanged: DoF off vs HDRP mean 0.00514, URP Bokeh
vs HDRP 0.00846; non-finite pixels 0. 120-frame HDRP leak smoke:
RT 19 -> 19, managed +184 B.

## Why this is equivalent

`FORCE_POINT_SAMPLING` sampled mip1 of HDRP's full-res chain, i.e. the 2x2
box average at half resolution. The P3b pyramid stores exactly that average
at mip0 (half-res base) and samples it with lod 0; the gather UV/clamp math
is unchanged. The second mip is the 4x4 average (quarter res) and is not
read by the point-sampling path.

## Acceptance scope

Still intentional divergences, not P3b gates: no CoC history/TAA
reprojection, no blade aperture, no blue noise. P4 may turn the effects on
by default with these semantics; the old URP DoF path stays until P5
acceptance.
