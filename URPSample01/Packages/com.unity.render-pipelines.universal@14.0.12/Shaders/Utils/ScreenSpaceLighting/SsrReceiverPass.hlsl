#ifndef UNIVERSAL_SSR_RECEIVER_PASS_INCLUDED
#define UNIVERSAL_SSR_RECEIVER_PASS_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/GBufferSmoothness.hlsl"

#if defined(_DETAIL_MULX2) || defined(_DETAIL_SCALED)
#define SSR_RECEIVER_DETAIL
#endif

#if defined(_ALPHATEST_ON) || defined(_PARALLAXMAP) || defined(_NORMALMAP) || defined(SSR_RECEIVER_DETAIL) || defined(_METALLICSPECGLOSSMAP) || defined(_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A) || defined(_CLEARCOATMAP)
#define SSR_RECEIVER_REQUIRES_UV
#endif

#if defined(_PARALLAXMAP) && !defined(SHADER_API_GLES)
#define SSR_RECEIVER_VIEWDIR_TS
#endif

#if defined(_NORMALMAP) || defined(_PARALLAXMAP) || defined(SSR_RECEIVER_DETAIL)
#define SSR_RECEIVER_REQUIRES_TANGENT
#endif

struct SsrReceiverAttributes
{
    float4 positionOS : POSITION;
    float4 tangentOS : TANGENT;
    float2 texcoord : TEXCOORD0;
    float3 normalOS : NORMAL;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct SsrReceiverVaryings
{
    float4 positionCS : SV_POSITION;
#if defined(SSR_RECEIVER_REQUIRES_UV)
    float2 uv : TEXCOORD0;
#endif
    half3 normalWS : TEXCOORD1;
#if defined(SSR_RECEIVER_REQUIRES_TANGENT)
    half4 tangentWS : TEXCOORD2;
#endif
    half3 viewDirWS : TEXCOORD3;
#if defined(_PARALLAXMAP) && !defined(SHADER_API_GLES)
    half3 viewDirTS : TEXCOORD4;
#endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

SsrReceiverVaryings SsrReceiverVertex(SsrReceiverAttributes input)
{
    SsrReceiverVaryings output = (SsrReceiverVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    VertexPositionInputs positionInputs = GetVertexPositionInputs(input.positionOS.xyz);
    VertexNormalInputs normalInputs = GetVertexNormalInputs(input.normalOS, input.tangentOS);
    output.positionCS = positionInputs.positionCS;
    output.normalWS = normalInputs.normalWS;
    output.viewDirWS = GetWorldSpaceNormalizeViewDir(positionInputs.positionWS);
#if defined(SSR_RECEIVER_REQUIRES_UV)
    output.uv = TRANSFORM_TEX(input.texcoord, _BaseMap);
#endif
#if defined(SSR_RECEIVER_REQUIRES_TANGENT)
    float tangentSign = input.tangentOS.w * GetOddNegativeScale();
    output.tangentWS = half4(normalInputs.tangentWS.xyz, tangentSign);
#endif
#if defined(_PARALLAXMAP) && !defined(SHADER_API_GLES)
    half3 viewDirTS = GetViewDirectionTangentSpace(output.tangentWS, output.normalWS, output.viewDirWS);
    output.viewDirTS = viewDirTS;
#endif
    return output;
}

void SsrReceiverFragment(SsrReceiverVaryings input, out half4 receiverData : SV_Target0)
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

#if defined(URP_TRANSPARENT_DEPTH_NORMALS) && !defined(_TRANSPARENT_SSR_RECEIVE)
    clip(-1.0);
    receiverData = half4(0.0, 0.0, 0.0, 0.0);
    return;
#endif

#if defined(_ALPHATEST_ON)
    Alpha(SampleAlbedoAlpha(input.uv, TEXTURE2D_ARGS(_BaseMap, sampler_BaseMap)).a, _BaseColor, _Cutoff);
#endif
#if defined(LOD_FADE_CROSSFADE)
    LODFadeCrossFade(input.positionCS);
#endif
#if defined(_PARALLAXMAP)
#if defined(SHADER_API_GLES)
    half3 viewDirTS = GetViewDirectionTangentSpace(input.tangentWS, input.normalWS, input.viewDirWS);
#else
    half3 viewDirTS = input.viewDirTS;
#endif
    ApplyPerPixelDisplacement(viewDirTS, input.uv);
#endif

    float2 smoothnessUV = 0.0;
#if defined(SSR_RECEIVER_REQUIRES_UV)
    smoothnessUV = input.uv;
#endif
    half albedoAlpha = 1.0h;
#if defined(_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A)
    albedoAlpha = SampleAlbedoAlpha(input.uv, TEXTURE2D_ARGS(_BaseMap, sampler_BaseMap)).a;
#endif
    half smoothness = saturate(SampleMetallicSpecGloss(smoothnessUV, albedoAlpha).a);
#if defined(_CLEARCOAT) || defined(_CLEARCOATMAP)
    if (SampleClearCoat(smoothnessUV).r > 0.0h)
        smoothness = 1.0h - CLEAR_COAT_SSR_PERCEPTUAL_ROUGHNESS;
#endif

#if defined(_NORMALMAP) || defined(SSR_RECEIVER_DETAIL)
    float tangentSign = input.tangentWS.w;
    float3 bitangentWS = tangentSign * cross(input.normalWS.xyz, input.tangentWS.xyz);
    float3 normalTS = SampleNormal(input.uv, TEXTURE2D_ARGS(_BumpMap, sampler_BumpMap), _BumpScale);
#if defined(SSR_RECEIVER_DETAIL)
    half detailMask = SAMPLE_TEXTURE2D(_DetailMask, sampler_DetailMask, input.uv).a;
    float2 detailUV = input.uv * _DetailAlbedoMap_ST.xy + _DetailAlbedoMap_ST.zw;
    normalTS = ApplyDetailNormal(detailUV, normalTS, detailMask);
#endif
    float3 normalWS = TransformTangentToWorld(normalTS, half3x3(input.tangentWS.xyz, bitangentWS, input.normalWS.xyz));
#else
    float3 normalWS = input.normalWS;
#endif

    receiverData = half4(NormalizeNormalPerPixel(normalWS), EncodeGBufferSmoothness(smoothness, true));
}

#endif
