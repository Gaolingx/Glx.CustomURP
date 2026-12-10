using NUnit.Framework;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal.Tests
{
    [TestFixture]
    class ScreenSpaceLightingHistoryTests
    {
        ScreenSpaceLightingHistory m_History;

        // Batch mode never creates a render pipeline, so the default RTHandle system is not
        // initialized and every allocation returns without a camera-sized budget. URP does this in
        // its pipeline constructor; the allocation tests need the same setup.
        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            RTHandles.Initialize(1280, 720);
        }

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
        public void FirstFrameHasNoReadableHistoryButStillHasAWriteSlot()
        {
            m_History.BeginFrame();

            Assert.IsFalse(m_History.hasValidHistory);
            Assert.AreEqual(-1, m_History.readSlot);
            Assert.AreEqual(1, m_History.writeSlot);
            Assert.IsFalse(m_History.sameFrameConflict);
            Assert.IsNull(m_History.readColorPyramid);
            Assert.IsNull(m_History.readPreviousDepth);
        }

        [Test]
        public void SwappedHistoryIsReadFromTheSlotWrittenLastFrame()
        {
            m_History.BeginFrame();
            m_History.SwapBuffers();
            m_History.BeginFrame();

            Assert.IsTrue(m_History.hasValidHistory);
            Assert.AreEqual(1, m_History.readSlot);
            Assert.AreEqual(0, m_History.writeSlot);
            Assert.AreNotEqual(m_History.readSlot, m_History.writeSlot);
        }

        [Test]
        public void SlotsAlternateEveryFrameAndNeverOverlapInTheSameFrame()
        {
            for (int frame = 0; frame < 6; frame++)
            {
                m_History.BeginFrame();
                Assert.AreNotEqual(m_History.readSlot, m_History.writeSlot, $"frame {frame} reads the slot it is about to write");
                Assert.IsFalse(m_History.sameFrameConflict);
                m_History.SwapBuffers();
            }
        }

        [Test]
        public void ResetInvalidatesHistoryAndRestartsThePingPong()
        {
            m_History.BeginFrame();
            m_History.SwapBuffers();

            m_History.Reset(320, 180, 2);

            Assert.IsFalse(m_History.hasValidHistory);
            Assert.AreEqual(0, m_History.bufferIndex);
            Assert.AreEqual(2, m_History.resetCount);
            Assert.AreEqual(2, m_History.lastResetFrame);
        }

        [Test]
        public void ViewProjectionRollsPreviousOncePerConsecutiveFrame()
        {
            var first = Matrix4x4.Translate(new Vector3(1f, 0f, 0f));
            var second = Matrix4x4.Translate(new Vector3(2f, 0f, 0f));
            var duplicate = Matrix4x4.Translate(new Vector3(3f, 0f, 0f));

            m_History.RecordViewProj(0, first, 10);
            Assert.IsFalse(m_History.TryGetPreviousViewProj(0, out _));

            m_History.RecordViewProj(0, second, 11);
            Assert.IsTrue(m_History.TryGetPreviousViewProj(0, out var previous));
            Assert.AreEqual(first, previous);

            m_History.RecordViewProj(0, duplicate, 11);
            Assert.IsTrue(m_History.TryGetPreviousViewProj(0, out previous));
            Assert.AreEqual(first, previous);

            m_History.RecordViewProj(0, duplicate, 13);
            Assert.IsFalse(m_History.TryGetPreviousViewProj(0, out _));
        }

        [Test]
        public void ViewProjectionResetInvalidatesPreviousFrame()
        {
            m_History.RecordViewProj(0, Matrix4x4.identity, 10);
            m_History.RecordViewProj(0, Matrix4x4.Translate(Vector3.right), 11);

            m_History.Reset(320, 180, 12);

            Assert.IsFalse(m_History.TryGetPreviousViewProj(0, out _));
        }

        [Test]
        public void ViewProjectionHistoryIsIsolatedPerEye()
        {
            m_History.RecordViewProj(0, Matrix4x4.identity, 10);
            m_History.RecordViewProj(1, Matrix4x4.Translate(Vector3.up), 10);
            m_History.RecordViewProj(0, Matrix4x4.Translate(Vector3.right), 11);

            Assert.IsTrue(m_History.TryGetPreviousViewProj(0, out var previousLeft));
            Assert.AreEqual(Matrix4x4.identity, previousLeft);
            Assert.IsFalse(m_History.TryGetPreviousViewProj(1, out _));

            m_History.RecordViewProj(1, Matrix4x4.Translate(Vector3.up * 2f), 11);
            Assert.IsTrue(m_History.TryGetPreviousViewProj(1, out var previousRight));
            Assert.AreEqual(Matrix4x4.Translate(Vector3.up), previousRight);
        }

        [Test]
        public void XrHistoryValidityRequiresPreviousMatricesForEveryView()
        {
            var views = new ScreenSpaceLightingXrViewConstants[2];
            views[0].hasPreviousViewProj = true;

            Assert.IsFalse(ScreenSpaceLightingXr.HasPreviousViewProjections(views, 2));

            views[1].hasPreviousViewProj = true;
            Assert.IsTrue(ScreenSpaceLightingXr.HasPreviousViewProjections(views, 2));
        }

        [Test]
        public void SameSizeKeepsResourcesAndSizeChangeReallocates()
        {
            m_History.BeginFrame();
            m_History.EnsureResources(320, 180, 1, TextureDimension.Tex2D, GraphicsFormat.R16G16B16A16_SFloat);
            var colorPyramid = m_History.writeColorPyramid;

            m_History.EnsureResources(320, 180, 1, TextureDimension.Tex2D, GraphicsFormat.R16G16B16A16_SFloat);

            Assert.AreSame(colorPyramid, m_History.writeColorPyramid);

            // The depth mip chain belongs to the shared ScreenSpaceDepthPyramidSystem, so only the
            // color history reallocates when the viewport size changes.
            m_History.EnsureResources(640, 360, 1, TextureDimension.Tex2D, GraphicsFormat.R16G16B16A16_SFloat);

            Assert.AreNotSame(colorPyramid, m_History.writeColorPyramid);
            Assert.AreEqual(640, m_History.writeColorPyramid.rt.width);
            Assert.AreEqual(360, m_History.writeColorPyramid.rt.height);

            var resizedPyramid = m_History.writeColorPyramid;
            var cameraFormat = GraphicsFormat.R8G8B8A8_UNorm;
            m_History.EnsureResources(640, 360, 1, TextureDimension.Tex2D, cameraFormat);
            Assert.AreNotSame(resizedPyramid, m_History.writeColorPyramid);
            Assert.AreEqual(cameraFormat, m_History.colorFormat);
        }

        [Test]
        public void AllocatedResourcesMatchTheRequestedLayout()
        {
            m_History.EnsureResources(320, 180, 2, TextureDimension.Tex2DArray, GraphicsFormat.R16G16B16A16_SFloat);

            // The depth mip chain is owned by ScreenSpaceDepthPyramidSystem, so this fixture only
            // checks the resources the history allocates itself.
            Assert.IsNotNull(m_History.GetHistoryColorPyramid(0));
            Assert.IsNotNull(m_History.GetPreviousDepth(0));
            Assert.AreEqual(2, m_History.slices);
            Assert.AreEqual(TextureDimension.Tex2DArray, m_History.dimension);
            Assert.AreEqual(2, m_History.GetHistoryColorPyramid(0).rt.volumeDepth);
            Assert.AreEqual(ScreenSpaceLightingHistory.ComputeColorPyramidMipCount(320, 180), m_History.colorPyramidMipCount);
        }

        [Test]
        public void DisposeReleasesAllocatedResources()
        {
            m_History.EnsureResources(320, 180, 1, TextureDimension.Tex2D, GraphicsFormat.R16G16B16A16_SFloat);

            m_History.Dispose();

            Assert.IsFalse(m_History.resourcesAllocated);
            Assert.IsNull(m_History.depthPyramid);
            Assert.IsNull(m_History.GetHistoryColorPyramid(0));
            Assert.IsNull(m_History.GetHistoryColorPyramid(1));
            Assert.IsNull(m_History.GetPreviousDepth(0));
            Assert.IsNull(m_History.GetPreviousDepth(1));
        }

        [Test]
        public void ColorPyramidHistoryExpiresWhenCapturesStop()
        {
            m_History.BeginFrame();
            m_History.EnsureResources(320, 180, 1, TextureDimension.Tex2D, GraphicsFormat.R16G16B16A16_SFloat);
            Assert.IsFalse(m_History.IsColorPyramidValid(Time.frameCount));

            m_History.SwapBuffers();
            m_History.BeginFrame();
            Assert.IsTrue(m_History.IsColorPyramidValid(Time.frameCount));
            Assert.IsFalse(m_History.IsColorPyramidValid(Time.frameCount + 2));

            m_History.Reset(320, 180, 2);
            Assert.IsFalse(m_History.IsColorPyramidValid(Time.frameCount));
        }

        [Test]
        public void ColorPyramidTargetsTheHistoryWriteSlot()
        {
            m_History.BeginFrame();
            m_History.EnsureResources(320, 180, 1, TextureDimension.Tex2D, GraphicsFormat.R16G16B16A16_SFloat);

            Assert.AreSame(m_History.GetHistoryColorPyramid(m_History.writeSlot), m_History.writeColorPyramid);
            Assert.AreEqual(ScreenSpaceLightingHistory.ComputeColorPyramidMipCount(320, 180), m_History.colorPyramidMipCount);

            // The same layout keeps the allocations instead of rebuilding the chain every frame.
            var pyramid = m_History.writeColorPyramid;
            m_History.EnsureResources(320, 180, 1, TextureDimension.Tex2D, GraphicsFormat.R16G16B16A16_SFloat);
            Assert.AreSame(pyramid, m_History.writeColorPyramid);
        }

        [Test]
        public void ViewportScaleAndLimitMatchesTheColorPyramidTexelBounds()
        {
            Vector4 scaleAndLimit = ScreenSpaceLightingRenderUtils.ComputeViewportScaleAndLimit(960, 540, 1024, 576);

            Assert.AreEqual(960f / 1024f, scaleAndLimit.x, 1e-6f);
            Assert.AreEqual(540f / 576f, scaleAndLimit.y, 1e-6f);
            Assert.AreEqual(959.5f / 1024f, scaleAndLimit.z, 1e-6f);
            Assert.AreEqual(539.5f / 576f, scaleAndLimit.w, 1e-6f);
        }

        [TestCase(1920, 1080, false, 0.5f, 0.75f, 1920, 1080)]
        [TestCase(1920, 1080, true, 0.5f, 0.75f, 960, 810)]
        [TestCase(1919, 1079, true, 0.5f, 0.75f, 960, 810)]
        [TestCase(1, 1, true, 0.1f, 0.1f, 1, 1)]
        public void DynamicViewportScalesOnlyOptedInTargetsAndRoundsUp(
            int width, int height, bool dynamicScale, float scaleX, float scaleY, int expectedWidth, int expectedHeight)
        {
            Assert.AreEqual(new Vector2Int(expectedWidth, expectedHeight),
                ScreenSpaceLightingRenderUtils.ComputeViewportSize(width, height, dynamicScale, new Vector2(scaleX, scaleY)));
        }

        [Test]
        public void CameraViewportRequiresBothDescriptorAndCameraDynamicResolution()
        {
            var cameraObject = new GameObject("DRS viewport test");
            try
            {
                var camera = cameraObject.AddComponent<Camera>();
                var cameraData = new CameraData
                {
                    camera = camera,
                    cameraTargetDescriptor = new RenderTextureDescriptor(1919, 1079) { useDynamicScale = true }
                };
                camera.allowDynamicResolution = false;
                Assert.AreEqual(new Vector2Int(1919, 1079), ScreenSpaceLightingRenderUtils.GetViewportSize(cameraData));

                camera.allowDynamicResolution = true;
                var expected = ScreenSpaceLightingRenderUtils.ComputeViewportSize(1919, 1079, true,
                    new Vector2(ScalableBufferManager.widthScaleFactor, ScalableBufferManager.heightScaleFactor));
                Assert.AreEqual(expected, ScreenSpaceLightingRenderUtils.GetViewportSize(cameraData));

                cameraData.cameraTargetDescriptor.useDynamicScale = false;
                Assert.AreEqual(new Vector2Int(1919, 1079), ScreenSpaceLightingRenderUtils.GetViewportSize(cameraData));
            }
            finally
            {
                Object.DestroyImmediate(cameraObject);
            }
        }

        [Test]
        public void DynamicViewportChangeResetsAllHistoryBeforeReadHandlesAreExposed()
        {
            var cameraObject = new GameObject("DRS history test");
            using var store = new CameraHistoryStore<ScreenSpaceLightingHistory>();
            try
            {
                var camera = cameraObject.AddComponent<Camera>();
                var history = store.GetOrCreate(camera, 0, 320, 180, 1, 0, out _);
                history.BeginFrame();
                history.EnsureResources(320, 180, 1, TextureDimension.Tex2D, GraphicsFormat.R16G16B16A16_SFloat);
                history.SwapBuffers();
                history.BeginSsgiFrame();
                history.SwapSsgiBuffers();
                history.BeginSsrPbrFrame();
                history.SwapSsrPbrBuffers();
                history.BeginFrame();
                Assert.IsNotNull(history.readColorPyramid);

                var resized = store.GetOrCreate(camera, 0, 160, 135, 2, 0, out bool reset);
                resized.BeginFrame();

                Assert.AreSame(history, resized);
                Assert.IsTrue(reset);
                Assert.IsNull(resized.readColorPyramid);
                Assert.IsNull(resized.readPreviousDepth);
                Assert.IsNull(resized.readPreviousNormals);
                Assert.IsFalse(resized.ssgiHasValidHistory);
                Assert.IsFalse(resized.ssrPbrHasValidHistory);
                Assert.AreEqual(-1, resized.readSlot);
            }
            finally
            {
                Object.DestroyImmediate(cameraObject);
            }
        }

        [Test]
        public void CompactHistoryAndPackedAtlasKeepPhysicalViewportDimensions()
        {
            var viewport = ScreenSpaceLightingRenderUtils.ComputeViewportSize(641, 361, true, new Vector2(0.5f, 0.75f));
            m_History.EnsureResources(viewport.x, viewport.y, 1, TextureDimension.Tex2D, GraphicsFormat.R16G16B16A16_SFloat);
            Assert.IsFalse(m_History.writeColorPyramid.rt.useDynamicScale);
            Assert.AreEqual(viewport, ScreenSpaceLightingRenderUtils.GetRenderTargetSize(m_History.writeColorPyramid));

            var info = new PackedMipChainInfo();
            info.ComputePackedMipChainInfo(viewport, applyDynamicResolution: false);
            Assert.AreEqual(viewport, info.mipLevelSizes[0]);
            for (int mip = 0; mip < info.mipLevelCount; mip++)
            {
                Assert.LessOrEqual(info.mipLevelOffsets[mip].x + info.mipLevelSizes[mip].x, info.textureSize.x);
                Assert.LessOrEqual(info.mipLevelOffsets[mip].y + info.mipLevelSizes[mip].y, info.textureSize.y);
            }
        }

        [Test]
        public void TransparentRasterAllocationDoesNotChangeCompactComputeDimensions()
        {
            m_History.EnsureTransparentSsrResources(160, 135, 1, TextureDimension.Tex2D, 320, 180, true);
            Assert.AreEqual(320, m_History.transparentDepth.rt.width);
            Assert.AreEqual(180, m_History.transparentNormals.rt.height);
            Assert.AreEqual(160, m_History.ssrTransparentHitPoint.rt.width);
            Assert.AreEqual(135, m_History.ssrTransparentOutput.rt.height);
            Assert.IsFalse(m_History.ssrTransparentHitPoint.rt.useDynamicScale);
            Assert.IsFalse(m_History.ssrTransparentOutput.rt.useDynamicScale);

            int generation = m_History.transparentResourceGeneration;
            m_History.EnsureTransparentSsrResources(160, 135, 1, TextureDimension.Tex2D, 320, 180, true);
            Assert.AreEqual(generation, m_History.transparentResourceGeneration);
            m_History.EnsureTransparentSsrResources(160, 135, 1, TextureDimension.Tex2D, 640, 360, true);
            Assert.Greater(m_History.transparentResourceGeneration, generation);
            Assert.AreEqual(640, m_History.transparentDepth.rt.width);
            Assert.AreEqual(160, m_History.ssrTransparentOutput.rt.width);
        }

        [Test]
        public void ColorPyramidMipCountStopsBelowTheGaussianBlock()
        {
            Assert.AreEqual(9, ScreenSpaceLightingHistory.ComputeColorPyramidMipCount(1280, 720));
            Assert.AreEqual(2, ScreenSpaceLightingHistory.ComputeColorPyramidMipCount(8, 8));
            Assert.AreEqual(1, ScreenSpaceLightingHistory.ComputeColorPyramidMipCount(4, 4));
        }
    }
}