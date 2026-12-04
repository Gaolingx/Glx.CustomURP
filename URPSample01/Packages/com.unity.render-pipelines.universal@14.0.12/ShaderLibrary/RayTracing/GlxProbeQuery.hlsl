#ifndef GLX_PROBE_QUERY_INCLUDED
#define GLX_PROBE_QUERY_INCLUDED

// Read-only lookup of the published GI probe generation, shared by the ray-tracing hit shading
// (feedback / hit low-frequency term) and the material-side diffuse consumer. Never writes probes
// or triggers an update. Inactive/unpublished neighbours drop out and the weights are renormalised.
// Layout matches RayTracingProbeUpdate.cs and GlxProbeUpdate.compute.
//
// Requires SM 4.5: the per-probe offset/state and the published mask are structured buffers.
// Material shaders must only include this from a ≥4.5 variant (see Lit/ComplexLit probe pragma).

#define GLX_PROBE_PER_ROW 8
#define GLX_PROBE_IRR_TILE 8
#define GLX_PROBE_IRR_INTERIOR 6
#define GLX_PROBE_DIST_TILE 16
#define GLX_PROBE_DIST_INTERIOR 14

TEXTURE2D(_GlxProbeIrrSnapshot);
TEXTURE2D(_GlxProbeDistSnapshot);
SAMPLER(sampler_GlxProbeIrrSnapshot);
StructuredBuffer<float4> _GlxProbeStateSnapshot;        // offset.xyz, state.w
StructuredBuffer<uint> _GlxProbePublishedSnapshot;
float4 _GlxProbeIrrSize;   // xy size, zw inverse size
float4 _GlxProbeDistSize;
uint _GlxProbeCountX, _GlxProbeCountY, _GlxProbeCountZ;
float4 _GlxProbeOrigin;
float _GlxProbeSpacing;
uint _GlxProbeSnapshotValid;
// Query biases in units of the probe spacing. They only move the lookup point, so they stay
// globals instead of producer config fields (a config change would rebuild the whole atlas).
float _GlxProbeNormalBias;
float _GlxProbeViewBias;

float2 GlxOctEncode(float3 direction)
{
    direction /= abs(direction.x) + abs(direction.y) + abs(direction.z) + 1e-8;
    if (direction.z >= 0)
        return direction.xy;
    return float2(direction.x >= 0 ? 1.0 : -1.0, direction.y >= 0 ? 1.0 : -1.0) *
           float2(1.0 - abs(direction.y), 1.0 - abs(direction.x));
}

float3 GlxSampleProbeIrradiance(int probe, float2 oct)
{
    uint2 tile = uint2((probe % GLX_PROBE_PER_ROW) * GLX_PROBE_IRR_TILE,
                       (probe / GLX_PROBE_PER_ROW) * GLX_PROBE_IRR_TILE);
    float2 texel = tile + 1 + saturate(oct * 0.5 + 0.5) * GLX_PROBE_IRR_INTERIOR;
    return SAMPLE_TEXTURE2D_LOD(_GlxProbeIrrSnapshot, sampler_GlxProbeIrrSnapshot, texel * _GlxProbeIrrSize.zw, 0).rgb;
}

float2 GlxSampleProbeMoments(int probe, float2 oct)
{
    uint2 tile = uint2((probe % GLX_PROBE_PER_ROW) * GLX_PROBE_DIST_TILE,
                       (probe / GLX_PROBE_PER_ROW) * GLX_PROBE_DIST_TILE);
    float2 texel = tile + 1 + saturate(oct * 0.5 + 0.5) * GLX_PROBE_DIST_INTERIOR;
    return SAMPLE_TEXTURE2D_LOD(_GlxProbeDistSnapshot, sampler_GlxProbeIrrSnapshot, texel * _GlxProbeDistSize.zw, 0).rg;
}

// RTXGI's volume blend: 1 inside the grid spanned by the outermost probes, fading to 0 one spacing
// past it. Without it the query keeps extrapolating from the last in-range corners and the
// receiver pops when it crosses the grid boundary.
float GlxProbeVolumeWeight(float3 position)
{
    float3 counts = float3(_GlxProbeCountX, _GlxProbeCountY, _GlxProbeCountZ);
    float3 extents = (counts - 1.0) * _GlxProbeSpacing * 0.5;
    float3 delta = abs(position - (_GlxProbeOrigin.xyz + extents)) - extents;
    if (all(delta < 0.0)) return 1.0;
    float3 fade = 1.0 - saturate(delta / _GlxProbeSpacing);
    return fade.x * fade.y * fade.z;
}

// Trilinear x normal wrap x Chebyshev, in the G1 query convention (E stored, Pgi = E/pi).
// viewDirection points from the shading point toward the eye (or the ray origin), so the view bias
// pushes the lookup out of the surface like the normal bias does. volumeWeight is 1 inside the grid
// and 0 a full spacing outside it, so the caller fades its own blend instead of popping at the
// boundary.
bool GlxProbeQuery(float3 position, float3 normal, float3 viewDirection, out float3 irradiance, out float volumeWeight)
{
    irradiance = 0;
    volumeWeight = 0;
    if (_GlxProbeSnapshotValid == 0) return false;

    // RTXGI bias: push the lookup off the surface, along the normal and toward the eye, so the
    // trilinear cell does not flicker while the receiver slides across a cell boundary. Both terms
    // move the point into free space; pushing it into the surface would sample probes behind it.
    float3 biased = position + (normal * _GlxProbeNormalBias + viewDirection * _GlxProbeViewBias) * _GlxProbeSpacing;
    volumeWeight = GlxProbeVolumeWeight(biased);
    if (volumeWeight <= 0) return false;

    float3 grid = (biased - _GlxProbeOrigin.xyz) / _GlxProbeSpacing;
    int3 cell = (int3)floor(grid);
    float3 fraction = grid - cell;
    float3 sum = 0;
    float total = 0;
    const float crushThreshold = 0.2;
    [unroll] for (uint corner = 0; corner < 8; ++corner)
    {
        int3 step = int3(corner & 1u, (corner >> 1u) & 1u, (corner >> 2u) & 1u);
        int3 coord = cell + step;
        if (any(coord < 0) || coord.x >= (int)_GlxProbeCountX ||
            coord.y >= (int)_GlxProbeCountY || coord.z >= (int)_GlxProbeCountZ) continue;
        int probe = coord.x + (int)_GlxProbeCountX * (coord.y + (int)_GlxProbeCountY * coord.z);
        float4 data = _GlxProbeStateSnapshot[probe];
        if (data.w <= 0.5 || _GlxProbePublishedSnapshot[probe] == 0) continue;
        float3 probePosition = _GlxProbeOrigin.xyz + coord * _GlxProbeSpacing + data.xyz;
        // The visibility test reads the biased point and the wrap term the unbiased one, like RTXGI.
        float3 visibilityDelta = probePosition - biased;
        float distance = length(visibilityDelta);
        // Point -> probe. The distance map is indexed outward from the probe, so the visibility
        // test samples -direction.
        float3 direction = distance > 1e-4 ? visibilityDelta / distance : normal;
        float3 wrapDelta = probePosition - position;
        float wrapLength = length(wrapDelta);
        float3 wrapDirection = wrapLength > 1e-4 ? wrapDelta / wrapLength : normal;
        float3 weight = float3(step.x == 0 ? 1.0 - fraction.x : fraction.x,
                               step.y == 0 ? 1.0 - fraction.y : fraction.y,
                               step.z == 0 ? 1.0 - fraction.z : fraction.z);
        float trilinear = weight.x * weight.y * weight.z;
        if (trilinear <= 0) continue;
        float2 moments = GlxSampleProbeMoments(probe, GlxOctEncode(-direction));
        float variance = abs(moments.x * moments.x - moments.y);
        float delta2 = moments.x - distance;
        float chebyshev = variance / (variance + delta2 * delta2 + 1e-6);
        // RTXGI: cube the visibility term and crush small weights, so a weakly lit probe
        // cannot leak through an occluder; the 0.05 floor keeps fully covered directions.
        chebyshev = max(chebyshev * chebyshev * chebyshev, 0.0);
        float wrap = saturate(dot(normal, wrapDirection) * 0.5 + 0.5);
        float w = max(wrap * max(chebyshev, 0.05), 1e-6);
        if (w < crushThreshold)
            w *= w * w * (1.0 / (crushThreshold * crushThreshold));
        w *= trilinear;
        sum += w * GlxSampleProbeIrradiance(probe, GlxOctEncode(normal));
        total += w;
    }
    if (total <= 0) return false;
    irradiance = sum / total;
    return true;
}

#endif
