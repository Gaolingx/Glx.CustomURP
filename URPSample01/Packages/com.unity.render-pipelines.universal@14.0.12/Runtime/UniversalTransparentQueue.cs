using UnityEngine.Rendering;

namespace UnityEngine.Rendering.Universal
{
    // HDRP's Before Refraction band (2650-2850, preset 2750), shared by the renderer's transparent
    // split, the screen-space lighting passes and the material inspector preset. A material in this
    // band is drawn before the color pyramid is built, so it is part of the chain that refraction
    // and next frame's SSR/SSGI read, but it cannot itself refract.
    internal static class UniversalTransparentQueue
    {
        internal const int k_PreRefractionFirst = 2650;
        internal const int k_PreRefraction = 2750;
        internal const int k_PreRefractionLast = 2850;

        internal static readonly RenderQueueRange preRefraction = new RenderQueueRange
        {
            lowerBound = k_PreRefractionFirst,
            upperBound = k_PreRefractionLast,
        };

        // Unity's RenderQueueRange cannot express a hole, so the main transparent draw is split
        // around the band. Every queue in RenderQueueRange.transparent belongs to exactly one of
        // these three ranges.
        internal static readonly RenderQueueRange mainBelowPreRefraction = new RenderQueueRange
        {
            lowerBound = RenderQueueRange.transparent.lowerBound,
            upperBound = k_PreRefractionFirst - 1,
        };

        internal static readonly RenderQueueRange mainAbovePreRefraction = new RenderQueueRange
        {
            lowerBound = k_PreRefractionLast + 1,
            upperBound = RenderQueueRange.transparent.upperBound,
        };

        internal static bool IsPreRefraction(int renderQueue)
        {
            return renderQueue >= k_PreRefractionFirst && renderQueue <= k_PreRefractionLast;
        }

        // HDRP's canHaveRefraction: a Before Refraction material is drawn before the chain exists,
        // so the refraction model is ignored even if the material still carries one.
        internal static int ResolveRefractionModel(int renderQueue, int refractionModel)
        {
            return IsPreRefraction(renderQueue) ? 0 : refractionModel;
        }
    }

    // Events between the skybox and BeforeRenderingTransparents (450). Distinct values make the
    // renderer's stable sort produce the HDRP order regardless of enqueue order:
    //   transparent depth/normals -> transparent SSR -> pre-refraction draw -> color pyramid
    //   -> refraction bindings -> main transparent draw.
    internal static class UniversalTransparentPassEvents
    {
        internal const RenderPassEvent k_TransparentDepthNormals = (RenderPassEvent)((int)RenderPassEvent.BeforeRenderingTransparents - 5);
        internal const RenderPassEvent k_TransparentSsr = (RenderPassEvent)((int)RenderPassEvent.BeforeRenderingTransparents - 4);
        internal const RenderPassEvent k_PreRefractionTransparent = (RenderPassEvent)((int)RenderPassEvent.BeforeRenderingTransparents - 3);
        internal const RenderPassEvent k_ColorPyramid = (RenderPassEvent)((int)RenderPassEvent.BeforeRenderingTransparents - 2);
        internal const RenderPassEvent k_RefractionBind = (RenderPassEvent)((int)RenderPassEvent.BeforeRenderingTransparents - 1);
        internal const RenderPassEvent k_MainTransparent = RenderPassEvent.BeforeRenderingTransparents;
    }
}
