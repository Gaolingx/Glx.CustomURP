#ifndef SG_SCREEN_SPACE_LIGHTING_RECEIVER_PASS_INCLUDED
#define SG_SCREEN_SPACE_LIGHTING_RECEIVER_PASS_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/GBufferSmoothness.hlsl"

PackedVaryings vert(Attributes input)
{
    Varyings output = (Varyings)0;
    output = BuildVaryings(input);
    PackedVaryings packedOutput = (PackedVaryings)0;
    packedOutput = PackVaryings(output);
    return packedOutput;
}

void frag(
    PackedVaryings packedInput
    , out half4 outNormalWS : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out float4 outRenderingLayers : SV_Target1
#endif
)
{
    Varyings unpacked = UnpackVaryings(packedInput);
    UNITY_SETUP_INSTANCE_ID(unpacked);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(unpacked);
    SurfaceDescription surfaceDescription = BuildSurfaceDescription(unpacked);

    #if defined(URP_TRANSPARENT_DEPTH_NORMALS)
        // Transparent contributors opt in explicitly, preventing unrelated surfaces from becoming
        // ray origins in front of an opted-in transparent object.
        #if !defined(_TRANSPARENT_SSR_RECEIVE)
            clip(-1.0);
            outNormalWS = half4(0.0, 0.0, 0.0, 0.0);
            #ifdef _WRITE_RENDERING_LAYERS
                outRenderingLayers = float4(0.0, 0.0, 0.0, 0.0);
            #endif
            return;
        #endif
    #endif

    #if defined(_ALPHATEST_ON)
        clip(surfaceDescription.Alpha - surfaceDescription.AlphaClipThreshold);
    #endif

    #if defined(LOD_FADE_CROSSFADE) && USE_UNITY_CROSSFADE
        LODFadeCrossFade(unpacked.positionCS);
    #endif

    float3 normalWS;
    // Resolve the graph normal in world space. This receiver always writes the non-oct encoding,
    // independently of the encoding used by URP's native DepthNormals pass.
    #if defined(_NORMALMAP)
        #if _NORMAL_DROPOFF_TS
            // IMPORTANT! If we ever support Flip on double sided materials ensure bitangent and tangent are NOT flipped.
            float crossSign = (unpacked.tangentWS.w > 0.0 ? 1.0 : -1.0) * GetOddNegativeScale();
            float3 bitangent = crossSign * cross(unpacked.normalWS.xyz, unpacked.tangentWS.xyz);
            normalWS = TransformTangentToWorld(surfaceDescription.NormalTS, half3x3(unpacked.tangentWS.xyz, bitangent, unpacked.normalWS.xyz));
        #elif _NORMAL_DROPOFF_OS
            normalWS = TransformObjectToWorldNormal(surfaceDescription.NormalOS);
        #elif _NORMAL_DROPOFF_WS
            normalWS = surfaceDescription.NormalWS;
        #endif
    #else
        normalWS = unpacked.normalWS;
    #endif

    half smoothness = saturate(surfaceDescription.Smoothness);
    #if defined(_CLEARCOAT)
        if (saturate(surfaceDescription.CoatMask) > 0.0h)
            smoothness = 1.0h;
    #endif
    half encodedSmoothness = EncodeGBufferSmoothness(smoothness, true);
    outNormalWS = half4(NormalizeNormalPerPixel(normalWS), encodedSmoothness);

    #ifdef _WRITE_RENDERING_LAYERS
        uint renderingLayers = GetMeshRenderingLayer();
        outRenderingLayers = float4(EncodeMeshRenderingLayer(renderingLayers), 0, 0, 0);
    #endif
}

#endif
