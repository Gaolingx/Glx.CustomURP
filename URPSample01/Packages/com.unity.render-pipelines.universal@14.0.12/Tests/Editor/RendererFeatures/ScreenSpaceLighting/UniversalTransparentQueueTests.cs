using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal.Tests
{
    // The Before Refraction split is a pipeline contract: the renderer draws the band in its own
    // pass before the SSL color pyramid, and the main transparent draw covers everything else
    // exactly once. The material preset and the refraction keyword exclusion use the same band.
    [TestFixture]
    class UniversalTransparentQueueTests
    {
        static bool Contains(RenderQueueRange range, int renderQueue)
        {
            return renderQueue >= range.lowerBound && renderQueue <= range.upperBound;
        }

        [Test]
        public void BeforeRefractionBandMatchesHdrp()
        {
            Assert.AreEqual(2725, UniversalTransparentQueue.k_PreRefractionFirst);
            Assert.AreEqual(2750, UniversalTransparentQueue.k_PreRefraction);
            Assert.AreEqual(2775, UniversalTransparentQueue.k_PreRefractionLast);
            Assert.AreEqual(2725, UniversalTransparentQueue.preRefraction.lowerBound);
            Assert.AreEqual(2775, UniversalTransparentQueue.preRefraction.upperBound);
        }

        [Test]
        public void TransparentRangesPartitionTheTransparentRange()
        {
            var transparent = RenderQueueRange.transparent;
            var pre = UniversalTransparentQueue.preRefraction;
            var below = UniversalTransparentQueue.mainBelowPreRefraction;
            var above = UniversalTransparentQueue.mainAbovePreRefraction;

            Assert.AreEqual(transparent.lowerBound, below.lowerBound);
            Assert.AreEqual(pre.lowerBound - 1, below.upperBound);
            Assert.AreEqual(pre.upperBound + 1, above.lowerBound);
            Assert.AreEqual(transparent.upperBound, above.upperBound);
            Assert.Less(below.lowerBound, below.upperBound);
            Assert.Less(above.lowerBound, above.upperBound);

            for (int queue = transparent.lowerBound; queue <= transparent.upperBound; queue++)
            {
                int owners = 0;
                if (Contains(pre, queue)) owners++;
                if (Contains(below, queue)) owners++;
                if (Contains(above, queue)) owners++;
                Assert.AreEqual(1, owners, $"Render queue {queue} must belong to exactly one transparent pass.");
            }
        }

        [Test]
        public void DefaultQueuesLandInTheExpectedPass()
        {
            Assert.IsTrue(Contains(UniversalTransparentQueue.preRefraction, UniversalTransparentQueue.k_PreRefraction));
            Assert.IsFalse(Contains(UniversalTransparentQueue.mainBelowPreRefraction, UniversalTransparentQueue.k_PreRefraction));
            Assert.IsFalse(Contains(UniversalTransparentQueue.mainAbovePreRefraction, UniversalTransparentQueue.k_PreRefraction));

            // Unity's default transparent queue and the shader defaults used by the sample materials
            // stay in the main draw.
            Assert.IsTrue(Contains(UniversalTransparentQueue.mainAbovePreRefraction, (int)RenderQueue.Transparent));
            Assert.IsTrue(Contains(UniversalTransparentQueue.mainAbovePreRefraction, 3000));
            Assert.IsTrue(Contains(UniversalTransparentQueue.mainBelowPreRefraction, 2501));
        }

        [Test]
        public void IsPreRefractionIncludesTheBandEdges()
        {
            Assert.IsFalse(UniversalTransparentQueue.IsPreRefraction(2724));
            Assert.IsTrue(UniversalTransparentQueue.IsPreRefraction(2725));
            Assert.IsTrue(UniversalTransparentQueue.IsPreRefraction(2750));
            Assert.IsTrue(UniversalTransparentQueue.IsPreRefraction(2775));
            Assert.IsFalse(UniversalTransparentQueue.IsPreRefraction(2776));
        }

        [Test]
        public void ResolveRefractionModelIgnoresBeforeRefraction()
        {
            Assert.AreEqual(0, UniversalTransparentQueue.ResolveRefractionModel(2750, 2));
            Assert.AreEqual(2, UniversalTransparentQueue.ResolveRefractionModel(2724, 2));
            Assert.AreEqual(2, UniversalTransparentQueue.ResolveRefractionModel(2776, 2));
            Assert.AreEqual(2, UniversalTransparentQueue.ResolveRefractionModel(3000, 2));
            Assert.AreEqual(0, UniversalTransparentQueue.ResolveRefractionModel(3000, 0));
        }

        [Test]
        public void BeforeRefractionPresetSurvivesAutomaticQueueAssignment()
        {
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            Assert.IsNotNull(shader, "The URP Lit shader must be importable in the editor test suite.");
            var material = new Material(shader);
            try
            {
                material.SetFloat("_Surface", 1f);
                BaseShaderGUI.SetBeforeRefractionQueue(material, true);
                Assert.AreEqual(UniversalTransparentQueue.k_PreRefraction, material.renderQueue);

                BaseShaderGUI.UpdateMaterialSurfaceOptions(material, automaticRenderQueue: true);
                Assert.AreEqual(UniversalTransparentQueue.k_PreRefraction, material.renderQueue,
                    "Automatic queue assignment must preserve the Before Refraction band.");

                BaseShaderGUI.SetBeforeRefractionQueue(material, false);
                BaseShaderGUI.UpdateMaterialSurfaceOptions(material, automaticRenderQueue: true);
                Assert.AreEqual((int)RenderQueue.Transparent, material.renderQueue,
                    "Clearing the preset must restore the transparent automatic queue.");

                material.SetFloat("_Surface", 0f);
                BaseShaderGUI.UpdateMaterialSurfaceOptions(material, automaticRenderQueue: true);
                Assert.AreEqual((int)RenderQueue.Geometry, material.renderQueue,
                    "Switching to Opaque must win over a leftover Before Refraction queue.");
            }
            finally
            {
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void PassEventsKeepTheHdrpOrder()
        {
            Assert.AreEqual(445, (int)UniversalTransparentPassEvents.k_TransparentDepthNormals);
            Assert.AreEqual(446, (int)UniversalTransparentPassEvents.k_TransparentSsr);
            Assert.AreEqual(447, (int)UniversalTransparentPassEvents.k_PreRefractionTransparent);
            Assert.AreEqual(448, (int)UniversalTransparentPassEvents.k_ColorPyramid);
            Assert.AreEqual(449, (int)UniversalTransparentPassEvents.k_RefractionBind);
            Assert.AreEqual((int)RenderPassEvent.BeforeRenderingTransparents, (int)UniversalTransparentPassEvents.k_MainTransparent);

            Assert.Less((int)UniversalTransparentPassEvents.k_TransparentDepthNormals, (int)UniversalTransparentPassEvents.k_TransparentSsr);
            Assert.Less((int)UniversalTransparentPassEvents.k_TransparentSsr, (int)UniversalTransparentPassEvents.k_PreRefractionTransparent);
            Assert.Less((int)UniversalTransparentPassEvents.k_PreRefractionTransparent, (int)UniversalTransparentPassEvents.k_ColorPyramid);
            Assert.Less((int)UniversalTransparentPassEvents.k_ColorPyramid, (int)UniversalTransparentPassEvents.k_RefractionBind);
            Assert.Less((int)UniversalTransparentPassEvents.k_RefractionBind, (int)UniversalTransparentPassEvents.k_MainTransparent);
        }
    }
}
