using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace UnityEngine.Rendering.Universal
{
    // The published probe atlases are Texture2DArrays and every consumer declares them
    // unconditionally, so an unbound declaration drops the dispatch. Consumers that must run while
    // the probe producer is off bind this one-texel array instead; _GlxProbeSnapshotValid is 0 in
    // that case, so GlxProbeQuery returns before it samples anything.
    internal static class RayTracingProbePlaceholders
    {
        static RenderTexture s_Array;

        internal static RenderTexture arrayTexture
        {
            get
            {
                if (s_Array == null)
                {
                    var descriptor = new RenderTextureDescriptor(1, 1, GraphicsFormat.R16G16B16A16_SFloat, 0)
                    {
                        dimension = TextureDimension.Tex2DArray, volumeDepth = 1, msaaSamples = 1,
                        useMipMap = false, sRGB = false, enableRandomWrite = false
                    };
                    s_Array = new RenderTexture(descriptor)
                    {
                        name = "G2 probe atlas placeholder",
                        hideFlags = HideFlags.HideAndDontSave
                    };
                    s_Array.Create();
                }
                return s_Array;
            }
        }

        internal static void Release()
        {
            if (s_Array == null) return;
            s_Array.Release();
            CoreUtils.Destroy(s_Array);
            s_Array = null;
        }
    }
}
