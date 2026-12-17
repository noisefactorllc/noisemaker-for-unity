#ifndef NM_EFFECT_TILES_BULLSEYEBRICK_INCLUDED
#define NM_EFFECT_TILES_BULLSEYEBRICK_INCLUDED

// =============================================================================
// BullseyeBrick.hlsl — tiles/bullseyeBrick (circular lenses in a brick lattice).
//
// Ported VERBATIM from shaders/effects/tiles/bullseyeBrick/wgsl/
// tileBullseyeBrick.wgsl (canonical). WGSL is top-left / D3D-oriented like
// Unity HLSL: NO per-effect Y flip.
//
// Helpers (rot/bell/pulse/travelAmount/pattern) are per-effect in the source
// and stay inline here under the nm_bullseye_ prefix. TAU is
// NM_BULLSEYE_TAU, the source's 6.28318530718 constant. Engine globals
// (time, fullResolution, tileOffset) come from NMFullscreen aliases.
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

#define NM_BULLSEYE_TAU 6.28318530718

float2 nm_bullseye_rot(float2 p, float a)
{
    return cos(a) * p + sin(a) * float2(-p.y, p.x);
}

float nm_bullseye_bell(float x)
{
    return 1.0 / (1.0 + x * x);
}

float nm_bullseye_pulse(float a)
{
    return 0.5 + 0.5 * cos(a);
}

// A zero motion setting holds the default animation at the selected phase.
float nm_bullseye_travelAmount()
{
    if (motion == 0.0) { return 0.72; }
    return motion;
}

float3 nm_bullseye_pattern(float2 p, float t)
{
    float2 q = p * float2(2.08, 3.13) + nm_bullseye_travelAmount() * float2(0.23 * sin(t), 0.17 * cos(t));
    q += float2(0.5 * floor(q.y), 0.0);
    float2 u = frac(q) - float2(0.5, 0.5);
    float d = 0.5 - max(abs(u.x), abs(u.y));
    float r = length(u * float2(1.44, 1.0));
    float ring = nm_bullseye_pulse(59.0 * r + 0.25 * sin(u.y * 23.0));
    float2 lens = u * (0.39 * shape / (0.043 + r * r) + 0.109 * ring - 0.74 * nm_bullseye_bell(d * 21.0));
    float2 ray = p * 2.71 + lens + nm_bullseye_travelAmount() * float2(1.61 * sin(t), 0.77 * cos(t));
    float ribbon = nm_bullseye_pulse(2.44 * ray.x - 2.83 * ray.y);
    float crossing = nm_bullseye_pulse(1.98 * ray.x + 2.12 * ray.y);
    float3 col = lerp(float3(0.024, 0.13, 0.18), float3(0.081, 0.61, 0.69), crossing);
    col = lerp(col, float3(0.92, 0.48, 0.19), smoothstep(0.58, 0.91, ribbon));
    col *= 0.77 + 0.18 * ring - 0.15 * nm_bullseye_bell(d * 11.0);
    col += float3(0.89, 0.96, 0.92) * relief * (pow(crossing, 9.0) * 0.36 + 0.62 * nm_bullseye_bell((r - 0.112) * 73.0) + nm_bullseye_bell((d - 0.062) * 86.0) * (u.y - u.x + 0.43));
    col += float3(0.86, 0.97, 1.0) * relief * 0.61 * nm_bullseye_bell(length(u - float2(-0.037, 0.056)) * 47.0);
    return lerp(float3(0.052, 0.089, 0.107), col, smoothstep(0.021, 0.043, d));
}

#endif
