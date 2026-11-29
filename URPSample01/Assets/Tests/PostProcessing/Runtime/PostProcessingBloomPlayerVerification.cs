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

// P0b Bloom verification in a standalone player. One executable renders the same scene with
// UniversalRendererData.useHDRPEffects off (URP bloom) and on (HDRP bloom), triggers one
// RenderDoc capture per case through the in-application API, and records PNG/metric evidence.
public sealed class PostProcessingBloomPlayerVerification : MonoBehaviour
{
    public UniversalRenderPipelineAsset pipelineAsset;
    public UniversalRendererData rendererData;
    public VolumeProfile volumeProfile;
    public Texture2D vignetteMask;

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
        m_Report.utcTimestamp = DateTime.UtcNow.ToString("O");
        m_Report.unityVersion = Application.unityVersion;
        m_Report.graphicsDeviceName = SystemInfo.graphicsDeviceName;
        m_Report.graphicsDeviceType = SystemInfo.graphicsDeviceType.ToString();
        m_Report.outputDirectory = m_OutputDirectory;
        m_Report.pipeline = pipelineAsset != null ? pipelineAsset.name : "missing";
        m_Report.renderer = rendererData != null ? rendererData.name : "missing";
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

    IEnumerator RenderCase(bool useHDRP, VignetteMode vignetteMode, string captureName, PostProcessingBloomCaseResult result)
    {
        rendererData.useHDRPEffects = useHDRP;
        SetVignetteMode(vignetteMode);
        m_CameraData.resetHistory = true;
        yield return WaitFrames(ToggleSettleFrames);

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
    public bool renderDocAvailable;
    public string renderDocVersion;
    public PostProcessingBloomCaseResult urp;
    public PostProcessingBloomCaseResult hdrp;
    public PostProcessingBloomCaseResult hdrpMasked;
    public float imageMeanDelta;
    public float haloMeanDelta;
    public int haloChangedPixels;
    public int haloPixelCount;
    public int renderTexturesBeforeLeak;
    public int renderTexturesAfterLeak;
    public int renderTextureDelta;
    public long managedMemoryBeforeLeak;
    public long managedMemoryAfterLeak;
    public bool passed;
    public bool completed;
    public string error;
    public List<string> issues;
    public string log;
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
