#ifndef HDRP_POST_PROCESS_SHIM_INCLUDED
#define HDRP_POST_PROCESS_SHIM_INCLUDED

// v1 keeps the non-array Texture2D path. XR single-pass array support is a
// later phase; HDRP's TextureXR.hlsl is kept verbatim and gated by this define.
#define DISABLE_TEXTURE2D_X_ARRAY 1

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/ScreenCoordOverride.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/UnityInstancing.hlsl"
#include "TextureXR.hlsl"

// HDRP redefines the override size to the post-process size.
#undef SCREEN_SIZE_OVERRIDE
#if defined(SCREEN_COORD_OVERRIDE)
    #define SCREEN_SIZE_OVERRIDE _ScreenSizeOverride
#else
    #define SCREEN_SIZE_OVERRIDE _PostProcessScreenSize
#endif

// Globals normally provided by HDRP's ShaderVariablesGlobal.
float4 _ScreenSize;              // xy: width/height, zw: 1/width, 1/height
float4 _PostProcessScreenSize;   // xy: width/height, zw: 1/width, 1/height
float4 _RTHandleScale;
float4 _RTHandlePostProcessScale;
float4 _ScreenCoordScaleBias;
float4 _ScreenSizeOverride;
float4 _TaaFrameInfo;           // HDRP TAA frame info; DoF reads z/w for its sampling noise offset.

// HDRP declares these in ShaderVariables.hlsl; core 14 does not.
SAMPLER(s_linear_clamp_sampler);
SAMPLER(s_point_clamp_sampler);
SAMPLER(s_linear_repeat_sampler);
SAMPLER(s_trilinear_clamp_sampler);
SAMPLER(s_trilinear_repeat_sampler);

// Post-process UV helpers, copied from HDRP ShaderVariables.hlsl.
float2 ClampAndScaleUV(float2 UV, float2 texelSize, float numberOfTexels, float2 scale)
{
    float2 maxCoord = 1.0f - numberOfTexels * texelSize;
    return min(UV, maxCoord) * scale;
}

float2 ClampAndScaleUV(float2 UV, float2 texelSize, float numberOfTexels)
{
    return ClampAndScaleUV(UV, texelSize, numberOfTexels, _RTHandleScale.xy);
}

float2 ClampAndScaleUVForBilinear(float2 UV, float2 texelSize)
{
    return ClampAndScaleUV(UV, texelSize, 0.5f);
}

float2 ClampAndScaleUVForBilinear(float2 UV)
{
    return ClampAndScaleUV(UV, _ScreenSize.zw, 0.5f);
}

float2 ClampAndScaleUVForBilinearPostProcessTexture(float2 UV)
{
    return ClampAndScaleUV(UV, _PostProcessScreenSize.zw, 0.5f, _RTHandlePostProcessScale.xy);
}

float2 ClampAndScaleUVForBilinearPostProcessTexture(float2 UV, float2 texelSize)
{
    return ClampAndScaleUV(UV, texelSize, 0.5f, _RTHandlePostProcessScale.xy);
}

float2 ClampAndScaleUVPostProcessTexture(float2 UV, float2 texelSize, float numberOfTexels)
{
    return ClampAndScaleUV(UV, texelSize, numberOfTexels, _RTHandlePostProcessScale.xy);
}

float2 ClampAndScaleUVForPoint(float2 UV)
{
    return min(UV, 1.0f) * _RTHandleScale.xy;
}

float2 ClampAndScaleUVPostProcessTextureForPoint(float2 UV)
{
    return min(UV, 1.0f) * _RTHandlePostProcessScale.xy;
}

// IMPORTANT: expects the corner, not the center.
float2 FromOutputPosSSToPreupsampleUV(int2 posSS)
{
    return (posSS + 0.5f) * _PostProcessScreenSize.zw;
}

float2 FromOutputPosSSToPreupsamplePosSS(float2 posSS)
{
    float2 uv = FromOutputPosSSToPreupsampleUV(posSS);
    return floor(uv * _ScreenSize.xy);
}

#endif // HDRP_POST_PROCESS_SHIM_INCLUDED
