using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal.Tests
{
    public class PostProcessingHDRPEffectsTests
    {
        [Test]
        public void RendererDataEnablesHDRPEffectsByDefault()
        {
            var data = ScriptableObject.CreateInstance<UniversalRendererData>();
            try
            {
                Assert.IsTrue(data.useHDRPEffects);
            }
            finally
            {
                Object.DestroyImmediate(data);
            }
        }
    }
}
