#ifndef NM_DIRECTIONAL_BLUR_INCLUDED
#define NM_DIRECTIONAL_BLUR_INCLUDED

// filter/directionalBlur — canonical WGSL port (single pass, 32 fixed taps).
#include "../../Include/NMFullscreen.hlsl"

float angle;
float blurDistance;

static const int NM_DIRECTIONAL_BLUR_TAPS = 32;

// Integer lattice hash: the cell index and salt enter the PCG fold, so
// backends agree bit-for-bit and negative cells stay unique.
float nm_directional_blur_cell_hash2(int2 cell, uint salt)
{
    // GLSL: nm_hash_to_unorm(nm_cell_hash2(cell, salt)) - two's-complement cast.
    return nm_hash_to_unorm(nm_cell_hash2(cell, salt));
}

float4 nm_directional_blur(Texture2D tex, SamplerState ss, float2 pos)
{
    // Recover WGSL @builtin(position)'s exact half-integer center before the
    // high-sensitivity hash and point-sampled fractional tap comb.
    pos = floor(pos) + 0.5;
    uint tw, th;
    tex.GetDimensions(tw, th);
    float2 texSize = float2(tw, th);
    float a = radians(angle);
    float2 dir = float2(cos(a), sin(a));

    float tapStep = blurDistance / (float)(NM_DIRECTIONAL_BLUR_TAPS - 1);
    float jitter = (nm_directional_blur_cell_hash2((int2)(pos + tileOffset), 0u) - 0.5) * tapStep;

    float4 sum = float4(0.0, 0.0, 0.0, 0.0);
    for (int tap = 0; tap < NM_DIRECTIONAL_BLUR_TAPS; tap++)
    {
        float t = ((float)tap / (float)(NM_DIRECTIONAL_BLUR_TAPS - 1) - 0.5) * blurDistance + jitter;
        float2 offset = dir * t;
        sum = sum + tex.Sample(ss, (pos + offset) / texSize);
    }
    return sum / (float)NM_DIRECTIONAL_BLUR_TAPS;
}

#endif
