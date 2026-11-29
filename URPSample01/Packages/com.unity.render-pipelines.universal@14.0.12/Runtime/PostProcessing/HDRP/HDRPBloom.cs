using UnityEngine.Experimental.Rendering;

namespace UnityEngine.Rendering.Universal
{
    // HDRP 14.0.12 bloom pyramid, hosted on URP's RTHandles and CommandBuffer.
    // Reference: HDRenderPipeline.PostProcess.BloomPass and Shaders/HDRPPostProcess/*.compute.
    internal sealed class HDRPBloom
    {
        const int k_MaxMipCount = 16;
        const int k_GroupSize = 8;
        const int k_GuardBandSize = 4;
        const string k_HighQualityKeyword = "HIGH_QUALITY";
        const string k_LowQualityKeyword = "LOW_QUALITY";
        const string k_EnableAlphaKeyword = "ENABLE_ALPHA";

        static readonly int _InputTexture = Shader.PropertyToID("_InputTexture");
        static readonly int _OutputTexture = Shader.PropertyToID("_OutputTexture");
        static readonly int _InputLowTexture = Shader.PropertyToID("_InputLowTexture");
        static readonly int _InputHighTexture = Shader.PropertyToID("_InputHighTexture");
        static readonly int _TexelSize = Shader.PropertyToID("_TexelSize");
        static readonly int _BloomThreshold = Shader.PropertyToID("_BloomThreshold");
        static readonly int _BloomClampMax = Shader.PropertyToID("_BloomClampMax");
        static readonly int _Params = Shader.PropertyToID("_Params");
        static readonly int _BloomBicubicParams = Shader.PropertyToID("_BloomBicubicParams");
        static readonly int _ScreenSize = Shader.PropertyToID("_ScreenSize");
        static readonly int _PostProcessScreenSize = Shader.PropertyToID("_PostProcessScreenSize");
        static readonly int _RTHandleScale = Shader.PropertyToID("_RTHandleScale");
        static readonly int _RTHandlePostProcessScale = Shader.PropertyToID("_RTHandlePostProcessScale");

        readonly ComputeShader m_PrefilterCS;
        readonly ComputeShader m_BlurCS;
        readonly ComputeShader m_UpsampleCS;
        readonly int m_PrefilterKernel;
        readonly int m_BlurKernel;
        readonly int m_DownsampleKernel;
        readonly int m_UpsampleKernel;
        readonly bool m_Valid;

        readonly Vector2Int[] m_MipSize = new Vector2Int[k_MaxMipCount];

        public bool isValid => m_Valid;

        public HDRPBloom(PostProcessData.ShaderResources resources)
        {
            m_PrefilterCS = resources != null ? resources.bloomPrefilterCS : null;
            m_BlurCS = resources != null ? resources.bloomBlurCS : null;
            m_UpsampleCS = resources != null ? resources.bloomUpsampleCS : null;

            if (m_PrefilterCS == null || m_BlurCS == null || m_UpsampleCS == null
                || !SystemInfo.supportsComputeShaders || SystemInfo.graphicsShaderLevel < 45)
                return;

            if (!m_PrefilterCS.HasKernel("KMain")
                || !m_BlurCS.HasKernel("KMain") || !m_BlurCS.HasKernel("KDownsample")
                || !m_UpsampleCS.HasKernel("KMain"))
                return;

            m_PrefilterKernel = m_PrefilterCS.FindKernel("KMain");
            m_BlurKernel = m_BlurCS.FindKernel("KMain");
            m_DownsampleKernel = m_BlurCS.FindKernel("KDownsample");
            m_UpsampleKernel = m_UpsampleCS.FindKernel("KMain");
            CoreUtils.SetKeyword(m_PrefilterCS, k_EnableAlphaKeyword, false);
            m_Valid = true;
        }

        public static GraphicsFormat SelectFormat(GraphicsFormat requested)
        {
            if (SystemInfo.IsFormatSupported(requested, FormatUsage.LoadStore))
                return requested;
            if (SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat, FormatUsage.LoadStore))
                return GraphicsFormat.R16G16B16A16_SFloat;
            return GraphicsFormat.None;
        }

        public bool Render(
            CommandBuffer cmd,
            Bloom bloom,
            in RenderTextureDescriptor descriptor,
            RTHandle source,
            RTHandle[] mipDown,
            RTHandle[] mipUp,
            GraphicsFormat format,
            out Vector4 thresholdParams)
        {
            thresholdParams = default;
            if (!isValid || format == GraphicsFormat.None)
                return false;

            int downres = bloom.downscale.value == BloomDownscaleMode.Quarter ? 2 : 1;
            int pixelWidth = descriptor.width;
            int pixelHeight = descriptor.height;

            int maxSize = Mathf.Max(pixelWidth, pixelHeight);
            int iterations = Mathf.FloorToInt(Mathf.Log(maxSize, 2f) - 2f - (downres == 1 ? 0f : 1f));
            int mipCount = Mathf.Clamp(iterations, 1, Mathf.Min(bloom.maxIterations.value, k_MaxMipCount));

            float resolutionScale = downres == 1 ? 0.5f : 0.25f;
            var mipDesc = descriptor;
            mipDesc.depthBufferBits = 0;
            mipDesc.depthStencilFormat = GraphicsFormat.None;
            mipDesc.msaaSamples = 1;
            mipDesc.graphicsFormat = format;
            mipDesc.useMipMap = false;
            mipDesc.autoGenerateMips = false;
            mipDesc.enableRandomWrite = true;

            for (int i = 0; i < mipCount; i++)
            {
                float mipScale = resolutionScale / Mathf.Pow(2f, i);
                m_MipSize[i] = new Vector2Int(
                    Mathf.Max(1, Mathf.RoundToInt(pixelWidth * mipScale)),
                    Mathf.Max(1, Mathf.RoundToInt(pixelHeight * mipScale)));

                mipDesc.width = m_MipSize[i].x;
                mipDesc.height = m_MipSize[i].y;
                RenderingUtils.ReAllocateIfNeeded(ref mipDown[i], mipDesc, FilterMode.Bilinear, TextureWrapMode.Clamp, name: mipDown[i].name);
                RenderingUtils.ReAllocateIfNeeded(ref mipUp[i], mipDesc, FilterMode.Bilinear, TextureWrapMode.Clamp, name: mipUp[i].name);
            }

            // The HDRP compute shaders read these globals through HDRPPostProcessShim.hlsl.
            // URP does not scale the post targets in this path, so both handle scales are 1.
            var screenSize = new Vector4(pixelWidth, pixelHeight, 1f / pixelWidth, 1f / pixelHeight);
            var unitScale = new Vector4(1f, 1f, 1f, 1f);
            cmd.SetGlobalVector(_ScreenSize, screenSize);
            cmd.SetGlobalVector(_PostProcessScreenSize, screenSize);
            cmd.SetGlobalVector(_RTHandleScale, unitScale);
            cmd.SetGlobalVector(_RTHandlePostProcessScale, unitScale);

            bool highQuality = bloom.highQualityFiltering.value;
            CoreUtils.SetKeyword(m_PrefilterCS, k_HighQualityKeyword, highQuality);
            CoreUtils.SetKeyword(m_PrefilterCS, k_LowQualityKeyword, !highQuality);
            CoreUtils.SetKeyword(m_UpsampleCS, k_HighQualityKeyword, highQuality);
            CoreUtils.SetKeyword(m_UpsampleCS, k_LowQualityKeyword, !highQuality);

            thresholdParams = GetThresholdParams(bloom.threshold.value);
            float scatter = Mathf.Lerp(0.05f, 0.95f, bloom.scatter.value);

            void DispatchWithGuardBands(ComputeShader cs, int kernel, in Vector2Int size)
            {
                int w = size.x;
                int h = size.y;
                if (w < pixelWidth && w % k_GroupSize < k_GuardBandSize)
                    w += k_GuardBandSize;
                if (h < pixelHeight && h % k_GroupSize < k_GuardBandSize)
                    h += k_GuardBandSize;

                cmd.DispatchCompute(cs, kernel, (w + k_GroupSize - 1) / k_GroupSize, (h + k_GroupSize - 1) / k_GroupSize, 1);
            }

            static Vector4 GetTexelSize(in Vector2Int size)
                => new Vector4(size.x, size.y, 1f / size.x, 1f / size.y);

            var mip0 = m_MipSize[0];
            cmd.SetComputeTextureParam(m_PrefilterCS, m_PrefilterKernel, _InputTexture, source);
            cmd.SetComputeTextureParam(m_PrefilterCS, m_PrefilterKernel, _OutputTexture, mipUp[0]);
            cmd.SetComputeVectorParam(m_PrefilterCS, _TexelSize, GetTexelSize(mip0));
            cmd.SetComputeVectorParam(m_PrefilterCS, _BloomThreshold, thresholdParams);
            cmd.SetComputeFloatParam(m_PrefilterCS, _BloomClampMax, bloom.clamp.value);
            DispatchWithGuardBands(m_PrefilterCS, m_PrefilterKernel, mip0);

            cmd.SetComputeTextureParam(m_BlurCS, m_BlurKernel, _InputTexture, mipUp[0]);
            cmd.SetComputeTextureParam(m_BlurCS, m_BlurKernel, _OutputTexture, mipDown[0]);
            cmd.SetComputeVectorParam(m_BlurCS, _TexelSize, GetTexelSize(mip0));
            DispatchWithGuardBands(m_BlurCS, m_BlurKernel, mip0);

            for (int i = 0; i < mipCount - 1; i++)
            {
                var size = m_MipSize[i + 1];
                cmd.SetComputeTextureParam(m_BlurCS, m_DownsampleKernel, _InputTexture, mipDown[i]);
                cmd.SetComputeTextureParam(m_BlurCS, m_DownsampleKernel, _OutputTexture, mipDown[i + 1]);
                cmd.SetComputeVectorParam(m_BlurCS, _TexelSize, GetTexelSize(size));
                DispatchWithGuardBands(m_BlurCS, m_DownsampleKernel, size);
            }

            for (int i = mipCount - 2; i >= 0; i--)
            {
                var low = i == mipCount - 2 ? mipDown : mipUp;
                var highSize = m_MipSize[i];
                var lowSize = m_MipSize[i + 1];

                cmd.SetComputeTextureParam(m_UpsampleCS, m_UpsampleKernel, _InputLowTexture, low[i + 1]);
                cmd.SetComputeTextureParam(m_UpsampleCS, m_UpsampleKernel, _InputHighTexture, mipDown[i]);
                cmd.SetComputeTextureParam(m_UpsampleCS, m_UpsampleKernel, _OutputTexture, mipUp[i]);
                cmd.SetComputeVectorParam(m_UpsampleCS, _Params, new Vector4(scatter, 0f, 0f, 0f));
                cmd.SetComputeVectorParam(m_UpsampleCS, _BloomBicubicParams, GetTexelSize(lowSize));
                cmd.SetComputeVectorParam(m_UpsampleCS, _TexelSize, GetTexelSize(highSize));
                DispatchWithGuardBands(m_UpsampleCS, m_UpsampleKernel, highSize);
            }

            return true;
        }

        static Vector4 GetThresholdParams(float threshold)
        {
            const float k_Softness = 0.5f;
            float linearThreshold = Mathf.GammaToLinearSpace(threshold);
            float knee = linearThreshold * k_Softness + 1e-5f;
            return new Vector4(linearThreshold, linearThreshold - knee, knee * 2f, 0.25f / knee);
        }
    }
}
