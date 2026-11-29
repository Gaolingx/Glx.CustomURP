using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Before Refraction verification in a standalone D3D11 player. The same green transparent panel is
// rendered once in the main transparent queue and once in HDRP's Before Refraction band. The floor is
// a smooth dielectric with SSR, so only the second frame should show the panel in its reflection.
// Both configurations are captured with RenderDoc's in-application API and measured on the player
// backbuffer; the .rdc files are then cross-checked with the MCP pixel tools.
public sealed class ScreenSpaceLightingPreRefractionPlayerVerification : MonoBehaviour
{
    public UniversalRenderPipelineAsset pipelineAsset;
    public VolumeProfile volumeProfile;
    public Renderer panelRenderer;
    public Material panelMaterial;
    public Renderer floorRenderer;

    const int RenderWidth = 1280;
    const int RenderHeight = 720;
    const int WarmupFrames = 20;
    const int BottomFractionPercent = 100;

    readonly StringBuilder m_Log = new StringBuilder();
    readonly PreRefractionPlayerReport m_Report = new PreRefractionPlayerReport();

    Material m_PanelInstance;
    Volume m_Volume;
    VolumeProfile m_ProfileInstance;
    RenderDocApi m_RenderDoc;
    string m_OutputDirectory;
    Capture m_Main;
    Capture m_Pre;

    sealed class Capture
    {
        public string name;
        public int queue;
        public string screenshot;
        public string rdc;
        public float greenMean;
        public int greenPixels;
        public Color32[] pixels;
    }

    void Awake()
    {
        m_OutputDirectory = ResolveOutputPath();
        Directory.CreateDirectory(m_OutputDirectory);
        Screen.SetResolution(RenderWidth, RenderHeight, FullScreenMode.Windowed);

        GraphicsSettings.defaultRenderPipeline = pipelineAsset;
        QualitySettings.renderPipeline = pipelineAsset;

        if (panelRenderer == null || panelMaterial == null)
            throw new InvalidOperationException("The verification scene has no panel.");

        m_PanelInstance = new Material(panelMaterial);
        m_PanelInstance.SetColor("_BaseColor", new Color(0.04f, 0.95f, 0.12f, 0.8f));
        m_PanelInstance.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m_PanelInstance.SetFloat("_Surface", 1f);
        m_PanelInstance.SetFloat("_Blend", 0f);
        m_PanelInstance.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        m_PanelInstance.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        m_PanelInstance.SetFloat("_ZWrite", 0f);
        panelRenderer.sharedMaterial = m_PanelInstance;

        if (floorRenderer != null)
        {
            var floor = new Material(floorRenderer.sharedMaterial);
            floor.SetFloat("_Metallic", 1f);
            floor.SetFloat("_Smoothness", 1f);
            floorRenderer.sharedMaterial = floor;
        }

        m_Volume = FindObjectOfType<Volume>();
        if (m_Volume == null)
            throw new InvalidOperationException("The verification scene has no volume.");
        m_ProfileInstance = ScriptableObject.Instantiate(volumeProfile);
        m_ProfileInstance.name = volumeProfile.name + " (PreRefraction Player)";
        foreach (var component in m_ProfileInstance.components)
            component.active = false;
        var ssr = m_ProfileInstance.components.OfType<ScreenSpaceReflection>().FirstOrDefault();
        if (ssr == null)
            throw new InvalidOperationException("The verification profile has no ScreenSpaceReflection override.");
        ssr.active = true;
        ssr.enabled.Override(true);
        ssr.enabledTransparent.Override(false);
        ssr.minSmoothness.Override(0.05f);
        ssr.smoothnessFadeStart.Override(0.1f);
        ssr.rayMaxIterations.Override(48);
        ssr.screenFadeDistance.Override(0.1f);
        ssr.reflectSky.Override(true);
        ssr.usedAlgorithm.Override(ScreenSpaceReflectionAlgorithm.Approximation);
        m_Volume.sharedProfile = m_ProfileInstance;

        DynamicGI.UpdateEnvironment();
    }

    IEnumerator Start()
    {
        m_Report.utcTimestamp = DateTime.UtcNow.ToString("O");
        m_Report.unityVersion = Application.unityVersion;
        m_Report.graphicsDeviceName = SystemInfo.graphicsDeviceName;
        m_Report.graphicsDeviceType = SystemInfo.graphicsDeviceType.ToString();
        m_Report.outputDirectory = m_OutputDirectory;
        m_Report.passed = false;

        yield return RunSafely(RunVerification());
        WriteOutputs();
        Application.Quit(m_Report.completed && m_Report.passed ? 0 : 1);
    }

    IEnumerator RunSafely(IEnumerator inner)
    {
        while (true)
        {
            object current;
            try
            {
                if (!inner.MoveNext())
                    yield break;
                current = inner.Current;
            }
            catch (Exception exception)
            {
                m_Report.error = exception.ToString();
                m_Log.AppendLine(exception.ToString());
                yield break;
            }

            yield return current;
        }
    }

    IEnumerator RunVerification()
    {
        m_RenderDoc = RenderDocApi.Load(m_OutputDirectory, m_Log);
        m_Report.renderDocAvailable = m_RenderDoc != null;
        m_Report.renderDocVersion = m_RenderDoc != null ? m_RenderDoc.Version : "unavailable";
        m_Log.AppendLine("renderDoc=" + m_Report.renderDocVersion);

        yield return WaitFrames(8);
        m_Main = new Capture { name = "Main", queue = (int)RenderQueue.Transparent };
        m_Pre = new Capture { name = "BeforeRefraction", queue = 2750 };

        yield return RunConfig(m_Main);
        yield return RunConfig(m_Pre);

        var imagePassed = Compare();
        var capturesPassed = m_Main.rdc.Length > 0 && m_Pre.rdc.Length > 0;
        m_Report.imagePassed = imagePassed;
        m_Report.capturesPassed = capturesPassed;
        m_Report.passed = imagePassed && capturesPassed;
        m_Report.completed = true;
    }

    IEnumerator RunConfig(Capture capture)
    {
        m_PanelInstance.renderQueue = capture.queue;
        yield return WaitFrames(WarmupFrames);
        yield return new WaitForEndOfFrame();

        var texture = ScreenCapture.CaptureScreenshotAsTexture();
        capture.screenshot = Path.Combine(m_OutputDirectory, $"Prerf_{capture.name}.png");
        File.WriteAllBytes(capture.screenshot, texture.EncodeToPNG());
        capture.pixels = texture.GetPixels32();
        Destroy(texture);

        yield return CaptureWithRenderDoc(capture);
        Measure(capture);
        m_Log.AppendLine($"config={capture.name} queue={capture.queue} greenMean={capture.greenMean:F4} greenPixels={capture.greenPixels} rdc={capture.rdc}");
    }

    IEnumerator CaptureWithRenderDoc(Capture capture)
    {
        if (m_RenderDoc == null)
            yield break;

        m_RenderDoc.SetCaptureFilePathTemplate(Path.Combine(m_OutputDirectory, "Prerf_" + capture.name));
        var before = m_RenderDoc.GetNumCaptures();
        m_RenderDoc.TriggerCapture();
        for (var i = 0; i < 12 && m_RenderDoc.GetNumCaptures() <= before; i++)
            yield return new WaitForEndOfFrame();
        var after = m_RenderDoc.GetNumCaptures();
        capture.rdc = after > before ? m_RenderDoc.GetCapturePath(after - 1) : string.Empty;
    }

    void Measure(Capture capture)
    {
        var bandHeight = Mathf.Max(1, RenderHeight * BottomFractionPercent / 100);
        var sum = 0f;
        var count = 0;
        for (var y = 0; y < bandHeight; y++)
        {
            for (var x = 0; x < RenderWidth; x++)
            {
                var color = capture.pixels[y * RenderWidth + x];
                var green = (color.g - Mathf.Max(color.r, color.b)) / 255f;
                sum += green;
                if (green > 0.04f)
                    count++;
            }
        }
        capture.greenMean = sum / (bandHeight * RenderWidth);
        capture.greenPixels = count;
    }

    bool Compare()
    {
        if (m_Main.pixels == null || m_Pre.pixels == null)
            return false;

        var bandHeight = Mathf.Max(1, RenderHeight * BottomFractionPercent / 100);
        var bestDelta = float.MinValue;
        var bestX = 0;
        var bestY = 0;
        for (var y = 0; y < bandHeight; y++)
        {
            for (var x = 0; x < RenderWidth; x++)
            {
                var index = y * RenderWidth + x;
                var mainColor = m_Main.pixels[index];
                var preColor = m_Pre.pixels[index];
                var mainGreen = (mainColor.g - Mathf.Max(mainColor.r, mainColor.b)) / 255f;
                var preGreen = (preColor.g - Mathf.Max(preColor.r, preColor.b)) / 255f;
                var delta = preGreen - mainGreen;
                if (delta > bestDelta)
                {
                    bestDelta = delta;
                    bestX = x;
                    bestY = y;
                }
            }
        }

        m_Report.mainGreenMean = m_Main.greenMean;
        m_Report.preGreenMean = m_Pre.greenMean;
        m_Report.mainGreenPixels = m_Main.greenPixels;
        m_Report.preGreenPixels = m_Pre.greenPixels;
        m_Report.bestGreenDelta = bestDelta;
        m_Report.bestPixelX = bestX;
        m_Report.bestPixelYFromBottom = bestY;
        m_Report.bestPixelYFromTop = RenderHeight - 1 - bestY;
        var mainBest = m_Main.pixels[bestY * RenderWidth + bestX];
        var preBest = m_Pre.pixels[bestY * RenderWidth + bestX];
        m_Report.mainBestPixel = new[] { (int)mainBest.r, (int)mainBest.g, (int)mainBest.b, (int)mainBest.a };
        m_Report.preBestPixel = new[] { (int)preBest.r, (int)preBest.g, (int)preBest.b, (int)preBest.a };

        return m_Pre.greenMean > m_Main.greenMean + 0.005f &&
               m_Pre.greenPixels > m_Main.greenPixels + 50 &&
               bestDelta > 0.1f;
    }

    IEnumerator WaitFrames(int frames)
    {
        for (var i = 0; i < frames; i++)
            yield return new WaitForEndOfFrame();
    }

    void WriteOutputs()
    {
        m_Report.mainScreenshot = m_Main != null ? m_Main.screenshot : string.Empty;
        m_Report.preScreenshot = m_Pre != null ? m_Pre.screenshot : string.Empty;
        m_Report.mainCapture = m_Main != null ? m_Main.rdc : string.Empty;
        m_Report.preCapture = m_Pre != null ? m_Pre.rdc : string.Empty;
        File.WriteAllText(Path.Combine(m_OutputDirectory, "PrerfPlayerReport.json"), JsonUtility.ToJson(m_Report, true));
        m_Log.Insert(0, $"completed={m_Report.completed} passed={m_Report.passed}\n");
        File.WriteAllText(Path.Combine(m_OutputDirectory, "PrerfPlayer.log"), m_Log.ToString());
        if (!string.IsNullOrEmpty(m_Report.error))
            Debug.LogError(m_Report.error);
    }

    static string ResolveOutputPath()
    {
        var args = Environment.GetCommandLineArgs();
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "-ssl-prerf-out")
                return args[i + 1];
        }
        return Path.Combine(Application.persistentDataPath, "SslPreRefractionPlayer");
    }
}

[Serializable]
public sealed class PreRefractionPlayerReport
{
    public string utcTimestamp;
    public string unityVersion;
    public string graphicsDeviceName;
    public string graphicsDeviceType;
    public string outputDirectory;
    public bool renderDocAvailable;
    public string renderDocVersion;
    public bool imagePassed;
    public bool capturesPassed;
    public bool passed;
    public bool completed;
    public string error;
    public string mainScreenshot;
    public string preScreenshot;
    public string mainCapture;
    public string preCapture;
    public float mainGreenMean;
    public float preGreenMean;
    public int mainGreenPixels;
    public int preGreenPixels;
    public float bestGreenDelta;
    public int bestPixelX;
    public int bestPixelYFromBottom;
    public int bestPixelYFromTop;
    public int[] mainBestPixel;
    public int[] preBestPixel;
}

internal sealed class RenderDocApi
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void SetCaptureFilePathTemplateDelegate([MarshalAs(UnmanagedType.LPStr)] string pathTemplate);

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
            m_SetTemplate = Marshal.GetDelegateForFunctionPointer<SetCaptureFilePathTemplateDelegate>(table.SetCaptureFilePathTemplate),
            m_GetNumCaptures = Marshal.GetDelegateForFunctionPointer<GetNumCapturesDelegate>(table.GetNumCaptures),
            m_GetCapture = Marshal.GetDelegateForFunctionPointer<GetCaptureDelegate>(table.GetCapture),
            m_TriggerCapture = Marshal.GetDelegateForFunctionPointer<TriggerCaptureDelegate>(table.TriggerCapture),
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
