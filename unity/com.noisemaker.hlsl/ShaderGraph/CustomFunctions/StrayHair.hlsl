#ifndef NM_STRAYHAIR_SG_INCLUDED
#define NM_STRAYHAIR_SG_INCLUDED

// =============================================================================
// ShaderGraph/CustomFunctions/StrayHair.hlsl
//
// Shader Graph Custom Function wrapper for filter/strayHair (the single fully
// procedural GPU pass; the CPU asyncInit + overlayTex design is gone upstream).
//
// Inputs:
//   InputTex   : source surface (upstream render texture)
//   UV         : 0..1 fragment UV (top-left origin, WGSL convention)
//   Density    : second-anchor enable threshold driver [0,1], default 0.5
//   Seed       : integer seed, default 1
//   Alpha      : hair opacity weight (globals.alpha, default 0.5)
// =============================================================================

#include "../../Shaders/Effects/filter/StrayHair.hlsl"

void NM_StrayHair_float(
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
    float2 fullRes = texSize;
    float rPx = 0.114 * max(min(fullRes.x, fullRes.y), 1.0);
    float2 p = pos + tileOffsetLocal;
    uint s = nm_seed_u32((int)Seed) * 0x9e3779b1u;

    uint h = sh_hash_u32(s ^ 0x243f6a88u);
    float2 dp = p - fullRes * (float2(0.13, 0.13) + float2((float)(h & 0xffu), (float)((h >> 8u) & 0xffu)) * (0.74 / 255.0));
    float m = max(abs(dp.x), abs(dp.y));

    if (Density > 0.55)
    {
        uint h1 = sh_hash_u32(s ^ 0x85ebca6bu);
        float2 t1 = p - fullRes * (float2(0.13, 0.13) + float2((float)(h1 & 0xffu), (float)((h1 >> 8u) & 0xffu)) * (0.74 / 255.0));
        float m1 = max(abs(t1.x), abs(t1.y));
        bool k1 = m1 < m;
        dp = k1 ? t1 : dp;
        h = k1 ? h1 : h;
        m = min(m, m1);
    }
    if (m >= rPx)
    {
        Out = base;
        return;
    }

    dp = dp * (0.114 / rPx);
    float2 q = ((h & 0x10000u) != 0u) ? dp.yx : dp;
    float sgn = ((h & 0x20000u) != 0u) ? 1.0 : -1.0;
    float u = ((h & 0x40000u) != 0u) ? ((q.x + sgn * q.y) * 0.707107) : q.x;
    float v = ((h & 0x40000u) != 0u) ? ((q.y - sgn * q.x) * 0.707107) : q.y;

    float b = (float)((h >> 19u) & 15u) * 0.55 - 4.125;
    float t = (float)((h >> 23u) & 15u) * 0.056 - 0.42;
    float halfLen = 0.068 + (float)((h >> 27u) & 7u) * 0.005;
    float invR = min(420.0, (0.72 / 0.114) * rPx);
    float nd = abs(v - ((b * u + t) * u - b * 0.0022)) * invR;
    float outA = max(1.0 - nd, 0.0) * clamp((halfLen - abs(u)) * 18.0, 0.0, 1.0) * 0.85 * max(Alpha, 0.0);
    Out = float4(lerp(base.rgb, float3(0.05, 0.05, 0.05), outA), base.a);
}

#endif // NM_STRAYHAIR_SG_INCLUDED
