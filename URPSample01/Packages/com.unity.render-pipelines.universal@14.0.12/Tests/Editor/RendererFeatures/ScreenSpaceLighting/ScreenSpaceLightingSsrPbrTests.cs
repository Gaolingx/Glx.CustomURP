using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal.Tests
{
    [TestFixture]
    class ScreenSpaceLightingSsrPbrTests
    {
        ScreenSpaceLightingHistory m_History;
        ScreenSpaceReflection m_Settings;

        [SetUp]
        public void SetUp()
        {
            m_History = new ScreenSpaceLightingHistory();
            m_History.Reset(320, 180, 1);
            m_Settings = ScriptableObject.CreateInstance<ScreenSpaceReflection>();
        }

        [TearDown]
        public void TearDown()
        {
            m_History?.Dispose();
            if (m_Settings != null)
                UnityEngine.Object.DestroyImmediate(m_Settings);
        }

        [Test]
        public void VolumeExposesPbrReflectionControls()
        {
            Assert.AreEqual(ScreenSpaceReflectionAlgorithm.Approximation, m_Settings.usedAlgorithm.value);
            Assert.IsTrue(m_Settings.fullResolution.value);
            Assert.IsTrue(m_Settings.denoise.value);
            Assert.AreEqual(8, m_Settings.denoiserRadius.value);
            Assert.AreEqual(1, m_Settings.denoiserRadius.min);
            Assert.AreEqual(32, m_Settings.denoiserRadius.max);
            Assert.IsFalse(m_Settings.affectSmoothSurfaces.value);
            Assert.IsTrue(m_Settings.singleReflectionBounce.value);
            Assert.AreEqual(0.5f, m_Settings.biasFactor.value, 1e-5f);
        }

        [Test]
        public void SsrHitPointsUseUnormWithZeroAsTheMissSentinel()
        {
            m_History.EnsureSsrResources(320, 180, 1, TextureDimension.Tex2D);
            m_History.EnsureTransparentSsrResources(320, 180, 1, TextureDimension.Tex2D);
            m_History.EnsureSsrPbrResources(320, 180, 320, 180, 1, TextureDimension.Tex2D);

            Assert.AreEqual(ScreenSpaceCapability.ssrHitPointFormat, m_History.ssrHitPoint.rt.graphicsFormat);
            Assert.AreEqual(ScreenSpaceCapability.ssrHitPointFormat, m_History.ssrTransparentHitPoint.rt.graphicsFormat);
            Assert.AreEqual(ScreenSpaceCapability.ssrHitPointFormat, m_History.ssrPbrHitPoint.rt.graphicsFormat);

            string computePath = UniversalRenderPipelineAsset.packagePath +
                "/Shaders/Utils/ScreenSpaceLighting/ScreenSpaceReflections.compute";
            string compute = File.ReadAllText(computePath);
            StringAssert.Contains("#define SSR_MISS_SENTINEL 0.0", compute);
            StringAssert.Contains("bool SsrIsValidHitPoint(float2 hitPositionNDC)", compute);
            StringAssert.Contains("any(hitPositionNDC > 0.0)", compute);

            string rayTracingPath = UniversalRenderPipelineAsset.packagePath +
                "/Shaders/Utils/ScreenSpaceLighting/RayTracingSsr.raytrace";
            string rayTracing = File.ReadAllText(rayTracingPath);
            StringAssert.Contains("!any(hitNdc > 0.0)", rayTracing);
        }

        [Test]
        public void ReflectionFilterMappingIsPackagedWithTheHdrpImportSettings()
        {
            var resources = new ScreenSpaceLightingResources();
            var mapping = resources.ssrReflectionFilterMapping;

            Assert.IsNotNull(mapping);
            Assert.IsFalse(ReferenceEquals(mapping, Texture2D.whiteTexture), "the packaged LUT must replace the white fallback");
            Assert.AreEqual(128, mapping.width);
            Assert.AreEqual(128, mapping.height);

            var path = AssetDatabase.GetAssetPath(mapping);
            Assert.IsFalse(string.IsNullOrEmpty(path), "the LUT must be resolved through a Resources folder");
            Assert.IsTrue(path.EndsWith("SsrDenoise/ReflectionKernelMapping.png"), path);

            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            Assert.IsNotNull(importer);
            Assert.IsTrue(importer.sRGBTexture, "HDRP decodes the LUT through the sRGB sampler");
            Assert.IsTrue(importer.mipmapEnabled, "HDRP samples the LUT with mipmaps enabled");
        }

        [Test]
        public void PbrReprojectionUsesMipZeroAndViewportScaledBounds()
        {
            string path = UniversalRenderPipelineAsset.packagePath +
                "/Shaders/Utils/ScreenSpaceLighting/ScreenSpaceReflections.compute";
            string source = File.ReadAllText(path);
            StringAssert.Contains("float mipLevel = lerp(0.0, _SsrColorPyramidMaxMip, perceptualRoughness);", source);
            StringAssert.Contains("float mipLevel = 0.0;", source);
            StringAssert.Contains("any(prevPyramidUv > limit)", source);
        }

        [Test]
        public void WorldSpeedRejectionUsesCameraRelativeMotion()
        {
            string path = UniversalRenderPipelineAsset.packagePath +
                "/Shaders/Utils/ScreenSpaceLighting/ScreenSpaceReflections.compute";
            string source = File.ReadAllText(path);
            StringAssert.Contains("float4 centerPosition = mul(SSL_INV_VIEW_PROJ, float4(0.0, 0.0, deviceDepth, 0.0));", source);
            StringAssert.Contains("return motionPosition.xyz / motionW - centerPosition.xyz / centerW;", source);
            StringAssert.DoesNotContain(
                "float4 worldSurfaceMotion = mul(SSL_INV_VIEW_PROJ, float4(surfaceMotionNDC, surfaceDepth, 0.0));",
                source);
            StringAssert.DoesNotContain(
                "float4 worldHitMotion = mul(SSL_INV_VIEW_PROJ, float4(hitMotionNDC, hitDepth, 0.0));",
                source);
        }

        [Test]
        public void PbrMissKeepsZeroCoverageEvenWhenItsNeighboursHit()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("GPU compute readback is required.");

            const int size = 5;
            var source = AssetDatabase.LoadAssetAtPath<ComputeShader>(UniversalRenderPipelineAsset.packagePath +
                "/Shaders/Utils/ScreenSpaceLighting/ScreenSpaceReflections.compute");
            var shader = UnityEngine.Object.Instantiate(source);
            var hits = new Texture2D(size, size, TextureFormat.RGFloat, false, true);
            var depth = new Texture2D(size, size, TextureFormat.RFloat, false, true);
            var normals = new Texture2D(size, size, TextureFormat.RGBAFloat, false, true);
            var motion = new Texture2D(size, size, TextureFormat.RGFloat, false, true);
            var pyramid = new Texture2D(size, size, TextureFormat.RGBAFloat, false, true);
            var hitPixels = new Color[size * size];
            var depthPixels = new Color[size * size];
            var normalPixels = new Color[size * size];
            var colorPixels = new Color[size * size];
            for (int i = 0; i < size * size; ++i)
            {
                hitPixels[i] = new Color(0.5f, 0.5f, 0, 0);
                depthPixels[i] = new Color(0.5f, 0, 0, 0);
                normalPixels[i] = new Color(0, 0, 1, 1);
                colorPixels[i] = new Color(2, 1, 0.5f, 1);
            }
            hitPixels[12] = Color.clear;
            hits.SetPixels(hitPixels); hits.Apply();
            depth.SetPixels(depthPixels); depth.Apply();
            normals.SetPixels(normalPixels); normals.Apply();
            motion.SetPixels(new Color[size * size]); motion.Apply();
            pyramid.SetPixels(colorPixels); pyramid.Apply();
            var output = new RenderTexture(size, size, 0, RenderTextureFormat.ARGBFloat) { enableRandomWrite = true };
            output.Create();
            try
            {
                shader.DisableKeyword("SSL_XR_ARRAY");
                shader.DisableKeyword("SSR_APPROX");
                shader.DisableKeyword("SSR_HALF_RES");
                shader.DisableKeyword("SSR_NORMALS_OCT");
                shader.SetInt("_SsrSkipInvalidPixels", 0);
                shader.SetInt("_SsrGbufferSmoothness", 0);
                shader.SetVector("_SsrScreenSize", new Vector4(size, size, 1f / size, 1f / size));
                shader.SetVector("_SsrTraceSize", new Vector4(size, size, 1f / size, 1f / size));
                shader.SetVector("_SsrMotionScale", Vector4.one);
                shader.SetVector("_SsrRoughnessFadeParams", new Vector4(0, 1, 1, 10));
                shader.SetVector("_SsrColorPyramidScaleAndLimitPrev", Vector4.one);
                shader.SetVector("_SsrCameraPositionWS", new Vector4(0, 0, 10, 1));
                shader.SetMatrix("unity_MatrixInvVP", Matrix4x4.identity);
                int kernel = shader.FindKernel("ScreenSpaceReflectionsReprojection");
                shader.SetTexture(kernel, "_SsrHitPointTextureRW", hits);
                shader.SetTexture(kernel, "_SsrDepthTexture", depth);
                shader.SetTexture(kernel, "_SsrNormalTexture", normals);
                shader.SetTexture(kernel, "_SsrMotionTexture", motion);
                shader.SetTexture(kernel, "_SsrColorPyramid", pyramid);
                shader.SetTexture(kernel, "_SsrReprojectTextureRW", output);
                shader.Dispatch(kernel, 1, 1, 1);
                var request = AsyncGPUReadback.Request(output, 0, TextureFormat.RGBAFloat);
                request.WaitForCompletion();
                Assert.IsFalse(request.hasError);
                var pixels = request.GetData<Color>();
                Assert.AreEqual(Color.clear, pixels[12], "A centre miss must not borrow neighbours' reflections.");
                Assert.Greater(pixels[11].a, 0.9f, "The neighbour hit must still produce reflection coverage.");
                Assert.Greater(pixels[11].r, 1f);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(shader);
                UnityEngine.Object.DestroyImmediate(hits);
                UnityEngine.Object.DestroyImmediate(depth);
                UnityEngine.Object.DestroyImmediate(normals);
                UnityEngine.Object.DestroyImmediate(motion);
                UnityEngine.Object.DestroyImmediate(pyramid);
                UnityEngine.Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void PbrResourcesCarryTheDenoiseIntermediatesAndSampleCounts()
        {
            Assert.IsFalse(m_History.ssrPbrResourcesAllocated);
            m_History.EnsureSsrPbrResources(320, 180, 320, 180, 1, TextureDimension.Tex2D);

            Assert.IsTrue(m_History.ssrPbrResourcesAllocated);
            Assert.IsNotNull(m_History.ssrPbrOriginal);
            Assert.IsNotNull(m_History.ssrDenoiseIntermediate0);
            Assert.IsNotNull(m_History.ssrDenoiseIntermediate1);
            Assert.AreNotSame(m_History.ssrDenoiseIntermediate0, m_History.ssrDenoiseIntermediate1);
        }

        [Test]
        public void EachHistorySlotOwnsItsSampleCountSlot()
        {
            m_History.EnsureSsrPbrResources(320, 180, 320, 180, 1, TextureDimension.Tex2D);

            Assert.IsNotNull(m_History.GetSsrPbrSampleCount(0));
            Assert.IsNotNull(m_History.GetSsrPbrSampleCount(1));
            Assert.AreNotSame(m_History.GetSsrPbrSampleCount(0), m_History.GetSsrPbrSampleCount(1));
            Assert.AreNotSame(m_History.GetSsrPbrHistory(0), m_History.GetSsrPbrHistory(1));
            Assert.IsNull(m_History.GetSsrPbrSampleCount(-1));
            Assert.IsNull(m_History.GetSsrPbrSampleCount(ScreenSpaceLightingHistory.k_HistoryBufferCount));
        }

        [Test]
        public void PbrSampleCountsSurviveAHistorySwap()
        {
            m_History.EnsureSsrPbrResources(320, 180, 320, 180, 1, TextureDimension.Tex2D);
            var slotZero = m_History.GetSsrPbrSampleCount(0);
            var slotOne = m_History.GetSsrPbrSampleCount(1);

            m_History.BeginSsrPbrFrame();
            Assert.AreEqual(slotOne, m_History.GetSsrPbrSampleCount(m_History.ssrPbrWriteSlot));
            m_History.SwapSsrPbrBuffers();
            m_History.BeginSsrPbrFrame();
            Assert.AreEqual(slotZero, m_History.GetSsrPbrSampleCount(m_History.ssrPbrWriteSlot));
            Assert.AreEqual(slotOne, m_History.GetSsrPbrSampleCount(m_History.ssrPbrReadSlot));
        }

        [Test]
        public void AlgorithmSwitchResetsTheAccumulationHistory()
        {
            m_History.EnsureSsrPbrResources(320, 180, 320, 180, 1, TextureDimension.Tex2D);
            int baselineResets = m_History.ssrPbrResetCount;
            m_History.SyncSsrPbrAlgorithm(ScreenSpaceReflectionAlgorithm.PBRAccumulation);
            Assert.AreEqual(baselineResets, m_History.ssrPbrResetCount, "the first selection initializes without a reset");

            m_History.BeginSsrPbrFrame();
            Assert.IsFalse(m_History.ssrPbrHasValidHistory);
            Assert.AreEqual(-1, m_History.ssrPbrReadSlot);
            m_History.SwapSsrPbrBuffers();
            Assert.IsTrue(m_History.ssrPbrHasValidHistory);

            m_History.SyncSsrPbrAlgorithm(ScreenSpaceReflectionAlgorithm.PBRAccumulation);
            Assert.AreEqual(baselineResets, m_History.ssrPbrResetCount, "an unchanged algorithm must not reset");

            m_History.SyncSsrPbrAlgorithm(ScreenSpaceReflectionAlgorithm.Approximation);
            Assert.AreEqual(baselineResets + 1, m_History.ssrPbrResetCount);
            Assert.IsFalse(m_History.ssrPbrHasValidHistory);

            m_History.SyncSsrPbrAlgorithm(ScreenSpaceReflectionAlgorithm.PBRAccumulation);
            Assert.AreEqual(baselineResets + 2, m_History.ssrPbrResetCount);
            Assert.IsFalse(m_History.ssrPbrHasValidHistory);
        }

        [Test]
        public void PbrSlotsAlternateAndNeverOverlapInTheSameFrame()
        {
            m_History.EnsureSsrPbrResources(320, 180, 320, 180, 1, TextureDimension.Tex2D);
            for (int frame = 0; frame < 6; frame++)
            {
                m_History.BeginSsrPbrFrame();
                Assert.AreNotEqual(m_History.ssrPbrReadSlot, m_History.ssrPbrWriteSlot, $"frame {frame} reads the slot it is about to write");
                m_History.SwapSsrPbrBuffers();
            }

            Assert.IsTrue(m_History.ssrPbrHasValidHistory);
        }

        [Test]
        public void PbrResourcesFollowTheCameraResolution()
        {
            m_History.EnsureSsrPbrResources(320, 180, 320, 180, 1, TextureDimension.Tex2D);
            Assert.IsTrue(m_History.ssrPbrResourcesAllocated);
            int generation = m_History.ssrPbrResourceGeneration;

            m_History.EnsureSsrPbrResources(320, 180, 320, 180, 1, TextureDimension.Tex2D);
            Assert.AreEqual(generation, m_History.ssrPbrResourceGeneration);

            m_History.EnsureSsrPbrResources(640, 360, 640, 360, 1, TextureDimension.Tex2D);
            Assert.AreEqual(generation + 1, m_History.ssrPbrResourceGeneration);
        }

        [Test]
        public void HalfResolutionPbrResourcesFollowTheTraceSize()
        {
            m_History.EnsureSsrPbrResources(320, 180, 160, 90, 1, TextureDimension.Tex2D);
            Assert.IsTrue(m_History.ssrPbrResourcesAllocated);
            Assert.IsNotNull(m_History.ssrPbrHitPoint);
            Assert.AreEqual(160, m_History.ssrPbrWidth);
            Assert.AreEqual(90, m_History.ssrPbrHeight);
            int generation = m_History.ssrPbrResourceGeneration;

            m_History.EnsureSsrPbrResources(320, 180, 160, 90, 1, TextureDimension.Tex2D);
            Assert.AreEqual(generation, m_History.ssrPbrResourceGeneration, "an unchanged trace size must not reallocate");

            m_History.EnsureSsrPbrResources(320, 180, 320, 180, 1, TextureDimension.Tex2D);
            Assert.AreEqual(generation + 1, m_History.ssrPbrResourceGeneration, "switching the trace size reallocates");
            Assert.AreEqual(320, m_History.ssrPbrWidth);
        }

        [TestCase(true, true, false, "ScreenSpaceReflectionsAccumulateNoWorldSpeedRejectionBoth")]
        [TestCase(true, false, false, "ScreenSpaceReflectionsAccumulateNoWorldSpeedRejectionSourceOnly")]
        [TestCase(false, true, false, "ScreenSpaceReflectionsAccumulateNoWorldSpeedRejectionTargetOnly")]
        [TestCase(true, true, true, "ScreenSpaceReflectionsAccumulateHardThresholdSpeedRejectionBothDebug")]
        public void AccumulationKernelSelectionMatchesMotionAndDebugModes(
            bool surface, bool target, bool debug, string expected)
        {
            m_Settings.speedSurfaceOnly.value = surface;
            m_Settings.speedTargetOnly.value = target;
            m_Settings.enableWorldSpeedRejection.value = debug;
            m_Settings.speedSmoothReject.value = false;

            Assert.AreEqual(expected,
                ScreenSpaceLightingSsrPass.GetAccumulationKernelName(m_Settings, debug));
        }

        [Test]
        public void SwitchingBetweenScreenAndRayTracingHistoryResetsAccumulationFrames()
        {
            m_History.EnsureSsrPbrResources(320, 180, 320, 180, 1, TextureDimension.Tex2D);
            m_History.SyncSsrTracing(false);
            m_History.BeginSsrPbrFrame();
            m_History.SwapSsrPbrBuffers();
            Assert.AreEqual(1, m_History.ssrPbrAccumulatedFrameCount);

            int resetCount = m_History.ssrPbrResetCount;
            m_History.SyncSsrTracing(true);
            Assert.AreEqual(resetCount + 1, m_History.ssrPbrResetCount);
            Assert.AreEqual(0, m_History.ssrPbrAccumulatedFrameCount);
            Assert.IsFalse(m_History.ssrPbrHasValidHistory);
        }

        [Test]
        public void CameraResetInvalidatesThePbrAccumulation()
        {
            m_History.EnsureSsrPbrResources(320, 180, 320, 180, 1, TextureDimension.Tex2D);
            m_History.BeginSsrPbrFrame();
            m_History.SwapSsrPbrBuffers();
            Assert.IsTrue(m_History.ssrPbrHasValidHistory);

            int resets = m_History.ssrPbrResetCount;
            m_History.Reset(320, 180, 2);
            Assert.IsFalse(m_History.ssrPbrHasValidHistory);
            Assert.AreEqual(resets + 1, m_History.ssrPbrResetCount);
        }

        static readonly string[] k_AccumulationKernels =
        {
            "ScreenSpaceReflectionsAccumulateNoWorldSpeedRejectionBoth",
            "ScreenSpaceReflectionsAccumulateNoWorldSpeedRejectionSourceOnly",
            "ScreenSpaceReflectionsAccumulateNoWorldSpeedRejectionTargetOnly",
            "ScreenSpaceReflectionsAccumulateHardThresholdSpeedRejectionBoth",
            "ScreenSpaceReflectionsAccumulateHardThresholdSpeedRejectionSourceOnly",
            "ScreenSpaceReflectionsAccumulateHardThresholdSpeedRejectionTargetOnly",
            "ScreenSpaceReflectionsAccumulateSmoothSpeedRejectionBoth",
            "ScreenSpaceReflectionsAccumulateSmoothSpeedRejectionSourceOnly",
            "ScreenSpaceReflectionsAccumulateSmoothSpeedRejectionTargetOnly",
            "ScreenSpaceReflectionsAccumulateNoWorldSpeedRejectionBothDebug",
            "ScreenSpaceReflectionsAccumulateNoWorldSpeedRejectionSourceOnlyDebug",
            "ScreenSpaceReflectionsAccumulateNoWorldSpeedRejectionTargetOnlyDebug",
            "ScreenSpaceReflectionsAccumulateHardThresholdSpeedRejectionBothDebug",
            "ScreenSpaceReflectionsAccumulateHardThresholdSpeedRejectionSourceOnlyDebug",
            "ScreenSpaceReflectionsAccumulateHardThresholdSpeedRejectionTargetOnlyDebug",
            "ScreenSpaceReflectionsAccumulateSmoothSpeedRejectionBothDebug",
            "ScreenSpaceReflectionsAccumulateSmoothSpeedRejectionSourceOnlyDebug",
            "ScreenSpaceReflectionsAccumulateSmoothSpeedRejectionTargetOnlyDebug",
        };

        [Test]
        public void EveryAccumulationVariantCompilesOnTheEditorDevice()
        {
            if (!SystemInfo.supportsComputeShaders)
                Assert.Ignore("the accumulation kernels require a compute-capable editor device");

            string path = UniversalRenderPipelineAsset.packagePath +
                "/Shaders/Utils/ScreenSpaceLighting/ScreenSpaceReflections.compute";
            var source = AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
            Assert.IsNotNull(source, path);

            var shader = UnityEngine.Object.Instantiate(source);
            try
            {
                foreach (var kernel in k_AccumulationKernels)
                {
                    Assert.IsTrue(shader.HasKernel(kernel), kernel);
                    Assert.IsTrue(shader.IsSupported(shader.FindKernel(kernel)), kernel);
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(shader);
            }

            foreach (var message in ShaderUtil.GetComputeShaderMessages(source))
            {
                if (message.severity == ShaderCompilerMessageSeverity.Error)
                    Assert.Fail($"{message.file}:{message.line}: {message.message} {message.messageDetails}");
            }
        }

        [Test]
        public void EverySettingCombinationSelectsAnExistingAccumulationKernel()
        {
            string path = UniversalRenderPipelineAsset.packagePath +
                "/Shaders/Utils/ScreenSpaceLighting/ScreenSpaceReflections.compute";
            var source = AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
            Assert.IsNotNull(source, path);

            foreach (bool world in new[] { false, true })
            foreach (bool smooth in new[] { false, true })
            foreach (bool surface in new[] { false, true })
            foreach (bool target in new[] { false, true })
            foreach (bool debug in new[] { false, true })
            {
                m_Settings.enableWorldSpeedRejection.value = world;
                m_Settings.speedSmoothReject.value = smooth;
                m_Settings.speedSurfaceOnly.value = surface;
                m_Settings.speedTargetOnly.value = target;

                string kernel = ScreenSpaceLightingSsrPass.GetAccumulationKernelName(m_Settings, debug);
                Assert.IsTrue(source.HasKernel(kernel),
                    $"world={world} smooth={smooth} surface={surface} target={target} debug={debug} -> {kernel}");
            }
        }
    }
}