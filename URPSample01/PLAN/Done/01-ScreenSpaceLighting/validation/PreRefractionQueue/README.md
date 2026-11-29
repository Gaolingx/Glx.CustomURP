# SSL: HDRP Before Refraction transparent queue (2026-11-29)

## Change

URP drew every transparent material in one `DrawObjectsPass` with
`RenderQueueRange.transparent`, so the SSL color pyramid could only be built from opaque+sky and
the HDRP "Before Refraction" content was unreachable. This round migrates HDRP's ordering:

- **Queue contract:** `UniversalTransparentQueue` reserves HDRP's 2725–2775 band (preset 2750).
  The main transparent range is split into 2501–2724 and 2776–5000 because `RenderQueueRange`
  cannot express a hole. The three ranges partition `RenderQueueRange.transparent`; a queue value
  belongs to exactly one pass.
- **Renderer split:** `UniversalRenderer` draws the band at event 447, then the SSL chain at 448,
  refraction bindings at 449 and the two main transparent passes at 450. The depth-only offscreen
  camera path enqueues the same three passes. The pre-refraction and below-band passes store both
  targets; only the last main pass keeps the resolve/discard policy.
- **Pass order:** transparent depth/normals 445 → transparent SSR 446 → pre-refraction draw 447 →
  color pyramid 448 → refraction bindings 449 → main transparent 450. Distinct events make the
  renderer's stable sort produce this order independent of enqueue order.
- **Chain content:** the pyramid is now built after the pre-refraction queue, so refraction,
  SSR, SSGI and transparent SSR see opaque+sky+Before Refraction. The main transparent queue is
  still absent, matching HDRP. The depth pyramid remains opaque-only, so Before Refraction
  surfaces contribute color but do not stop rays (same HDRP limitation).
- **Material side:** the Lit/ShaderGraph surface options expose a "Before Refraction" toggle that
  writes queue 2750 and keeps it across automatic queue assignment. Refraction keywords are forced
  off for that queue (HDRP's `canHaveRefraction`), and the Lit/ShaderGraph inspector disables the
  refraction inputs with an explanatory help box.

## Gates

| Gate | Result |
| --- | --- |
| `dotnet build` Runtime / Editor / Editor.Tests / Runtime.Tests / ScreenSpaceLighting.Tests.PlayMode | 0 errors |
| Full project EditMode suite | 609 passed / 0 failed, see `UnityEditModeTests.xml` |
| `Shader error` / `error CS` in the run log | 0 / 0 |
| New `UniversalTransparentQueueTests` | 7/7 passed (band, partition, defaults, edge values, refraction exclusion, material preset, event order) |
| D3D11 Player + RenderDoc reflection capture | passed, see `Player/MCPVerification.md` |

## Player verification

A D3D11 development player renders a mirror floor, an opaque backdrop and a green transparent
panel. The same panel is captured once in the main transparent queue (`3000`) and once in the
Before Refraction band (`2750`):

- `PrerfPlayerReport.json`: `passed = true`; mean green `-0.05431` (main) → `+0.05447`
  (Before Refraction); green pixels `196,958` → `354,277`; best pixel delta `0.8118`.
- `pick_pixel(350, 372)` on the final `Present`: main `(0.0627, 0.2706, 0.5961)` (blue
  backdrop reflection), Before Refraction `(0.1608, 0.6941, 0.2078)` (green panel reflection).
- Pass order in `Prerf_BeforeRefraction_frame204.rdc`: panel draw EID 474 under
  `Render Pre-Refraction Objects` (436), then `SSL Current Color Pyramid` (483). In
  `Prerf_Main_frame181.rdc` the pre-refraction marker (436) is empty and the panel draw is EID 818
  under `DrawTransparentObjects` (780).

This fixture proves the chain content and the visible SSR reflection. It does not measure the GPU
cost of the extra (usually empty) 2501–2724 pass, and it does not capture refraction/SSGI
appearance.

## Not covered

- Refraction and SSGI appearance with a Before Refraction surface was not captured; only SSR was
  exercised.
- The extra 2501–2724 transparency pass cost and the absence of duplicate draws in arbitrary
  scenes were not measured beyond this fixture (the pre-refraction marker is empty in the main
  capture, and `DrawTransparentObjects` is empty in the Before Refraction capture).
- Transparent sorting across the band changes by design: Before Refraction objects always draw
  before the main transparent queue, like HDRP. No pixel A/B across multiple transparent bands.
- The Render Graph path (`RENDER_GRAPH_ENABLED`) is not used by this fork and does not record the
  split; the screen-space lighting passes already lack a Render Graph implementation.
