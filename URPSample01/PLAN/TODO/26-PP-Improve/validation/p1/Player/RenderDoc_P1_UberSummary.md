# P1 Uber evidence (D3D11 player, RenderDoc 1.47)

The player toggles `UniversalRendererData.useHDRPEffects` at runtime and
switches the Vignette volume between procedural and masked. One executable
produced three captures from the same camera and scene:

- `PP_Bloom_URP_frame161.rdc`: URP Uber path (`useHDRPEffects=false`).
- `PP_Bloom_HDRP_frame179.rdc`: HDRP Uber path, procedural vignette.
- `PP_Bloom_HDRP_Masked_frame197.rdc`: HDRP Uber path, masked vignette.

## Pass and dispatch census

From `RenderDoc_*_pass-stats.json`:

| Capture | Draws | Dispatches | Bloom marker |
|---|---|---|---|
| URP | 22 | 0 | 16 blit draws |
| HDRP procedural | 6 | 12 | 12 Bloom compute dispatches |
| HDRP masked | 6 | 12 | 12 Bloom compute dispatches |

The Bloom dispatch count is unchanged from P0b: prefilter 1 + blur 1 +
downsample 5 + upsample 5.

## Uber draw

| Capture | Uber draw EID | Pixel shader resource |
|---|---|---|
| URP | 380 | `ResourceId::8688` |
| HDRP procedural | 388 | `ResourceId::8688` |
| HDRP masked | 388 | `ResourceId::8688` |

All three captures use the same compiled pixel shader resource. The CA and
vignette migration adds uniforms and runtime branches, not new
`multi_compile` keywords, so the Uber variant count is unchanged.

## HDRP-only resources

- HDRP procedural capture: `Chromatic Aberration Spectral LUT`, 3x1
  R8G8B8A8_SRGB, `ResourceId::8820`; `get_resource_usage` reports
  `PS_Resource` at EID 388 (the Uber draw). The shader integrates the
  spectrum with the HDRP tap-count loop instead of the fixed 3-sample path.
- HDRP masked capture: `PostProcessingBloomVignetteMask`, 64x64
  R8G8B8A8_UNORM, `ResourceId::8520`; `get_resource_usage` reports
  `PS_Resource` at EID 388.
- URP capture: neither resource is present. The URP path does not create or
  bind the spectral LUT or the mask.

## Image metrics (`Report.json`)

| Case | Center luminance | Halo mean | Capture |
|---|---|---|---|
| URP | 0.98985 | 0.48968 | yes |
| HDRP procedural | 0.98051 | 0.49857 | yes |
| HDRP masked | 0.91194 | 0.27623 | yes |

URP vs HDRP procedural: image mean luminance delta 0.01283, halo mean delta
0.00959 over 38627 changed halo pixels (45248 sampled). The masked vignette
darkens the halo and edges relative to procedural, confirming the mask path.

Leak smoke with HDRP enabled: render textures 23 -> 23 over 120 frames;
managed allocation delta 900 bytes.

## Reproduce

```bash
cd URPSample01/PLAN/TODO/26-PP-Improve/validation/p1/Player
"/c/Program Files/RenderDoc/renderdoccmd.exe" capture -w --opt-hook-children \
  -c "$(pwd)/manual" -d "$(pwd)" "$(pwd)/PostProcessingBloomPlayer.exe" \
  -pp-bloom-out "$(pwd)"

CLI="E:/GitHub/renderdoc-mcp/_dist/package/renderdoc-mcp-windows-x64-v0.3.0/bin/renderdoc-cli.exe"
"$CLI" PP_Bloom_HDRP_frame179.rdc pass-stats
"$CLI" PP_Bloom_URP_frame161.rdc pass-stats
```
