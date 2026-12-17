#ifndef NM_EFFECT_TILES_CAIROFAN_INCLUDED
#define NM_EFFECT_TILES_CAIROFAN_INCLUDED

#include "../../Include/NMFullscreen.hlsl"

float zoom;
float angle;
float phase;
float shape;
float relief;
float motion;
float hue;

#define NM_CAIRO_TAU 6.28318530718

float nm_cairo_px()
{
    return 2.0 / (fullResolution.y * zoom);
}

float2 nm_cairo_rot(float2 p, float a)
{
    return cos(a) * p + sin(a) * float2(-p.y, p.x);
}

float nm_cairo_cell(float x)
{
    return frac(x + 0.5) - 0.5;
}

float nm_cairo_bell(float x)
{
    return 1.0 / (1.0 + x * x);
}

float nm_cairo_pulse(float a)
{
    return 0.5 + 0.5 * cos(a);
}

float nm_cairo_aa(float dist, float width)
{
    float w = max(0.000001, width);
    return 1.0 - smoothstep(-w, w, dist);
}

// A zero motion setting holds the default animation at the selected phase.
float nm_cairo_travelAmount()
{
    if (motion == 0.0) { return 0.72; }
    return motion;
}

float3 nm_cairo_pattern(float2 p, float t)
{
    float2 grid = nm_cairo_rot(p, 0.31) * 1.86 + float2(0.22 * cos(t), 0.18 * sin(t)) * nm_cairo_travelAmount();
    float h = 0.577350269;
    float spine = 0.5 * (1.0 - h);
    float2 id = floor(grid + float2(0.5, 0.5));
    float2 q = grid - id;
    float flip = frac(dot(id, float2(0.5, 0.5)));
    if (flip > 0.0) { q = q.yx; }
    if (abs(q.x) > spine + h * abs(q.y)) {
        q = float2(q.y, q.x - sign(q.x));
        flip = 0.5 - flip;
    }
    float mirror = step(0.0, q.y);
    q = float2(q.x, abs(q.y));
    float edge = min(q.y, min((spine - abs(q.x)) * 0.866025404 + 0.5 * q.y, 0.866025404 * (1.0 - spine - q.y) - 0.5 * abs(q.x)));
    float a = atan2(q.x, q.y + 0.27);
    float wave = nm_cairo_pulse(2.0 * t + 0.97 * grid.x + 1.27 * grid.y);
    float r = length(q + float2(0.0, 0.27));
    float crease = nm_cairo_cell(a * (4.0 + 6.0 * shape) + 1.52 * nm_cairo_travelAmount() * wave);
    float3 dye = lerp(float3(0.16, 0.55, 0.61), float3(0.82, 0.13, 0.043), 2.0 * flip);
    dye = lerp(dye, float3(0.99, 0.59, 0.16), mirror * 0.39);
    dye *= 0.56 + 0.47 * q.y + relief * (0.74 * crease + 0.23 * wave);
    dye += float3(1.0, 0.78, 0.5) * (0.69 * nm_cairo_bell(94.0 * (edge - 0.036)) + 0.28 * nm_cairo_bell(19.0 * (crease + 0.38)) + 0.47 * nm_cairo_bell(65.0 * (r - 0.76)));
    dye *= 1.0 - relief * 0.69 * nm_cairo_bell(29.0 * (q.y - 0.086));
    return lerp(float3(0.037, 0.046, 0.079), dye, nm_cairo_aa(0.013 - edge, nm_cairo_px() * 1.94));
}

#endif
