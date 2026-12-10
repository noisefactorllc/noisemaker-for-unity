#ifndef NM_SCRATCHES_INCLUDED
#define NM_SCRATCHES_INCLUDED

// =============================================================================
// Scratches.hlsl — filter/scratches, ported VERBATIM from the pinned WGSL:
//   shaders/effects/filter/scratches/wgsl/scratches.wgsl
//
// Procedural film-scratch overlay: hashed cell spawning draws thin dark
// scratches along a rotated diagonal grid. Single fully GPU render pass (the
// previous CPU asyncInit + blend design is gone upstream).
//
// PORTING-GUIDE notes:
//  * The WGSL defines its own nm_hash_u32 locally (a murmur-style finalize that
//    DIFFERS from the shared hash library's nm_hash_u32). It is ported inline
//    as scr_hash_u32 to avoid clashing with NMCore's different function.
//    nm_seed_u32 and nm_lattice_ivec2 are bit-identical to NMCore's and are
//    reused from there (the sanctioned sharing).
//  * Full 32-bit float (H4). No half/min16float.
//  * select(b, a, cond) (WGSL) -> cond ? a : b (HLSL).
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
uint scr_hash_u32(uint x)
{
    uint h = (x ^ (x >> 15u)) * 0x85ebca6bu;
    return h ^ (h >> 13u);
}

static const float SCR_GRID_FREQ = 17.0;

// ---- Pass: "scratches" (progName "scratches") ---------------------------------
float4 NMFrag_scratches(NMVaryings i) : SV_Target
{
    float2 pos = NM_FragCoord(i);
    uint tw, th;
    inputTex.GetDimensions(tw, th);
    int2 maxCoord = int2((int)tw, (int)th) - int2(1, 1);
    float4 base = inputTex.Load(int3(clamp((int2)pos, int2(0, 0), maxCoord), 0));
    float2 p = (pos + tileOffset) * (SCR_GRID_FREQ / max(min(fullResolution.x, fullResolution.y), 1.0));
    float2 gp = float2(0.8 * p.x - 0.6 * p.y, 0.6 * p.x + 0.8 * p.y);
    int2 cell = (int2)floor(gp);
    uint cellKey = ((uint)cell.x & 0xffffu) | (((uint)cell.y) << 16u);
    uint h0 = scr_hash_u32(cellKey ^ (nm_seed_u32(seed) * 0x6c8e9cf5u));
    if ((h0 & 0xffu) > (uint)(90.0 + clamp(density, 0.0, 1.0) * 145.0))
    {
        return base;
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
    float sc = clamp((1.0 - nd) * 1.15, 0.0, 1.0) * clamp((halfLen - abs(u)) * 12.0, 0.0, 1.0) * max(alpha, 0.0);
    return float4(max(base.rgb, float3(sc, sc, sc)), base.a);
}

#endif // NM_SCRATCHES_INCLUDED
