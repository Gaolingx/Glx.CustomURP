using UnityEngine;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// Adds screen-space global illumination, reflections and refraction.
    /// The individual effects are enabled through the matching volume overrides under <c>Lighting</c>.
    /// </summary>
    [DisallowMultipleRendererFeature("Screen Space Lighting")]
    [Tooltip("Screen-space global illumination, reflections and refraction. Each effect is enabled by its own volume override.")]
    public sealed class ScreenSpaceLightingRendererFeature : ScriptableRendererFeature
    {
        [SerializeField] ScreenSpaceLightingSettings m_Settings = new ScreenSpaceLightingSettings();

        ScreenSpaceLightingSetupPass m_SetupPass;
        ScreenSpaceLightingRayTracingPass m_RayTracingPass;
        ScreenSpaceLightingGlobalStatePass m_GlobalStateResetPass;
        ScreenSpaceLightingSsgiPass m_SsgiPass;
        ScreenSpaceLightingSsrPass m_SsrPass;
        ScreenSpaceLightingSsrIndirectSpecularPass m_SsrIndirectSpecularPass;
        ScreenSpaceLightingSsrBindPass m_SsrBindPass;
        SsrRayTracingCameras m_HybridCameras;
        ScreenSpaceLightingTransparentDepthNormalsPass m_TransparentDepthNormalsPass;
        ScreenSpaceLightingTransparentSsrPass m_TransparentSsrPass;
        ScreenSpaceLightingRefractionPass m_RefractionPass;
        ScreenSpaceLightingCleanupPass m_CleanupPass;
        ScreenSpaceLightingCurrentColorPyramidPass m_CurrentColorPyramidPass;
        ScreenSpaceLightingColorHistoryCapturePass m_ColorHistoryCapturePass;
        ScreenSpaceLightingDebugPass m_DebugPass;
        CameraHistoryStore<ScreenSpaceLightingHistory> m_HistoryStore;
        // One scene service serves both RT consumers (reflections and the GI probe fallback).
        RayTracingSceneResources m_RayTracingScene;
        RayTracingProbeFallback m_ProbeFallback;
        readonly System.Collections.Generic.Dictionary<int, int> m_CameraViews = new System.Collections.Generic.Dictionary<int, int>();
        bool m_LoggedMissingResources;
        // The hybrid path is silently idle without an enabled SSR volume; warn once per broken episode.
        bool m_LoggedRayTracingReflectionConfig;
#if UNITY_EDITOR
        ScreenSpaceEditorCameraMotionPass m_EditorMotionPass;
#endif

        /// <summary>Registers a newly spawned light with the active reflection scene. Authored lights are discovered on first use.</summary>
        public void RegisterRayTracingLight(Light light) => m_HybridCameras?.RegisterLight(light);

        /// <summary>Removes a runtime light from the active reflection scene without rebuilding its geometry.</summary>
        public void UnregisterRayTracingLight(Light light) => m_HybridCameras?.UnregisterLight(light);

        internal ScreenSpaceLightingSettings settings => m_Settings;
        internal RayTracingSceneResources rayTracingScene => m_RayTracingScene;
        internal ScreenSpaceLightingSetupPass setupPass => m_SetupPass;
        internal ScreenSpaceLightingRayTracingPass rayTracingPass => m_RayTracingPass;
        internal ScreenSpaceLightingSsgiPass ssgiPass => m_SsgiPass;
        internal ScreenSpaceLightingSsrPass ssrPass => m_SsrPass;
        internal ScreenSpaceLightingSsrIndirectSpecularPass ssrIndirectSpecularPass => m_SsrIndirectSpecularPass;
        internal ScreenSpaceLightingSsrBindPass ssrBindPass => m_SsrBindPass;
        internal ScreenSpaceLightingTransparentDepthNormalsPass transparentDepthNormalsPass => m_TransparentDepthNormalsPass;
        internal ScreenSpaceLightingTransparentSsrPass transparentSsrPass => m_TransparentSsrPass;
        internal ScreenSpaceLightingRefractionPass refractionPass => m_RefractionPass;
        internal ScreenSpaceLightingCleanupPass cleanupPass => m_CleanupPass;
        internal ScreenSpaceLightingCurrentColorPyramidPass currentColorPyramidPass => m_CurrentColorPyramidPass;
        internal ScreenSpaceLightingColorHistoryCapturePass colorHistoryCapturePass => m_ColorHistoryCapturePass;
        internal ScreenSpaceLightingDebugPass debugPass => m_DebugPass;
        internal CameraHistoryStore<ScreenSpaceLightingHistory> historyStore => m_HistoryStore;
#if UNITY_EDITOR
        internal ScreenSpaceEditorCameraMotionPass editorMotionPass => m_EditorMotionPass;
#endif

        internal static bool HasAnyEffectEnabled(VolumeStack stack)
        {
            if (stack == null)
                return false;

            var ssgi = stack.GetComponent<ScreenSpaceGlobalIllumination>();
            if (ssgi != null && ssgi.enabled.value)
                return true;

            var ssr = stack.GetComponent<ScreenSpaceReflection>();
            if (ssr != null && ssr.enabled.value)
                return true;

            var refraction = stack.GetComponent<ScreenSpaceRefraction>();
            return refraction != null && refraction.enabled.value;
        }

        /// <inheritdoc/>
        public override void Create()
        {
            if (m_Settings == null)
                m_Settings = new ScreenSpaceLightingSettings();

            m_Settings.EnsureResources();

            m_HybridCameras?.Dispose();
            m_HybridCameras = null;
            m_ProbeFallback?.Dispose();
            m_ProbeFallback = null;
            m_RayTracingScene?.Dispose();
            m_RayTracingScene = new RayTracingSceneResources();
            m_ProbeFallback = new RayTracingProbeFallback(m_Settings, m_RayTracingScene);
            m_HistoryStore?.Dispose();
            m_HistoryStore = new CameraHistoryStore<ScreenSpaceLightingHistory>();
            m_CameraViews.Clear();
            m_SetupPass = new ScreenSpaceLightingSetupPass();
            m_RayTracingPass = new ScreenSpaceLightingRayTracingPass();
            m_GlobalStateResetPass = new ScreenSpaceLightingGlobalStatePass(RenderPassEvent.BeforeRendering);
            m_SsgiPass = new ScreenSpaceLightingSsgiPass();
            m_SsrPass = new ScreenSpaceLightingSsrPass();
            m_SsrIndirectSpecularPass = new ScreenSpaceLightingSsrIndirectSpecularPass();
            m_SsrBindPass = new ScreenSpaceLightingSsrBindPass();
            m_TransparentDepthNormalsPass = new ScreenSpaceLightingTransparentDepthNormalsPass();
            m_TransparentSsrPass = new ScreenSpaceLightingTransparentSsrPass();
            m_RefractionPass = new ScreenSpaceLightingRefractionPass();
            m_CleanupPass = new ScreenSpaceLightingCleanupPass();
            m_CurrentColorPyramidPass = new ScreenSpaceLightingCurrentColorPyramidPass();
            m_ColorHistoryCapturePass = new ScreenSpaceLightingColorHistoryCapturePass();
            m_DebugPass = new ScreenSpaceLightingDebugPass();
#if UNITY_EDITOR
            m_EditorMotionPass = new ScreenSpaceEditorCameraMotionPass();
#endif

            ScreenSpaceDepthPyramidSystem.RegisterOwner(this);
        }

        /// <inheritdoc/>
        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            m_SsrPass.ResetOutputState();
            m_SsgiPass.ResetOutputState();
            // One pass owns both ends of the camera lifecycle: Execute resets before rendering and
            // OnCameraCleanup resets afterwards without a rendered pass rebinding the camera target.
            renderer.EnqueuePass(m_GlobalStateResetPass);

            // Core URP must not reference the plugin, so the non-Forward+ probe atlas toggle is
            // pushed here; AddRenderPasses runs before SetupLights for this camera.
            if (renderer is UniversalRenderer universalRenderer)
                universalRenderer.SetProbeAtlasPublishing(m_Settings.publishProbeAtlas);

            var cameraData = renderingData.cameraData;
            int frameIndex = Time.frameCount;
            m_SsrPass.SetRayTracing(null, null);
            var stack = VolumeManager.instance.stack;
            if (!m_Settings.rayTracingProbeFallback)
                m_ProbeFallback?.Reset();
            var ssr = stack != null ? stack.GetComponent<ScreenSpaceReflection>() : null;
            bool hybrid = SsrRayTracingCameras.Eligible(cameraData, m_Settings, ssr);
            if (!m_Settings.rayTracingReflections || m_Settings.rayTracingSamples <= 0)
                m_HybridCameras?.Clear();
            else if (!hybrid)
                m_HybridCameras?.Forget(cameraData.camera);
            LogRayTracingReflectionConfigTrapOnce(cameraData, ssr);

            m_HistoryStore.PruneDestroyedCameras();
            m_HistoryStore.PruneUnused(frameIndex, m_Settings.maxUnusedFrames);
            m_HistoryStore.TrimToCount(m_Settings.maxCachedCameras);

            if (!ScreenSpaceCapability.EvaluatePlatform().supported)
                return;

            if (!ScreenSpaceCapability.EvaluateCamera(cameraData).supported)
                return;

            var ssgi = stack != null ? stack.GetComponent<ScreenSpaceGlobalIllumination>() : null;
            var refraction = stack != null ? stack.GetComponent<ScreenSpaceRefraction>() : null;
            bool ssgiActive = ssgi != null && ssgi.enabled.value;
            bool ssrActive = ssr != null && ssr.enabled.value;
            bool refractionActive = refraction != null && refraction.enabled.value && refraction.intensity.value > 0f;
            bool transparentSsrActive = ssrActive && ssr.enabledTransparent.value;
            bool anyEffectEnabled = ssgiActive || ssrActive || refractionActive;
            // DDGIOnly runs without any volume override: the probe volume alone owns the diffuse term.
            bool probeOnly = m_Settings.rayTracingProbeFallback &&
                m_Settings.giTracingMode == GiTracingMode.DDGIOnly;
            if (!anyEffectEnabled && !probeOnly && !m_Settings.debugEnabled)
                return;

            bool debugDepthPyramid = m_Settings.debugMode == ScreenSpaceLightingDebugMode.DepthPyramid ||
                                     m_Settings.debugMode == ScreenSpaceLightingDebugMode.DepthPyramidUv;
            bool debugCurrentColorPyramid = m_Settings.debugMode == ScreenSpaceLightingDebugMode.CurrentColorPyramid;
            bool debugPreviousColor = m_Settings.debugMode == ScreenSpaceLightingDebugMode.PreviousColor ||
                                      m_Settings.debugMode == ScreenSpaceLightingDebugMode.PreviousDepth;
            bool debugSsgiHistory = m_Settings.debugMode == ScreenSpaceLightingDebugMode.SsgiRaw ||
                                    m_Settings.debugMode == ScreenSpaceLightingDebugMode.SsgiDenoised ||
                                    m_Settings.debugMode == ScreenSpaceLightingDebugMode.SsgiHistory ||
                                    m_Settings.debugMode == ScreenSpaceLightingDebugMode.SsgiWeight;
            bool debugSsrHistory = m_Settings.debugMode == ScreenSpaceLightingDebugMode.SsrRaw ||
                                   m_Settings.debugMode == ScreenSpaceLightingDebugMode.SsrWeight ||
                                   m_Settings.debugMode == ScreenSpaceLightingDebugMode.SsrPbrParams ||
                                   m_Settings.debugMode == ScreenSpaceLightingDebugMode.SsrSpeedRejection;
            bool debugTransparentHistory = m_Settings.debugMode == ScreenSpaceLightingDebugMode.TransparentDepth ||
                                           m_Settings.debugMode == ScreenSpaceLightingDebugMode.SsrTransparentRaw ||
                                           m_Settings.debugMode == ScreenSpaceLightingDebugMode.SsrTransparentWeight;
            bool debugNeedsDepth = m_Settings.debugMode == ScreenSpaceLightingDebugMode.CameraDepth;
            bool ssgiDispatchActive = ssgiActive && m_Settings.giTracingMode != GiTracingMode.DDGIOnly;
            bool debugColorHistory = debugPreviousColor || ssgiDispatchActive && debugSsgiHistory ||
                                     ssrActive && debugSsrHistory || transparentSsrActive && debugTransparentHistory;
            bool transparentSsrPassActive = transparentSsrActive;
            bool needsDepthPyramid = ssgiDispatchActive || ssrActive || debugDepthPyramid;
            bool needsCurrentColorPyramid = ssgiDispatchActive || ssrActive || refractionActive ||
                                            debugCurrentColorPyramid || debugColorHistory;
            bool needsColorHistory = ssgiDispatchActive || ssrActive || debugColorHistory;
            m_Settings.EnsureResources();
            if (!m_Settings.resources.hasRuntimeResources)
            {
                LogMissingResourcesOnce();
                return;
            }

            m_LoggedMissingResources = false;

            int xrEye = cameraData.xr.enabled ? cameraData.xr.multipassId : 0;
            int viewCount = ScreenSpaceLightingXr.GetViewCount(cameraData);
            // A stereo layout change (multipass <-> single-pass) invalidates every camera's history
            // layout: entries are keyed per eye, so the previous key set no longer describes this
            // frame. Dropping the store is rare and keeps stale eye entries from lingering.
            int cameraId = cameraData.camera.GetInstanceID();
            if (m_CameraViews.TryGetValue(cameraId, out int previousViewCount) && previousViewCount != viewCount)
                m_HistoryStore.Clear();
            m_CameraViews[cameraId] = viewCount;

            // Reset before BeginFrame exposes readable handles: a DRS resize must not bind the
            // previous nominal/viewport layout while the capture pass reallocates later this frame.
            var viewportSize = ScreenSpaceLightingRenderUtils.GetViewportSize(cameraData);
            var history = m_HistoryStore.GetOrCreate(
                cameraData.camera,
                xrEye,
                viewportSize.x,
                viewportSize.y,
                frameIndex,
                cameraData.taaSettings.resetHistoryFrames,
                out _);
            history.BeginFrame();
            if (!ssgiDispatchActive)
                history.ResetSsgiHistory();

            // Snapshot XR matrices once before consumers read the previous-frame view.
            if (cameraData.xr.enabled)
            {
                for (int viewIndex = 0; viewIndex < viewCount; viewIndex++)
                    history.RecordViewProj(viewIndex, ScreenSpaceLightingXr.GetViewProjection(cameraData, viewIndex), frameIndex);
            }

            ScreenSpaceDepthPyramid depthPyramid = null;
            if (needsDepthPyramid)
            {
                depthPyramid = ScreenSpaceDepthPyramidSystem.Acquire(
                    renderer,
                    in renderingData,
                    m_Settings.resources.depthPyramidCompute,
                    m_Settings.maxUnusedFrames,
                    m_Settings.maxCachedCameras);
                if (depthPyramid == null)
                    return;
            }
            history.depthPyramidSource = depthPyramid;

            if (needsCurrentColorPyramid && renderer is UniversalRenderer queueRenderer)
                queueRenderer.RequestPreRefractionPass(in cameraData);
            if (hybrid)
            {
                m_HybridCameras ??= new SsrRayTracingCameras(this, m_RayTracingScene);
                m_HybridCameras.Prepare(cameraData, m_Settings, m_SsrPass);
            }

            // The probe producer runs once per scene frame before SSGI (205) and the binding pass
            // (207). Both consumers share the scene service, so the TLAS is built at most once.
            var ssgiSettings = stack != null ? stack.GetComponent<ScreenSpaceGlobalIllumination>() : null;
            bool probeActive = m_ProbeFallback != null && m_ProbeFallback.Prepare(cameraData, ssgiSettings);
            m_SsgiPass.SetProbeFallback(
                m_Settings.rayTracingProbeFallback && probeActive ? m_ProbeFallback : null,
                probeActive ? m_Settings.probeCoverage : 0f);
            m_SetupPass.SetProbeFallback(m_ProbeFallback, probeActive ? m_Settings.probeCoverage : 0f);
            m_CleanupPass.SetProbeFallback(probeActive ? m_ProbeFallback : null,
                probeActive ? m_Settings.probeCoverage : 0f);
            m_RayTracingPass.Setup(hybrid ? m_HybridCameras : null, probeActive ? m_ProbeFallback : null);

            m_SsgiPass.SetDdgiOnly(m_Settings.giTracingMode == GiTracingMode.DDGIOnly);
            m_SsgiPass.ConfigureInput(ssgiDispatchActive
                ? ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal | ScriptableRenderPassInput.Motion
                : ScriptableRenderPassInput.None);
            m_SsgiPass.Setup(history, m_Settings.resources);
            m_SsrPass.ConfigureInput(ssrActive
                ? ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal | ScriptableRenderPassInput.Motion
                : ScriptableRenderPassInput.None);
            m_SsrPass.Setup(history, m_Settings.resources, m_Settings);
            m_SsrIndirectSpecularPass.Setup(history, m_Settings.resources, m_Settings, m_SsrPass);
            m_SsrBindPass.Setup(m_SsrPass);
            m_TransparentDepthNormalsPass.Setup(history, m_Settings.resources);
            m_TransparentSsrPass.ConfigureInput(transparentSsrPassActive
                ? ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Motion
                : ScriptableRenderPassInput.None);
            m_TransparentSsrPass.Setup(history, m_Settings.resources, m_TransparentDepthNormalsPass);
            m_RefractionPass.Setup(history);
            m_SetupPass.Setup(m_SsgiPass, m_SsrPass, m_SsrIndirectSpecularPass);
            m_CurrentColorPyramidPass.Setup(history, m_Settings.resources);
            m_ColorHistoryCapturePass.Setup(history, m_Settings.resources, ssgiDispatchActive || ssrActive);
            m_DebugPass.ConfigureInput(debugNeedsDepth
                ? ScriptableRenderPassInput.Depth
                : ScriptableRenderPassInput.None);
            m_DebugPass.Setup(history, m_Settings, m_SsgiPass, m_SsrPass,
                m_TransparentDepthNormalsPass, m_TransparentSsrPass);
            m_DebugPass.SetProbeFallback(m_ProbeFallback);

#if UNITY_EDITOR
            // SSGI and SSR both reproject previous history with camera motion. Scene View and other
            // editor-created cameras have no UniversalAdditionalCameraData, so URP leaves the motion
            // target cleared and the shared supplement has to run before SSGI (205) and SSR (206).
            bool needsCameraMotion = ssgiDispatchActive || ssrActive;
            if (needsCameraMotion &&
                !ScreenSpaceEditorCameraMotionPass.s_EditorSuppressEditorMotionPass &&
                m_EditorMotionPass != null &&
                !cameraData.camera.TryGetComponent<UniversalAdditionalCameraData>(out _))
            {
                renderer.EnqueuePass(m_EditorMotionPass);
            }
#endif

            if ((hybrid && m_HybridCameras.pending) || probeActive)
                renderer.EnqueuePass(m_RayTracingPass);
            renderer.EnqueuePass(m_SetupPass);
            if (ssgiDispatchActive)
                renderer.EnqueuePass(m_SsgiPass);
            if (ssrActive)
            {
                renderer.EnqueuePass(m_SsrPass);
                renderer.EnqueuePass(m_SsrBindPass);
            }
            renderer.EnqueuePass(m_SsrIndirectSpecularPass);
            renderer.EnqueuePass(m_CleanupPass);
            if (needsCurrentColorPyramid)
                renderer.EnqueuePass(m_CurrentColorPyramidPass);
            if (transparentSsrPassActive)
            {
                renderer.EnqueuePass(m_TransparentDepthNormalsPass);
                renderer.EnqueuePass(m_TransparentSsrPass);
            }
            if (refractionActive)
                renderer.EnqueuePass(m_RefractionPass);
            if (needsColorHistory)
                renderer.EnqueuePass(m_ColorHistoryCapturePass);

            if (m_Settings.debugEnabled && m_Settings.resources.debugShader != null)
                renderer.EnqueuePass(m_DebugPass);
        }

        // RR needs an enabled SSR volume; without one the hybrid path stays idle. Report it once per
        // broken episode rather than every frame.
        void LogRayTracingReflectionConfigTrapOnce(in CameraData cameraData, ScreenSpaceReflection ssr)
        {
            if (!m_Settings.rayTracingReflections || m_Settings.rayTracingSamples <= 0)
            {
                m_LoggedRayTracingReflectionConfig = false;
                return;
            }

            // Only game cameras decide the episode, so an editor camera with a different stack
            // cannot clear the flag and make the game camera warn again every repaint.
            var camera = cameraData.camera;
            if (camera == null || cameraData.cameraType != CameraType.Game || cameraData.renderType != CameraRenderType.Base)
                return;

            if (ssr != null && ssr.enabled.value)
            {
                m_LoggedRayTracingReflectionConfig = false;
                return;
            }

            if (m_LoggedRayTracingReflectionConfig)
                return;

            m_LoggedRayTracingReflectionConfig = true;
            string reason = ssr == null ? "no Screen Space Reflection volume is active"
                : "the Screen Space Reflection volume is disabled";
            Debug.LogWarning(
                $"Screen space ray tracing reflections (RR) are enabled, but {camera.name} keeps screen-space only: {reason}. " +
                "Enable the Screen Space Reflection volume.");
        }

        void LogMissingResourcesOnce()
        {
            if (m_LoggedMissingResources)
                return;

            m_LoggedMissingResources = true;
            Debug.LogWarning(
                "Screen Space Lighting is enabled but its depth pyramid compute or color pyramid shader is missing. " +
                "Assign the package resources in the renderer feature inspector.");
        }

        /// <inheritdoc/>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                m_HybridCameras?.Dispose();
                m_HybridCameras = null;
                m_ProbeFallback?.Dispose();
                m_ProbeFallback = null;
                m_RayTracingScene?.Dispose();
                m_RayTracingScene = null;
                ScreenSpaceDepthPyramidSystem.UnregisterOwner(this);
                m_HistoryStore?.Dispose();
                m_HistoryStore = null;
                m_Settings?.resources?.DisposeMaterials();
#if UNITY_EDITOR
                m_EditorMotionPass = null;
#endif
            }

            base.Dispose(disposing);
        }
    }
}
