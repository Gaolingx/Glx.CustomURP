namespace UnityEngine.Rendering.Universal
{
    // Records the shared TLAS build and the DDGI probe batch into the camera command sequence.
    // Runs before SSGI (205), which consumes the published probe generation and the same TLAS.
    internal sealed class ScreenSpaceLightingRayTracingPass : ScriptableRenderPass
    {
        internal const RenderPassEvent k_RenderPassEvent = (RenderPassEvent)((int)RenderPassEvent.AfterRenderingPrePasses + 4);

        SsrRayTracingCameras m_HybridCameras;
        RayTracingProbeFallback m_ProbeFallback;

        internal ScreenSpaceLightingRayTracingPass()
        {
            renderPassEvent = k_RenderPassEvent;
            ConfigureInput(ScriptableRenderPassInput.None);
        }

        internal void Setup(SsrRayTracingCameras hybridCameras, RayTracingProbeFallback probeFallback)
        {
            m_HybridCameras = hybridCameras;
            m_ProbeFallback = probeFallback;
        }

        public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
        {
            var cmd = renderingData.commandBuffer;
            m_HybridCameras?.RecordBuild(cmd, renderingData.cameraData);
            m_ProbeFallback?.Record(cmd, renderingData.cameraData);
        }
    }
}
