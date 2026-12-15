#ifndef GLX_PROBE_QUERY_INCLUDED
#define GLX_PROBE_QUERY_INCLUDED

// Read-only lookup of the published GI probe generation, shared by the ray-tracing hit shading
// (feedback / hit low-frequency term) and the material-side diffuse consumer. Never writes probes
// or triggers an update. Inactive/unpublished neighbours drop out and the weights are renormalised.
// Irradiance tiles store pow(E_est, 1/5); this lookup decodes them to sqrt(E_est), averages in
// that space, then squares and multiplies 2*PI, so the output is irradiance E (use E/pi for
// radiance). Layout matches RayTracingProbeUpdate.cs and GlxProbeUpdate.compute: a Texture2DArray
// per atlas, one slice per Y plane, probes packed X-major inside a slice.
//
// Requires SM 4.5: the per-probe offset/state and the published mask are structured buffers.
// Material shaders must only include this from a ≥4.5 variant (see Lit/ComplexLit probe pragma).

#define GLX_PROBE_IRR_TILE 8
#define GLX_PROBE_IRR_INTERIOR 6
#define GLX_PROBE_DIST_TILE 16
#define GLX_PROBE_DIST_INTERIOR 14
#define GLX_PROBE_IRR_ENCODING_GAMMA 5.0
#define GLX_PROBE_IRR_DECODE_EXPONENT (GLX_PROBE_IRR_ENCODING_GAMMA * 0.5)
#define GLX_TWO_PI 6.283185307179586

TEXTURE2D_ARRAY(_GlxProbeIrrSnapshot);
TEXTURE2D_ARRAY(_GlxProbeDistSnapshot);
SAMPLER(sampler_GlxProbeIrrSnapshot);
StructuredBuffer<float4> _GlxProbeStateSnapshot;        // offset.xyz (world units), state.w
StructuredBuffer<uint> _GlxProbePublishedSnapshot;
float4 _GlxProbeIrrSize;   // xy size of one slice, zw inverse
float4 _GlxProbeDistSize;
uint _GlxProbeCountX, _GlxProbeCountY, _GlxProbeCountZ;
float4 _GlxProbeOrigin;     // unrotated corner of probe (0,0,0)
float4 _GlxProbeSpacing;    // xyz per-axis spacing
float4 _GlxProbeRotation;   // quaternion, volume space -> world, about the volume centre
uint _GlxProbeSnapshotValid;
int _GlxProbeScrollX, _GlxProbeScrollY, _GlxProbeScrollZ;
// Query biases in world units (RTXGI's defaults are 0.1 each). They only move the lookup point,
// so they stay globals instead of producer config fields (a config change would rebuild the atlas).
float _GlxProbeNormalBias;
float _GlxProbeViewBias;

float3 GlxRotate(float3 v, float4 q)
{
    float3 b = q.xyz;
    return v + 2.0 * cross(b, cross(b, v) + q.w * v);
}

float3 GlxRotateInverse(float3 v, float4 q)
{
    return GlxRotate(v, float4(-q.xyz, q.w));
}

float3 GlxProbeExtents()
{
    return (float3(_GlxProbeCountX, _GlxProbeCountY, _GlxProbeCountZ) - 1.0) * _GlxProbeSpacing.xyz * 0.5;
}

float3 GlxProbeCenter()
{
    return _GlxProbeOrigin.xyz + GlxProbeExtents();
}

// World -> volume space, expressed in world units with the origin at the unrotated grid corner.
float3 GlxProbeToVolume(float3 positionWS)
{
    return GlxRotateInverse(positionWS - GlxProbeCenter(), _GlxProbeRotation) + GlxProbeExtents();
}

float3 GlxProbeWorldPosition(int3 coord)
{
    return GlxProbeCenter() + GlxRotate(coord * _GlxProbeSpacing.xyz - GlxProbeExtents(), _GlxProbeRotation);
}

// Y-up linear index: slices are Y planes, probes inside a slice are X-major.
int GlxProbeIndex(int3 coord)
{
    return coord.x + (int)_GlxProbeCountX * (coord.z + (int)_GlxProbeCountZ * coord.y);
}

int3 GlxProbePhysicalCoord(int3 logical)
{
    int3 counts = int3((int)_GlxProbeCountX, (int)_GlxProbeCountY, (int)_GlxProbeCountZ);
    int3 coord = (logical + int3(_GlxProbeScrollX, _GlxProbeScrollY, _GlxProbeScrollZ)) % counts;
    if (coord.x < 0) coord.x += counts.x;
    if (coord.y < 0) coord.y += counts.y;
    if (coord.z < 0) coord.z += counts.z;
    return coord;
}

// Texel coordinate inside the probe tile (border included) plus the slice that owns the probe.
float3 GlxProbeAtlasTexel(int probe, int tile, int interior, float2 oct)
{
    int perPlane = (int)(_GlxProbeCountX * _GlxProbeCountZ);
    int slice = probe / perPlane;
    int inPlane = probe - slice * perPlane;
    float2 corner = float2(inPlane % (int)_GlxProbeCountX, inPlane / (int)_GlxProbeCountX) * tile;
    return float3(corner + 1.0 + saturate(oct * 0.5 + 0.5) * interior, slice);
}

float2 GlxOctEncode(float3 direction)
{
    direction /= abs(direction.x) + abs(direction.y) + abs(direction.z) + 1e-8;
    if (direction.z >= 0)
        return direction.xy;
    return float2(direction.x >= 0 ? 1.0 : -1.0, direction.y >= 0 ? 1.0 : -1.0) *
           float2(1.0 - abs(direction.y), 1.0 - abs(direction.x));
}

// Raw stored irradiance: pow(E_est, 1/5). GlxProbeQuery decodes it to sqrt(E_est).
float3 GlxSampleProbeIrradiance(int probe, float2 oct)
{
    float3 texel = GlxProbeAtlasTexel(probe, GLX_PROBE_IRR_TILE, GLX_PROBE_IRR_INTERIOR, oct);
    return SAMPLE_TEXTURE2D_ARRAY_LOD(_GlxProbeIrrSnapshot, sampler_GlxProbeIrrSnapshot,
        texel.xy * _GlxProbeIrrSize.zw, texel.z, 0).rgb;
}

float2 GlxSampleProbeMoments(int probe, float2 oct)
{
    float3 texel = GlxProbeAtlasTexel(probe, GLX_PROBE_DIST_TILE, GLX_PROBE_DIST_INTERIOR, oct);
    return SAMPLE_TEXTURE2D_ARRAY_LOD(_GlxProbeDistSnapshot, sampler_GlxProbeIrrSnapshot,
        texel.xy * _GlxProbeDistSize.zw, texel.z, 0).rg;
}

// RTXGI's volume blend: 1 inside the grid spanned by the outermost probes, fading to 0 one spacing
// past it. Without it the query keeps extrapolating from the last in-range corners and the receiver
// pops when it crosses the grid boundary.
float GlxProbeVolumeWeight(float3 position)
{
    float3 local = abs(GlxRotateInverse(position - GlxProbeCenter(), _GlxProbeRotation));
    float3 delta = local - GlxProbeExtents();
    if (all(delta < 0.0)) return 1.0;
    float3 fade = 1.0 - saturate(delta / _GlxProbeSpacing.xyz);
    return fade.x * fade.y * fade.z;
}

// Trilinear x RTXGI backface x Chebyshev. Stored tiles are decoded and averaged in sqrt space,
// then squared and scaled by 2*PI, so the output irradiance follows the G1 convention
// (Pgi = E/pi). viewDirection points from the shading point toward the eye (or the ray origin),
// so the view bias pushes the lookup out of the surface like the normal bias does. volumeWeight is
// 1 inside the grid and 0 a full spacing outside it, so the caller fades its own blend instead of
// popping at the boundary.
bool GlxProbeQuery(float3 position, float3 normal, float3 viewDirection, out float3 irradiance, out float volumeWeight)
{
    irradiance = 0;
    volumeWeight = 0;
    if (_GlxProbeSnapshotValid == 0) return false;

    // RTXGI bias (world units): push the lookup off the surface, along the normal and toward the
    // eye, so the trilinear cell does not flicker while the receiver slides across a cell boundary.
    // Both terms move the point into free space; pushing it into the surface would sample probes
    // behind it.
    float3 biased = position + normal * _GlxProbeNormalBias + viewDirection * _GlxProbeViewBias;
    volumeWeight = GlxProbeVolumeWeight(biased);
    if (volumeWeight <= 0) return false;

    float3 grid = GlxProbeToVolume(biased) / _GlxProbeSpacing.xyz;
    int3 cell = (int3)floor(grid);
    float3 fraction = grid - cell;
    float3 sum = 0;
    float total = 0;
    const float crushThreshold = 0.2;
    // RTXGI clamps a corner that leaves the grid onto the boundary probe instead of dropping it.
    // The duplicate then carries its trilinear weight twice, so an axis that runs past the grid
    // still totals 1 instead of renormalising over the corners that stayed in range.
    int3 maxCoord = int3(_GlxProbeCountX, _GlxProbeCountY, _GlxProbeCountZ) - 1;
    [unroll] for (uint corner = 0; corner < 8; ++corner)
    {
        int3 step = int3(corner & 1u, (corner >> 1u) & 1u, (corner >> 2u) & 1u);
        int3 coord = clamp(cell + step, int3(0, 0, 0), maxCoord);
        int probe = GlxProbeIndex(GlxProbePhysicalCoord(coord));
        float4 data = _GlxProbeStateSnapshot[probe];
        if (data.w <= 0.5 || _GlxProbePublishedSnapshot[probe] == 0) continue;
        float3 probePosition = GlxProbeWorldPosition(coord) + data.xyz;
        // The visibility test reads the biased point and the wrap term the unbiased one, like RTXGI.
        float3 visibilityDelta = probePosition - biased;
        float distance = length(visibilityDelta);
        // Point -> probe. The distance map is indexed outward from the probe, so the visibility
        // test samples -direction.
        float3 direction = distance > 1e-4 ? visibilityDelta / distance : normal;
        float3 wrapDelta = probePosition - position;
        float wrapLength = length(wrapDelta);
        float3 wrapDirection = wrapLength > 1e-4 ? wrapDelta / wrapLength : normal;
        // RTXGI floors each axis at 0.001 so a corner landing exactly on a cell plane still
        // contributes; dropping it would renormalise over the corners that stayed off the plane.
        float3 weight = float3(max(0.001, step.x == 0 ? 1.0 - fraction.x : fraction.x),
                               max(0.001, step.y == 0 ? 1.0 - fraction.y : fraction.y),
                               max(0.001, step.z == 0 ? 1.0 - fraction.z : fraction.z));
        float trilinear = weight.x * weight.y * weight.z;
        float2 moments = GlxSampleProbeMoments(probe, GlxOctEncode(-direction));
        // RTXGI visibility: the Chebyshev bound only applies behind the directional mean depth.
        // A receiver in front of the mean is unoccluded; evaluating the bound there would darken
        // every receiver closer than the probes around it.
        float chebyshev = 1.0;
        if (distance > moments.x)
        {
            float variance = abs(moments.x * moments.x - moments.y);
            float delta = moments.x - distance;
            chebyshev = variance / (variance + delta * delta);
            chebyshev = max(chebyshev * chebyshev * chebyshev, 0.0);
        }
        // RTXGI backface weight: remap to [0,1], square it, and keep the 0.2 floor so a probe
        // behind the receiver still contributes instead of being culled to zero. The 0.05
        // visibility floor keeps fully covered directions from being renormalised away.
        float wrap = saturate(dot(normal, wrapDirection) * 0.5 + 0.5);
        float backface = wrap * wrap + 0.2;
        float w = max(backface * max(chebyshev, 0.05), 1e-6);
        // Crush small weights so a weakly lit probe cannot leak through an occluder.
        if (w < crushThreshold)
            w *= w * w * (1.0 / (crushThreshold * crushThreshold));
        w *= trilinear;
        // RTXGI stores pow(E_est, 1/5). Decode to sqrt(E_est) and accumulate in that space; the
        // square and 2*PI after the weighted average reconstruct irradiance E.
        float3 encoded = GlxSampleProbeIrradiance(probe, GlxOctEncode(normal));
        sum += w * pow(max(encoded, 0.0), GLX_PROBE_IRR_DECODE_EXPONENT);
        total += w;
    }
    if (total <= 0) return false;
    float3 average = sum / total;
    irradiance = average * average * GLX_TWO_PI;
    return true;
}

#endif
