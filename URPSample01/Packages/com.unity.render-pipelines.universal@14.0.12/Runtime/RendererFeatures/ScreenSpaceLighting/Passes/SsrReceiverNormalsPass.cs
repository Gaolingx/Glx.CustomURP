using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;

namespace UnityEngine.Rendering.Universal
{
    // Produces the opaque receiver data consumed by SSR without reusing URP's camera normals or GBuffer.
    internal sealed class ScreenSpaceLightingSsrReceiverNormalsPass : ScriptableRenderPass
    {
        internal const RenderPassEvent k_RenderPassEvent = (RenderPassEvent)((int)RenderPassEvent.AfterRenderingGbuffer + 1);
        internal const string k_ProfilingSamplerName = "SSL SSR Receiver Normals";

        static readonly ProfilingSampler s_ProfilingSampler = new ProfilingSampler(k_ProfilingSamplerName);
        static readonly List<ShaderTagId> s_ShaderTagIds = new List<ShaderTagId>
        {
            new ShaderTagId("ScreenSpaceLightingReceiver")
        };

        ScreenSpaceLightingHistory m_History;
        ScreenSpaceLightingResources m_Resources;

        internal ScreenSpaceLightingSsrReceiverNormalsPass()
        {
            renderPassEvent = k_RenderPassEvent;
            ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        internal void Setup(ScreenSpaceLightingHistory history, ScreenSpaceLightingResources resources)
        {
            m_History = history;
            m_Resources = resources;
        }

        internal static int ResolveOpaqueLayerMask(ScriptableRenderer renderer, int cameraCullingMask) =>
            renderer is UniversalRenderer universalRenderer
                ? universalRenderer.opaqueLayerMask
                : cameraCullingMask;

        public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
        {
            if (m_History == null)
                return;

            var stack = VolumeManager.instance != null ? VolumeManager.instance.stack : null;
            var settings = stack != null ? stack.GetComponent<ScreenSpaceReflection>() : null;
            if (settings == null || !settings.enabled.value || m_Resources == null ||
                m_Resources.transparentDepthCopyMaterial == null)
                return;

            var viewportSize = ScreenSpaceLightingRenderUtils.GetViewportSize(renderingData.cameraData);
            m_History.EnsureSsrReceiverResources(
                viewportSize.x, viewportSize.y,
                ScreenSpaceLightingXr.GetViewCount(renderingData.cameraData),
                ScreenSpaceLightingXr.GetResourceDimension(renderingData.cameraData));

            var depth = ScreenSpaceRenderUtils.GetCameraDepthTexture(renderingData.cameraData.renderer);
            if (depth == null)
                return;

            var cameraData = renderingData.cameraData;
            var cmd = renderingData.commandBuffer;
            int width = m_History.ssrReceiverWidth;
            int height = m_History.ssrReceiverHeight;
            bool foveationDisabled = ScreenSpaceLightingXr.DisableFoveatedRendering(cmd, cameraData);

            using (new ProfilingScope(cmd, s_ProfilingSampler))
            {
                CoreUtils.SetRenderTarget(cmd, m_History.ssrReceiverDepth, ClearFlag.None);
                cmd.SetGlobalTexture(ScreenSpaceLightingShaderIDs.CameraDepthAttachment, depth.nameID);
                cmd.DisableShaderKeyword("_DEPTH_MSAA_2");
                cmd.DisableShaderKeyword("_DEPTH_MSAA_4");
                cmd.DisableShaderKeyword("_DEPTH_MSAA_8");
                cmd.EnableShaderKeyword(ScreenSpaceLightingShaderIDs.OutputDepthKeyword);
                bool yflip = cameraData.IsHandleYFlipped(depth) != cameraData.IsHandleYFlipped(m_History.ssrReceiverDepth);
                var sourceSize = ScreenSpaceLightingRenderUtils.GetRenderTargetSize(depth);
                float scaleX = width / (float)sourceSize.x;
                float scaleY = height / (float)sourceSize.y;
                Blitter.BlitTexture(cmd, depth,
                    new Vector4(scaleX, yflip ? -scaleY : scaleY, 0f, yflip ? scaleY : 0f),
                    m_Resources.transparentDepthCopyMaterial, 0);
                cmd.DisableShaderKeyword(ScreenSpaceLightingShaderIDs.OutputDepthKeyword);
                context.ExecuteCommandBuffer(cmd);
                cmd.Clear();

                CoreUtils.SetRenderTarget(cmd, m_History.ssrReceiverNormals, m_History.ssrReceiverDepth,
                    ClearFlag.Color, Color.black);
                cmd.SetViewport(new Rect(0f, 0f, width, height));
                context.ExecuteCommandBuffer(cmd);
                cmd.Clear();

                var sortingSettings = new SortingSettings(cameraData.camera)
                {
                    criteria = cameraData.defaultOpaqueSortFlags
                };
                var drawingSettings = RenderingUtils.CreateDrawingSettings(
                    s_ShaderTagIds, ref renderingData, sortingSettings.criteria);
                drawingSettings.perObjectData = PerObjectData.None;
                drawingSettings.enableDynamicBatching = renderingData.supportsDynamicBatching;
                drawingSettings.enableInstancing = cameraData.cameraType != CameraType.Preview;

                int opaqueLayerMask = ResolveOpaqueLayerMask(cameraData.renderer, cameraData.camera.cullingMask);
                var filteringSettings = new FilteringSettings(RenderQueueRange.opaque, opaqueLayerMask);
                var renderStateBlock = new RenderStateBlock(RenderStateMask.Depth)
                {
                    depthState = new DepthState(false, CompareFunction.LessEqual)
                };
                context.DrawRenderers(
                    renderingData.cullResults,
                    ref drawingSettings,
                    ref filteringSettings,
                    ref renderStateBlock);
            }

            ScreenSpaceLightingXr.RestoreFoveatedRendering(cmd, foveationDisabled);
            m_History.MarkSsrReceiverFrame(Time.frameCount);
        }
    }
}
