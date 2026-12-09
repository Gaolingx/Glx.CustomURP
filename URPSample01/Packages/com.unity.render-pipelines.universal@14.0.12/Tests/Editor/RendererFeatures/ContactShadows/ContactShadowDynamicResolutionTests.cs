using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace UnityEditor.Rendering.Universal.Tests
{
    // The lit shaders load the contact shadow mask with physical screen pixels and the shared depth
    // atlas is built at the physical viewport. The history must therefore be allocated from the
    // viewport, not from the nominal target, which hardware dynamic resolution leaves larger.
    [TestFixture]
    class ContactShadowDynamicResolutionTests
    {
        const string k_PackageRoot = "Packages/com.unity.render-pipelines.universal@14.0.12";
        const string k_FeaturePath = k_PackageRoot +
            "/Runtime/RendererFeatures/ContactShadows/ScreenSpaceContactShadowsRendererFeature.cs";

        static string ReadSource(string relativePath)
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            string path = Path.Combine(projectRoot, relativePath);
            Assert.IsTrue(File.Exists(path), $"Source file not found: {path}");
            return File.ReadAllText(path);
        }

        [Test]
        public void HistoryAllocatesThePhysicalViewport()
        {
            string feature = ReadSource(k_FeaturePath);

            StringAssert.Contains("ScreenSpaceLightingRenderUtils.GetViewportSize(camera)", feature);
            StringAssert.DoesNotContain("descriptor.width, descriptor.height", feature);
        }
    }
}
