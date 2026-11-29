# Before Refraction reflection verification (RenderDoc 1.7, D3D11)

## Fixture

- Player: `SslPreRefractionPlayer.exe`, D3D11, 1280x720, `SslT11ForwardPipeline`.
- Scene: mirror floor (`Metal` with runtime smoothness 1.0), blue opaque backdrop, green
  transparent panel nearly coplanar with the backdrop.
- The panel is rendered twice through the same material instance:
  - `Main`: `renderQueue = 3000`, drawn by the main transparent pass.
  - `BeforeRefraction`: `renderQueue = 2750`, drawn by the pre-refraction pass.
- SSR is the only active volume component (`ScreenSpaceReflection`, Approximation,
  `minSmoothness = 0.05`); the floor is fully metallic and smooth.
- Each configuration warms up 20 frames before the screenshot and RenderDoc capture, so the
  previous-frame color pyramid matches the configuration.

## Player metrics (`PrerfPlayerReport.json`)

| Configuration | mean green | green pixels | best pixel delta |
| --- | --- | --- | --- |
| Main (queue 3000) | -0.05431 | 196,958 | — |
| Before Refraction (2750) | +0.05447 | 354,277 | 0.8118 |

`passed = true`; `imagePassed = true`; `capturesPassed = true`.

The best reflection pixel is `(x=350, y=372)` in RenderDoc's top-left coordinates.

## RenderDoc pass order

### Before Refraction capture (`Prerf_BeforeRefraction_frame204.rdc`)

| EID | Action |
| --- | --- |
| 436 | push `Render Pre-Refraction Objects` |
| 474 | panel cube draw, 36 indices, output `ResourceId::8581` (camera color) |
| 483 | push `SSL Current Color Pyramid` (after the panel draw) |
| 830 | push `SSL Color History Capture` |
| 946 | `Present` |

### Main capture (`Prerf_Main_frame181.rdc`)

| EID | Action |
| --- | --- |
| 436 | push `Render Pre-Refraction Objects` (empty) |
| 439 | push `SSL Current Color Pyramid` |
| 780 | push `DrawTransparentObjects` |
| 818 | panel cube draw, 36 indices |
| 945 | `Present` |

## Pixel proof (final presentation)

`pick_pixel(350, 372)` on the final `Present`:

| Capture | RGB |
| --- | --- |
| Before Refraction frame 204 | `(0.1608, 0.6941, 0.2078)` — green reflection |
| Main frame 181 | `(0.0627, 0.2706, 0.5961)` — blue backdrop reflection |

The only difference between the two captures is the panel's render queue: the floor reflection
changes from the blue backdrop to the green panel exactly when the panel moves into the Before
Refraction band and the color pyramid is built after it.

## Repro

```bash
renderdoccmd.exe capture -w --opt-hook-children -c "<dir>/manual" -d "<dir>" \
  "<dir>/SslPreRefractionPlayer.exe" -ssl-prerf-out "<dir>"
```

MCP calls used: `open_capture`, `list_events`, `get_draw_info`, `pick_pixel`, `export_texture`.
