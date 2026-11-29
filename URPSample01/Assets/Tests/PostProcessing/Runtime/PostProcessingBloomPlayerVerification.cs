using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

public enum PostProcessingVerificationMode
{
    Bloom,
    DepthOfField,
    Platform,
    FrameTiming,
}

// P0b Bloom / P3 DoF / P4 platform verification in a standalone player. One executable renders
// the scene with the URP or HDRP effect path, triggers RenderDoc captures, and records PNG/metric
// evidence. The Platform mode covers default-on, MSAA, orthographic, camera stacking, UI overlay
// and the useHDRPEffects rollback path.
public sealed class PostProcessingBloomPlayerVerification : MonoBehaviour
{
    public UniversalRenderPipelineAsset pipelineAsset;
    public UniversalRendererData rendererData;
    public VolumeProfile volumeProfile;
    public Texture2D vignetteMask;
    public PostProcessingVerificationMode mode = PostProcessingVerificationMode.Bloom;

    const int RenderWidth = 1280;
    const int RenderHeight = 720;
    const int WarmupFrames = 20;
    const int ToggleSettleFrames = 15;
    const int LeakFrames = 120;
    const int HaloRadiusMin = 90;
    const int HaloRadiusMax = 150;

    readonly PostProcessingBloomPlayerReport m_Report = new PostProcessingBloomPlayerReport();
    readonly StringBuilder m_Log = new StringBuilder();

    Camera m_Camera;
    UniversalAdditionalCameraData m_CameraData;
    Vignette m_Vignette;
    RenderDocApi m_RenderDoc;
    string m_OutputDirectory;
    GameObject m_StackRigRoot;
    Camera m_OverlayCamera;
    GameObject m_StackSphere;
    GameObject m_UiCanvas;
    int m_SavedCullingMask;
    Vector3 m_StackScreen;
    const int kStackLayer = 31;

    void Awake()
    {
        m_OutputDirectory = ResolveOutputPath();
        Directory.CreateDirectory(m_OutputDirectory);
        Screen.SetResolution(RenderWidth, RenderHeight, FullScreenMode.Windowed);

        GraphicsSettings.defaultRenderPipeline = pipelineAsset;
        QualitySettings.renderPipeline = pipelineAsset;

        m_Camera = Camera.main;
        if (m_Camera == null)
            throw new InvalidOperationException("The Bloom player scene has no main camera.");
        m_CameraData = m_Camera.GetComponent<UniversalAdditionalCameraData>();
        if (m_CameraData == null)
            throw new InvalidOperationException("The Bloom player camera has no UniversalAdditionalCameraData.");
        if (rendererData == null)
            throw new InvalidOperationException("The Bloom player scene has no renderer data reference.");

        var volume = FindObjectOfType<Volume>();
        if (volume != null && volume.sharedProfile != null && volume.sharedProfile.TryGet<Vignette>(out var vignette))
            m_Vignette = vignette;
    }

    IEnumerator Start()
    {
        mode = ResolveMode(mode);
        if (mode == PostProcessingVerificationMode.FrameTiming)
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
        }

        m_Report.utcTimestamp = DateTime.UtcNow.ToString("O");
        m_Report.unityVersion = Application.unityVersion;
        m_Report.graphicsDeviceName = SystemInfo.graphicsDeviceName;
        m_Report.graphicsDeviceType = SystemInfo.graphicsDeviceType.ToString();
        m_Report.outputDirectory = m_OutputDirectory;
        m_Report.pipeline = pipelineAsset != null ? pipelineAsset.name : "missing";
        m_Report.renderer = rendererData != null ? rendererData.name : "missing";
        m_Report.mode = mode.ToString();
        m_Log.AppendLine($"mode={mode} vsync={QualitySettings.vSyncCount} targetFrameRate={Application.targetFrameRate}");
        m_Report.passed = false;

        var routine = RunVerification();
        while (true)
        {
            object current;
            try
            {
                if (!routine.MoveNext())
                    break;
                current = routine.Current;
            }
            catch (Exception exception)
            {
                m_Report.error = exception.ToString();
                m_Report.completed = true;
                m_Report.passed = false;
                m_Log.AppendLine("verification failed: " + exception);
                break;
            }

            yield return current;
        }

        WriteOutputs();
        Application.Quit(m_Report.completed && m_Report.passed ? 0 : 1);
    }

    IEnumerator RunVerification()
    {
        if (mode == PostProcessingVerificationMode.DepthOfField)
        {
            yield return RunDofVerification();
            yield break;
        }

        if (mode == PostProcessingVerificationMode.Platform)
        {
            yield return RunPlatformVerification();
            yield break;
        }

        if (mode == PostProcessingVerificationMode.FrameTiming)
        {
            yield return RunFrameTimingVerification();
            yield break;
        }

        yield return WaitFrames(WarmupFrames);

        m_RenderDoc = RenderDocApi.Load(m_OutputDirectory, m_Log);
        m_Report.renderDocAvailable = m_RenderDoc != null;
        m_Report.renderDocVersion = m_RenderDoc != null ? m_RenderDoc.Version : "unavailable";
        m_Log.AppendLine("renderDoc=" + m_Report.renderDocVersion);

        m_Report.urp = new PostProcessingBloomCaseResult { name = "URP" };
        yield return RenderCase(false, VignetteMode.Procedural, "PP_Bloom_URP", m_Report.urp);
        m_Log.AppendLine($"URP: capture={m_Report.urp.captureSucceeded} center={m_Report.urp.centerLuminance:F5} halo={m_Report.urp.haloLuminance:F5} edge={m_Report.urp.edgeLuminance:F5}");

        m_Report.hdrp = new PostProcessingBloomCaseResult { name = "HDRP" };
        yield return RenderCase(true, VignetteMode.Procedural, "PP_Bloom_HDRP", m_Report.hdrp);
        m_Log.AppendLine($"HDRP: capture={m_Report.hdrp.captureSucceeded} center={m_Report.hdrp.centerLuminance:F5} halo={m_Report.hdrp.haloLuminance:F5} edge={m_Report.hdrp.edgeLuminance:F5}");

        m_Report.hdrpMasked = new PostProcessingBloomCaseResult { name = "HDRP-Masked" };
        yield return RenderCase(true, VignetteMode.Masked, "PP_Bloom_HDRP_Masked", m_Report.hdrpMasked);
        m_Log.AppendLine($"HDRP masked: capture={m_Report.hdrpMasked.captureSucceeded} edge={m_Report.hdrpMasked.edgeLuminance:F5}");

        if (m_Report.urp.pixels != null && m_Report.hdrp.pixels != null)
        {
            Compare(m_Report.urp, m_Report.hdrp);
            m_Log.AppendLine($"compare: haloMeanDelta={m_Report.haloMeanDelta:F5} haloChangedPixels={m_Report.haloChangedPixels}");
        }

        // The HDRP path stays enabled for the leak smoke.
        SetVignetteMode(VignetteMode.Procedural);
        rendererData.useHDRPEffects = true;
        yield return WaitFrames(ToggleSettleFrames);
        m_Report.renderTexturesBeforeLeak = CountRenderTextures();
        m_Report.managedMemoryBeforeLeak = Profiler.GetTotalAllocatedMemoryLong();
        yield return WaitFrames(LeakFrames);
        m_Report.renderTexturesAfterLeak = CountRenderTextures();
        m_Report.managedMemoryAfterLeak = Profiler.GetTotalAllocatedMemoryLong();
        m_Report.renderTextureDelta = m_Report.renderTexturesAfterLeak - m_Report.renderTexturesBeforeLeak;
        m_Log.AppendLine($"leak smoke: rts {m_Report.renderTexturesBeforeLeak}->{m_Report.renderTexturesAfterLeak} managedDelta={m_Report.managedMemoryAfterLeak - m_Report.managedMemoryBeforeLeak}");

        Evaluate();
        m_Report.completed = true;
    }

    IEnumerator RunDofVerification()
    {
        yield return WaitFrames(WarmupFrames);

        m_RenderDoc = RenderDocApi.Load(m_OutputDirectory, m_Log);
        m_Report.renderDocAvailable = m_RenderDoc != null;
        m_Report.renderDocVersion = m_RenderDoc != null ? m_RenderDoc.Version : "unavailable";
        m_Log.AppendLine("renderDoc=" + m_Report.renderDocVersion);

        if (volumeProfile == null || !volumeProfile.TryGet<DepthOfField>(out var dof))
            throw new InvalidOperationException("The DoF player scene profile has no DepthOfField.");

        dof.mode.Override(DepthOfFieldMode.Off);
        m_Report.dofOff = new PostProcessingBloomCaseResult { name = "DoF-Off" };
        yield return RenderCase(false, VignetteMode.Procedural, "PP_DoF_Off", m_Report.dofOff);
        m_Log.AppendLine($"DoF off: capture={m_Report.dofOff.captureSucceeded}");

        dof.mode.Override(DepthOfFieldMode.Bokeh);
        dof.focusDistance.Override(6f);
        dof.aperture.Override(1f);
        dof.focalLength.Override(50f);
        dof.highQualitySampling.Override(true);

        m_Report.dofUrp = new PostProcessingBloomCaseResult { name = "DoF-URP" };
        yield return RenderCase(false, VignetteMode.Procedural, "PP_DoF_URP", m_Report.dofUrp);
        m_Log.AppendLine($"DoF URP: capture={m_Report.dofUrp.captureSucceeded}");

        m_Report.dofHdrp = new PostProcessingBloomCaseResult { name = "DoF-HDRP" };
        yield return RenderCase(true, VignetteMode.Procedural, "PP_DoF_HDRP", m_Report.dofHdrp);
        m_Log.AppendLine($"DoF HDRP: capture={m_Report.dofHdrp.captureSucceeded}");

        if (m_Report.dofOff.pixels != null && m_Report.dofHdrp.pixels != null)
        {
            int width = Mathf.Min(m_Report.dofOff.width, m_Report.dofHdrp.width);
            int height = Mathf.Min(m_Report.dofOff.height, m_Report.dofHdrp.height);
            var farRect = MakeRegion(width, height, 0.43f, 0.48f, 110);
            var nearRect = MakeRegion(width, height, 0.84f, 0.64f, 110);
            m_Report.dofFarSharpnessOff = Sharpness(m_Report.dofOff.pixels, width, height, farRect);
            m_Report.dofFarSharpnessHdrp = Sharpness(m_Report.dofHdrp.pixels, width, height, farRect);
            m_Report.dofNearSharpnessOff = Sharpness(m_Report.dofOff.pixels, width, height, nearRect);
            m_Report.dofNearSharpnessHdrp = Sharpness(m_Report.dofHdrp.pixels, width, height, nearRect);
            m_Log.AppendLine($"DoF sharpness: far {m_Report.dofFarSharpnessOff:F5}->{m_Report.dofFarSharpnessHdrp:F5} near {m_Report.dofNearSharpnessOff:F5}->{m_Report.dofNearSharpnessHdrp:F5}");
        }

        if (m_Report.dofUrp.pixels != null && m_Report.dofHdrp.pixels != null)
        {
            int width = Mathf.Min(m_Report.dofUrp.width, m_Report.dofHdrp.width);
            int height = Mathf.Min(m_Report.dofUrp.height, m_Report.dofHdrp.height);
            m_Report.dofImageMeanDelta = MeanLuminanceDelta(m_Report.dofUrp.pixels, m_Report.dofHdrp.pixels, width, height);
            m_Log.AppendLine($"DoF URP vs HDRP mean delta={m_Report.dofImageMeanDelta:F5}");
        }

        if (m_Report.dofOff.pixels != null && m_Report.dofHdrp.pixels != null)
        {
            int width = Mathf.Min(m_Report.dofOff.width, m_Report.dofHdrp.width);
            int height = Mathf.Min(m_Report.dofOff.height, m_Report.dofHdrp.height);
            m_Report.dofOffHdrpMeanDelta = MeanLuminanceDelta(m_Report.dofOff.pixels, m_Report.dofHdrp.pixels, width, height);
            m_Log.AppendLine($"DoF off vs HDRP mean delta={m_Report.dofOffHdrpMeanDelta:F5}");
        }

        rendererData.useHDRPEffects = true;
        yield return WaitFrames(ToggleSettleFrames);
        m_Report.renderTexturesBeforeLeak = CountRenderTextures();
        m_Report.managedMemoryBeforeLeak = Profiler.GetTotalAllocatedMemoryLong();
        yield return WaitFrames(LeakFrames);
        m_Report.renderTexturesAfterLeak = CountRenderTextures();
        m_Report.managedMemoryAfterLeak = Profiler.GetTotalAllocatedMemoryLong();
        m_Report.renderTextureDelta = m_Report.renderTexturesAfterLeak - m_Report.renderTexturesBeforeLeak;
        m_Log.AppendLine($"leak smoke: rts {m_Report.renderTexturesBeforeLeak}->{m_Report.renderTexturesAfterLeak} managedDelta={m_Report.managedMemoryAfterLeak - m_Report.managedMemoryBeforeLeak}");

        EvaluateDof();
        m_Report.completed = true;
    }

    static RectInt MakeRegion(int width, int height, float centerX, float centerY, int radius)
    {
        int cx = Mathf.RoundToInt(width * centerX);
        int cy = Mathf.RoundToInt(height * centerY);
        int x = Mathf.Clamp(cx - radius, 0, width - 1);
        int y = Mathf.Clamp(cy - radius, 0, height - 1);
        int w = Mathf.Clamp(cx + radius, 0, width - 1) - x;
        int h = Mathf.Clamp(cy + radius, 0, height - 1) - y;
        return new RectInt(x, y, Mathf.Max(1, w), Mathf.Max(1, h));
    }

    static float Sharpness(Color32[] pixels, int width, int height, RectInt region)
    {
        double sum = 0;
        int count = 0;
        int xMax = Mathf.Min(region.xMax - 1, width - 2);
        int yMax = Mathf.Min(region.yMax - 1, height - 2);
        for (int y = region.y; y <= yMax; y++)
        {
            for (int x = region.x; x <= xMax; x++)
            {
                int index = y * width + x;
                float center = Luminance(pixels[index]);
                sum += Mathf.Abs(Luminance(pixels[index + 1]) - center);
                sum += Mathf.Abs(Luminance(pixels[index + width]) - center);
                count += 2;
            }
        }
        return count > 0 ? (float)(sum / count) : 0f;
    }

    static float MeanLuminanceDelta(Color32[] a, Color32[] b, int width, int height)
    {
        double sum = 0;
        int count = width * height;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int index = y * width + x;
                sum += Mathf.Abs(Luminance(a[index]) - Luminance(b[index]));
            }
        }
        return count > 0 ? (float)(sum / count) : 0f;
    }

    void EvaluateDof()
    {
        var issues = new List<string>();
        if (!m_Report.renderDocAvailable)
            issues.Add("RenderDoc was not injected.");
        if (m_Report.dofOff == null || !m_Report.dofOff.captureSucceeded)
            issues.Add("DoF-off capture did not complete.");
        if (m_Report.dofUrp == null || !m_Report.dofUrp.captureSucceeded)
            issues.Add("URP Bokeh capture did not complete.");
        if (m_Report.dofHdrp == null || !m_Report.dofHdrp.captureSucceeded)
            issues.Add("HDRP DoF capture did not complete.");
        if (m_Report.dofHdrp != null && m_Report.dofHdrp.nonFinitePixels > 0)
            issues.Add("HDRP DoF screenshot has non-finite pixels.");
        if (m_Report.dofOffHdrpMeanDelta <= 0.0005f)
            issues.Add("HDRP DoF did not change the image versus DoF off.");
        if (m_Report.dofImageMeanDelta <= 0.0002f)
            issues.Add("URP Bokeh and HDRP DoF images are effectively identical, the HDRP path may not have run.");
        if (m_Report.renderTextureDelta > 4)
            issues.Add("Render textures grew during the 120-frame HDRP DoF leak smoke.");

        m_Report.issues = issues;
        m_Report.passed = issues.Count == 0;
    }

    IEnumerator RunPlatformVerification()
    {
        yield return WaitFrames(WarmupFrames);

        m_RenderDoc = RenderDocApi.Load(m_OutputDirectory, m_Log);
        m_Report.renderDocAvailable = m_RenderDoc != null;
        m_Report.renderDocVersion = m_RenderDoc != null ? m_RenderDoc.Version : "unavailable";
        m_Log.AppendLine("renderDoc=" + m_Report.renderDocVersion);

        m_Report.useHDRPDefaultEnabled = rendererData.useHDRPEffects;
        m_Log.AppendLine($"useHDRPEffects default={m_Report.useHDRPDefaultEnabled}");

        CreateBloomVolume();
        CreateStackRig();
        CreateUiOverlay();
        m_StackScreen = m_Camera.WorldToScreenPoint(m_StackSphere.transform.position);

        m_Report.platformDefault = new PostProcessingBloomCaseResult { name = "Platform-Default" };
        yield return RunPlatformCase("PP_P4_Default", m_Report.platformDefault);
        m_Log.AppendLine($"default: capture={m_Report.platformDefault.captureSucceeded} center={m_Report.platformDefault.centerLuminance:F5}");

        m_Camera.allowMSAA = true;
        m_Report.platformMsaa = new PostProcessingBloomCaseResult { name = "Platform-MSAA" };
        yield return RunPlatformCase("PP_P4_MSAA", m_Report.platformMsaa);
        m_Log.AppendLine($"msaa: capture={m_Report.platformMsaa.captureSucceeded} center={m_Report.platformMsaa.centerLuminance:F5}");
        m_Camera.allowMSAA = false;

        m_Camera.orthographic = true;
        m_Report.platformOrtho = new PostProcessingBloomCaseResult { name = "Platform-Ortho" };
        yield return RunPlatformCase("PP_P4_Ortho", m_Report.platformOrtho);
        m_Log.AppendLine($"ortho: capture={m_Report.platformOrtho.captureSucceeded} center={m_Report.platformOrtho.centerLuminance:F5}");
        m_Camera.orthographic = false;

        SetStackEnabled(true);
        m_Report.platformStack = new PostProcessingBloomCaseResult { name = "Platform-Stack" };
        yield return RunPlatformCase("PP_P4_Stack", m_Report.platformStack);
        m_Log.AppendLine($"stack: capture={m_Report.platformStack.captureSucceeded} center={m_Report.platformStack.centerLuminance:F5}");
        SetStackEnabled(false);

        if (m_UiCanvas != null)
            m_UiCanvas.SetActive(true);
        m_Report.platformUi = new PostProcessingBloomCaseResult { name = "Platform-UI" };
        yield return RunPlatformCase("PP_P4_UI", m_Report.platformUi);
        m_Log.AppendLine($"ui: capture={m_Report.platformUi.captureSucceeded} center={m_Report.platformUi.centerLuminance:F5}");
        if (m_UiCanvas != null)
            m_UiCanvas.SetActive(false);

        rendererData.useHDRPEffects = false;
        m_Report.platformRollback = new PostProcessingBloomCaseResult { name = "Platform-URP" };
        yield return RunPlatformCase("PP_P4_URP", m_Report.platformRollback);
        m_Log.AppendLine($"rollback: capture={m_Report.platformRollback.captureSucceeded} center={m_Report.platformRollback.centerLuminance:F5}");
        rendererData.useHDRPEffects = true;

        m_Report.platformMsaaMeanDelta = MeanLuminanceDelta(m_Report.platformDefault, m_Report.platformMsaa);
        m_Report.platformOrthoMeanDelta = MeanLuminanceDelta(m_Report.platformDefault, m_Report.platformOrtho);
        m_Report.platformRollbackMeanDelta = MeanLuminanceDelta(m_Report.platformDefault, m_Report.platformRollback);
        m_Log.AppendLine($"deltas: msaa={m_Report.platformMsaaMeanDelta:F5} ortho={m_Report.platformOrthoMeanDelta:F5} rollback={m_Report.platformRollbackMeanDelta:F5}");

        if (m_Report.platformStack.pixels != null)
        {
            var rect = MakePixelRegion((int)m_StackScreen.x, (int)m_StackScreen.y, 40, m_Report.platformStack.width, m_Report.platformStack.height);
            m_Report.stackOverlayLuminance = MeanLuminance(m_Report.platformStack.pixels, m_Report.platformStack.width, m_Report.platformStack.height, rect);
        }
        if (m_Report.platformDefault.pixels != null)
        {
            var rect = MakePixelRegion((int)m_StackScreen.x, (int)m_StackScreen.y, 40, m_Report.platformDefault.width, m_Report.platformDefault.height);
            m_Report.stackBaselineLuminance = MeanLuminance(m_Report.platformDefault.pixels, m_Report.platformDefault.width, m_Report.platformDefault.height, rect);
        }
        m_Log.AppendLine($"stack sample: overlay={m_Report.stackOverlayLuminance:F5} baseline={m_Report.stackBaselineLuminance:F5}");

        if (m_Report.platformUi.pixels != null)
        {
            int x = Mathf.Clamp(160, 0, m_Report.platformUi.width - 1);
            int y = Mathf.Clamp(m_Report.platformUi.height - 100, 0, m_Report.platformUi.height - 1);
            var uiPixel = m_Report.platformUi.pixels[y * m_Report.platformUi.width + x];
            m_Report.uiPixelRed = uiPixel.r;
            m_Report.uiPixelGreen = uiPixel.g;
            m_Report.uiPixelBlue = uiPixel.b;
        }
        m_Log.AppendLine($"ui pixel: r={m_Report.uiPixelRed} g={m_Report.uiPixelGreen} b={m_Report.uiPixelBlue}");

        yield return WaitFrames(ToggleSettleFrames);
        m_Report.renderTexturesBeforeLeak = CountRenderTextures();
        m_Report.managedMemoryBeforeLeak = Profiler.GetTotalAllocatedMemoryLong();
        yield return WaitFrames(LeakFrames);
        m_Report.renderTexturesAfterLeak = CountRenderTextures();
        m_Report.managedMemoryAfterLeak = Profiler.GetTotalAllocatedMemoryLong();
        m_Report.renderTextureDelta = m_Report.renderTexturesAfterLeak - m_Report.renderTexturesBeforeLeak;
        m_Log.AppendLine($"leak smoke: rts {m_Report.renderTexturesBeforeLeak}->{m_Report.renderTexturesAfterLeak} managedDelta={m_Report.managedMemoryAfterLeak - m_Report.managedMemoryBeforeLeak}");

        EvaluatePlatform();
        m_Report.completed = true;
    }

    IEnumerator RunFrameTimingVerification()
    {
        const int settleFrames = 30;
        const int measureFrames = 600;
        const int rounds = 3;

        m_Report.useHDRPDefaultEnabled = rendererData.useHDRPEffects;
        m_Report.frameTimingVsync = QualitySettings.vSyncCount;
        m_Report.frameTimingWidth = Screen.width;
        m_Report.frameTimingHeight = Screen.height;
        m_Report.frameTimingHdrpEligible = rendererData.useHDRPEffects
            && SystemInfo.supportsComputeShaders
            && SystemInfo.graphicsShaderLevel >= 45
            && SystemInfo.graphicsDeviceType != GraphicsDeviceType.OpenGLES2
            && SystemInfo.graphicsDeviceType != GraphicsDeviceType.OpenGLES3
            && SystemInfo.graphicsDeviceType != GraphicsDeviceType.OpenGLCore;
        m_Log.AppendLine($"frame timing: default={rendererData.useHDRPEffects} eligible={m_Report.frameTimingHdrpEligible} api={SystemInfo.graphicsDeviceType} shaderLevel={SystemInfo.graphicsShaderLevel}");

        CreateBloomVolume();
        m_Report.frameTimingRounds = new List<PostProcessingFrameTimingRound>();
        var hdrpMedians = new List<float>();
        var urpMedians = new List<float>();

        for (int round = 0; round < rounds; round++)
        {
            bool hdrpFirst = (round % 2) == 0;
            for (int order = 0; order < 2; order++)
            {
                bool hdrp = (order == 0) == hdrpFirst;
                rendererData.useHDRPEffects = hdrp;
                m_CameraData.resetHistory = true;
                yield return WaitFrames(settleFrames);

                var samples = new float[measureFrames];
                for (int i = 0; i < measureFrames; i++)
                {
                    yield return new WaitForEndOfFrame();
                    samples[i] = Time.unscaledDeltaTime * 1000f;
                }

                Array.Sort(samples);
                var row = new PostProcessingFrameTimingRound
                {
                    name = hdrp ? "HDRP" : "URP",
                    round = round,
                    order = order,
                    medianMs = samples[measureFrames / 2],
                    meanMs = samples.Average(),
                    p95Ms = samples[Mathf.Clamp((int)(measureFrames * 0.95f), 0, measureFrames - 1)],
                };
                m_Report.frameTimingRounds.Add(row);
                (hdrp ? hdrpMedians : urpMedians).Add(row.medianMs);
                m_Log.AppendLine($"frame timing: {row.name} round={round} order={order} median={row.medianMs:F3} mean={row.meanMs:F3} p95={row.p95Ms:F3}");
            }
        }

        rendererData.useHDRPEffects = m_Report.useHDRPDefaultEnabled;
        m_Report.frameTimingHdrpMedianMs = Median(hdrpMedians);
        m_Report.frameTimingUrpMedianMs = Median(urpMedians);
        m_Report.frameTimingDeltaMs = m_Report.frameTimingHdrpMedianMs - m_Report.frameTimingUrpMedianMs;
        m_Log.AppendLine($"frame timing: HDRP median={m_Report.frameTimingHdrpMedianMs:F3} URP median={m_Report.frameTimingUrpMedianMs:F3} delta={m_Report.frameTimingDeltaMs:F3}");

        var issues = new List<string>();
        if (!m_Report.useHDRPDefaultEnabled)
            issues.Add("useHDRPEffects is not enabled by default on the renderer data.");
        if (!m_Report.frameTimingHdrpEligible)
            issues.Add("The HDRP post path is not eligible on this device, so the A/B does not measure it.");
        if (m_Report.frameTimingHdrpMedianMs <= 0f || m_Report.frameTimingUrpMedianMs <= 0f)
            issues.Add("Frame timing samples are empty.");
        if (m_Report.frameTimingDeltaMs > 0.5f)
            issues.Add($"HDRP default regresses frame time by {m_Report.frameTimingDeltaMs:F3} ms (> 0.5 ms).");

        m_Report.frameTimingPassed = issues.Count == 0;
        m_Report.issues = issues;
        m_Report.passed = issues.Count == 0;
        m_Report.completed = true;
    }

    static float Median(List<float> values)
    {
        if (values.Count == 0)
            return 0f;
        var sorted = new List<float>(values);
        sorted.Sort();
        return sorted[sorted.Count / 2];
    }

    IEnumerator RunPlatformCase(string captureName, PostProcessingBloomCaseResult result)
    {
        m_CameraData.resetHistory = true;
        yield return WaitFrames(ToggleSettleFrames);
        yield return CaptureAndSample(captureName, result);
    }

    void CreateBloomVolume()
    {
        var go = new GameObject("P4 Bloom Volume");
        var volume = go.AddComponent<Volume>();
        volume.isGlobal = true;
        volume.priority = 10f;
        volume.weight = 1f;

        var profile = ScriptableObject.CreateInstance<VolumeProfile>();
        var bloom = profile.Add<Bloom>(true);
        bloom.intensity.Override(1.2f);
        bloom.threshold.Override(0.8f);
        bloom.scatter.Override(0.7f);
        bloom.clamp.Override(65472f);
        bloom.highQualityFiltering.Override(true);
        bloom.maxIterations.Override(6);
        volume.sharedProfile = profile;
    }

    void CreateStackRig()
    {
        var source = GameObject.Find("PP DoF Near Sphere");
        if (source == null)
            throw new InvalidOperationException("The platform scene has no near sphere material for the overlay camera.");

        m_StackRigRoot = new GameObject("P4 Stack Rig");

        var overlayObject = new GameObject("P4 Overlay Camera");
        overlayObject.transform.SetParent(m_StackRigRoot.transform, false);
        overlayObject.transform.SetPositionAndRotation(m_Camera.transform.position, m_Camera.transform.rotation);
        m_OverlayCamera = overlayObject.AddComponent<Camera>();
        m_OverlayCamera.CopyFrom(m_Camera);
        m_OverlayCamera.clearFlags = CameraClearFlags.Depth;
        m_OverlayCamera.cullingMask = 1 << kStackLayer;
        m_OverlayCamera.allowMSAA = false;
        var overlayData = overlayObject.AddComponent<UniversalAdditionalCameraData>();
        overlayData.renderType = CameraRenderType.Overlay;
        overlayData.renderPostProcessing = false;

        m_StackSphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        m_StackSphere.name = "P4 Stack Sphere";
        m_StackSphere.layer = kStackLayer;
        m_StackSphere.transform.SetParent(m_StackRigRoot.transform, false);
        m_StackSphere.transform.position = new Vector3(2.4f, 2.2f, -3f);
        m_StackSphere.transform.localScale = Vector3.one * 0.8f;
        m_StackSphere.GetComponent<Renderer>().sharedMaterial = source.GetComponent<Renderer>().sharedMaterial;

        m_StackRigRoot.SetActive(false);
    }

    void SetStackEnabled(bool enabled)
    {
        if (m_StackRigRoot == null || m_OverlayCamera == null)
            return;

        var stack = m_CameraData.cameraStack;
        if (enabled)
        {
            m_SavedCullingMask = m_Camera.cullingMask;
            m_Camera.cullingMask &= ~(1 << kStackLayer);
            m_StackRigRoot.SetActive(true);
            if (stack != null && !stack.Contains(m_OverlayCamera))
                stack.Add(m_OverlayCamera);
        }
        else
        {
            if (stack != null)
                stack.Remove(m_OverlayCamera);
            m_StackRigRoot.SetActive(false);
            m_Camera.cullingMask = m_SavedCullingMask;
        }
    }

    void CreateUiOverlay()
    {
        m_UiCanvas = new GameObject("P4 UI Canvas");
        var canvas = m_UiCanvas.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        m_UiCanvas.AddComponent<CanvasScaler>();
        m_UiCanvas.AddComponent<GraphicRaycaster>();

        var imageObject = new GameObject("P4 UI Image");
        var rect = imageObject.AddComponent<RectTransform>();
        rect.SetParent(m_UiCanvas.transform, false);
        rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(40f, -40f);
        rect.sizeDelta = new Vector2(240f, 120f);

        var image = imageObject.AddComponent<Image>();
        image.color = new Color(0.9f, 0.1f, 0.1f, 1f);

        m_UiCanvas.SetActive(false);
    }

    void EvaluatePlatform()
    {
        var issues = new List<string>();
        if (!m_Report.renderDocAvailable)
            issues.Add("RenderDoc was not injected.");
        if (!m_Report.useHDRPDefaultEnabled)
            issues.Add("useHDRPEffects is not enabled by default on the renderer data.");

        CheckCase(m_Report.platformDefault, "Default", issues);
        CheckCase(m_Report.platformMsaa, "MSAA", issues);
        CheckCase(m_Report.platformOrtho, "Ortho", issues);
        CheckCase(m_Report.platformStack, "Stack", issues);
        CheckCase(m_Report.platformUi, "UI", issues);
        CheckCase(m_Report.platformRollback, "URP rollback", issues);

        if (m_Report.platformDefault != null && m_Report.platformDefault.centerLuminance <= 0.01f)
            issues.Add("The default frame is black.");
        if (m_Report.platformMsaaMeanDelta >= 0.05f)
            issues.Add("MSAA changed the frame by more than 0.05 mean luminance.");
        if (m_Report.platformOrthoMeanDelta <= 0.0005f)
            issues.Add("The orthographic view did not change the frame.");
        if (m_Report.platformRollbackMeanDelta <= 0.0005f)
            issues.Add("useHDRPEffects=false produced the same frame as the HDRP path.");
        if (m_Report.stackOverlayLuminance <= m_Report.stackBaselineLuminance + 0.02f)
            issues.Add("The overlay camera did not cover the base image.");
        if (m_Report.platformUi != null && (m_Report.uiPixelRed < 140 || m_Report.uiPixelGreen > 90))
            issues.Add("The screen-space UI overlay was not found in the screenshot.");
        if (m_Report.renderTextureDelta > 4)
            issues.Add("Render textures grew during the 120-frame platform leak smoke.");

        m_Report.issues = issues;
        m_Report.passed = issues.Count == 0;
    }

    static void CheckCase(PostProcessingBloomCaseResult result, string label, List<string> issues)
    {
        if (result == null || !result.captureSucceeded)
            issues.Add(label + " capture did not complete.");
        else if (result.nonFinitePixels > 0)
            issues.Add(label + " screenshot has non-finite pixels.");
    }

    static float MeanLuminanceDelta(PostProcessingBloomCaseResult a, PostProcessingBloomCaseResult b)
    {
        if (a == null || b == null || a.pixels == null || b.pixels == null)
            return 0f;

        int width = Mathf.Min(a.width, b.width);
        int height = Mathf.Min(a.height, b.height);
        return MeanLuminanceDelta(a.pixels, b.pixels, width, height);
    }

    static RectInt MakePixelRegion(int cx, int cy, int radius, int width, int height)
    {
        int x = Mathf.Clamp(cx - radius, 0, width - 1);
        int y = Mathf.Clamp(cy - radius, 0, height - 1);
        int w = Mathf.Clamp(cx + radius, 0, width - 1) - x;
        int h = Mathf.Clamp(cy + radius, 0, height - 1) - y;
        return new RectInt(x, y, Mathf.Max(1, w), Mathf.Max(1, h));
    }

    static float MeanLuminance(Color32[] pixels, int width, int height, RectInt region)
    {
        double sum = 0;
        int count = 0;
        for (int y = region.y; y < region.yMax && y < height; y++)
        {
            for (int x = region.x; x < region.xMax && x < width; x++)
            {
                sum += Luminance(pixels[y * width + x]);
                count++;
            }
        }
        return count > 0 ? (float)(sum / count) : 0f;
    }

    IEnumerator RenderCase(bool useHDRP, VignetteMode vignetteMode, string captureName, PostProcessingBloomCaseResult result)
    {
        rendererData.useHDRPEffects = useHDRP;
        SetVignetteMode(vignetteMode);
        m_CameraData.resetHistory = true;
        yield return WaitFrames(ToggleSettleFrames);

        yield return CaptureAndSample(captureName, result);
    }

    IEnumerator CaptureAndSample(string captureName, PostProcessingBloomCaseResult result)
    {
        if (m_RenderDoc != null)
        {
            result.captureTriggered = true;
            int before = (int)m_RenderDoc.GetNumCaptures();
            result.captureCountBefore = before;
            m_RenderDoc.SetCaptureFilePathTemplate(Path.Combine(m_OutputDirectory, captureName));
            m_RenderDoc.TriggerCapture();

            int frames = 0;
            while (m_RenderDoc.GetNumCaptures() == before && frames < 20)
            {
                yield return new WaitForEndOfFrame();
                frames++;
            }

            int after = (int)m_RenderDoc.GetNumCaptures();
            result.captureCountAfter = after;
            result.captureSucceeded = after > before;
            if (result.captureSucceeded)
                result.capture = m_RenderDoc.GetCapturePath((uint)(after - 1));
            else
                m_Log.AppendLine(captureName + ": capture count did not increase.");
        }

        yield return new WaitForEndOfFrame();
        var screenshot = ScreenCapture.CaptureScreenshotAsTexture();
        if (screenshot != null)
        {
            var pngPath = Path.Combine(m_OutputDirectory, captureName + ".png");
            File.WriteAllBytes(pngPath, screenshot.EncodeToPNG());
            result.screenshot = pngPath;
            result.pixels = screenshot.GetPixels32();
            result.width = screenshot.width;
            result.height = screenshot.height;
            Sample(result);
            Destroy(screenshot);
        }
        else
        {
            m_Log.AppendLine(captureName + ": screenshot unavailable.");
        }
    }

    void SetVignetteMode(VignetteMode mode)
    {
        if (m_Vignette == null)
            return;

        m_Vignette.mode.Override(mode);
        if (mode == VignetteMode.Masked)
        {
            m_Vignette.mask.Override(vignetteMask);
            m_Vignette.opacity.Override(1f);
        }
    }

    void Sample(PostProcessingBloomCaseResult result)
    {
        int width = result.width;
        int height = result.height;
        int cx = width / 2;
        int cy = height / 2;

        result.centerLuminance = Luminance(result.pixels[cy * width + cx]);
        result.backgroundLuminance = Luminance(result.pixels[(height - 20) * width + 20]);
        result.edgeLuminance = 0.5f * (
            Luminance(result.pixels[cy * width + 20]) +
            Luminance(result.pixels[cy * width + (width - 21)]));

        float haloMax = 0f;
        float haloSum = 0f;
        int haloCount = 0;
        for (int i = 0; i < 720; i++)
        {
            float angle = i * Mathf.PI * 2f / 720f;
            for (int radius = HaloRadiusMin; radius <= HaloRadiusMax; radius += 10)
            {
                int x = Mathf.Clamp(cx + Mathf.RoundToInt(Mathf.Cos(angle) * radius), 0, width - 1);
                int y = Mathf.Clamp(cy + Mathf.RoundToInt(Mathf.Sin(angle) * radius), 0, height - 1);
                float luminance = Luminance(result.pixels[y * width + x]);
                haloMax = Mathf.Max(haloMax, luminance);
                haloSum += luminance;
                haloCount++;
            }
        }

        result.haloLuminance = haloCount > 0 ? haloSum / haloCount : 0f;
        result.haloMaxLuminance = haloMax;

        int nonFinite = 0;
        foreach (var pixel in result.pixels)
        {
            if (float.IsNaN(pixel.r) || float.IsNaN(pixel.g) || float.IsNaN(pixel.b))
                nonFinite++;
        }
        result.nonFinitePixels = nonFinite;
    }

    void Compare(PostProcessingBloomCaseResult urp, PostProcessingBloomCaseResult hdrp)
    {
        int width = Mathf.Min(urp.width, hdrp.width);
        int height = Mathf.Min(urp.height, hdrp.height);
        int cx = width / 2;
        int cy = height / 2;

        double haloSum = 0;
        int haloCount = 0;
        int haloChanged = 0;
        double imageSum = 0;
        int imageCount = 0;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int index = y * width + x;
                float delta = Mathf.Abs(Luminance(urp.pixels[index]) - Luminance(hdrp.pixels[index]));
                imageSum += delta;
                imageCount++;

                int dx = x - cx;
                int dy = y - cy;
                int radiusSquared = dx * dx + dy * dy;
                if (radiusSquared >= HaloRadiusMin * HaloRadiusMin && radiusSquared <= HaloRadiusMax * HaloRadiusMax)
                {
                    haloSum += delta;
                    haloCount++;
                    if (delta > 1f / 255f)
                        haloChanged++;
                }
            }
        }

        m_Report.imageMeanDelta = imageCount > 0 ? (float)(imageSum / imageCount) : 0f;
        m_Report.haloMeanDelta = haloCount > 0 ? (float)(haloSum / haloCount) : 0f;
        m_Report.haloChangedPixels = haloChanged;
        m_Report.haloPixelCount = haloCount;
    }

    void Evaluate()
    {
        var issues = new List<string>();
        if (!m_Report.renderDocAvailable)
            issues.Add("RenderDoc was not injected.");
        if (m_Report.urp == null || !m_Report.urp.captureSucceeded)
            issues.Add("URP bloom capture did not complete.");
        if (m_Report.hdrp == null || !m_Report.hdrp.captureSucceeded)
            issues.Add("HDRP bloom capture did not complete.");
        if (m_Report.hdrpMasked == null || !m_Report.hdrpMasked.captureSucceeded)
            issues.Add("HDRP masked vignette capture did not complete.");
        if (m_Report.urp != null && m_Report.urp.nonFinitePixels > 0)
            issues.Add("URP screenshot has non-finite pixels.");
        if (m_Report.hdrp != null && m_Report.hdrp.nonFinitePixels > 0)
            issues.Add("HDRP screenshot has non-finite pixels.");
        if (m_Report.hdrpMasked != null && m_Report.hdrpMasked.nonFinitePixels > 0)
            issues.Add("HDRP masked screenshot has non-finite pixels.");
        if (m_Report.hdrp != null && m_Report.hdrp.haloLuminance <= m_Report.hdrp.backgroundLuminance + 0.001f)
            issues.Add("HDRP bloom halo is not above the background.");
        if (m_Report.urp != null && m_Report.urp.haloLuminance <= m_Report.urp.backgroundLuminance + 0.001f)
            issues.Add("URP bloom halo is not above the background.");
        if (m_Report.renderTextureDelta > 4)
            issues.Add("Render textures grew during the 120-frame HDRP leak smoke.");

        m_Report.issues = issues;
        m_Report.passed = issues.Count == 0;
    }

    void WriteOutputs()
    {
        m_Report.log = m_Log.ToString();
        File.WriteAllText(Path.Combine(m_OutputDirectory, "Report.json"), JsonUtility.ToJson(m_Report, true));
        File.WriteAllText(Path.Combine(m_OutputDirectory, "Player.log.txt"), m_Report.log);
        m_Log.AppendLine("report written to " + m_OutputDirectory);
    }

    IEnumerator WaitFrames(int frames)
    {
        for (int i = 0; i < frames; i++)
            yield return new WaitForEndOfFrame();
    }

    static int CountRenderTextures()
    {
        return Resources.FindObjectsOfTypeAll<RenderTexture>().Length;
    }

    static float Luminance(Color32 color)
    {
        return (0.2126f * color.r + 0.7152f * color.g + 0.0722f * color.b) / 255f;
    }

    static PostProcessingVerificationMode ResolveMode(PostProcessingVerificationMode fallback)
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "-pp-mode" && Enum.TryParse(args[i + 1], true, out PostProcessingVerificationMode parsed))
                return parsed;
        }

        return fallback;
    }

    string ResolveOutputPath()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "-pp-bloom-out")
                return Path.GetFullPath(args[i + 1]);
        }

        return Path.Combine(Application.persistentDataPath, "PostProcessingBloom");
    }

    sealed class RenderDocApi
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate void SetCaptureFilePathTemplateDelegate(
            [MarshalAs(UnmanagedType.LPStr)] string pathTemplate);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate uint GetNumCapturesDelegate();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate uint GetCaptureDelegate(uint index, byte[] filename, ref uint pathLength, out ulong timestamp);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate void TriggerCaptureDelegate();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int GetApiDelegate(uint version, out IntPtr apiPointers);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate void GetVersionDelegate(out int major, out int minor, out int patch);

        [DllImport("kernel32", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern IntPtr GetModuleHandle(string moduleName);

        [DllImport("kernel32", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern IntPtr GetProcAddress(IntPtr module, string procName);

        [StructLayout(LayoutKind.Sequential)]
        struct ApiTable
        {
            public IntPtr GetAPIVersion;
            public IntPtr SetCaptureOptionU32;
            public IntPtr SetCaptureOptionF32;
            public IntPtr GetCaptureOptionU32;
            public IntPtr GetCaptureOptionF32;
            public IntPtr SetFocusToggleKeys;
            public IntPtr SetCaptureKeys;
            public IntPtr GetOverlayBits;
            public IntPtr MaskOverlayBits;
            public IntPtr Shutdown;
            public IntPtr UnloadCrashHandler;
            public IntPtr SetCaptureFilePathTemplate;
            public IntPtr GetCaptureFilePathTemplate;
            public IntPtr GetNumCaptures;
            public IntPtr GetCapture;
            public IntPtr TriggerCapture;
            public IntPtr IsTargetControlConnected;
            public IntPtr LaunchReplayUI;
            public IntPtr SetActiveWindow;
            public IntPtr StartFrameCapture;
            public IntPtr IsFrameCapturing;
            public IntPtr EndFrameCapture;
        }

        const uint ApiVersion = 10600;

        SetCaptureFilePathTemplateDelegate m_SetTemplate;
        GetNumCapturesDelegate m_GetNumCaptures;
        GetCaptureDelegate m_GetCapture;
        TriggerCaptureDelegate m_TriggerCapture;

        public string Version { get; private set; } = "unavailable";

        public static RenderDocApi Load(string outputDirectory, StringBuilder log)
        {
            var module = GetModuleHandle("renderdoc.dll");
            if (module == IntPtr.Zero)
            {
                log.AppendLine("renderdoc.dll not loaded; run the player through renderdoccmd capture.");
                return null;
            }

            var getApiAddress = GetProcAddress(module, "RENDERDOC_GetAPI");
            if (getApiAddress == IntPtr.Zero)
                throw new InvalidOperationException("renderdoc.dll has no RENDERDOC_GetAPI export.");
            var getApi = Marshal.GetDelegateForFunctionPointer<GetApiDelegate>(getApiAddress);
            if (getApi(ApiVersion, out var apiPointers) == 0 || apiPointers == IntPtr.Zero)
                throw new InvalidOperationException("RENDERDOC_GetAPI rejected version 1.6.0.");

            var table = Marshal.PtrToStructure<ApiTable>(apiPointers);
            var api = new RenderDocApi
            {
                m_SetTemplate = Marshal.GetDelegateForFunctionPointer<SetCaptureFilePathTemplateDelegate>(
                    table.SetCaptureFilePathTemplate),
                m_GetNumCaptures = Marshal.GetDelegateForFunctionPointer<GetNumCapturesDelegate>(
                    table.GetNumCaptures),
                m_GetCapture = Marshal.GetDelegateForFunctionPointer<GetCaptureDelegate>(
                    table.GetCapture),
                m_TriggerCapture = Marshal.GetDelegateForFunctionPointer<TriggerCaptureDelegate>(
                    table.TriggerCapture),
            };
            var version = Marshal.GetDelegateForFunctionPointer<GetVersionDelegate>(table.GetAPIVersion);
            version(out var major, out var minor, out var patch);
            api.Version = $"{major}.{minor}.{patch}";
            log.AppendLine("renderdoc api " + api.Version + " output=" + outputDirectory);
            return api;
        }

        public void SetCaptureFilePathTemplate(string pathTemplate)
        {
            m_SetTemplate(pathTemplate.Replace('\\', '/'));
        }

        public uint GetNumCaptures()
        {
            return m_GetNumCaptures();
        }

        public void TriggerCapture()
        {
            m_TriggerCapture();
        }

        public string GetCapturePath(uint index)
        {
            var buffer = new byte[1024];
            uint length = (uint)buffer.Length;
            if (m_GetCapture(index, buffer, ref length, out _) == 0)
                return string.Empty;
            var count = (int)Math.Min(length, (uint)buffer.Length);
            return Encoding.UTF8.GetString(buffer, 0, count).TrimEnd('\0');
        }
    }
}

[Serializable]
public sealed class PostProcessingBloomPlayerReport
{
    public string utcTimestamp;
    public string unityVersion;
    public string graphicsDeviceName;
    public string graphicsDeviceType;
    public string outputDirectory;
    public string pipeline;
    public string renderer;
    public string mode;
    public bool renderDocAvailable;
    public string renderDocVersion;
    public PostProcessingBloomCaseResult urp;
    public PostProcessingBloomCaseResult hdrp;
    public PostProcessingBloomCaseResult hdrpMasked;
    public PostProcessingBloomCaseResult dofOff;
    public PostProcessingBloomCaseResult dofUrp;
    public PostProcessingBloomCaseResult dofHdrp;
    public bool useHDRPDefaultEnabled;
    public PostProcessingBloomCaseResult platformDefault;
    public PostProcessingBloomCaseResult platformMsaa;
    public PostProcessingBloomCaseResult platformOrtho;
    public PostProcessingBloomCaseResult platformStack;
    public PostProcessingBloomCaseResult platformUi;
    public PostProcessingBloomCaseResult platformRollback;
    public float platformMsaaMeanDelta;
    public float platformOrthoMeanDelta;
    public float platformRollbackMeanDelta;
    public float stackOverlayLuminance;
    public float stackBaselineLuminance;
    public int uiPixelRed;
    public int uiPixelGreen;
    public int uiPixelBlue;
    public float dofFarSharpnessOff;
    public float dofFarSharpnessHdrp;
    public float dofNearSharpnessOff;
    public float dofNearSharpnessHdrp;
    public float dofImageMeanDelta;
    public float dofOffHdrpMeanDelta;
    public float imageMeanDelta;
    public float haloMeanDelta;
    public int haloChangedPixels;
    public int haloPixelCount;
    public int renderTexturesBeforeLeak;
    public int renderTexturesAfterLeak;
    public int renderTextureDelta;
    public long managedMemoryBeforeLeak;
    public long managedMemoryAfterLeak;
    public int frameTimingVsync;
    public int frameTimingWidth;
    public int frameTimingHeight;
    public bool frameTimingHdrpEligible;
    public float frameTimingHdrpMedianMs;
    public float frameTimingUrpMedianMs;
    public float frameTimingDeltaMs;
    public bool frameTimingPassed;
    public List<PostProcessingFrameTimingRound> frameTimingRounds;
    public bool passed;
    public bool completed;
    public string error;
    public List<string> issues;
    public string log;
}

[Serializable]
public sealed class PostProcessingFrameTimingRound
{
    public string name;
    public int round;
    public int order;
    public float medianMs;
    public float meanMs;
    public float p95Ms;
}

[Serializable]
public sealed class PostProcessingBloomCaseResult
{
    public string name;
    public bool captureTriggered;
    public bool captureSucceeded;
    public int captureCountBefore;
    public int captureCountAfter;
    public string capture;
    public string screenshot;
    public int width;
    public int height;
    public float centerLuminance;
    public float haloLuminance;
    public float haloMaxLuminance;
    public float backgroundLuminance;
    public float edgeLuminance;
    public int nonFinitePixels;

    [NonSerialized] public Color32[] pixels;
}
