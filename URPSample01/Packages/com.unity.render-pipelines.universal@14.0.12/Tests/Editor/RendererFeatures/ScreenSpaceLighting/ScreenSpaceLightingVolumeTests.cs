using System;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal.Tests
{
    [TestFixture]
    class ScreenSpaceLightingVolumeTests
    {
        VolumeStack m_Stack;

        [SetUp]
        public void SetUp()
        {
            m_Stack = VolumeManager.instance.CreateStack();
        }

        [TearDown]
        public void TearDown()
        {
            m_Stack?.Dispose();
            m_Stack = null;
        }

        static void AssertMenu<T>(string expectedMenu) where T : VolumeComponent
        {
            var attribute = (VolumeComponentMenuForRenderPipeline)Attribute.GetCustomAttribute(
                typeof(T), typeof(VolumeComponentMenuForRenderPipeline));

            Assert.IsNotNull(attribute);
            Assert.AreEqual(expectedMenu, attribute.menu);
            CollectionAssert.Contains(attribute.pipelineTypes, typeof(UniversalRenderPipeline));
        }

        [Test]
        public void VolumeComponentsUseLightingMenu()
        {
            AssertMenu<ScreenSpaceGlobalIllumination>("Lighting/Screen Space Global Illumination");
            AssertMenu<ScreenSpaceReflection>("Lighting/Screen Space Reflection");
            AssertMenu<ScreenSpaceRefraction>("Lighting/Screen Space Refraction");
        }

        [Test]
        public void VolumeComponentsDefaultToDisabled()
        {
            var ssgi = ScriptableObject.CreateInstance<ScreenSpaceGlobalIllumination>();
            var ssr = ScriptableObject.CreateInstance<ScreenSpaceReflection>();
            var refraction = ScriptableObject.CreateInstance<ScreenSpaceRefraction>();
            try
            {
                Assert.IsFalse(ssgi.enabled.value);
                Assert.IsFalse(ssr.enabled.value);
                Assert.IsFalse(refraction.enabled.value);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(ssgi);
                UnityEngine.Object.DestroyImmediate(ssr);
                UnityEngine.Object.DestroyImmediate(refraction);
            }
        }

        [TestCase(ScreenSpaceLightingQuality.Low, false, 16, 32, 24, 4)]
        [TestCase(ScreenSpaceLightingQuality.Medium, false, 32, 64, 48, 8)]
        [TestCase(ScreenSpaceLightingQuality.High, true, 64, 128, 96, 12)]
        public void QualityPresetsWriteOverridesAndPreserveSceneControls(
            ScreenSpaceLightingQuality quality, bool fullResolution, int giSteps, int reflectionSteps, int mixedSteps, int radius)
        {
            var gi = ScriptableObject.CreateInstance<ScreenSpaceGlobalIllumination>();
            var reflection = ScriptableObject.CreateInstance<ScreenSpaceReflection>();
            var giEditor = (ScreenSpaceGlobalIlluminationEditor)Editor.CreateEditor(gi);
            var reflectionEditor = (ScreenSpaceReflectionEditor)Editor.CreateEditor(reflection);
            try
            {
                gi.intensity.Override(1.7f);
                gi.temporalAccumulation.value = false;
                reflection.usedAlgorithm.Override(ScreenSpaceReflectionAlgorithm.PBRAccumulation);
                reflection.speedRejectionParam.Override(0.37f);
                giEditor.serializedObject.Update();
                reflectionEditor.serializedObject.Update();
                giEditor.ApplyPreset(quality);
                reflectionEditor.ApplyPreset(quality);
                giEditor.serializedObject.ApplyModifiedProperties();
                reflectionEditor.serializedObject.ApplyModifiedProperties();
                Assert.AreEqual(quality, gi.quality.value);
                Assert.AreEqual(quality, reflection.quality.value);
                Assert.AreEqual(fullResolution, gi.fullResolution.value);
                Assert.AreEqual(fullResolution, reflection.fullResolution.value);
                Assert.AreEqual(giSteps, gi.maxRaySteps.value);
                Assert.AreEqual(reflectionSteps, reflection.rayMaxIterations.value);
                Assert.AreEqual(mixedSteps, reflection.mixedRayMaxIterations.value);
                Assert.AreEqual(radius, reflection.denoiserRadius.value);
                Assert.IsTrue(gi.temporalAccumulation.value);
                Assert.IsTrue(gi.denoise.value);
                Assert.IsTrue(reflection.denoise.value);
                Assert.AreEqual(quality != ScreenSpaceLightingQuality.Low, gi.secondDenoiserPass.value);
                foreach (var parameter in new VolumeParameter[]
                {
                    gi.quality, gi.fullResolution, gi.maxRaySteps, gi.temporalAccumulation,
                    gi.denoise, gi.denoiserRadius, gi.secondDenoiserPass, gi.halfResolutionDenoiser,
                    gi.bilateralUpsample, reflection.quality, reflection.fullResolution,
                    reflection.rayMaxIterations, reflection.mixedRayMaxIterations, reflection.denoise, reflection.denoiserRadius
                })
                    Assert.IsTrue(parameter.overrideState);
                Assert.AreEqual(1.7f, gi.intensity.value);
                Assert.AreEqual(ScreenSpaceReflectionAlgorithm.PBRAccumulation, reflection.usedAlgorithm.value);
                Assert.AreEqual(0.37f, reflection.speedRejectionParam.value);
                Assert.IsFalse(gi.enabled.overrideState);
                Assert.IsFalse(reflection.enabled.overrideState);
                string giJson = EditorJsonUtility.ToJson(gi);
                string reflectionJson = EditorJsonUtility.ToJson(reflection);
                giEditor.ApplyPreset(ScreenSpaceLightingQuality.Custom);
                reflectionEditor.ApplyPreset(ScreenSpaceLightingQuality.Custom);
                giEditor.serializedObject.ApplyModifiedProperties();
                reflectionEditor.serializedObject.ApplyModifiedProperties();
                Assert.AreEqual(giJson, EditorJsonUtility.ToJson(gi));
                Assert.AreEqual(reflectionJson, EditorJsonUtility.ToJson(reflection));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(giEditor);
                UnityEngine.Object.DestroyImmediate(reflectionEditor);
                UnityEngine.Object.DestroyImmediate(gi);
                UnityEngine.Object.DestroyImmediate(reflection);
            }
        }

        [Test]
        public void QualityPresetSupportsMultipleSelectionAndSerialization()
        {
            var first = ScriptableObject.CreateInstance<ScreenSpaceGlobalIllumination>();
            var second = ScriptableObject.CreateInstance<ScreenSpaceGlobalIllumination>();
            var restored = ScriptableObject.CreateInstance<ScreenSpaceGlobalIllumination>();
            var editor = (ScreenSpaceGlobalIlluminationEditor)Editor.CreateEditor(new UnityEngine.Object[] { first, second });
            try
            {
                editor.ApplyPreset(ScreenSpaceLightingQuality.High);
                editor.serializedObject.ApplyModifiedProperties();
                foreach (var settings in new[] { first, second })
                {
                    Assert.AreEqual(ScreenSpaceLightingQuality.High, settings.quality.value);
                    Assert.AreEqual(64, settings.maxRaySteps.value);
                    Assert.IsTrue(settings.fullResolution.value);
                    Assert.IsTrue(settings.maxRaySteps.overrideState);
                }
                EditorJsonUtility.FromJsonOverwrite(EditorJsonUtility.ToJson(first), restored);
                Assert.AreEqual(ScreenSpaceLightingQuality.High, restored.quality.value);
                Assert.AreEqual(64, restored.maxRaySteps.value);
                Assert.IsTrue(restored.maxRaySteps.overrideState);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(editor);
                UnityEngine.Object.DestroyImmediate(first);
                UnityEngine.Object.DestroyImmediate(second);
                UnityEngine.Object.DestroyImmediate(restored);
            }
        }

        [Test]
        public void QualityPresetSupportsUndoAndRedo()
        {
            var settings = ScriptableObject.CreateInstance<ScreenSpaceReflection>();
            var editor = (ScreenSpaceReflectionEditor)Editor.CreateEditor(settings);
            try
            {
                Assert.AreEqual(ScreenSpaceLightingQuality.Custom, settings.quality.value);
                Undo.IncrementCurrentGroup();
                int group = Undo.GetCurrentGroup();
                editor.ApplyPreset(ScreenSpaceLightingQuality.Low);
                editor.serializedObject.ApplyModifiedProperties();
                Undo.FlushUndoRecordObjects();
                Undo.CollapseUndoOperations(group);
                Undo.PerformUndo();
                Assert.AreEqual(ScreenSpaceLightingQuality.Custom, settings.quality.value);
                Assert.AreEqual(64, settings.rayMaxIterations.value);
                Assert.IsFalse(settings.rayMaxIterations.overrideState);
                Undo.PerformRedo();
                Assert.AreEqual(ScreenSpaceLightingQuality.Low, settings.quality.value);
                Assert.AreEqual(32, settings.rayMaxIterations.value);
                Assert.IsTrue(settings.rayMaxIterations.overrideState);
            }
            finally
            {
                Undo.ClearUndo(settings);
                UnityEngine.Object.DestroyImmediate(editor);
                UnityEngine.Object.DestroyImmediate(settings);
            }
        }

        [Test]
        public void VolumeComponentsAreNotPostProcessComponents()
        {
            Assert.IsFalse(typeof(IPostProcessComponent).IsAssignableFrom(typeof(ScreenSpaceGlobalIllumination)));
            Assert.IsFalse(typeof(IPostProcessComponent).IsAssignableFrom(typeof(ScreenSpaceReflection)));
            Assert.IsFalse(typeof(IPostProcessComponent).IsAssignableFrom(typeof(ScreenSpaceRefraction)));
        }

        [Test]
        public void FeatureIsDisabledWhenNoVolumeComponentIsEnabled()
        {
            Assert.IsFalse(ScreenSpaceLightingRendererFeature.HasAnyEffectEnabled(null));
            Assert.IsFalse(ScreenSpaceLightingRendererFeature.HasAnyEffectEnabled(m_Stack));
        }

        [Test]
        public void EachVolumeComponentCanEnableTheFeature()
        {
            var ssgi = m_Stack.GetComponent<ScreenSpaceGlobalIllumination>();
            var ssr = m_Stack.GetComponent<ScreenSpaceReflection>();
            var refraction = m_Stack.GetComponent<ScreenSpaceRefraction>();
            Assert.IsNotNull(ssgi);
            Assert.IsNotNull(ssr);
            Assert.IsNotNull(refraction);

            ssgi.enabled.Override(true);
            Assert.IsTrue(ScreenSpaceLightingRendererFeature.HasAnyEffectEnabled(m_Stack));
            ssgi.enabled.Override(false);

            ssr.enabled.Override(true);
            Assert.IsTrue(ScreenSpaceLightingRendererFeature.HasAnyEffectEnabled(m_Stack));
            ssr.enabled.Override(false);

            refraction.enabled.Override(true);
            Assert.IsTrue(ScreenSpaceLightingRendererFeature.HasAnyEffectEnabled(m_Stack));
        }
    }
}
