using UnityEngine;

namespace UnityEngine.Rendering.Universal
{
    internal static class ScreenSpaceLightingRenderUtils
    {
        // URP's descriptor remains nominal under hardware DRS. Compact compute/history targets
        // are allocated at this viewport size and must never opt into hardware scaling themselves.
        internal static Vector2Int GetViewportSize(in CameraData cameraData)
        {
            var descriptor = cameraData.cameraTargetDescriptor;
            return ComputeViewportSize(descriptor.width, descriptor.height,
                descriptor.useDynamicScale && cameraData.camera != null && cameraData.camera.allowDynamicResolution,
                new Vector2(ScalableBufferManager.widthScaleFactor, ScalableBufferManager.heightScaleFactor));
        }

        internal static Vector2Int ComputeViewportSize(int width, int height, bool useDynamicScale, Vector2 scale)
        {
            return new Vector2Int(
                Mathf.Max(1, useDynamicScale ? Mathf.CeilToInt(width * scale.x) : width),
                Mathf.Max(1, useDynamicScale ? Mathf.CeilToInt(height * scale.y) : height));
        }

        // RenderTexture.width/height and RTHandle allocation sizes are nominal for hardware DRS.
        // RTHandle properties describe the backing allocation (which can exceed this camera's
        // viewport), whereas fixed compact SSL targets already have physical pixel dimensions.
        internal static Vector2Int GetRenderTargetSize(RTHandle handle)
        {
            if (handle == null || handle.rt == null)
                return Vector2Int.one;

            var size = new Vector2Int(handle.rt.width, handle.rt.height);
            if (handle.useScaling)
            {
                var allocationSize = handle.rtHandleProperties.currentRenderTargetSize;
                if (allocationSize.x > 0 && allocationSize.y > 0)
                    size = handle.GetScaledSize(allocationSize);
            }

            return ComputeViewportSize(size.x, size.y, handle.rt.useDynamicScale,
                new Vector2(ScalableBufferManager.widthScaleFactor, ScalableBufferManager.heightScaleFactor));
        }

        // Maps normalized viewport UVs into the active portion of a texture that may have a larger backing allocation.
        internal static Vector4 GetViewportScale(int width, int height, RTHandle target)
        {
            var size = GetRenderTargetSize(target);
            return ComputeViewportScaleAndLimit(width, height, size.x, size.y);
        }

        internal static Vector4 ComputeViewportScaleAndLimit(int viewportWidth, int viewportHeight, int bufferWidth, int bufferHeight)
        {
            float scaleX = viewportWidth / (float)bufferWidth;
            float scaleY = viewportHeight / (float)bufferHeight;
            return new Vector4(
                scaleX,
                scaleY,
                (viewportWidth - 0.5f) / bufferWidth,
                (viewportHeight - 0.5f) / bufferHeight);
        }

        internal static int DivideRoundUp(int value, int divisor)
        {
            return (value + divisor - 1) / divisor;
        }

        // SSR traverses the actual packed depth chain. Cap at the chain's last level, like HDRP's
        // _SsrDepthPyramidMaxMip, so a trace never reads an offset that was not built.
        internal static int ComputeDepthPyramidMaxMip(int mipLevelCount)
        {
            return Mathf.Clamp(mipLevelCount - 1, 0, PackedMipChainInfo.k_MaxMipLevelCount - 1);
        }

        // Previous frame view projection from the motion vector history. The temporal filters use it
        // to reconstruct the world position a reprojected pixel had last frame.
        internal static Matrix4x4 GetPreviousViewProjection(in CameraData cameraData)
        {
            var camera = cameraData.camera;
            if (camera != null &&
                camera.TryGetComponent<UniversalAdditionalCameraData>(out var additionalCameraData) &&
                additionalCameraData.motionVectorsPersistentData != null)
            {
                return additionalCameraData.motionVectorsPersistentData.previousViewProjection;
            }

            return cameraData.GetGPUProjectionMatrix(cameraData.IsCameraProjectionMatrixFlipped()) * cameraData.GetViewMatrix();
        }

        // Eye space spread of one pixel along the narrower axis, used by the denoiser tap radius.
        internal static float ComputePixelSpreadTangent(float fieldOfView, int width, int height)
        {
            return Mathf.Tan(fieldOfView * Mathf.Deg2Rad * 0.5f) * 2.0f / Mathf.Max(1, Mathf.Min(width, height));
        }

        // Unity's linear depth parameters for the current platform's depth convention.
        internal static Vector4 ComputeZBufferParams(float nearPlane, float farPlane)
        {
            nearPlane = Mathf.Max(1e-5f, nearPlane);
            farPlane = Mathf.Max(nearPlane + 1e-4f, farPlane);

            if (SystemInfo.usesReversedZBuffer)
            {
                float x = -1f + farPlane / nearPlane;
                return new Vector4(x, 1f, x / farPlane, 1f / farPlane);
            }

            float xn = 1f - farPlane / nearPlane;
            float yn = farPlane / nearPlane;
            return new Vector4(xn, yn, xn / farPlane, 1f / nearPlane);
        }

        internal static RTHandle GetNormalTexture(ScriptableRenderer renderer)
        {
            if (renderer is UniversalRenderer universalRenderer)
                return universalRenderer.cameraNormalsTextureHandle;

            return null;
        }

        internal static RTHandle GetMotionTexture(ScriptableRenderer renderer)
        {
            if (renderer is UniversalRenderer universalRenderer)
                return universalRenderer.m_MotionVectorColor;

            return null;
        }

        internal static void RenderColorGaussianPyramid(
            CommandBuffer cmd,
            Material material,
            MaterialPropertyBlock propertyBlock,
            RTHandle source,
            RTHandle destination,
            RTHandle tempDownsample,
            RTHandle tempBlur,
            int width,
            int height,
            int mipCount)
        {
            if (material == null || source == null || destination == null || tempDownsample == null || tempBlur == null)
                return;
            if (source.rt == null || destination.rt == null || tempDownsample.rt == null || tempBlur.rt == null)
                return;

            // Copy the top mip. The source can be the camera color target or an already scaled RTHandle.
            propertyBlock.SetTexture(ScreenSpaceLightingShaderIDs.Source, source);
            var sourceSize = GetRenderTargetSize(source);
            propertyBlock.SetVector(ScreenSpaceLightingShaderIDs.SrcScaleBias, new Vector4(width / (float)sourceSize.x, height / (float)sourceSize.y, 0f, 0f));
            propertyBlock.SetFloat(ScreenSpaceLightingShaderIDs.SourceMip, 0f);
            CoreUtils.SetRenderTarget(cmd, destination, ClearFlag.None, 0, CubemapFace.Unknown, -1);
            cmd.SetViewport(new Rect(0f, 0f, width, height));
            cmd.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3, 1, propertyBlock);

            int srcWidth = width;
            int srcHeight = height;
            int tempWidth = Mathf.Max(1, tempDownsample.rt.width);
            int tempHeight = Mathf.Max(1, tempDownsample.rt.height);
            int blurWidth = Mathf.Max(1, tempBlur.rt.width);
            int blurHeight = Mathf.Max(1, tempBlur.rt.height);

            for (int mipLevel = 1; mipLevel < mipCount; mipLevel++)
            {
                int dstWidth = Mathf.Max(1, srcWidth >> 1);
                int dstHeight = Mathf.Max(1, srcHeight >> 1);

                // Downsample the previous level into the half-resolution temporary target.
                propertyBlock.SetTexture(ScreenSpaceLightingShaderIDs.Source, destination);
                propertyBlock.SetVector(ScreenSpaceLightingShaderIDs.SrcScaleBias, new Vector4(srcWidth / (float)width, srcHeight / (float)height, 0f, 0f));
                propertyBlock.SetFloat(ScreenSpaceLightingShaderIDs.SourceMip, mipLevel - 1);
                CoreUtils.SetRenderTarget(cmd, tempDownsample, ClearFlag.None, 0, CubemapFace.Unknown, -1);
                cmd.SetViewport(new Rect(0f, 0f, dstWidth, dstHeight));
                cmd.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3, 1, propertyBlock);

                // Horizontal Gaussian.
                propertyBlock.SetTexture(ScreenSpaceLightingShaderIDs.Source, tempDownsample);
                propertyBlock.SetVector(ScreenSpaceLightingShaderIDs.SrcScaleBias, new Vector4(dstWidth / (float)tempWidth, dstHeight / (float)tempHeight, 0f, 0f));
                propertyBlock.SetVector(ScreenSpaceLightingShaderIDs.SrcUvLimits,
                    new Vector4((dstWidth - 0.5f) / tempWidth, (dstHeight - 0.5f) / tempHeight, 1f / tempWidth, 0f));
                propertyBlock.SetFloat(ScreenSpaceLightingShaderIDs.SourceMip, 0f);
                CoreUtils.SetRenderTarget(cmd, tempBlur, ClearFlag.None, 0, CubemapFace.Unknown, -1);
                cmd.SetViewport(new Rect(0f, 0f, dstWidth, dstHeight));
                cmd.DrawProcedural(Matrix4x4.identity, material, 1, MeshTopology.Triangles, 3, 1, propertyBlock);

                // Vertical Gaussian into the destination mip.
                propertyBlock.SetTexture(ScreenSpaceLightingShaderIDs.Source, tempBlur);
                propertyBlock.SetVector(ScreenSpaceLightingShaderIDs.SrcScaleBias, new Vector4(dstWidth / (float)blurWidth, dstHeight / (float)blurHeight, 0f, 0f));
                propertyBlock.SetVector(ScreenSpaceLightingShaderIDs.SrcUvLimits,
                    new Vector4((dstWidth - 0.5f) / blurWidth, (dstHeight - 0.5f) / blurHeight, 0f, 1f / blurHeight));
                propertyBlock.SetFloat(ScreenSpaceLightingShaderIDs.SourceMip, 0f);
                CoreUtils.SetRenderTarget(cmd, destination, ClearFlag.None, mipLevel, CubemapFace.Unknown, -1);
                cmd.SetViewport(new Rect(0f, 0f, dstWidth, dstHeight));
                cmd.DrawProcedural(Matrix4x4.identity, material, 1, MeshTopology.Triangles, 3, 1, propertyBlock);

                srcWidth = dstWidth;
                srcHeight = dstHeight;
            }
        }

        // Captures the current depth into a full-resolution previous-depth slot with the same packed
        // copy kernel used for mip 0 of the pyramid. The destination offset is zero.
        internal static void CopyDepthToPrevious(
            CommandBuffer cmd,
            ComputeShader compute,
            RTHandle depthTexture,
            RTHandle destination,
            int width,
            int height,
            int viewCount,
            bool useTextureArray,
            int[] srcOffsetAndLimit,
            int[] dstOffset)
        {
            if (compute == null || depthTexture == null || destination == null)
                return;

            if (useTextureArray)
                compute.EnableKeyword(ScreenSpaceShaderIDs.XrArrayKeyword);
            else
                compute.DisableKeyword(ScreenSpaceShaderIDs.XrArrayKeyword);

            int kernel = compute.FindKernel("KDepthPyramidCopy");
            int limitX = Mathf.Max(0, width - 1);
            int limitY = Mathf.Max(0, height - 1);
            srcOffsetAndLimit[0] = 0;
            srcOffsetAndLimit[1] = 0;
            srcOffsetAndLimit[2] = limitX;
            srcOffsetAndLimit[3] = limitY;
            dstOffset[0] = 0;
            dstOffset[1] = 0;
            dstOffset[2] = 0;
            dstOffset[3] = 0;

            cmd.SetComputeTextureParam(compute, kernel, ScreenSpaceShaderIDs.CameraDepthTexture, depthTexture);
            cmd.SetComputeTextureParam(compute, kernel, ScreenSpaceShaderIDs.DepthMipChain, destination);
            cmd.SetComputeIntParams(compute, ScreenSpaceShaderIDs.SrcOffsetAndLimit, srcOffsetAndLimit);
            cmd.SetComputeIntParams(compute, ScreenSpaceShaderIDs.DstOffset, dstOffset);
            cmd.DispatchCompute(compute, kernel, DivideRoundUp(width, 8), DivideRoundUp(height, 8), viewCount);
        }

        // Captures the current camera normals into the next history slot, encoding untouched. The
        // temporal filter decodes it with the same keyword the trace uses (signed or octahedron).
        internal static void CopyNormalsToPrevious(
            CommandBuffer cmd,
            ComputeShader compute,
            RTHandle normalTexture,
            RTHandle destination,
            int width,
            int height,
            int viewCount,
            bool useTextureArray)
        {
            if (compute == null || normalTexture == null || destination == null)
                return;

            if (useTextureArray)
                compute.EnableKeyword(ScreenSpaceShaderIDs.XrArrayKeyword);
            else
                compute.DisableKeyword(ScreenSpaceShaderIDs.XrArrayKeyword);

            int kernel = compute.FindKernel("CopyHistoryNormals");
            int[] copySize = { Mathf.Max(0, width), Mathf.Max(0, height), 0, 0 };

            cmd.SetComputeTextureParam(compute, kernel, ScreenSpaceLightingShaderIDs.SsgiSourceNormalTexture, normalTexture);
            cmd.SetComputeTextureParam(compute, kernel, ScreenSpaceLightingShaderIDs.SsgiOutputHistoryNormalTextureRW, destination);
            cmd.SetComputeIntParams(compute, ScreenSpaceLightingShaderIDs.SsgiHistoryCopySize, copySize);
            cmd.DispatchCompute(compute, kernel, DivideRoundUp(width, 8), DivideRoundUp(height, 8), viewCount);
        }
    }
}