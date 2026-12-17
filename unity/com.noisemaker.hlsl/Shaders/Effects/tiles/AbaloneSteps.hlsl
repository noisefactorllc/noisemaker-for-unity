#ifndef NM_EFFECT_TILES_ABALONESTEPS_INCLUDED
#define NM_EFFECT_TILES_ABALONESTEPS_INCLUDED

// =============================================================================
// AbaloneSteps.hlsl — tiles/abaloneSteps (pearlescent stepped terraces).
//
// Ported VERBATIM from shaders/effects/tiles/abaloneSteps/wgsl/
// tileAbaloneSteps.wgsl (canonical). WGSL is top-left / D3D-oriented like
// Unity HLSL: NO per-effect Y flip.
//
// Helpers (rot/hash21/noise2/fbm/bell/pulse/travelAmount/pattern) are
// per-effect in the source and stay inline here under the nm_abalone_ prefix.
// TAU is NM_ABALONE_TAU, the source's 6.28318530718 constant. Engine globals
// (time, fullResolution, tileOffset) come from NMFullscreen aliases.
//
// PARITY HAZARDS handled here:
//   H10 — u32 hash mix: (uint) casts reproduce WGSL `u32(...)` two's
//        complement for negative lattice indices; 32-bit multiply wraps.
//   H6  — frac/fract: WGSL fract -> HLSL frac.
//   Loops — the fbm loop is a fixed 4-iteration i32 loop, unrolled by the
//        compiler; no float accumulation order changes.
//   Full 32-bit float throughout (hash bit-sensitive).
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

#define NM_ABALONE_TAU 6.28318530718

float2 nm_abalone_rot(float2 p, float a)
{
    return cos(a) * p + sin(a) * float2(-p.y, p.x);
}

float nm_abalone_hash21(int2 id)
{
    uint x = (uint)id.x * 1597334677u + (uint)id.y * 3812015801u;
    x = (x ^ (x >> 16u)) * 2246822519u;
    x = (x ^ (x >> 13u)) * 3266489917u;
    return (float)((x ^ (x >> 16u)) & 16777215u) / 16777216.0;
}

float nm_abalone_noise2(float2 p)
{
    int2 a = (int2)floor(p);
    float2 f = frac(p);
    float2 u = f * f * (float2(3.0, 3.0) - 2.0 * f);
    float b = lerp(nm_abalone_hash21(a), nm_abalone_hash21(a + int2(1, 0)), u.x);
    float c = lerp(nm_abalone_hash21(a + int2(0, 1)), nm_abalone_hash21(a + int2(1, 1)), u.x);
    return lerp(b, c, u.y);
}

float nm_abalone_fbm(float2 p)
{
    float2 q = p;
    float value = 0.0;
    float scale = 0.5333333;
    for (int i = 0; i < 4; i++)
    {
        value += scale * nm_abalone_noise2(q);
        q = float2(q.x * 1.72 - q.y * 1.13, q.x * 1.13 + q.y * 1.72) + float2(8.4, 4.6);
        scale *= 0.5;
    }
    return value;
}

float nm_abalone_bell(float x)
{
    return 1.0 / (1.0 + x * x);
}

float nm_abalone_pulse(float a)
{
    return 0.5 + 0.5 * cos(a);
}

// A zero motion setting holds the default animation at the selected phase.
float nm_abalone_travelAmount()
{
    if (motion == 0.0) { return 0.72; }
    return motion;
}

float3 nm_abalone_pattern(float2 p, float t)
{
    float2 q = nm_abalone_rot(p, -0.38) * 2.7 + nm_abalone_travelAmount() * float2(0.33 * sin(t), 0.48 * cos(t));
    float fold = q.y + 0.31 * nm_abalone_fbm(q * 1.6) + 0.46 * sin(q.x + 0.32 * q.y + nm_abalone_travelAmount() * sin(t + 0.35 * q.y)) + 0.091 * sin(5.4 * q.x + 1.8 * q.y);
    float level = fold * (3.8 - 2.6 * shape);
    float k = floor(level);
    float v = frac(level);
    float chip = nm_abalone_noise2(float2(q.x * 2.0, k));
    float flake = nm_abalone_pulse(q.x * 6.3 + fold * 2.1 + chip * 5.7);
    float flash = nm_abalone_travelAmount() * (1.83 * sin(t * 2.0 + q.x * 0.6) + 0.86 * cos(t + q.y * 0.74)) + 0.45 * q.y;
    float tint = 4.9 * chip + 0.42 * v + 0.44 * q.x + flash + 0.26 * nm_abalone_noise2(q * 15.0);
    float3 col = float3(0.60, 0.64, 0.67) + float3(0.29, 0.22, 0.19) * cos(float3(0.2, 2.8, 4.04) + float3(tint, tint, tint));
    float jade = smoothstep(0.21, 0.62, nm_abalone_noise2(q * 0.75));
    col *= lerp(float3(0.16, 0.28, 0.43), float3(1.0, 0.99, 1.0), jade);
    col *= 0.74 + 0.21 * v + 0.12 * flake + 0.071 * nm_abalone_pulse(25.0 * level + 1.1 * flake) - relief * 0.78 * nm_abalone_bell(v * 9.0);
    col += relief * float3(0.99, 0.94, 0.75) * (0.52 * nm_abalone_bell(20.0 * (1.0 - v)) + 0.34 * nm_abalone_bell((sin(tint + v) - 0.81) * 6.0));
    col += float3(0.72, 0.95, 0.91) * relief * flake * nm_abalone_bell((v - 0.82) * 38.0) * 0.28;
    return col;
}

#endif
