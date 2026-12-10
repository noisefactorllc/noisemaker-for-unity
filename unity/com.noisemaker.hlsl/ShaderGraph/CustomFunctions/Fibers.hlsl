#ifndef NM_FIBERS_SG_INCLUDED
#define NM_FIBERS_SG_INCLUDED

// =============================================================================
// ShaderGraph/CustomFunctions/Fibers.hlsl
//
// Shader Graph Custom Function wrapper for filter/fibers (the single fully
// procedural GPU pass; the CPU asyncInit + overlayTex design is gone upstream).
//
// Inputs:
//   InputTex   — base input surface (UnityTexture2D)
//   UV         — 0..1 fragment UV (top-left origin, WGSL convention)
//   Density    — fiber spawn density [0..1], default 0.5
//   Seed       — integer seed, default 1
//   Alpha      — composite weight [0..1], default 0.5
//
// The pass uses textureLoad (integer coord, no sampler). The wrapper recovers
// the pixel coord from UV * textureDimensions and drives the effect globals.
// =============================================================================

#include "../../Shaders/Effects/filter/Fibers.hlsl"

void NM_Fibers_float(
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
    float pScale = 1.0 / max(min(texSize.x, texSize.y), 1.0);
    float2 p = (pos + tileOffsetLocal) * pScale;
    uint spawnThresh = (uint)(64.0 + clamp(Density, 0.0, 1.0) * 166.0);
    uint s = nm_seed_u32((int)Seed) * 0x6c8e9cf5u;

    float4 f0 = fib_evalFiber(p * 34.0, s ^ 0x243f6a88u, spawnThresh);
    float2 pRot = float2(0.8 * p.x - 0.6 * p.y, 0.6 * p.x + 0.8 * p.y);
    float4 f1 = fib_evalFiber(pRot * 37.0, s ^ 0x85ebca6bu, spawnThresh);

    float accAlpha = f1.a + f0.a * (1.0 - f1.a);
    if (accAlpha <= 0.0)
    {
        Out = base;
        return;
    }
    float alphaU = max(Alpha, 0.0);
    float3 accRgb = f1.rgb + f0.rgb * (1.0 - f1.a);
    Out = float4(base.rgb * (1.0 - accAlpha * alphaU) + accRgb * alphaU, base.a);
}

#endif // NM_FIBERS_SG_INCLUDED
