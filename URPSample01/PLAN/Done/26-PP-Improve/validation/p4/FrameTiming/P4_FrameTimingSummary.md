# P4 G1 frame timing (D3D11 player)

Date: 2026-11-29. Device: NVIDIA GeForce RTX 5060 Ti, Windows, Direct3D11.
Resolution 1280x720 windowed, VSync off, `targetFrameRate = -1`.

Control: the same player and scene with `UniversalRendererData.useHDRPEffects`
switched off. That is the P4 parent-equivalent control (the pre-P4 default was
the URP path), not a player built from the parent revision. The report and this
note keep that distinction explicit.

## Method

- Scene: generated platform scene (DoF Bokeh volume from
  `PostProcessingDofProfile`), plus the runtime Bloom volume used by the
  Platform default case.
- `PostProcessingVerificationMode.FrameTiming` (`-pp-mode FrameTiming`) toggles
  the renderer flag, waits 30 settle frames, then samples 600 consecutive
  frames of `Time.unscaledDeltaTime` and records the leg median, mean and p95.
- Three rounds with alternating order: HDRP->URP, URP->HDRP, HDRP->URP.
  Per-path value is the median of the three leg medians.
- Gate: `HDRP median <= URP median + 0.5 ms`.

## Result

| Round | First leg | Second leg |
|---|---|---|
| 0 | HDRP 0.887 ms (mean 0.937, p95 1.130) | URP 0.479 ms (mean 0.515, p95 0.603) |
| 1 | URP 0.478 ms (mean 0.507, p95 0.594) | HDRP 0.890 ms (mean 0.961, p95 1.363) |
| 2 | HDRP 0.893 ms (mean 0.975, p95 1.426) | URP 0.476 ms (mean 0.520, p95 0.705) |

- HDRP median: **0.890 ms**
- URP median: **0.478 ms**
- Delta: **+0.412 ms** -> G1 PASS (`Report.json` `frameTimingPassed = true`,
  `passed = true`, exit code 0).

## Caveats

- Uncapped wall-clock frame time at this resolution is CPU-submission bound
  (about 0.5 ms per URP frame), so the delta shows the added submission cost of
  the HDRP Bloom/DoF compute chain rather than a GPU-bound budget. It is still
  the same-player, same-fixture full-frame comparison the gate asks for.
- GPU per-pass hardware counters are not collected here; the P4 RenderDoc
  dispatch census remains the GPU-side evidence and the counter gate is still
  PENDING/owner-signed.
- Android Vulkan/GLES3, XR, HDR display and art sign-off remain PENDING; this
  run does not close them.

## Artifacts

- `Report.json`, `Player.log.txt`, `PostProcessingPlatformBuildSummary.json`.
- `build.txt`: extracted build result lines from the batchmode build log
  (`Build Finished, Result: Success`, `errors=0`).
