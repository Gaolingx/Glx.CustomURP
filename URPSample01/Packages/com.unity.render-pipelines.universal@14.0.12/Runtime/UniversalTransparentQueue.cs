using UnityEngine.Rendering;

namespace UnityEngine.Rendering.Universal
{
    // HDRP's Before Refraction band (2650-2850, preset 2750), used when a camera requests the
    // screen-space color chain. A material in this band is drawn before the chain is built, so it is
    // included in refraction and next frame's SSR/SSGI input, but it cannot itself refract.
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

    // Events between the skybox and BeforeRenderingTransparents (450). When requested, distinct
    // values make the stable sort produce the HDRP color-chain order regardless of enqueue order.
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
