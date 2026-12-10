#ifndef NM_STRAYHAIR_INCLUDED
#define NM_STRAYHAIR_INCLUDED

// =============================================================================
// StrayHair.hlsl — filter/strayHair, ported VERBATIM from the pinned WGSL:
//   shaders/effects/filter/strayHair/wgsl/strayHair.wgsl
//
// Procedural stray-hair overlay: up to two hashed strand anchors per frame,
// each drawing one thin curved dark hair. Single fully GPU render pass.
//
// PORTING-GUIDE notes:
//  * The WGSL defines its own nm_hash_u32 locally (a murmur-style finalize that
//    DIFFERS from the shared hash library's nm_hash_u32). It is ported inline
//    as sh_hash_u32 to avoid clashing with NMCore's different function.
//    nm_seed_u32 is bit-identical to NMCore's and is reused from there.
//  * Full 32-bit float (H4). No half/min16float.
//  * select(b, a, cond) (WGSL) -> cond ? a : b (HLSL); mix -> lerp.
//  * textureLoad -> Texture2D.Load on integer texel coords (bit-exact).
// =============================================================================

#include "../../Include/NMFullscreen.hlsl"

Texture2D inputTex;

// ---- Per-effect named uniforms (mirror definition.js globals[*].uniform) -----
float density;   // globals.density.uniform, [0,1]
int   seed;      // globals.seed.uniform, int
float alpha;     // globals.alpha.uniform, [0,1]

// The WGSL's local 32-bit hash (murmur-style finalize). NOT the shared
// library's nm_hash_u32 (different constant schedule) — kept effect-local.
uint sh_hash_u32(uint x)
{
    uint h = (x ^ (x >> 15u)) * 0x85ebca6bu;
    return h ^ (h >> 13u);
}

// ---- Pass: "strayHair" (progName "strayHair") ---------------------------------
float4 NMFrag_strayHair(NMVaryings i) : SV_Target
{
    float2 pos = NM_FragCoord(i);
    uint tw, th;
    inputTex.GetDimensions(tw, th);
    int2 maxCoord = int2((int)tw, (int)th) - int2(1, 1);
    float4 base = inputTex.Load(int3(clamp((int2)pos, int2(0, 0), maxCoord), 0));
    float2 fullRes = fullResolution;
    float rPx = 0.114 * max(min(fullRes.x, fullRes.y), 1.0);
    float2 p = pos + tileOffset;
    uint s = nm_seed_u32(seed) * 0x9e3779b1u;

    uint h = sh_hash_u32(s ^ 0x243f6a88u);
    float2 dp = p - fullRes * (float2(0.13, 0.13) + float2((float)(h & 0xffu), (float)((h >> 8u) & 0xffu)) * (0.74 / 255.0));
    float m = max(abs(dp.x), abs(dp.y));

    if (density > 0.55)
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
        return base;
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
    float outA = max(1.0 - nd, 0.0) * clamp((halfLen - abs(u)) * 18.0, 0.0, 1.0) * 0.85 * max(alpha, 0.0);
    return float4(lerp(base.rgb, float3(0.05, 0.05, 0.05), outA), base.a);
}

#endif // NM_STRAYHAIR_INCLUDED
