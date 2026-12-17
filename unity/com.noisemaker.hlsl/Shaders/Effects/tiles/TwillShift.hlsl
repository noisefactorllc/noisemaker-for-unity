#ifndef NM_EFFECT_TILES_TWILLSHIFT_INCLUDED
#define NM_EFFECT_TILES_TWILLSHIFT_INCLUDED

// =============================================================================
// TwillShift.hlsl — tiles/twillShift (woven twill courses with a moving fold).
//
// Ported VERBATIM from shaders/effects/tiles/twillShift/wgsl/twillShift.wgsl
// (canonical). WGSL is top-left / D3D-oriented like Unity HLSL: NO per-effect
// Y flip.
//
// Helpers (px/rot/hash21/bell/aa/travelAmount/pattern) are per-effect in the
// source and stay inline here under the nm_twill_ prefix. TAU is
// NM_TWILL_TAU, the source's 6.28318530718 constant. Engine globals
// (time, fullResolution, tileOffset) come from NMFullscreen aliases.
//
// PARITY HAZARDS handled here:
//   H10 — u32 hash mix: (uint) casts reproduce WGSL `u32(...)` two's
//        complement for negative lattice indices; 32-bit multiply wraps.
//   H6  — frac/fract: WGSL fract -> HLSL frac; WGSL mix with a swizzled
//        second argument becomes lerp(frac(x), frac(x.yx), over).
// =============================================================================

#include "../../Include/NMFullscreen.hlsl"

// ---- per-effect named uniforms (definition globals[*].uniform) --------------
float zoom;
float angle;
float phase;
float shape;
float relief;
float motion;
float hue;

#define NM_TWILL_TAU 6.28318530718

float nm_twill_px()
{
    return 2.0 / (fullResolution.y * zoom);
}

float2 nm_twill_rot(float2 p, float a)
{
    return cos(a) * p + sin(a) * float2(-p.y, p.x);
}

float nm_twill_hash21(int2 id)
{
    uint x = (uint)id.x * 1597334677u + (uint)id.y * 3812015801u;
    x = (x ^ (x >> 16u)) * 2246822519u;
    x = (x ^ (x >> 13u)) * 3266489917u;
    return (float)((x ^ (x >> 16u)) & 16777215u) / 16777216.0;
}

float nm_twill_bell(float x)
{
    return 1.0 / (1.0 + x * x);
}

float nm_twill_aa(float dist, float width)
{
    float w = max(0.000001, width);
    return 1.0 - smoothstep(-w, w, dist);
}

// A zero motion setting holds the default animation at the selected phase.
float nm_twill_travelAmount()
{
    if (motion == 0.0) { return 0.72; }
    return motion;
}

float3 nm_twill_pattern(float2 p, float t)
{
    float2 v = nm_twill_rot(p, -0.26) * 12.0;
    float fold = sin(v.x * 0.23 + v.y * 0.15 + t);
    float2 x = v + nm_twill_travelAmount() * float2(2.4 * fold + 1.41 * cos(t), 1.37 * sin(t) + 0.91 * sin(2.0 * t + v.y * 0.29));
    float2 i = floor(x);
    float course = frac((i.x - i.y) * 0.25);
    float over = step(0.5, course);
    float2 q = lerp(frac(x), frac(x.yx), over) - float2(0.5, 0.5);
    float index = lerp(i.x, i.y, over);
    float key = step(0.5, frac(index * 0.125));
    float n = nm_twill_hash21((int2)floor(i));
    float3 yarn = lerp(float3(0.084, 0.164, 0.21), float3(0.847, 0.65, 0.471), key);
    float u = q.x / (0.33 + 0.181 * shape);
    float core = sqrt(max(0.0, 1.0 - u * u));
    float sheen = nm_twill_bell(5.7 * (u + 0.47 * cos(t + 0.49 * index)));
    float ply = cos(q.x * 27.0 + q.y * NM_TWILL_TAU * 2.0);
    yarn *= 0.67 + 0.33 * core + relief * (0.13 * ply + 0.21 * n + 0.29 * fold);
    yarn *= 0.85 + 0.15 * smoothstep(0.01, 0.38, abs(course - 0.5) + 0.185 * (q.y + 0.5));
    yarn += float3(0.26, 0.19, 0.136) * relief * sheen;
    return lerp(float3(0.032, 0.01, 0.027), yarn, nm_twill_aa(abs(u) - 1.0, nm_twill_px() * 25.0));
}

#endif
