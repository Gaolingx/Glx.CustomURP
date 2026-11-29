using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Builds the standalone D3D11 player that toggles a transparent panel between the main queue and
// HDRP's Before Refraction band. The scene is generated into a temp asset folder so the fixture can
// be recreated without touching the archived T11/T13/T14 scenes.
public static class ScreenSpaceLightingPreRefractionPlayerSetup
{
    const string TempFolder = "Assets/Tests/ScreenSpaceLighting/PreRefractionPlayerTemp";
    const string ScenePath = TempFolder + "/ScreenSpaceLightingPreRefractionPlayer.unity";
    const string PipelinePath = "Assets/Tests/ScreenSpaceLighting/Renderers/SslT11ForwardPipeline.asset";
    const string ProfilePath = "Assets/Tests/ScreenSpaceLighting/Profiles/ScreenSpaceLightingT3Profile.asset";
    const string FloorMaterialPath = "Assets/Tests/ScreenSpaceLighting/Materials/Metal.mat";
    const string WallMaterialPath = "Assets/Tests/ScreenSpaceLighting/Materials/SmoothDielectric.mat";
    const string PanelMaterialPath = "Assets/Tests/ScreenSpaceLighting/Materials/T11LegacyTransparent.mat";
    const string OutputRoot = "PLAN/Done/01-ScreenSpaceLighting/validation/PreRefractionQueue/Player";
    const string ExecutableName = "SslPreRefractionPlayer.exe";

    [MenuItem("Tests/Screen Space Lighting/Create PreRefraction Player Scene")]
    public static void CreateScene()
    {
        Directory.CreateDirectory(TempFolder);
        AssetDatabase.Refresh();

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        RenderSettings.skybox = AssetDatabase.LoadAssetAtPath<Material>(
            "Assets/Tests/ScreenSpaceLighting/Materials/BaselineSkybox.mat");
        RenderSettings.ambientMode = AmbientMode.Skybox;
        RenderSettings.ambientIntensity = 1f;
        RenderSettings.fog = false;

        var cameraObject = new GameObject("PreRefraction Camera");
        cameraObject.tag = "MainCamera";
        cameraObject.transform.position = new Vector3(0f, 2.2f, -6.5f);
        cameraObject.transform.rotation = Quaternion.Euler(10f, 0f, 0f);
        var camera = cameraObject.AddComponent<Camera>();
        camera.fieldOfView = 55f;
        camera.nearClipPlane = 0.1f;
        camera.farClipPlane = 100f;
        camera.allowHDR = true;
        camera.allowMSAA = false;
        camera.clearFlags = CameraClearFlags.Skybox;
        var cameraData = cameraObject.AddComponent<UniversalAdditionalCameraData>();
        cameraData.renderPostProcessing = false;
        cameraData.antialiasing = AntialiasingMode.None;

        var lightObject = new GameObject("PreRefraction Directional Light");
        var directional = lightObject.AddComponent<Light>();
        directional.type = LightType.Directional;
        directional.color = new Color(1f, 0.93f, 0.82f);
        directional.intensity = 1.4f;
        directional.shadows = LightShadows.Soft;
        lightObject.transform.rotation = Quaternion.Euler(48f, -32f, 0f);
        RenderSettings.sun = directional;

        var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(ProfilePath);
        var volumeObject = new GameObject("PreRefraction Volume");
        var volume = volumeObject.AddComponent<Volume>();
        volume.isGlobal = true;
        volume.sharedProfile = profile;

        var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
        floor.name = "Reflective Floor";
        floor.transform.position = Vector3.zero;
        floor.transform.localScale = new Vector3(2f, 1f, 2f);
        floor.GetComponent<MeshRenderer>().sharedMaterial =
            AssetDatabase.LoadAssetAtPath<Material>(FloorMaterialPath);

        var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
        wall.name = "Opaque Backdrop";
        wall.transform.position = new Vector3(0f, 2.5f, 5f);
        wall.transform.localScale = new Vector3(12f, 6f, 0.2f);
        wall.GetComponent<MeshRenderer>().sharedMaterial =
            AssetDatabase.LoadAssetAtPath<Material>(WallMaterialPath);

        var panel = GameObject.CreatePrimitive(PrimitiveType.Cube);
        panel.name = "Before Refraction Panel";
        // The panel covers most of the backdrop so every floor ray that reaches the opaque wall
        // samples the panel's screen area. A small panel only changes a few hit pixels and makes the
        // reflection test sensitive to the exact ray jitter.
        // Nearly coplanar with the opaque wall: the floor ray passes through the transparent panel
        // and hits the wall at almost the same screen pixel, so the hit color actually samples the
        // panel. A visible parallax gap pushes most hits outside the panel's screen footprint.
        panel.transform.position = new Vector3(0f, 2.5f, 4.88f);
        panel.transform.localScale = new Vector3(10f, 5f, 0.02f);
        var panelRenderer = panel.GetComponent<MeshRenderer>();
        var panelMaterial = AssetDatabase.LoadAssetAtPath<Material>(PanelMaterialPath);
        panelRenderer.sharedMaterial = panelMaterial;

        var rigObject = new GameObject("PreRefraction Player Verification");
        var verification = rigObject.AddComponent<ScreenSpaceLightingPreRefractionPlayerVerification>();
        verification.pipelineAsset = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(PipelinePath);
        verification.volumeProfile = profile;
        verification.panelRenderer = panelRenderer;
        verification.panelMaterial = panelMaterial;
        verification.floorRenderer = floor.GetComponent<MeshRenderer>();

        EditorSceneManager.SaveScene(scene, ScenePath);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("PreRefraction player scene created at " + ScenePath);
    }

    [MenuItem("Tests/Screen Space Lighting/Build PreRefraction Player")]
    public static void BuildPlayer()
    {
        CreateScene();

        var projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        var outputDirectory = Path.Combine(projectRoot, OutputRoot);
        Directory.CreateDirectory(outputDirectory);
        var executablePath = Path.Combine(outputDirectory, ExecutableName);

        var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(PipelinePath);
        var options = new BuildPlayerOptions
        {
            scenes = new[] { ScenePath },
            locationPathName = executablePath,
            target = BuildTarget.StandaloneWindows64,
            targetGroup = BuildTargetGroup.Standalone,
            options = BuildOptions.Development | BuildOptions.IncludeTestAssemblies,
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
        File.WriteAllText(Path.Combine(outputDirectory, "PrerfPlayerBuildSummary.json"),
            JsonUtility.ToJson(new PreRefractionPlayerBuildSummary
            {
                result = summary.result.ToString(),
                totalErrors = summary.totalErrors,
                totalWarnings = summary.totalWarnings,
                totalSizeBytes = (long)summary.totalSize,
                totalTimeSeconds = summary.totalTime.TotalSeconds,
                executablePath = executablePath,
                graphicsDeviceType = GraphicsDeviceType.Direct3D11.ToString(),
                unityVersion = Application.unityVersion,
            }, true));

        Debug.Log($"PreRefraction player build: {summary.result} errors={summary.totalErrors} path={executablePath}");
        EditorApplication.Exit(summary.result == BuildResult.Succeeded && summary.totalErrors == 0 ? 0 : 1);
    }
}

[Serializable]
public sealed class PreRefractionPlayerBuildSummary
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
