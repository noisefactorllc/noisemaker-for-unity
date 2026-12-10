#ifndef NM_SCRATCHES_SG_INCLUDED
#define NM_SCRATCHES_SG_INCLUDED

// =============================================================================
// ShaderGraph/CustomFunctions/Scratches.hlsl
//
// Shader Graph Custom Function wrapper for filter/scratches (the single fully
// procedural GPU pass; the CPU asyncInit + overlayTex design is gone upstream).
//
// Inputs:
//   InputTex   : main input surface
//   UV         : 0..1 fragment UV (top-left origin, WGSL convention)
//   Density    : scratch spawn density [0,1], default 0.5
//   Seed       : integer seed, default 1
//   Alpha      : scratch intensity [0,1], default 0.75
// =============================================================================

#include "../../Shaders/Effects/filter/Scratches.hlsl"

void NM_Scratches_float(
    UnityTexture2D    InputTex,
    float2            UV,
    float             Density,
    float             Seed,
    float             Alpha,
    out float4        Out)
{
    uint tw, th;
    InputTex.tex.GetDimensions(tw, th);
    int2 texDims = int2((int)tw, (int)th);
    int2 maxCoord = texDims - int2(1, 1);
    float2 texSize = float2(texDims);
    float2 pos = UV * texSize;
    float2 tileOffsetLocal = float2(0.0, 0.0);

    float4 base = InputTex.tex.Load(int3(clamp((int2)pos, int2(0, 0), maxCoord), 0));
    float2 p = (pos + tileOffsetLocal) * (SCR_GRID_FREQ / max(min(texSize.x, texSize.y), 1.0));
    float2 gp = float2(0.8 * p.x - 0.6 * p.y, 0.6 * p.x + 0.8 * p.y);
    int2 cell = (int2)floor(gp);
    uint cellKey = ((uint)cell.x & 0xffffu) | (((uint)cell.y) << 16u);
    uint h0 = scr_hash_u32(cellKey ^ (nm_seed_u32((int)Seed) * 0x6c8e9cf5u));
    if ((h0 & 0xffu) > (uint)(90.0 + clamp(Density, 0.0, 1.0) * 145.0))
    {
        Out = base;
        return;
    }

    float2 dp = frac(gp) - float2(
        0.45 + (float)((h0 >> 19u) & 63u) * (0.10 / 63.0),
        0.45 + (float)(h0 >> 25u) * (0.10 / 127.0)
    );
    float2 q = ((h0 & 0x100u) != 0u) ? dp.yx : dp;
    float sgn = ((h0 & 0x200u) != 0u) ? 1.0 : -1.0;
    float u = ((h0 & 0x400u) != 0u) ? ((q.x + sgn * q.y) * 0.707107) : q.x;
    float v = ((h0 & 0x400u) != 0u) ? ((q.y - sgn * q.x) * 0.707107) : q.y;

    float halfLen = 0.24 + (float)((h0 >> 13u) & 7u) * 0.028;
    float bend = (float)((h0 >> 16u) & 7u) * 0.06 - 0.21;
    float tilt = (float)((h0 >> 11u) & 7u) * 0.11 - 0.385;
    float nd = abs(v - ((bend * u + tilt) * u - bend * 0.02)) * 36.0;
    float sc = clamp((1.0 - nd) * 1.15, 0.0, 1.0) * clamp((halfLen - abs(u)) * 12.0, 0.0, 1.0) * max(Alpha, 0.0);
    Out = float4(max(base.rgb, float3(sc, sc, sc)), base.a);
}

#endif // NM_SCRATCHES_SG_INCLUDED
