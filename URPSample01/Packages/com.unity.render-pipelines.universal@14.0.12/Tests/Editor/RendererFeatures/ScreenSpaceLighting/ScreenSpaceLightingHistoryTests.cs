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

        [Test]
        public void ColorPyramidMipCountStopsBelowTheGaussianBlock()
        {
            Assert.AreEqual(9, ScreenSpaceLightingHistory.ComputeColorPyramidMipCount(1280, 720));
            Assert.AreEqual(2, ScreenSpaceLightingHistory.ComputeColorPyramidMipCount(8, 8));
            Assert.AreEqual(1, ScreenSpaceLightingHistory.ComputeColorPyramidMipCount(4, 4));
        }
    }
}