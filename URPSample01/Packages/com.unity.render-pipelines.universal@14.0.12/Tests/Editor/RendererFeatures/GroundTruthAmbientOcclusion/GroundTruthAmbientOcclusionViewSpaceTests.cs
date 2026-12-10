using NUnit.Framework;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal.Tests
{
    // Dynamic resolution scales the AO raster independently of the projection. The depth-to-view
    // coefficients rebuild view space from screen pixels, so they must take the horizontal scale
    // from the projection; deriving it from the (possibly non-uniformly scaled) raster shears the
    // reconstructed positions and leaks into the horizon search.
    [TestFixture]
    class GroundTruthAmbientOcclusionViewSpaceTests
    {
        GameObject m_CameraObject;
        GroundTruthAmbientOcclusionHistory m_History;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            RTHandles.Initialize(1280, 720);
        }

        [SetUp]
        public void SetUp()
        {
            m_CameraObject = new GameObject("GtaoViewSpaceCamera", typeof(Camera));
            m_History = new GroundTruthAmbientOcclusionHistory();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(m_CameraObject);
            m_CameraObject = null;
            m_History?.Dispose();
            m_History = null;
        }

        [Test]
        public void DepthToViewAspectTracksTheProjectionNotTheRaster()
        {
            if (!SystemInfo.supportsComputeShaders ||
                !SystemInfo.IsFormatSupported(GraphicsFormat.R32_SFloat, FormatUsage.LoadStore) ||
                !SystemInfo.IsFormatSupported(ScreenSpaceCapability.occlusionFormat, FormatUsage.LoadStore))
                Assert.Ignore("Requires load/store history and occlusion targets.");

            var camera = m_CameraObject.GetComponent<Camera>();
            camera.fieldOfView = 60f;
            camera.aspect = 16f / 9f;

            // Non-uniform scale: the raster is not 16:9 although the projection still is.
            const int areaWidth = 960;
            const int areaHeight = 405;
            m_History.EnsureResources(areaWidth, areaHeight, true, 1, TextureDimension.Tex2D);
            Assert.IsTrue(m_History.resourcesAllocated);

            var pass = new GroundTruthAmbientOcclusionPass();
            pass.Setup(m_History, new GroundTruthAmbientOcclusionSettings(), null);
            var cameraData = new CameraData { camera = camera };
            pass.ComputeShaderVariables(ref cameraData, 1, out var cb);

            var expected = GroundTruthAmbientOcclusionPass.ComputeDepthToViewParams(
                camera.projectionMatrix, areaWidth, areaHeight);
            Assert.That(cb._GtaoDepthToViewParams.x, Is.EqualTo(expected.x).Within(expected.x * 1e-4f));
            Assert.That(cb._GtaoDepthToViewParams.z, Is.EqualTo(expected.z).Within(expected.z * 1e-4f));

            // The raster-derived ratio would report this; make sure it is not what was uploaded.
            float rasterInvAspect = areaHeight / (float)areaWidth;
            float projectionInvAspect = Mathf.Abs(camera.projectionMatrix.m00 / camera.projectionMatrix.m11);
            Assert.AreNotEqual(rasterInvAspect, projectionInvAspect, "Test input must expose a non-uniform scale.");
        }

        [Test]
        public void ProjectionOffsetsAreIncludedInViewReconstruction()
        {
            var perspective = Matrix4x4.identity;
            perspective.m00 = 2f;
            perspective.m11 = 4f;
            perspective.m02 = 0.2f;
            perspective.m12 = -0.1f;
            var perspectiveParams = GroundTruthAmbientOcclusionPass.ComputeDepthToViewParams(perspective, 200, 100);

            Assert.AreEqual(new Vector4(0.005f, 0.005f, 0.4f, 0.275f), perspectiveParams);

            var orthographic = Matrix4x4.identity;
            orthographic.m00 = 0.5f;
            orthographic.m11 = 0.25f;
            orthographic.m03 = 0.2f;
            orthographic.m13 = -0.1f;
            var orthoParams = GroundTruthAmbientOcclusionPass.ComputeOrthoHalfSize(orthographic);

            Assert.AreEqual(new Vector4(2f, 4f, -0.4f, 0.4f), orthoParams);
        }
    }
}
