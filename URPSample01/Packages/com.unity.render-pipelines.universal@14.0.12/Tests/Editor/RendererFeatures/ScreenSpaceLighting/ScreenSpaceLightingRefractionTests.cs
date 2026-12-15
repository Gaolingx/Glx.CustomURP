using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal.Tests
{
    // T11: the refraction bindings run after the color pyramid and the transparent prepass, and
    // before transparent SSR and the URP transparent draw. The volume defaults mirror HDRP and the
    // effect is opt-in, so a missing override never changes an existing camera.
    [TestFixture]
    class ScreenSpaceLightingRefractionTests
    {
        [Test]
        public void VolumeDefaultsMatchHDRPAndAreOptOut()
        {
            var refraction = ScriptableObject.CreateInstance<ScreenSpaceRefraction>();
            try
            {
                Assert.IsFalse(refraction.enabled.value, "Screen-space refraction must be opt-in by default.");
                Assert.AreEqual(0.1f, refraction.screenFadeDistance.value, 1e-6f);
                Assert.AreEqual(1f, refraction.intensity.value, 1e-6f);
            }
            finally
            {
                Object.DestroyImmediate(refraction);
            }
        }

        [Test]
        public void RefractionBindingsRunAfterTheChainAndBeforeTheMainTransparentDraw()
        {
            int prepass = (int)ScreenSpaceLightingTransparentDepthNormalsPass.k_RenderPassEvent;
            int transparentSsr = (int)ScreenSpaceLightingTransparentSsrPass.k_RenderPassEvent;
            int preRefraction = (int)UniversalTransparentPassEvents.k_PreRefractionTransparent;
            int pyramid = (int)ScreenSpaceLightingCurrentColorPyramidPass.k_RenderPassEvent;
            int bindings = (int)ScreenSpaceLightingRefractionPass.k_RenderPassEvent;

            Assert.AreEqual(445, prepass);
            Assert.AreEqual(446, transparentSsr);
            Assert.AreEqual(447, preRefraction);
            Assert.AreEqual(448, pyramid);
            Assert.AreEqual(449, bindings);
            Assert.Less(prepass, transparentSsr);
            Assert.Less(transparentSsr, preRefraction);
            Assert.Less(preRefraction, pyramid);
            Assert.Less(pyramid, bindings);
            Assert.Less(bindings, (int)RenderPassEvent.BeforeRenderingTransparents);
            Assert.Greater(bindings, (int)RenderPassEvent.AfterRenderingSkybox);
        }

        [Test]
        public void KeywordStringsStayStable()
        {
            Assert.AreEqual("_SCREEN_SPACE_REFRACTION", ShaderKeywordStrings.RefractionKeyword);
            Assert.AreEqual("_REFRACTION_PLANE", ShaderKeywordStrings.RefractionPlane);
            Assert.AreEqual("_REFRACTION_SPHERE", ShaderKeywordStrings.RefractionSphere);
            Assert.AreEqual("_REFRACTION_THIN", ShaderKeywordStrings.RefractionThin);
        }

        [Test]
        public void FeatureOwnsTheRefractionPass()
        {
            var feature = ScriptableObject.CreateInstance<ScreenSpaceLightingRendererFeature>();
            try
            {
                feature.Create();
                Assert.IsNotNull(feature.refractionPass, "The Screen Space Lighting feature must create the refraction binding pass.");
            }
            finally
            {
                Object.DestroyImmediate(feature);
            }
        }

        [Test]
        public void RefractionMaterialBindingsAreResetByTheSslLifecycle()
        {
            var projectRoot = Path.GetDirectoryName(Application.dataPath);
            var passPath = Path.Combine(
                projectRoot, "Packages", "com.unity.render-pipelines.universal@14.0.12",
                "Runtime", "RendererFeatures", "ScreenSpaceLighting", "Passes", "ScreenSpaceLightingSetupPass.cs");
            var featurePath = Path.Combine(
                projectRoot, "Packages", "com.unity.render-pipelines.universal@14.0.12",
                "Runtime", "RendererFeatures", "ScreenSpaceLighting", "ScreenSpaceLightingRendererFeature.cs");
            var rendererPath = Path.Combine(
                projectRoot, "Packages", "com.unity.render-pipelines.universal@14.0.12",
                "Runtime", "ScriptableRenderer.cs");
            Assert.IsTrue(File.Exists(passPath), $"SSL state pass source not found at {passPath}.");

            var pass = File.ReadAllText(passPath);
            StringAssert.Contains("ScreenSpaceRefractionKeyword", pass);
            StringAssert.Contains("RefractionParams", pass);
            StringAssert.Contains("RefractionProbeCount", pass);
            StringAssert.Contains("RefractionColorPyramid", pass);
            StringAssert.Contains("RefractionDepthTexture", pass);

            var feature = File.ReadAllText(featurePath);
            StringAssert.Contains("renderer.EnqueuePass(m_GlobalStateResetPass);", feature);
            StringAssert.DoesNotContain("m_GlobalStateCleanupPass", feature);
            StringAssert.Contains("public override void OnCameraCleanup(CommandBuffer cmd)", pass);

            var renderer = File.ReadAllText(rendererPath);
            StringAssert.DoesNotContain("_SslRefraction", renderer);
        }
    }
}