# 26-PP-Improve known differences

As of 2026-11-29 (P5). These are deliberate scopes or recorded limitations, not
regressions to fix silently.

## Rendering behavior vs the pre-migration URP path

1. **Bokeh DoF on MSAA / orthographic cameras is skipped.** The HDRP DoF chain
   requires non-MSAA, perspective depth; the URP Bokeh fallback was deleted in
   P5, so these cameras now get a blit-through with no DoF. Gaussian DoF is
   unchanged. The P5 MSAA/Ortho captures versus P4 differ only by this change
   (mean channel delta 1.99 / 4.60, max 52 / 87; Default/Stack/UI are
   byte-identical).
2. **Bloom/DoF need Linear + a non-RGBM HDR format.** On gamma color space or
   an RGBM fallback, HDRP Bloom is skipped with one warning and HDRP DoF
   blits through; the rest of the post stack (LUT, tonemap, Uber) still runs.
   GL/GLES and devices without compute keep the P4 behavior: the whole post
   stack is disabled (final blit only) and one warning is logged.
3. **No URP fallback A/B path remains.** `useHDRPEffects` and the URP
   Bloom/Bokeh branches are gone; a device without compute does not get the
   removed URP effects either.

## Deliberate divergence from HDRP 14.0.12 (unchanged since P3/P1)

- DoF has no CoC history / TAA reprojection, no blue noise (RNG path), no
  blade-shaped aperture (physical circular aperture), `ENABLE_ALPHA` off, and
  the color pyramid is a fixed half-res 2-mip chain.
- Bloom keeps URP numeric semantics (threshold in gamma space, intensity not
  `2^x-1`) and URP dirt semantics.
- Uber keeps the URP 2D LUT, tonemapping, `postExposure` and final output; the
  HDRP 3D LUT, HDRP Volume/frame settings and HDRP final/UI composite are not
  ported. TAA (P2) is still the URP implementation.
- XR vignette uses the URP `ApplyVignette` path; non-XR uses the HDRP
  procedural/masked vignette.

## Evidence still open

- Android Vulkan/GLES3, XR and HDR display devices; the GL/no-compute branch
  is code-inspected only.
- Art sign-off for Bloom/DoF/Uber.
- Parent-revision 1e-6 / T0 / V1 pixel parity; the P4/P5 comparisons use the
  archived same-path images and the same-player controls, not a rebuilt parent
  player.
- GPU hardware pass counters; RenderDoc dispatch/draw counts are the available
  GPU-side evidence.
- G2 parent memory baseline; current RT counts and `graphicsDriverBytes`
  (88,707,575 in the P5 player) are recorded, but no parent player was rebuilt.
