using System;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal.Tests
{
    [TestFixture]
    class ScreenSpaceLightingSsgiTests
    {
        ScreenSpaceLightingHistory m_History;

        [SetUp]
        public void SetUp()
        {
            m_History = new ScreenSpaceLightingHistory();
            m_History.Reset(320, 180, 1);
        }

        [TearDown]
        public void TearDown()
        {
            m_History?.Dispose();
        }

        [Test]
        public void SsgiPassOrderIsTraceThenBindThenCleanup()
        {
            Assert.AreEqual(205, (int)ScreenSpaceLightingSsgiPass.k_RenderPassEvent);
            Assert.AreEqual(207, (int)ScreenSpaceLightingSetupPass.k_RenderPassEvent);
            Assert.AreEqual(300, (int)ScreenSpaceLightingCleanupPass.k_RenderPassEvent);
            Assert.Less((int)ScreenSpaceLightingSsgiPass.k_RenderPassEvent, (int)RenderPassEvent.BeforeRenderingGbuffer);
            Assert.Greater((int)ScreenSpaceLightingCleanupPass.k_RenderPassEvent, (int)RenderPassEvent.BeforeRenderingOpaques);
        }

        [Test]
        public void VolumeComponentExposesSsgiQualityControls()
        {
            var ssgi = ScriptableObject.CreateInstance<ScreenSpaceGlobalIllumination>();
            try
            {
                Assert.IsFalse(ssgi.enabled.value);
                Assert.IsTrue(ssgi.fullResolution.value);
                Assert.AreEqual(32, ssgi.maxRaySteps.value);
                Assert.AreEqual(0.1f, ssgi.depthBufferThickness.value, 1e-5f);
                Assert.AreEqual(1f, ssgi.intensity.value, 1e-5f);
                Assert.IsTrue(ssgi.temporalAccumulation.value);
                Assert.IsTrue(ssgi.denoise.value);
                Assert.IsTrue(ssgi.secondDenoiserPass.value);
                Assert.IsFalse(ssgi.halfResolutionDenoiser.value);
                Assert.IsTrue(ssgi.bilateralUpsample.value);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(ssgi);
            }
        }

        [Test]
        public void FirstSsgiFrameHasNoReadableHistoryButStillHasAWriteSlot()
        {
            m_History.BeginSsgiFrame();

            Assert.IsFalse(m_History.ssgiHasValidHistory);
            Assert.AreEqual(-1, m_History.ssgiReadSlot);
            Assert.AreEqual(1, m_History.ssgiWriteSlot);
            Assert.IsNull(m_History.GetSsgiHistoryHF(m_History.ssgiReadSlot));
        }

        [Test]
        public void SsgiSlotsAlternateAndNeverOverlapInTheSameFrame()
        {
            for (int frame = 0; frame < 6; frame++)
            {
                m_History.BeginSsgiFrame();
                Assert.AreNotEqual(m_History.ssgiReadSlot, m_History.ssgiWriteSlot, $"frame {frame} reads the slot it is about to write");
                m_History.SwapSsgiBuffers();
            }

            Assert.IsTrue(m_History.ssgiHasValidHistory);
        }

        [Test]
        public void ResetInvalidatesSsgiHistory()
        {
            m_History.BeginSsgiFrame();
            m_History.SwapSsgiBuffers();

            m_History.Reset(320, 180, 2);

            Assert.IsFalse(m_History.ssgiHasValidHistory);
            Assert.AreEqual(0, m_History.ssgiBufferIndex);
            Assert.AreEqual(-1, m_History.ssgiReadSlot);
        }

        [Test]
        public void SsgiResourcesFollowTheTraceResolution()
        {
            m_History.EnsureSsgiResources(320, 180, 160, 90, 1, TextureDimension.Tex2D);

            Assert.IsTrue(m_History.ssgiResourcesAllocated);
            Assert.AreEqual(160, m_History.ssgiTraceWidth);
            Assert.AreEqual(90, m_History.ssgiTraceHeight);

            int generation = m_History.ssgiResourceGeneration;
            m_History.EnsureSsgiResources(320, 180, 160, 90, 1, TextureDimension.Tex2D);
            Assert.AreEqual(generation, m_History.ssgiResourceGeneration, "an unchanged size must not reallocate");

            m_History.EnsureSsgiResources(320, 180, 320, 180, 1, TextureDimension.Tex2D);
            Assert.AreEqual(generation + 1, m_History.ssgiResourceGeneration);
            Assert.AreEqual(320, m_History.ssgiTraceWidth);
            Assert.AreEqual(180, m_History.ssgiTraceHeight);
        }

        [Test]
        public void PointDistributionInitializationIsOwnedByEachHistoryBuffer()
        {
            var secondHistory = new ScreenSpaceLightingHistory();
            try
            {
                m_History.EnsureSsgiResources(320, 180, 320, 180, 1, TextureDimension.Tex2D);
                secondHistory.EnsureSsgiResources(320, 180, 320, 180, 1, TextureDimension.Tex2D);

                Assert.AreNotSame(m_History.ssgiPointDistribution, secondHistory.ssgiPointDistribution);
                Assert.IsFalse(m_History.ssgiPointDistributionInitialized);
                Assert.IsFalse(secondHistory.ssgiPointDistributionInitialized);

                m_History.MarkSsgiPointDistributionInitialized();
                Assert.IsTrue(m_History.ssgiPointDistributionInitialized);
                Assert.IsFalse(secondHistory.ssgiPointDistributionInitialized);

                m_History.EnsureSsgiResources(640, 360, 640, 360, 1, TextureDimension.Tex2D);
                Assert.IsFalse(m_History.ssgiPointDistributionInitialized);
            }
            finally
            {
                secondHistory.Dispose();
            }
        }

        [Test]
        public void PointDistributionDispatchMatchesTheBufferLength()
        {
            string packageRoot = Path.Combine(
                Path.GetDirectoryName(Application.dataPath),
                "Packages",
                "com.unity.render-pipelines.universal@14.0.12");
            string pass = File.ReadAllText(Path.Combine(packageRoot,
                "Runtime/RendererFeatures/ScreenSpaceLighting/Passes/SsgiPass.cs"));
            string compute = File.ReadAllText(Path.Combine(packageRoot,
                "Shaders/Utils/Denoising/DiffuseDenoiser.compute"));

            StringAssert.Contains("DispatchCompute(cmd, denoiserCompute, kernel, 1, 1, 1, s_PointDistribution)", pass);
            StringAssert.Contains("[numthreads(SSGI_POINT_DISTRIBUTION_COUNT, 1, 1)]", compute);
            Assert.AreEqual(64, ScreenSpaceLightingHistory.k_SsgiPointDistributionCount);
        }

        [Test]
        public void SsgiConstantBufferLayoutMatchesTheGeneratedInclude()
        {
            var expectedFields = new[]
            {
                "_SsgiScreenSize",
                "_SsgiTraceSize",
                "_SsgiRayMarchingParams",
                "_SsgiRayMarchingParams2",
                "_SsgiZBufferParams",
                "_SsgiColorPyramidScaleAndLimitPrev",
                "_SsgiTemporalParams",
                "_SsgiDenoiserParams",
                "_SsgiCameraPositionWS",
                "_SsgiPrevInvViewProj",
            };

            var fields = typeof(ScreenSpaceLightingSsgiShaderVariables)
                .GetFields(BindingFlags.Public | BindingFlags.Instance)
                .Select(field => field.Name)
                .ToArray();

            CollectionAssert.AreEqual(expectedFields, fields);

            foreach (var field in typeof(ScreenSpaceLightingSsgiShaderVariables).GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                Assert.IsTrue(
                    field.FieldType == typeof(Vector4) || field.FieldType == typeof(Matrix4x4),
                    $"{field.Name} uses {field.FieldType.Name}; only Vector4 and Matrix4x4 map to the HLSL buffer.");
            }

            // Nine Vector4 blocks and one matrix = 144 + 64 bytes.
            Assert.AreEqual(9 * 16 + 1 * 64, System.Runtime.InteropServices.Marshal.SizeOf<ScreenSpaceLightingSsgiShaderVariables>());
        }

        [TestCase(18, 10, false)]
        [TestCase(17, 9, false)]
        [TestCase(1, 1, false)]
        [TestCase(17, 9, true)]
        public void BilateralUpsampleMatchesHdrpTapsAcrossTileEdges(int width, int height, bool array)
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback ||
                (array && !SystemInfo.supports2DArrayTextures))
                Assert.Ignore("GPU compute readback is required.");

            int lowWidth = Mathf.Max(1, width / 2);
            int lowHeight = Mathf.Max(1, height / 2);
            int slices = array ? 2 : 1;
            var lowPixels = new Color[slices][];
            var depthPixels = new Color[slices][];
            for (int slice = 0; slice < slices; ++slice)
            {
                lowPixels[slice] = new Color[lowWidth * lowHeight];
                depthPixels[slice] = new Color[width * height];
                for (int y = 0; y < lowHeight; ++y)
                for (int x = 0; x < lowWidth; ++x)
                    lowPixels[slice][y * lowWidth + x] =
                        new Color(0.2f + x * 0.13f, 0.1f + y * 0.17f, 0.4f + slice, slice == 0 ? 0f : 0.7f);
                for (int y = 0; y < height; ++y)
                for (int x = 0; x < width; ++x)
                    depthPixels[slice][y * width + x] =
                        new Color(x < width / 2 ? 0.2f : 0.8f, 0, 0, 0);
            }

            Texture low;
            Texture depth;
            if (array)
            {
                var lowArray = new Texture2DArray(lowWidth, lowHeight, slices, TextureFormat.RGBAFloat, false, true);
                var depthArray = new Texture2DArray(width, height, slices, TextureFormat.RFloat, false, true);
                for (int slice = 0; slice < slices; ++slice)
                {
                    lowArray.SetPixels(lowPixels[slice], slice);
                    depthArray.SetPixels(depthPixels[slice], slice);
                }
                lowArray.Apply();
                depthArray.Apply();
                low = lowArray;
                depth = depthArray;
            }
            else
            {
                var lowTexture = new Texture2D(lowWidth, lowHeight, TextureFormat.RGBAFloat, false, true);
                var depthTexture = new Texture2D(width, height, TextureFormat.RFloat, false, true);
                lowTexture.SetPixels(lowPixels[0]);
                depthTexture.SetPixels(depthPixels[0]);
                lowTexture.Apply();
                depthTexture.Apply();
                low = lowTexture;
                depth = depthTexture;
            }

            var descriptor = new RenderTextureDescriptor(width, height, RenderTextureFormat.ARGBFloat, 0)
            {
                enableRandomWrite = true,
                dimension = array ? TextureDimension.Tex2DArray : TextureDimension.Tex2D,
                volumeDepth = slices
            };
            var output = new RenderTexture(descriptor);
            output.Create();
            var shader = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                UniversalRenderPipelineAsset.packagePath + "/Shaders/Utils/ScreenSpaceCommon/BilateralUpsample.compute"));
            try
            {
                if (array) shader.EnableKeyword("SSL_XR_ARRAY");
                else shader.DisableKeyword("SSL_XR_ARRAY");
                int kernel = shader.FindKernel("BilateralUpSampleColor");
                shader.SetVector("_SsgiScreenSize", new Vector4(width, height, 1f / width, 1f / height));
                shader.SetVector("_SsgiTraceSize", new Vector4(lowWidth, lowHeight, 1f / lowWidth, 1f / lowHeight));
                shader.SetTexture(kernel, "_SsgiDepthTexture", depth);
                shader.SetTexture(kernel, "_SsgiLowResolutionTexture", low);
                shader.SetTexture(kernel, "_SsgiUpsampledTextureRW", output);
                shader.Dispatch(kernel, (width + 7) / 8, (height + 7) / 8, slices);
                var request = AsyncGPUReadback.Request(output, 0, TextureFormat.RGBAFloat);
                request.WaitForCompletion();
                Assert.IsFalse(request.hasError);
                for (int slice = 0; slice < slices; ++slice)
                {
                    var actual = request.GetData<Color>(slice);
                    for (int y = 0; y < height; ++y)
                    for (int x = 0; x < width; ++x)
                    {
                        Color sum = Color.clear;
                        float weights = 0f;
                        float highDepth = depthPixels[slice][y * width + x].r;
                        for (int dy = 0; dy < 2; ++dy)
                        for (int dx = 0; dx < 2; ++dx)
                        {
                            int ox = dx + (x % 2 == 0 ? -1 : 0);
                            int oy = dy + (y % 2 == 0 ? -1 : 0);
                            int lx = Mathf.Clamp(x / 2 + ox, 0, lowWidth - 1);
                            int ly = Mathf.Clamp(y / 2 + oy, 0, lowHeight - 1);
                            float distanceX = ox - (x % 2 == 0 ? -0.25f : 0.25f);
                            float distanceY = oy - (y % 2 == 0 ? -0.25f : 0.25f);
                            float spatial = Mathf.Exp(-distanceX * distanceX - distanceY * distanceY);
                            float weight = spatial / (Mathf.Abs(highDepth - depthPixels[slice][ly * 2 * width + lx * 2].r) + 1e-5f);
                            sum += lowPixels[slice][ly * lowWidth + lx] * weight;
                            weights += weight;
                        }
                        Color expected = (sum + new Color(1, 1, 1, 0)) / (weights + 1f);
                        expected.a = sum.a / weights;
                        Color pixel = actual[y * width + x];
                        for (int channel = 0; channel < 4; ++channel)
                            Assert.AreEqual(expected[channel], pixel[channel], 2e-5f, $"({x},{y}) slice={slice} channel={channel}");
                    }
                }
                foreach (var message in ShaderUtil.GetComputeShaderMessages(shader))
                    if (message.severity == ShaderCompilerMessageSeverity.Error)
                        Assert.Fail(message.message);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(shader);
                UnityEngine.Object.DestroyImmediate(output);
                UnityEngine.Object.DestroyImmediate(depth);
                UnityEngine.Object.DestroyImmediate(low);
            }
        }

        [Test]
        public void FeatureEnqueuesSsgiPassForEveryVolumeToggle()
        {
            var camera = ScreenSpaceTestUtils.CreateCamera("SsgiCamera");
            var rendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
            rendererData.debugShaders = new ScriptableRendererData.DebugShaderResources();
            var renderer = new ScreenSpaceTestUtils.TestRenderer(rendererData);
            var feature = ScriptableObject.CreateInstance<ScreenSpaceLightingRendererFeature>();
            var stack = VolumeManager.instance.CreateStack();
            var previousStack = VolumeManager.instance.stack;
            VolumeManager.instance.stack = stack;
            try
            {
                feature.Create();
                stack.GetComponent<ScreenSpaceGlobalIllumination>().enabled.Override(true);
                var renderingData = ScreenSpaceTestUtils.CreateRenderingData(ScreenSpaceTestUtils.CreateCameraData(camera));
                feature.AddRenderPasses(renderer, ref renderingData);

                Assert.Contains(feature.ssgiPass, renderer.queuedPasses);
                Assert.Contains(feature.cleanupPass, renderer.queuedPasses);
                // Scheduling is by event, not enqueue order: the SSGI dispatch must run before the
                // material binding pass.
                Assert.Less(
                    (int)feature.ssgiPass.renderPassEvent,
                    (int)feature.setupPass.renderPassEvent);
            }
            finally
            {
                VolumeManager.instance.stack = previousStack;
                stack.Dispose();
                feature.Dispose();
                UnityEngine.Object.DestroyImmediate(feature);
                renderer.Dispose();
                UnityEngine.Object.DestroyImmediate(rendererData);
                ScreenSpaceTestUtils.DestroyCamera(camera);
            }
        }
    }
}