using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Builds the D3D11 player used by the P0b Bloom A/B and RenderDoc dispatch check.
// The player toggles UniversalRendererData.useHDRPEffects at runtime, so one executable
// produces the URP and HDRP bloom frames from the same camera and scene.
public static class PostProcessingBloomPlayerSetup
{
    const string ScenePath = "Assets/Tests/PostProcessing/Scenes/PostProcessingBloomPlayer.unity";
    const string PipelinePath = "Assets/Settings/URP-HighFidelity.asset";
    const string RendererPath = "Assets/Settings/URP-HighFidelity-Renderer.asset";
    const string ProfilePath = "Assets/Tests/PostProcessing/Profiles/PostProcessingBloomProfile.asset";
    const string MaterialRoot = "Assets/Tests/PostProcessing/Materials";
    const string OutputRoot = "PLAN/TODO/26-PP-Improve/validation/p1/Player";

    const string DofScenePath = "Assets/Tests/PostProcessing/Scenes/PostProcessingDofPlayer.unity";
    const string DofProfilePath = "Assets/Tests/PostProcessing/Profiles/PostProcessingDofProfile.asset";
    const string DofOutputRoot = "PLAN/TODO/26-PP-Improve/validation/p3/Player";

    const string PlatformScenePath = "Assets/Tests/PostProcessing/Scenes/PostProcessingPlatformPlayer.unity";
    const string PlatformOutputRoot = "PLAN/TODO/26-PP-Improve/validation/p4/Player";

    [MenuItem("Tests/Post Processing/Create Bloom Player Scene")]
    public static void CreateScene()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        RenderSettings.skybox = null;
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.02f, 0.02f, 0.025f);
        RenderSettings.fog = false;

        var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(PipelinePath);
        var rendererData = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(RendererPath);
        if (pipeline == null || rendererData == null)
            throw new InvalidOperationException("URP-HighFidelity pipeline or renderer data is missing.");

        var profile = CreateProfile();
        var vignetteMask = CreateVignetteMask();
        var vignette = profile.TryGet<Vignette>(out var existingVignette) ? existingVignette : null;
        if (vignette != null)
        {
            vignette.mask.Override(vignetteMask);
            EditorUtility.SetDirty(vignette);
        }

        var floorMaterial = CreateLitMaterial(
            MaterialRoot + "/PostProcessingBloomFloor.mat", "PostProcessingBloomFloor",
            new Color(0.03f, 0.03f, 0.035f), 0f, 0.2f, false, Color.black);
        var emissiveMaterial = CreateLitMaterial(
            MaterialRoot + "/PostProcessingBloomEmissive.mat", "PostProcessingBloomEmissive",
            new Color(0.02f, 0.02f, 0.02f), 0f, 0.5f, true, new Color(12f, 6f, 1f));

        var cameraObject = new GameObject("PP Bloom Camera");
        cameraObject.tag = "MainCamera";
        cameraObject.transform.SetPositionAndRotation(new Vector3(0f, 1.5f, -6f), Quaternion.identity);
        var camera = cameraObject.AddComponent<Camera>();
        camera.fieldOfView = 60f;
        camera.nearClipPlane = 0.1f;
        camera.farClipPlane = 100f;
        camera.allowHDR = true;
        camera.allowMSAA = false;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = Color.black;
        var cameraData = cameraObject.AddComponent<UniversalAdditionalCameraData>();
        cameraData.renderPostProcessing = true;
        cameraData.antialiasing = AntialiasingMode.None;
        cameraData.renderShadows = false;

        var lightObject = new GameObject("PP Bloom Directional Light");
        var directional = lightObject.AddComponent<Light>();
        directional.type = LightType.Directional;
        directional.color = new Color(1f, 0.95f, 0.9f);
        directional.intensity = 1f;
        directional.shadows = LightShadows.None;
        lightObject.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
        RenderSettings.sun = directional;

        var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        sphere.name = "PP Bloom Emissive Sphere";
        sphere.transform.position = new Vector3(0f, 1.5f, 0f);
        sphere.transform.localScale = Vector3.one * 1.5f;
        sphere.GetComponent<Renderer>().sharedMaterial = emissiveMaterial;

        var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
        floor.name = "PP Bloom Floor";
        floor.transform.position = Vector3.zero;
        floor.transform.localScale = new Vector3(20f, 1f, 20f);
        floor.GetComponent<Renderer>().sharedMaterial = floorMaterial;

        var volumeObject = new GameObject("PP Bloom Volume");
        var volume = volumeObject.AddComponent<Volume>();
        volume.isGlobal = true;
        volume.priority = 0f;
        volume.sharedProfile = profile;

        var rigObject = new GameObject("PP Bloom Player Verification");
        var verification = rigObject.AddComponent<PostProcessingBloomPlayerVerification>();
        verification.pipelineAsset = pipeline;
        verification.rendererData = rendererData;
        verification.volumeProfile = profile;
        verification.vignetteMask = vignetteMask;

        Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
        EditorSceneManager.SaveScene(scene, ScenePath);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("Post-processing Bloom player scene created at " + ScenePath);
    }

    [MenuItem("Tests/Post Processing/Build Bloom Player")]
    public static void BuildPlayer()
    {
        CreateScene();

        var projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        var outputDirectory = Path.Combine(projectRoot, OutputRoot);
        Directory.CreateDirectory(outputDirectory);
        var executablePath = Path.Combine(outputDirectory, "PostProcessingBloomPlayer.exe");

        var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(PipelinePath);
        var options = new BuildPlayerOptions
        {
            scenes = new[] { ScenePath },
            locationPathName = executablePath,
            target = BuildTarget.StandaloneWindows64,
            targetGroup = BuildTargetGroup.Standalone,
            options = BuildOptions.Development,
        };

        var previousApis = PlayerSettings.GetGraphicsAPIs(BuildTarget.StandaloneWindows64);
        var previousFullScreenMode = PlayerSettings.fullScreenMode;
        var previousWidth = PlayerSettings.defaultScreenWidth;
        var previousHeight = PlayerSettings.defaultScreenHeight;
        var previousPipeline = GraphicsSettings.defaultRenderPipeline;
        var previousQualityPipeline = QualitySettings.renderPipeline;
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 1280;
        PlayerSettings.defaultScreenHeight = 720;

        BuildReport report;
        try
        {
            GraphicsSettings.defaultRenderPipeline = pipeline;
            QualitySettings.renderPipeline = pipeline;
            report = BuildPipeline.BuildPlayer(options);
        }
        finally
        {
            GraphicsSettings.defaultRenderPipeline = previousPipeline;
            QualitySettings.renderPipeline = previousQualityPipeline;
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, previousApis);
            PlayerSettings.fullScreenMode = previousFullScreenMode;
            PlayerSettings.defaultScreenWidth = previousWidth;
            PlayerSettings.defaultScreenHeight = previousHeight;
        }

        var summary = report.summary;
        var summaryJson = JsonUtility.ToJson(new PostProcessingBloomBuildSummary
        {
            result = summary.result.ToString(),
            totalErrors = summary.totalErrors,
            totalWarnings = summary.totalWarnings,
            totalSizeBytes = (long)summary.totalSize,
            totalTimeSeconds = summary.totalTime.TotalSeconds,
            executablePath = executablePath,
            graphicsDeviceType = GraphicsDeviceType.Direct3D11.ToString(),
            unityVersion = Application.unityVersion,
        }, true);
        File.WriteAllText(Path.Combine(outputDirectory, "PostProcessingBloomBuildSummary.json"), summaryJson);

        Debug.Log($"Post-processing Bloom player build: {summary.result} errors={summary.totalErrors} path={executablePath}");
        EditorApplication.Exit(summary.result == BuildResult.Succeeded && summary.totalErrors == 0 ? 0 : 1);
    }

    [MenuItem("Tests/Post Processing/Create DoF Player Scene")]
    public static void CreateDofScene()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        RenderSettings.skybox = null;
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.02f, 0.02f, 0.025f);
        RenderSettings.fog = false;

        var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(PipelinePath);
        var rendererData = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(RendererPath);
        if (pipeline == null || rendererData == null)
            throw new InvalidOperationException("URP-HighFidelity pipeline or renderer data is missing.");

        var profile = CreateDofProfile();
        var floorMaterial = CreateLitMaterial(
            MaterialRoot + "/PostProcessingBloomFloor.mat", "PostProcessingBloomFloor",
            new Color(0.03f, 0.03f, 0.035f), 0f, 0.2f, false, Color.black);
        var focusMaterial = CreateLitMaterial(
            MaterialRoot + "/PostProcessingBloomEmissive.mat", "PostProcessingBloomEmissive",
            new Color(0.02f, 0.02f, 0.02f), 0f, 0.5f, true, new Color(12f, 6f, 1f));
        var nearMaterial = CreateLitMaterial(
            MaterialRoot + "/PostProcessingDofNear.mat", "PostProcessingDofNear",
            new Color(0.02f, 0.02f, 0.02f), 0f, 0.5f, true, new Color(5f, 5f, 5f));
        var farMaterial = CreateLitMaterial(
            MaterialRoot + "/PostProcessingDofFar.mat", "PostProcessingDofFar",
            new Color(0.02f, 0.02f, 0.02f), 0f, 0.5f, true, new Color(4f, 4f, 7f));

        var cameraObject = new GameObject("PP DoF Camera");
        cameraObject.tag = "MainCamera";
        cameraObject.transform.SetPositionAndRotation(new Vector3(0f, 1.5f, -6f), Quaternion.identity);
        var camera = cameraObject.AddComponent<Camera>();
        camera.fieldOfView = 60f;
        camera.nearClipPlane = 0.1f;
        camera.farClipPlane = 100f;
        camera.allowHDR = true;
        camera.allowMSAA = false;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = Color.black;
        var cameraData = cameraObject.AddComponent<UniversalAdditionalCameraData>();
        cameraData.renderPostProcessing = true;
        cameraData.antialiasing = AntialiasingMode.None;
        cameraData.renderShadows = false;

        var lightObject = new GameObject("PP DoF Directional Light");
        var directional = lightObject.AddComponent<Light>();
        directional.type = LightType.Directional;
        directional.color = new Color(1f, 0.95f, 0.9f);
        directional.intensity = 1f;
        directional.shadows = LightShadows.None;
        lightObject.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
        RenderSettings.sun = directional;

        var focusSphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        focusSphere.name = "PP DoF Focus Sphere";
        focusSphere.transform.position = new Vector3(0f, 1.5f, 0f);
        focusSphere.transform.localScale = Vector3.one * 1.2f;
        focusSphere.GetComponent<Renderer>().sharedMaterial = focusMaterial;

        var nearSphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        nearSphere.name = "PP DoF Near Sphere";
        nearSphere.transform.position = new Vector3(1.2f, 1.2f, -4f);
        nearSphere.transform.localScale = Vector3.one * 0.8f;
        nearSphere.GetComponent<Renderer>().sharedMaterial = nearMaterial;

        var farSphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        farSphere.name = "PP DoF Far Sphere";
        farSphere.transform.position = new Vector3(-1.5f, 1.8f, -20f);
        farSphere.transform.localScale = Vector3.one * 1.6f;
        farSphere.GetComponent<Renderer>().sharedMaterial = farMaterial;

        var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
        floor.name = "PP DoF Floor";
        floor.transform.position = Vector3.zero;
        floor.transform.localScale = new Vector3(20f, 1f, 20f);
        floor.GetComponent<Renderer>().sharedMaterial = floorMaterial;

        var volumeObject = new GameObject("PP DoF Volume");
        var volume = volumeObject.AddComponent<Volume>();
        volume.isGlobal = true;
        volume.priority = 0f;
        volume.sharedProfile = profile;

        var rigObject = new GameObject("PP DoF Player Verification");
        var verification = rigObject.AddComponent<PostProcessingBloomPlayerVerification>();
        verification.mode = PostProcessingVerificationMode.DepthOfField;
        verification.pipelineAsset = pipeline;
        verification.rendererData = rendererData;
        verification.volumeProfile = profile;

        Directory.CreateDirectory(Path.GetDirectoryName(DofScenePath));
        EditorSceneManager.SaveScene(scene, DofScenePath);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("Post-processing DoF player scene created at " + DofScenePath);
    }

    [MenuItem("Tests/Post Processing/Build DoF Player")]
    public static void BuildDofPlayer()
    {
        CreateDofScene();

        var projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        var outputDirectory = ResolveDofOutputDirectory(projectRoot);
        Directory.CreateDirectory(outputDirectory);
        var executablePath = Path.Combine(outputDirectory, "PostProcessingDofPlayer.exe");

        var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(PipelinePath);
        var options = new BuildPlayerOptions
        {
            scenes = new[] { DofScenePath },
            locationPathName = executablePath,
            target = BuildTarget.StandaloneWindows64,
            targetGroup = BuildTargetGroup.Standalone,
            options = BuildOptions.Development,
        };

        var previousApis = PlayerSettings.GetGraphicsAPIs(BuildTarget.StandaloneWindows64);
        var previousFullScreenMode = PlayerSettings.fullScreenMode;
        var previousWidth = PlayerSettings.defaultScreenWidth;
        var previousHeight = PlayerSettings.defaultScreenHeight;
        var previousPipeline = GraphicsSettings.defaultRenderPipeline;
        var previousQualityPipeline = QualitySettings.renderPipeline;
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 1280;
        PlayerSettings.defaultScreenHeight = 720;

        BuildReport report;
        try
        {
            GraphicsSettings.defaultRenderPipeline = pipeline;
            QualitySettings.renderPipeline = pipeline;
            report = BuildPipeline.BuildPlayer(options);
        }
        finally
        {
            GraphicsSettings.defaultRenderPipeline = previousPipeline;
            QualitySettings.renderPipeline = previousQualityPipeline;
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, previousApis);
            PlayerSettings.fullScreenMode = previousFullScreenMode;
            PlayerSettings.defaultScreenWidth = previousWidth;
            PlayerSettings.defaultScreenHeight = previousHeight;
        }

        var summary = report.summary;
        var summaryJson = JsonUtility.ToJson(new PostProcessingBloomBuildSummary
        {
            result = summary.result.ToString(),
            totalErrors = summary.totalErrors,
            totalWarnings = summary.totalWarnings,
            totalSizeBytes = (long)summary.totalSize,
            totalTimeSeconds = summary.totalTime.TotalSeconds,
            executablePath = executablePath,
            graphicsDeviceType = GraphicsDeviceType.Direct3D11.ToString(),
            unityVersion = Application.unityVersion,
        }, true);
        File.WriteAllText(Path.Combine(outputDirectory, "PostProcessingDofBuildSummary.json"), summaryJson);

        Debug.Log($"Post-processing DoF player build: {summary.result} errors={summary.totalErrors} path={executablePath}");
        EditorApplication.Exit(summary.result == BuildResult.Succeeded && summary.totalErrors == 0 ? 0 : 1);
    }

    static string ResolveDofOutputDirectory(string projectRoot)
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "-pp-dof-out")
                return Path.GetFullPath(args[i + 1]);
        }

        return Path.Combine(projectRoot, DofOutputRoot);
    }

    [MenuItem("Tests/Post Processing/Build Platform Player")]
    public static void BuildPlatformPlayer()
    {
        CreateDofScene();

        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(PlatformScenePath) != null)
            AssetDatabase.DeleteAsset(PlatformScenePath);
        if (!AssetDatabase.CopyAsset(DofScenePath, PlatformScenePath))
            throw new InvalidOperationException("Could not copy the DoF scene to the platform scene.");

        var scene = EditorSceneManager.OpenScene(PlatformScenePath, OpenSceneMode.Single);
        var verification = UnityEngine.Object.FindObjectOfType<PostProcessingBloomPlayerVerification>();
        if (verification == null)
            throw new InvalidOperationException("The platform scene has no verification component.");
        verification.mode = PostProcessingVerificationMode.Platform;
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);

        var projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        var outputDirectory = ResolvePlatformOutputDirectory(projectRoot);
        Directory.CreateDirectory(outputDirectory);
        var executablePath = Path.Combine(outputDirectory, "PostProcessingPlatformPlayer.exe");

        var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(PipelinePath);
        var options = new BuildPlayerOptions
        {
            scenes = new[] { PlatformScenePath },
            locationPathName = executablePath,
            target = BuildTarget.StandaloneWindows64,
            targetGroup = BuildTargetGroup.Standalone,
            options = BuildOptions.Development,
        };

        var previousApis = PlayerSettings.GetGraphicsAPIs(BuildTarget.StandaloneWindows64);
        var previousFullScreenMode = PlayerSettings.fullScreenMode;
        var previousWidth = PlayerSettings.defaultScreenWidth;
        var previousHeight = PlayerSettings.defaultScreenHeight;
        var previousPipeline = GraphicsSettings.defaultRenderPipeline;
        var previousQualityPipeline = QualitySettings.renderPipeline;
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 1280;
        PlayerSettings.defaultScreenHeight = 720;

        BuildReport report;
        try
        {
            GraphicsSettings.defaultRenderPipeline = pipeline;
            QualitySettings.renderPipeline = pipeline;
            report = BuildPipeline.BuildPlayer(options);
        }
        finally
        {
            GraphicsSettings.defaultRenderPipeline = previousPipeline;
            QualitySettings.renderPipeline = previousQualityPipeline;
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, previousApis);
            PlayerSettings.fullScreenMode = previousFullScreenMode;
            PlayerSettings.defaultScreenWidth = previousWidth;
            PlayerSettings.defaultScreenHeight = previousHeight;
        }

        var summary = report.summary;
        var summaryJson = JsonUtility.ToJson(new PostProcessingBloomBuildSummary
        {
            result = summary.result.ToString(),
            totalErrors = summary.totalErrors,
            totalWarnings = summary.totalWarnings,
            totalSizeBytes = (long)summary.totalSize,
            totalTimeSeconds = summary.totalTime.TotalSeconds,
            executablePath = executablePath,
            graphicsDeviceType = GraphicsDeviceType.Direct3D11.ToString(),
            unityVersion = Application.unityVersion,
        }, true);
        File.WriteAllText(Path.Combine(outputDirectory, "PostProcessingPlatformBuildSummary.json"), summaryJson);

        Debug.Log($"Post-processing platform player build: {summary.result} errors={summary.totalErrors} path={executablePath}");
        EditorApplication.Exit(summary.result == BuildResult.Succeeded && summary.totalErrors == 0 ? 0 : 1);
    }

    static string ResolvePlatformOutputDirectory(string projectRoot)
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "-pp-platform-out")
                return Path.GetFullPath(args[i + 1]);
        }

        return Path.Combine(projectRoot, PlatformOutputRoot);
    }

    static VolumeProfile CreateDofProfile()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DofProfilePath));
        if (AssetDatabase.LoadAssetAtPath<VolumeProfile>(DofProfilePath) != null)
            AssetDatabase.DeleteAsset(DofProfilePath);

        var profile = ScriptableObject.CreateInstance<VolumeProfile>();
        AssetDatabase.CreateAsset(profile, DofProfilePath);

        var dof = profile.Add<DepthOfField>(true);
        dof.mode.Override(DepthOfFieldMode.Bokeh);
        dof.focusDistance.Override(6f);
        dof.aperture.Override(1f);
        dof.focalLength.Override(50f);
        dof.highQualitySampling.Override(true);
        AssetDatabase.AddObjectToAsset(dof, profile);

        var tonemapping = profile.Add<Tonemapping>(true);
        tonemapping.mode.Override(TonemappingMode.Neutral);
        AssetDatabase.AddObjectToAsset(tonemapping, profile);

        EditorUtility.SetDirty(profile);
        return profile;
    }

    static VolumeProfile CreateProfile()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ProfilePath));
        if (AssetDatabase.LoadAssetAtPath<VolumeProfile>(ProfilePath) != null)
            AssetDatabase.DeleteAsset(ProfilePath);

        var profile = ScriptableObject.CreateInstance<VolumeProfile>();
        AssetDatabase.CreateAsset(profile, ProfilePath);

        var bloom = profile.Add<Bloom>(true);
        bloom.intensity.Override(1f);
        bloom.threshold.Override(0.9f);
        bloom.scatter.Override(0.7f);
        bloom.clamp.Override(65472f);
        bloom.highQualityFiltering.Override(true);
        bloom.downscale.Override(BloomDownscaleMode.Half);
        bloom.maxIterations.Override(6);
        AssetDatabase.AddObjectToAsset(bloom, profile);

        var tonemapping = profile.Add<Tonemapping>(true);
        tonemapping.mode.Override(TonemappingMode.Neutral);
        AssetDatabase.AddObjectToAsset(tonemapping, profile);

        var chromaticAberration = profile.Add<ChromaticAberration>(true);
        chromaticAberration.intensity.Override(0.5f);
        chromaticAberration.maxSamples.Override(6);
        AssetDatabase.AddObjectToAsset(chromaticAberration, profile);

        var vignette = profile.Add<Vignette>(true);
        vignette.mode.Override(VignetteMode.Procedural);
        vignette.intensity.Override(0.4f);
        vignette.smoothness.Override(0.3f);
        vignette.roundness.Override(0.5f);
        vignette.rounded.Override(true);
        vignette.opacity.Override(1f);
        AssetDatabase.AddObjectToAsset(vignette, profile);

        EditorUtility.SetDirty(profile);
        return profile;
    }

    static Texture2D CreateVignetteMask()
    {
        const string path = "Assets/Tests/PostProcessing/Textures/PostProcessingBloomVignetteMask.asset";
        var existing = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        if (existing != null)
            return existing;

        Directory.CreateDirectory(Path.GetDirectoryName(path));
        const int size = 64;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
        {
            name = "PostProcessingBloomVignetteMask",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
        };

        var pixels = new Color[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f) / size * 2f - 1f;
                float dy = (y + 0.5f) / size * 2f - 1f;
                float radius = Mathf.Sqrt(dx * dx + dy * dy);
                float alpha = 1f - Mathf.SmoothStep(0.35f, 0.95f, radius);
                pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
            }
        }

        texture.SetPixels(pixels);
        texture.Apply();
        AssetDatabase.CreateAsset(texture, path);
        return texture;
    }

    static Material CreateLitMaterial(
        string path, string name, Color baseColor, float metallic, float smoothness,
        bool emissive, Color emissionColor)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null)
                throw new InvalidOperationException("Universal Render Pipeline/Lit shader is missing.");
            material = new Material(shader) { name = name };
            AssetDatabase.CreateAsset(material, path);
        }

        material.SetColor("_BaseColor", baseColor);
        material.SetFloat("_Metallic", metallic);
        material.SetFloat("_Smoothness", smoothness);
        material.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
        if (emissive)
        {
            material.EnableKeyword("_EMISSION");
            material.SetColor("_EmissionColor", emissionColor);
        }
        else
        {
            material.DisableKeyword("_EMISSION");
            material.SetColor("_EmissionColor", Color.black);
        }

        EditorUtility.SetDirty(material);
        return material;
    }
}

[Serializable]
public sealed class PostProcessingBloomBuildSummary
{
    public string result;
    public int totalErrors;
    public int totalWarnings;
    public long totalSizeBytes;
    public double totalTimeSeconds;
    public string executablePath;
    public string graphicsDeviceType;
    public string unityVersion;
}
