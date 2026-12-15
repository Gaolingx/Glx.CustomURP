using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal.Tests
{
    [TestFixture]
    class ScreenSpaceLightingRendererFeatureTests
    {
        Camera m_Camera;
        UniversalRendererData m_RendererData;
        ScreenSpaceLightingRendererFeature m_Feature;
        ScreenSpaceTestUtils.TestRenderer m_Renderer;
        VolumeStack m_Stack;
        VolumeStack m_PreviousStack;

        [SetUp]
        public void SetUp()
        {
            m_Camera = ScreenSpaceTestUtils.CreateCamera("ScreenSpaceLightingCamera");
            m_RendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
            m_RendererData.debugShaders = new ScriptableRendererData.DebugShaderResources();
            m_Renderer = new ScreenSpaceTestUtils.TestRenderer(m_RendererData);
            m_Feature = ScriptableObject.CreateInstance<ScreenSpaceLightingRendererFeature>();
            m_Stack = VolumeManager.instance.CreateStack();
            m_PreviousStack = VolumeManager.instance.stack;
            VolumeManager.instance.stack = m_Stack;
        }

        [TearDown]
        public void TearDown()
        {
            VolumeManager.instance.stack = m_PreviousStack;
            m_Stack?.Dispose();
            m_Feature?.Dispose();
            if (m_Feature != null)
                Object.DestroyImmediate(m_Feature);
            m_Renderer?.Dispose();
            if (m_RendererData != null)
                Object.DestroyImmediate(m_RendererData);
            ScreenSpaceTestUtils.DestroyCamera(m_Camera);
        }

        void InvokeAddRenderPasses(CameraData cameraData)
        {
            var renderingData = ScreenSpaceTestUtils.CreateRenderingData(cameraData);
            m_Feature.AddRenderPasses(m_Renderer, ref renderingData);
        }

        [Test]
        public void SetupPassUsesReservedMaterialBindingEvent()
        {
            Assert.AreEqual(207, (int)ScreenSpaceLightingSetupPass.k_RenderPassEvent);
            Assert.AreEqual(207, (int)m_Feature.setupPass.renderPassEvent);
            Assert.AreEqual(ScriptableRenderPassInput.None, m_Feature.setupPass.input,
                "The empty T3 pass must not change built-in URP input scheduling.");
        }

        [Test]
        public void RayTracingPassUsesCameraQueueAndRunsBeforeConsumers()
        {
            Assert.AreEqual(204, (int)ScreenSpaceLightingRayTracingPass.k_RenderPassEvent);
            Assert.Less((int)m_Feature.rayTracingPass.renderPassEvent,
                (int)ScreenSpaceLightingSsgiPass.k_RenderPassEvent);
            var projectRoot = Path.GetDirectoryName(Application.dataPath);
            var root = Path.Combine(projectRoot, "Packages", "com.unity.render-pipelines.universal@14.0.12",
                "Runtime", "RendererFeatures");
            var rtPass = File.ReadAllText(Path.Combine(root, "ScreenSpaceLighting", "Passes",
                "ScreenSpaceLightingRayTracingPass.cs"));
            StringAssert.Contains("RecordBuild(cmd", rtPass);
            StringAssert.Contains("Record(cmd", rtPass);
            StringAssert.DoesNotContain("ExecuteCommandBuffer", rtPass);
            var fallback = File.ReadAllText(Path.Combine(root, "RayTracing", "GI", "RayTracingProbeFallback.cs"));
            StringAssert.Contains("m_Producer.TryUpdate(cmd, m_PendingFrame", fallback);
            StringAssert.Contains("internal void Record(CommandBuffer cmd", fallback);
            var cleanup = File.ReadAllText(Path.Combine(root, "ScreenSpaceLighting", "Passes",
                "ScreenSpaceLightingSetupPass.cs"));
            StringAssert.Contains("SetProbeFallback(RayTracingProbeFallback probe", cleanup);
            StringAssert.Contains("m_ProbeFallback.BindPublishedGlobals(cmd)", cleanup);
        }

        [Test]
        public void PassIsNotEnqueuedWhileEveryVolumeComponentIsDisabled()
        {
            InvokeAddRenderPasses(ScreenSpaceTestUtils.CreateCameraData(m_Camera));

            Assert.IsFalse(m_Renderer.queuedPasses.Contains(m_Feature.setupPass));
            Assert.AreEqual(0, m_Feature.historyStore.entryCount);
        }

        [Test]
        public void RefractionOnlyDoesNotRequestTraceInputsOrDepthPyramid()
        {
            m_Stack.GetComponent<ScreenSpaceRefraction>().enabled.Override(true);

            InvokeAddRenderPasses(ScreenSpaceTestUtils.CreateCameraData(m_Camera));

            Assert.Contains(m_Feature.refractionPass, m_Renderer.queuedPasses);
            Assert.Contains(m_Feature.currentColorPyramidPass, m_Renderer.queuedPasses);
            Assert.IsFalse(m_Renderer.queuedPasses.Contains(m_Feature.ssgiPass));
            Assert.IsFalse(m_Renderer.queuedPasses.Contains(m_Feature.ssrPass));
            Assert.IsFalse(m_Renderer.queuedPasses.Any(pass => pass is ScreenSpaceDepthPyramidPass));
            Assert.AreEqual(ScriptableRenderPassInput.None, m_Feature.ssgiPass.input);
            Assert.AreEqual(ScriptableRenderPassInput.None, m_Feature.ssrPass.input);
            Assert.AreEqual(ScriptableRenderPassInput.None, m_Feature.transparentSsrPass.input);
        }

        [Test]
        public void SsrOnlyDoesNotEnqueueSsgiOrRequestSsgiInputs()
        {
            m_Stack.GetComponent<ScreenSpaceReflection>().enabled.Override(true);

            InvokeAddRenderPasses(ScreenSpaceTestUtils.CreateCameraData(m_Camera));

            Assert.Contains(m_Feature.ssrPass, m_Renderer.queuedPasses);
            Assert.Contains(m_Feature.ssrBindPass, m_Renderer.queuedPasses);
            Assert.IsFalse(m_Renderer.queuedPasses.Contains(m_Feature.ssgiPass));
            Assert.AreEqual(ScriptableRenderPassInput.None, m_Feature.ssgiPass.input);
            Assert.AreEqual(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal | ScriptableRenderPassInput.Motion, m_Feature.ssrPass.input);
            Assert.AreEqual(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal, m_Feature.colorHistoryCapturePass.input);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DisabledSsrCameraClearsThePreviousCameraOutput(bool keepRefraction)
        {
            var ssr = m_Stack.GetComponent<ScreenSpaceReflection>();
            ssr.enabled.Override(true);
            InvokeAddRenderPasses(ScreenSpaceTestUtils.CreateCameraData(m_Camera));
            var output = RTHandles.Alloc(4, 4,
                colorFormat: UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat,
                name: "SSR output state test");
            try
            {
                m_Feature.ssrPass.SetOutput(output);
                Assert.IsTrue(m_Feature.ssrPass.producedOutput);

                ssr.enabled.Override(false);
                m_Stack.GetComponent<ScreenSpaceRefraction>().enabled.Override(keepRefraction);
                m_Renderer.queuedPasses.Clear();
                InvokeAddRenderPasses(ScreenSpaceTestUtils.CreateCameraData(m_Camera));

                Assert.IsFalse(m_Renderer.queuedPasses.Contains(m_Feature.ssrPass));
                Assert.AreEqual(keepRefraction, m_Renderer.queuedPasses.Contains(m_Feature.ssrIndirectSpecularPass));
                Assert.IsFalse(m_Feature.ssrPass.producedOutput);
                Assert.IsNull(m_Feature.ssrPass.outputTexture);
            }
            finally
            {
                RTHandles.Release(output);
            }
        }

        [Test]
        public void NextCameraClearsThePreviousCameraSsrOutputBeforeEnqueue()
        {
            m_Stack.GetComponent<ScreenSpaceReflection>().enabled.Override(true);
            InvokeAddRenderPasses(ScreenSpaceTestUtils.CreateCameraData(m_Camera));
            var output = RTHandles.Alloc(4, 4,
                colorFormat: UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat,
                name: "SSR camera transition test");
            var nextCamera = ScreenSpaceTestUtils.CreateCamera("NextSsrCamera");
            try
            {
                m_Feature.ssrPass.SetOutput(output);
                Assert.IsTrue(m_Feature.ssrPass.producedOutput);

                InvokeAddRenderPasses(ScreenSpaceTestUtils.CreateCameraData(nextCamera));

                Assert.IsFalse(m_Feature.ssrPass.producedOutput);
                Assert.IsNull(m_Feature.ssrPass.outputTexture);
            }
            finally
            {
                RTHandles.Release(output);
                ScreenSpaceTestUtils.DestroyCamera(nextCamera);
            }
        }

        [Test]
        public void SsgiOnlyDoesNotEnqueueSsrPasses()
        {
            m_Stack.GetComponent<ScreenSpaceGlobalIllumination>().enabled.Override(true);

            InvokeAddRenderPasses(ScreenSpaceTestUtils.CreateCameraData(m_Camera));

            Assert.Contains(m_Feature.ssgiPass, m_Renderer.queuedPasses);
            Assert.IsFalse(m_Renderer.queuedPasses.Contains(m_Feature.ssrPass));
            Assert.IsFalse(m_Renderer.queuedPasses.Contains(m_Feature.ssrBindPass));
            Assert.AreEqual(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal | ScriptableRenderPassInput.Motion,
                m_Feature.ssgiPass.input);
            Assert.AreEqual(ScriptableRenderPassInput.None, m_Feature.ssrPass.input);
        }

        [Test]
        public void EnabledVolumeComponentEnqueuesPassAndCreatesHistory()
        {
            m_Stack.GetComponent<ScreenSpaceRefraction>().enabled.Override(true);

            InvokeAddRenderPasses(ScreenSpaceTestUtils.CreateCameraData(m_Camera));

            Assert.Contains(m_Feature.setupPass, m_Renderer.queuedPasses);
            Assert.AreEqual(1, m_Feature.historyStore.entryCount);
        }

        [Test]
        public void SameCameraKeepsOneHistoryEntry()
        {
            m_Stack.GetComponent<ScreenSpaceGlobalIllumination>().enabled.Override(true);

            InvokeAddRenderPasses(ScreenSpaceTestUtils.CreateCameraData(m_Camera));
            InvokeAddRenderPasses(ScreenSpaceTestUtils.CreateCameraData(m_Camera));

            Assert.AreEqual(1, m_Feature.historyStore.entryCount);
        }

        [Test]
        public void EditorMotionPassIsEnqueuedWhenSsgiOrSsrNeedsIt()
        {
            m_Stack.GetComponent<ScreenSpaceReflection>().enabled.Override(true);

            InvokeAddRenderPasses(ScreenSpaceTestUtils.CreateCameraData(m_Camera));

            Assert.Contains(m_Feature.editorMotionPass, m_Renderer.queuedPasses);
            Assert.AreEqual(203, (int)m_Feature.editorMotionPass.renderPassEvent);
            Assert.Less(
                (int)m_Feature.editorMotionPass.renderPassEvent,
                (int)ScreenSpaceLightingSsgiPass.k_RenderPassEvent,
                "The supplement must run before SSGI samples the motion texture.");
            Assert.Less(
                (int)m_Feature.editorMotionPass.renderPassEvent,
                (int)ScreenSpaceLightingSsrPass.k_RenderPassEvent,
                "The supplement must run before SSR samples the motion texture.");
        }

        [Test]
        public void EditorMotionPassIsNotEnqueuedForRefractionOnly()
        {
            m_Stack.GetComponent<ScreenSpaceRefraction>().enabled.Override(true);

            InvokeAddRenderPasses(ScreenSpaceTestUtils.CreateCameraData(m_Camera));

            Assert.IsFalse(m_Renderer.queuedPasses.Contains(m_Feature.editorMotionPass),
                "Refraction alone does not consume temporal history.");
        }

        [Test]
        public void EditorMotionPassSkipsCamerasThatUrpAlreadyHandles()
        {
            m_Camera.gameObject.AddComponent<UniversalAdditionalCameraData>();
            m_Stack.GetComponent<ScreenSpaceGlobalIllumination>().enabled.Override(true);

            InvokeAddRenderPasses(ScreenSpaceTestUtils.CreateCameraData(m_Camera));

            Assert.IsFalse(m_Renderer.queuedPasses.Contains(m_Feature.editorMotionPass));
            Assert.Contains(m_Feature.setupPass, m_Renderer.queuedPasses);
        }

        [Test]
        public void EditorMotionPassCanBeSuppressedForBaselineRuns()
        {
            m_Stack.GetComponent<ScreenSpaceReflection>().enabled.Override(true);
            ScreenSpaceEditorCameraMotionPass.s_EditorSuppressEditorMotionPass = true;
            try
            {
                InvokeAddRenderPasses(ScreenSpaceTestUtils.CreateCameraData(m_Camera));

                Assert.IsFalse(m_Renderer.queuedPasses.Contains(m_Feature.editorMotionPass));
                Assert.Contains(m_Feature.setupPass, m_Renderer.queuedPasses);
            }
            finally
            {
                ScreenSpaceEditorCameraMotionPass.s_EditorSuppressEditorMotionPass = false;
            }
        }

        [Test]
        public void CreateRebuildsTheEditorMotionPass()
        {
            var previousPass = m_Feature.editorMotionPass;

            m_Feature.Create();

            Assert.AreNotSame(previousPass, m_Feature.editorMotionPass);
            Assert.AreEqual(203, (int)m_Feature.editorMotionPass.renderPassEvent);
        }

        [Test]
        public void PreviewAndOverlayCamerasDoNotEnqueue()
        {
            m_Stack.GetComponent<ScreenSpaceReflection>().enabled.Override(true);

            InvokeAddRenderPasses(ScreenSpaceTestUtils.CreateCameraData(m_Camera, CameraType.Preview));
            Assert.IsFalse(m_Renderer.queuedPasses.Contains(m_Feature.setupPass));

            InvokeAddRenderPasses(ScreenSpaceTestUtils.CreateCameraData(m_Camera, CameraType.Game, CameraRenderType.Overlay));
            Assert.IsFalse(m_Renderer.queuedPasses.Contains(m_Feature.setupPass));
            Assert.AreEqual(0, m_Feature.historyStore.entryCount);
        }

        [Test]
        public void CreateRebuildsPassAndHistoryStore()
        {
            var previousPass = m_Feature.setupPass;
            var previousStore = m_Feature.historyStore;

            m_Feature.Create();

            Assert.IsNotNull(m_Feature.setupPass);
            Assert.IsNotNull(m_Feature.historyStore);
            Assert.AreNotSame(previousPass, m_Feature.setupPass);
            Assert.AreNotSame(previousStore, m_Feature.historyStore);
            Assert.AreEqual(ScreenSpaceLightingSetupPass.k_RenderPassEvent, m_Feature.setupPass.renderPassEvent);
        }

        [Test]
        public void DisposeReleasesHistoryStore()
        {
            m_Stack.GetComponent<ScreenSpaceGlobalIllumination>().enabled.Override(true);
            InvokeAddRenderPasses(ScreenSpaceTestUtils.CreateCameraData(m_Camera));

            m_Feature.Dispose();

            Assert.IsNull(m_Feature.historyStore);
        }

        [Test]
        public void SslMaterialBindingsAreOwnedByTheFeature()
        {
            var projectRoot = Path.GetDirectoryName(Application.dataPath);
            var rendererPath = Path.Combine(
                projectRoot, "Packages", "com.unity.render-pipelines.universal@14.0.12",
                "Runtime", "ScriptableRenderer.cs");
            var featurePath = Path.Combine(
                projectRoot, "Packages", "com.unity.render-pipelines.universal@14.0.12",
                "Runtime", "RendererFeatures", "ScreenSpaceLighting", "ScreenSpaceLightingRendererFeature.cs");
            var passPath = Path.Combine(
                projectRoot, "Packages", "com.unity.render-pipelines.universal@14.0.12",
                "Runtime", "RendererFeatures", "ScreenSpaceLighting", "Passes", "ScreenSpaceLightingSetupPass.cs");
            Assert.IsTrue(File.Exists(rendererPath), $"URP renderer source not found at {rendererPath}.");
            Assert.IsTrue(File.Exists(featurePath), $"SSL feature source not found at {featurePath}.");
            Assert.IsTrue(File.Exists(passPath), $"SSL state pass source not found at {passPath}.");

            var renderer = File.ReadAllText(rendererPath);
            StringAssert.DoesNotContain("_ScreenSpaceGiTexture", renderer);
            StringAssert.DoesNotContain("_ScreenSpaceSsrTexture", renderer);
            StringAssert.DoesNotContain("_SslRefraction", renderer);
            StringAssert.Contains("s_ScreenSpaceOcclusionTextureID", renderer);
            StringAssert.Contains("ShaderKeywordStrings.ScreenSpaceOcclusion", renderer);

            var feature = File.ReadAllText(featurePath);
            int enqueue = feature.IndexOf("renderer.EnqueuePass(m_GlobalStateResetPass);", System.StringComparison.Ordinal);
            int earlyReturn = feature.IndexOf("if (!ScreenSpaceCapability.EvaluatePlatform().supported)", System.StringComparison.Ordinal);
            Assert.GreaterOrEqual(enqueue, 0, "SSL must enqueue its reset pass for every camera.");
            Assert.Greater(earlyReturn, enqueue, "SSL reset must be enqueued before capability early returns.");
            StringAssert.DoesNotContain("m_GlobalStateCleanupPass", feature,
                "Global state cleanup must run in OnCameraCleanup so no rendered pass rebinds the camera target.");

            var pass = File.ReadAllText(passPath);
            StringAssert.Contains("public override void OnCameraCleanup(CommandBuffer cmd)", pass);
            StringAssert.Contains("ScreenSpaceGlobalIlluminationKeyword", pass);
            StringAssert.Contains("ScreenSpaceReflectionKeyword", pass);
            StringAssert.Contains("ScreenSpaceTransparentReflectionKeyword", pass);
            StringAssert.Contains("ScreenSpaceRefractionKeyword", pass);
            StringAssert.Contains("RefractionProbeCount", pass);
        }
    }
}
