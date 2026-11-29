# P0b Bloom dispatch evidence (D3D11 player, RenderDoc 1.47)

Captures were produced by `PostProcessingBloomPlayer.exe` under
`renderdoccmd capture`; the player triggered one capture per case through
the RenderDoc in-application API.

## HDRP path (`useHDRPEffects=true`)

File: `PP_Bloom_HDRP_frame180.rdc` (D3D11).

- Bloom marker: EID 147.
- Dispatch count inside the marker: **12**, draw count 0.
- Dispatch EIDs: 163, 177, 195, 213, 231, 249, 267, 286, 305, 324, 343, 362.
- Compute shader resources at the marker:

| Event | Stage | Shader resource | Inputs | Output | Constant buffers |
|---|---|---|---|---|---|
| 163 | cs | `ResourceId::8817` | 1 SRV | 1 UAV | 64 B + 48 B |
| 177 | cs | `ResourceId::8820` | 1 SRV | 1 UAV | 16 B |
| 195 | cs | `ResourceId::8822` | 1 SRV | 1 UAV | 64 B + 16 B |
| 286 | cs | `ResourceId::8824` | 2 SRV | 1 UAV | 64 B + 48 B |
| 362 | cs | `ResourceId::8824` | 2 SRV | 1 UAV | 64 B + 48 B |

Expected count with `maxIterations=6`, half-resolution start at 1280x720:

```
mipCount            = 6
prefilter           = 1
blur KMain          = 1
downsample KDownsample = mipCount - 1 = 5
upsample KMain      = mipCount - 1 = 5
total               = 12 dispatches
```

`163` is the `BloomPrefilter` KMain dispatch (1 SRV + 1 UAV, threshold and
clamp constants). `177` is `BloomBlur` KMain (single 16-byte texel-size
constant). `195` is the first `BloomBlur` KDownsample dispatch. `286`/`362`
are `BloomUpsample` KMain (two SRVs: low and high mips).

## URP path (`useHDRPEffects=false`)

File: `PP_Bloom_URP_frame162.rdc` (D3D11).

- Bloom marker: EID 147.
- Dispatch count inside the marker: **0**; draw count **16**.
- Draw EIDs: 165, 178, 191, 204, 217, 230, 243, 256, 269, 282, 295, 309, 321,
  333, 345, 357.
- Pass-level `pass-stats`: 22 draws / 0 dispatches (HDRP case: 6 draws /
  12 dispatches).

## Reproduce

```bash
cd URPSample01/PLAN/TODO/26-PP-Improve/validation/p0b/Player
"/c/Program Files/RenderDoc/renderdoccmd.exe" capture -w --opt-hook-children \
  -c "$(pwd)/manual" -d "$(pwd)" "$(pwd)/PostProcessingBloomPlayer.exe" \
  -pp-bloom-out "$(pwd)"

CLI="E:/GitHub/renderdoc-mcp/_dist/package/renderdoc-mcp-windows-x64-v0.3.0/bin/renderdoc-cli.exe"
"$CLI" PP_Bloom_HDRP_frame180.rdc pass-stats
"$CLI" PP_Bloom_URP_frame162.rdc pass-stats
```

The player report (`Report.json`) records both captures, the final
luminance metrics, and the 120-frame leak smoke: 23 -> 23 render textures,
managed allocation delta 1284 bytes.
