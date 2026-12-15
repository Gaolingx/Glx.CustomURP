#ifndef UNIVERSAL_GBUFFER_SMOOTHNESS_INCLUDED
#define UNIVERSAL_GBUFFER_SMOOTHNESS_INCLUDED

// GBuffer2 alpha (and the depth-normals normal alpha) carries both smoothness and whether the
// material is a screen-space reflection receiver, so the deferred GBuffer attachment, the
// depth-normals prepass and forward-only geometry can share a single decode:
// - receiver:      [0.5, 1]  = 0.5 + 0.5 * smoothness
// - non-receiver:  [0, 0.5)  = smoothness * 0.49
// The 0.49 scale keeps the maximum non-receiver value strictly below the 0.5 threshold after
// UNorm8/SNorm8 quantization.
#define GBUFFER_SSR_RECEIVER_THRESHOLD 0.5h
#define GBUFFER_NON_RECEIVER_SMOOTHNESS_SCALE 0.49h

half EncodeGBufferSmoothness(half smoothness, bool ssrReceiver)
{
    smoothness = saturate(smoothness);
    return ssrReceiver
        ? GBUFFER_SSR_RECEIVER_THRESHOLD + (1.0h - GBUFFER_SSR_RECEIVER_THRESHOLD) * smoothness
        : smoothness * GBUFFER_NON_RECEIVER_SMOOTHNESS_SCALE;
}

half4 EncodeNormalSmoothness(half3 normalData, half smoothness, bool ssrReceiver)
{
    return half4(normalData, EncodeGBufferSmoothness(smoothness, ssrReceiver));
}

half DecodeGBufferSmoothness(half encodedSmoothness, out bool ssrReceiver)
{
    ssrReceiver = encodedSmoothness >= GBUFFER_SSR_RECEIVER_THRESHOLD;
    return ssrReceiver
        ? saturate((encodedSmoothness - GBUFFER_SSR_RECEIVER_THRESHOLD) /
            (1.0h - GBUFFER_SSR_RECEIVER_THRESHOLD))
        : saturate(encodedSmoothness / GBUFFER_NON_RECEIVER_SMOOTHNESS_SCALE);
}

half DecodeGBufferSmoothness(half encodedSmoothness)
{
    bool ssrReceiver;
    return DecodeGBufferSmoothness(encodedSmoothness, ssrReceiver);
}

#endif
