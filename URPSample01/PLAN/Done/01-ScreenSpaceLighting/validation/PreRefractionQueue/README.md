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

## Not covered

- No Player or RenderDoc capture was taken. The GPU pass order, absence of duplicate transparent
  draws, the extra (usually empty) 2501–2724 pass cost and the visible Before Refraction result in
  refraction/SSR/SSGI are **not** signed off.
- Transparent sorting across the band changes by design: Before Refraction objects always draw
  before the main transparent queue, like HDRP. No pixel A/B was recorded.
- The Render Graph path (`RENDER_GRAPH_ENABLED`) is not used by this fork and does not record the
  split; the screen-space lighting passes already lack a Render Graph implementation.
