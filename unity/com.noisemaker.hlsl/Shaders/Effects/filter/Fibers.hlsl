#ifndef NM_FIBERS_INCLUDED
#define NM_FIBERS_INCLUDED

// =============================================================================
// Fibers.hlsl — filter/fibers, ported VERBATIM from the pinned WGSL:
//   shaders/effects/filter/fibers/wgsl/fibers.wgsl
//
// The reference effect is now a single fully procedural GPU pass: hashed cell
// spawning draws short curved fiber strokes composited over the input. The
// previous CPU asyncInit + overlayTex blend design is gone upstream.
//
// PORTING-GUIDE notes:
//  * The WGSL defines its own nm_hash_u32 locally (a murmur-style finalize that
//    DIFFERS from the shared hash library's nm_hash_u32). It is ported inline
//    as fib_hash_u32 to avoid clashing with NMCore's different function.
//    nm_seed_u32 and nm_lattice_ivec2 are bit-identical to NMCore's and are
//    reused from there (the sanctioned sharing).
//  * Full 32-bit float (H4). No half/min16float.
//  * select(b, a, cond) (WGSL) -> cond ? a : b (HLSL).
//  * textureLoad -> Texture2D.Load on integer texel coords (bit-exact).
// =============================================================================

#include "../../Include/NMFullscreen.hlsl"

Texture2D inputTex;

// ---- Per-effect named uniforms (mirror definition.js globals[*].uniform) -----
float density;   // globals.density.uniform, [0,1], default 0.5
int   seed;      // globals.seed.uniform, int, default 1
float alpha;     // globals.alpha.uniform, [0,1], default 0.5

// The WGSL's local 32-bit hash (murmur-style finalize). NOT the shared
// library's nm_hash_u32 (different constant schedule) — kept effect-local.
uint fib_hash_u32(uint x)
{
    uint h = (x ^ (x >> 15u)) * 0x85ebca6bu;
    return h ^ (h >> 13u);
}

// WGSL fn evalFiber(gp: vec2<f32>, seedSalt: u32, spawnThresh: u32) -> vec4<f32>
float4 fib_evalFiber(float2 gp, uint seedSalt, uint spawnThresh)
{
    int2 cell = (int2)floor(gp);
    uint cellKey = ((uint)cell.x & 0xffffu) | (((uint)cell.y) << 16u);
    uint h0 = fib_hash_u32(cellKey ^ seedSalt);
    if ((h0 & 0xffu) > spawnThresh)
    {
        return float4(0.0, 0.0, 0.0, 0.0);
    }

    float2 dp = frac(gp) - float2(
        0.39 + (float)((h0 >> 19u) & 63u) * (0.22 / 63.0),
        0.39 + (float)(h0 >> 25u) * (0.22 / 127.0)
    );
    float2 q = ((h0 & 0x100u) != 0u) ? dp.yx : dp;
    float sgn = ((h0 & 0x200u) != 0u) ? 1.0 : -1.0;
    float u = ((h0 & 0x400u) != 0u) ? ((q.x + sgn * q.y) * 0.707107) : q.x;
    float v = ((h0 & 0x400u) != 0u) ? ((q.y - sgn * q.x) * 0.707107) : q.y;

    float halfLen = 0.18 + (float)((h0 >> 11u) & 7u) * 0.015;
    float bend = (float)((h0 >> 14u) & 7u) * 0.16 - 0.56;
    float tilt = (float)((h0 >> 17u) & 7u) * 0.10 - 0.35;
    float nd = abs(v - ((bend * u + tilt) * u - bend * 0.02)) * 12.5;
    float cov = clamp((1.0 - nd) * 1.9, 0.0, 1.0) * clamp((halfLen - abs(u)) * 6.5, 0.0, 1.0);
    if (cov <= 0.0)
    {
        return float4(0.0, 0.0, 0.0, 0.0);
    }

    uint hC = fib_hash_u32(h0 ^ 0x13198a2eu);
    float bright = 0.92 + (float)(hC >> 24u) * (0.28 / 255.0);
    float3 rgb = clamp(float3(
        75.0 + (float)(hC & 0xffu) * (180.0 / 255.0),
        75.0 + (float)((hC >> 8u) & 0xffu) * (180.0 / 255.0),
        75.0 + (float)((hC >> 16u) & 0xffu) * (180.0 / 255.0)
    ) * (bright / 255.0), float3(0.0, 0.0, 0.0), float3(1.0, 1.0, 1.0));
    float a = clamp(cov * 0.92, 0.0, 1.0);
    return float4(rgb * a, a);
}

// ---- Pass: "fibers" (progName "fibers") --------------------------------------
// WGSL main(@builtin(position) pos):
//   base = textureLoad(inputTex, vec2<i32>(pos.xy), 0);
//   p = (pos.xy + uniforms.tileOffset) * (1.0 / max(min(fullRes.x, fullRes.y), 1.0));
float4 NMFrag_fibers(NMVaryings i) : SV_Target
{
    float2 pos = NM_FragCoord(i);
    uint tw, th;
    inputTex.GetDimensions(tw, th);
    int2 maxCoord = int2((int)tw, (int)th) - int2(1, 1);
    float4 base = inputTex.Load(int3(clamp((int2)pos, int2(0, 0), maxCoord), 0));
    float pScale = 1.0 / max(min(fullResolution.x, fullResolution.y), 1.0);
    float2 p = (pos + tileOffset) * pScale;
    uint spawnThresh = (uint)(64.0 + clamp(density, 0.0, 1.0) * 166.0);
    uint s = nm_seed_u32(seed) * 0x6c8e9cf5u;

    float4 f0 = fib_evalFiber(p * 34.0, s ^ 0x243f6a88u, spawnThresh);
    float2 pRot = float2(0.8 * p.x - 0.6 * p.y, 0.6 * p.x + 0.8 * p.y);
    float4 f1 = fib_evalFiber(pRot * 37.0, s ^ 0x85ebca6bu, spawnThresh);

    float accAlpha = f1.a + f0.a * (1.0 - f1.a);
    if (accAlpha <= 0.0)
    {
        return base;
    }
    float alphaU = max(alpha, 0.0);
    float3 accRgb = f1.rgb + f0.rgb * (1.0 - f1.a);
    return float4(base.rgb * (1.0 - accAlpha * alphaU) + accRgb * alphaU, base.a);
}

#endif // NM_FIBERS_INCLUDED
