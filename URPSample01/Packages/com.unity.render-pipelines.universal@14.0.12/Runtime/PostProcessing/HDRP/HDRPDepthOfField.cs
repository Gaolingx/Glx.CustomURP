using UnityEngine.Experimental.Rendering;

namespace UnityEngine.Rendering.Universal
{
    // HDRP 14.0.12 physically based DoF chain, hosted on URP RTHandles and CommandBuffer.
    // Reference: HDRenderPipeline.PostProcess.DoPhysicallyBasedDepthOfField and Shaders/HDRPPostProcess/DoF*.compute.
    // Deliberate divergences (not part of this round's acceptance): no CoC history/TAA reprojection, no blue noise
    // (RNG path), no blades (physical circular aperture), ENABLE_ALPHA off, and MSAA/orthographic fall back to URP Bokeh.
    // The color pyramid is a fixed half-resolution 2-mip chain: FORCE_POINT_SAMPLING only reads the half-res level,
    // which is stored at mip0 here instead of mip1 of HDRP's full-resolution chain.
    internal sealed class HDRPDepthOfField
    {
        const int k_GroupSize = 8;
        const int k_TileSize = 8;
        const int k_PyramidMips = 2;
        const float k_HalfRes = 2f;
        const int k_FarSampleCount = 7;
        const int k_NearSampleCount = 5;
        const float k_FarMaxBlur = 8f;
        const float k_NearMaxBlur = 4f;

        static readonly Vector2 k_HighQualityAdaptiveSamplingWeights = new Vector2(4.0f, 1.0f);
        static readonly Vector2 k_LowQualityAdaptiveSamplingWeights = new Vector2(1.0f, 0.75f);

        static readonly int _InputTexture = Shader.PropertyToID("_InputTexture");
        static readonly int _InputCoCTexture = Shader.PropertyToID("_InputCoCTexture");
        static readonly int _InputNearTexture = Shader.PropertyToID("_InputNearTexture");
        static readonly int _TileList = Shader.PropertyToID("_TileList");
        static readonly int _OutputTexture = Shader.PropertyToID("_OutputTexture");
        static readonly int _OutputMip1 = Shader.PropertyToID("_OutputMip1");
        static readonly int _OutputMip2 = Shader.PropertyToID("_OutputMip2");
        static readonly int _CameraDepthTexture = Shader.PropertyToID("_CameraDepthTexture");
        static readonly int _Params = Shader.PropertyToID("_Params");
        static readonly int _Params2 = Shader.PropertyToID("_Params2");
        static readonly int _Params3 = Shader.PropertyToID("_Params3");
        static readonly int _ScreenSize = Shader.PropertyToID("_ScreenSize");
        static readonly int _PostProcessScreenSize = Shader.PropertyToID("_PostProcessScreenSize");
        static readonly int _RTHandleScale = Shader.PropertyToID("_RTHandleScale");
        static readonly int _RTHandlePostProcessScale = Shader.PropertyToID("_RTHandlePostProcessScale");
        static readonly int _TaaFrameInfo = Shader.PropertyToID("_TaaFrameInfo");

        const string k_HighQualityKeyword = "HIGH_QUALITY";
        const string k_ForcePointSamplingKeyword = "FORCE_POINT_SAMPLING";
        const string k_EnableAlphaKeyword = "ENABLE_ALPHA";

        readonly ComputeShader m_CoCCS;
        readonly ComputeShader m_CoCMinMaxCS;
        readonly ComputeShader m_DilateCS;
        readonly ComputeShader m_GatherCS;
        readonly ComputeShader m_CombineCS;
        readonly ComputeShader m_MipCS;

        readonly int m_CoCKernel;
        readonly int m_CoCMinMaxKernel;
        readonly int m_DilateKernel;
        readonly int m_GatherKernel;
        readonly int m_CombineKernel;
        readonly int m_MipKernel;

        readonly GraphicsFormat m_CoCFormat;
        readonly GraphicsFormat m_TileFormat;

        RTHandle m_FullCoC;
        RTHandle m_TilesPing;
        RTHandle m_TilesPong;
        RTHandle m_ColorPyramid;
        RTHandle m_ScaledDof;
        RTHandle m_DofOutput;

        public bool isValid { get; }

        public HDRPDepthOfField(PostProcessData.ShaderResources resources)
        {
            m_CoCCS = resources != null ? resources.dofCircleOfConfusionCS : null;
            m_CoCMinMaxCS = resources != null ? resources.dofCoCMinMaxCS : null;
            m_DilateCS = resources != null ? resources.dofMinMaxDilateCS : null;
            m_GatherCS = resources != null ? resources.dofGatherCS : null;
            m_CombineCS = resources != null ? resources.dofCombineCS : null;
            m_MipCS = resources != null ? resources.dofMipCS : null;

            if (m_CoCCS == null || m_CoCMinMaxCS == null || m_DilateCS == null
                || m_GatherCS == null || m_CombineCS == null || m_MipCS == null
                || !SystemInfo.supportsComputeShaders || SystemInfo.graphicsShaderLevel < 45)
                return;

            if (!m_CoCCS.HasKernel("KMainCoCPhysical")
                || !m_CoCMinMaxCS.HasKernel("KMainCoCMinMax")
                || !m_DilateCS.HasKernel("KMain")
                || !m_GatherCS.HasKernel("KMain")
                || !m_CombineCS.HasKernel("KMain")
                || !m_MipCS.HasKernel("KMainColorHalf"))
                return;

            m_CoCKernel = m_CoCCS.FindKernel("KMainCoCPhysical");
            m_CoCMinMaxKernel = m_CoCMinMaxCS.FindKernel("KMainCoCMinMax");
            m_DilateKernel = m_DilateCS.FindKernel("KMain");
            m_GatherKernel = m_GatherCS.FindKernel("KMain");
            m_CombineKernel = m_CombineCS.FindKernel("KMain");
            m_MipKernel = m_MipCS.FindKernel("KMainColorHalf");

            m_CoCFormat = SelectCoCFormat();
            if (m_CoCFormat == GraphicsFormat.None)
                return;

            m_TileFormat = GraphicsFormat.R16G16B16A16_SFloat;
            if (!SystemInfo.IsFormatSupported(m_TileFormat, FormatUsage.LoadStore))
                return;

            CoreUtils.SetKeyword(m_GatherCS, k_HighQualityKeyword, false);
            CoreUtils.SetKeyword(m_GatherCS, k_ForcePointSamplingKeyword, true);
            CoreUtils.SetKeyword(m_GatherCS, k_EnableAlphaKeyword, false);
            CoreUtils.SetKeyword(m_CombineCS, k_ForcePointSamplingKeyword, true);
            CoreUtils.SetKeyword(m_CombineCS, k_EnableAlphaKeyword, false);
            isValid = true;
        }

        public void Dispose()
        {
            m_FullCoC?.Release();
            m_TilesPing?.Release();
            m_TilesPong?.Release();
            m_ColorPyramid?.Release();
            m_ScaledDof?.Release();
            m_DofOutput?.Release();
        }

        static GraphicsFormat SelectCoCFormat()
        {
            if (SystemInfo.IsFormatSupported(GraphicsFormat.R16_SFloat, FormatUsage.LoadStore))
                return GraphicsFormat.R16_SFloat;
            if (SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat, FormatUsage.LoadStore))
                return GraphicsFormat.R16G16B16A16_SFloat;
            return GraphicsFormat.None;
        }

        // RTHandles' descriptor path always allocates a full mip chain when useMipMap is set,
        // so the pyramid is created as a plain RenderTexture and wrapped for compute binding.
        static void ReAllocateColorPyramid(ref RTHandle handle, int width, int height, GraphicsFormat format, in RenderTextureDescriptor source)
        {
            var current = handle?.rt;
            if (current != null && current.width == width && current.height == height
                && current.graphicsFormat == format && current.mipmapCount == k_PyramidMips
                && current.dimension == source.dimension && current.volumeDepth == source.volumeDepth)
                return;

            handle?.Release();

            var descriptor = new RenderTextureDescriptor(width, height, format, 0)
            {
                msaaSamples = 1,
                useMipMap = true,
                mipCount = k_PyramidMips,
                autoGenerateMips = false,
                enableRandomWrite = true,
                dimension = source.dimension,
                volumeDepth = source.volumeDepth,
                vrUsage = source.vrUsage,
            };
            var pyramid = new RenderTexture(descriptor)
            {
                name = "_HDRPDoFColorPyramid",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
            };
            pyramid.Create();
            handle = RTHandles.Alloc(pyramid);
        }

        public bool Render(CommandBuffer cmd, Camera camera, DepthOfField dof, in RenderTextureDescriptor descriptor, GraphicsFormat colorFormat, RTHandle source, RTHandle depth, RTHandle destination)
        {
            if (!isValid || colorFormat == GraphicsFormat.None || depth == null
                || depth.nameID == BuiltinRenderTextureType.CameraTarget)
                return false;

            int width = descriptor.width;
            int height = descriptor.height;
            if (width <= 0 || height <= 0)
                return false;

            int scaledWidth = Mathf.Max(1, width / (int)k_HalfRes);
            int scaledHeight = Mathf.Max(1, height / (int)k_HalfRes);
            int tileWidth = (width + k_TileSize - 1) / k_TileSize;
            int tileHeight = (height + k_TileSize - 1) / k_TileSize;

            var cocDesc = descriptor;
            cocDesc.width = width;
            cocDesc.height = height;
            cocDesc.depthBufferBits = 0;
            cocDesc.depthStencilFormat = GraphicsFormat.None;
            cocDesc.msaaSamples = 1;
            cocDesc.graphicsFormat = m_CoCFormat;
            cocDesc.useMipMap = false;
            cocDesc.autoGenerateMips = false;
            cocDesc.enableRandomWrite = true;
            RenderingUtils.ReAllocateIfNeeded(ref m_FullCoC, cocDesc, FilterMode.Point, TextureWrapMode.Clamp, name: "_HDRPDoFFullCoC");

            var tileDesc = cocDesc;
            tileDesc.width = tileWidth;
            tileDesc.height = tileHeight;
            tileDesc.graphicsFormat = m_TileFormat;
            RenderingUtils.ReAllocateIfNeeded(ref m_TilesPing, tileDesc, FilterMode.Point, TextureWrapMode.Clamp, name: "_HDRPDoFTilesPing");
            RenderingUtils.ReAllocateIfNeeded(ref m_TilesPong, tileDesc, FilterMode.Point, TextureWrapMode.Clamp, name: "_HDRPDoFTilesPong");

            ReAllocateColorPyramid(ref m_ColorPyramid, scaledWidth, scaledHeight, colorFormat, descriptor);

            var scaledDesc = cocDesc;
            scaledDesc.width = scaledWidth;
            scaledDesc.height = scaledHeight;
            scaledDesc.graphicsFormat = colorFormat;
            RenderingUtils.ReAllocateIfNeeded(ref m_ScaledDof, scaledDesc, FilterMode.Bilinear, TextureWrapMode.Clamp, name: "_HDRPDoFScaled");

            var outputDesc = scaledDesc;
            outputDesc.width = width;
            outputDesc.height = height;
            RenderingUtils.ReAllocateIfNeeded(ref m_DofOutput, outputDesc, FilterMode.Bilinear, TextureWrapMode.Clamp, name: "_HDRPDoFOutput");

            var screenSize = new Vector4(width, height, 1f / width, 1f / height);
            var unitScale = Vector4.one;
            cmd.SetGlobalVector(_ScreenSize, screenSize);
            cmd.SetGlobalVector(_PostProcessScreenSize, screenSize);
            cmd.SetGlobalVector(_RTHandleScale, unitScale);
            cmd.SetGlobalVector(_RTHandlePostProcessScale, unitScale);
            cmd.SetGlobalVector(_TaaFrameInfo, Vector4.zero);

            float focusDistance = dof.focusDistance.value;
            float focalLength = dof.focalLength.value / 1000f;
            float aperture = dof.focalLength.value / dof.aperture.value;

            float sensorScale;
            if (camera.gateFit == Camera.GateFitMode.Horizontal)
                sensorScale = (0.5f / camera.sensorSize.x) * width;
            else
                sensorScale = (0.5f / camera.sensorSize.y) * height;

            float farClip = camera.farClipPlane;
            float nearClip = camera.nearClipPlane;
            float maxFarCoC = sensorScale * (aperture * focalLength) / Mathf.Max(focusDistance - focalLength, 1e-6f);
            float cocBias = maxFarCoC * (1f - focusDistance / farClip);
            float cocScale = maxFarCoC * focusDistance * (farClip - nearClip) / (farClip * nearClip);

            float blurScale = Mathf.Min(width / 1920f, height / 1080f) * 2f;
            float farMaxBlur = Mathf.Max(blurScale * k_FarMaxBlur, 0.01f);
            float nearMaxBlur = Mathf.Max(blurScale * k_NearMaxBlur, 0.01f);
            float maxCoc = Mathf.Max(farMaxBlur, nearMaxBlur);

            float sampleScale = (height / 1080f) * 2f;
            int nearSamples = Mathf.Max(3, Mathf.CeilToInt(k_NearSampleCount * sampleScale));
            int farSamples = Mathf.Max(3, Mathf.CeilToInt(k_FarSampleCount * sampleScale));
            float sampleCount = Mathf.Max(nearSamples, farSamples);
            Vector2 adaptiveWeights = dof.highQualitySampling.value
                ? k_HighQualityAdaptiveSamplingWeights
                : k_LowQualityAdaptiveSamplingWeights;

            // Circle of confusion.
            int cocGroupsX = (width + k_GroupSize - 1) / k_GroupSize;
            int cocGroupsY = (height + k_GroupSize - 1) / k_GroupSize;
            cmd.SetComputeTextureParam(m_CoCCS, m_CoCKernel, _CameraDepthTexture, depth);
            cmd.SetComputeTextureParam(m_CoCCS, m_CoCKernel, _OutputTexture, m_FullCoC);
            cmd.SetComputeVectorParam(m_CoCCS, _Params, new Vector4(farMaxBlur, nearMaxBlur, cocScale, cocBias));
            cmd.DispatchCompute(m_CoCCS, m_CoCKernel, cocGroupsX, cocGroupsY, 1);

            // Color pyramid: half-res mip0 is the 2x2 average HDRP keeps at mip1 of its full-res chain;
            // mip1 is the quarter-res average. FORCE_POINT_SAMPLING reads only the half-res level.
            int mipGroupsX = (scaledWidth + k_GroupSize - 1) / k_GroupSize;
            int mipGroupsY = (scaledHeight + k_GroupSize - 1) / k_GroupSize;
            cmd.SetComputeTextureParam(m_MipCS, m_MipKernel, _InputTexture, source);
            cmd.SetComputeTextureParam(m_MipCS, m_MipKernel, _OutputMip1, m_ColorPyramid, 0);
            cmd.SetComputeTextureParam(m_MipCS, m_MipKernel, _OutputMip2, m_ColorPyramid, 1);
            cmd.DispatchCompute(m_MipCS, m_MipKernel, mipGroupsX, mipGroupsY, 1);

            // CoC min/max tiles, then dilate so large bokeh can search neighbour tiles.
            int tileGroupsX = ((width / k_TileSize) + k_GroupSize - 1) / k_GroupSize;
            int tileGroupsY = ((height / k_TileSize) + k_GroupSize - 1) / k_GroupSize;
            cmd.SetComputeTextureParam(m_CoCMinMaxCS, m_CoCMinMaxKernel, _InputTexture, m_FullCoC);
            cmd.SetComputeTextureParam(m_CoCMinMaxCS, m_CoCMinMaxKernel, _OutputTexture, m_TilesPing);
            cmd.DispatchCompute(m_CoCMinMaxCS, m_CoCMinMaxKernel, tileGroupsX, tileGroupsY, 1);

            int dilateIterations = Mathf.Max(Mathf.CeilToInt(nearMaxBlur / k_TileSize), 1);
            for (int i = 0; i < dilateIterations; i++)
            {
                cmd.SetComputeTextureParam(m_DilateCS, m_DilateKernel, _InputTexture, m_TilesPing);
                cmd.SetComputeTextureParam(m_DilateCS, m_DilateKernel, _OutputTexture, m_TilesPong);
                cmd.DispatchCompute(m_DilateCS, m_DilateKernel, tileGroupsX, tileGroupsY, 1);
                (m_TilesPing, m_TilesPong) = (m_TilesPong, m_TilesPing);
            }

            // Gather at half resolution.
            float mipLevel = 1f + Mathf.Ceil(Mathf.Log(maxCoc, 2f));
            CoreUtils.SetKeyword(m_GatherCS, k_HighQualityKeyword, dof.highQualitySampling.value);
            CoreUtils.SetKeyword(m_GatherCS, k_ForcePointSamplingKeyword, true);
            CoreUtils.SetKeyword(m_CombineCS, k_ForcePointSamplingKeyword, true);
            cmd.SetComputeTextureParam(m_GatherCS, m_GatherKernel, _InputTexture, m_ColorPyramid);
            cmd.SetComputeTextureParam(m_GatherCS, m_GatherKernel, _InputCoCTexture, m_FullCoC);
            cmd.SetComputeTextureParam(m_GatherCS, m_GatherKernel, _TileList, m_TilesPing);
            cmd.SetComputeTextureParam(m_GatherCS, m_GatherKernel, _OutputTexture, m_ScaledDof);
            cmd.SetComputeVectorParam(m_GatherCS, _Params, new Vector4(sampleCount, maxCoc, 0f, 0f));
            cmd.SetComputeVectorParam(m_GatherCS, _Params2, new Vector4(mipLevel, k_PyramidMips - 1, 1f / k_HalfRes, k_HalfRes));
            cmd.SetComputeVectorParam(m_GatherCS, _Params3, new Vector4(adaptiveWeights.x, adaptiveWeights.y, 0f, 0f));
            cmd.DispatchCompute(m_GatherCS, m_GatherKernel, mipGroupsX, mipGroupsY, 1);

            // Combine at full resolution.
            cmd.SetComputeTextureParam(m_CombineCS, m_CombineKernel, _InputTexture, source);
            cmd.SetComputeTextureParam(m_CombineCS, m_CombineKernel, _InputCoCTexture, m_FullCoC);
            cmd.SetComputeTextureParam(m_CombineCS, m_CombineKernel, _InputNearTexture, m_ScaledDof);
            cmd.SetComputeTextureParam(m_CombineCS, m_CombineKernel, _TileList, m_TilesPing);
            cmd.SetComputeTextureParam(m_CombineCS, m_CombineKernel, _OutputTexture, m_DofOutput);
            cmd.SetComputeVectorParam(m_CombineCS, _Params, new Vector4(sampleCount, maxCoc, 0f, 0f));
            cmd.SetComputeVectorParam(m_CombineCS, _Params2, new Vector4(adaptiveWeights.x, adaptiveWeights.y, 0f, 0f));
            cmd.DispatchCompute(m_CombineCS, m_CombineKernel, cocGroupsX, cocGroupsY, 1);

            Blitter.BlitCameraTexture(cmd, m_DofOutput, destination);
            return true;
        }
    }
}
