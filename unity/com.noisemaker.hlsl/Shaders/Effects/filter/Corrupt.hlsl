#ifndef NM_CORRUPT_INCLUDED
#define NM_CORRUPT_INCLUDED

// =============================================================================
// Corrupt.hlsl — filter/corrupt, ported PIXEL-IDENTICALLY from the canonical WGSL:
//   shaders/effects/filter/corrupt/wgsl/corrupt.wgsl
//
// Scanline-based data corruption: pixel sorting, horizontal byte-shifting, bit
// manipulation, channel separation, melt, and per-pixel scatter — all along
// horizontal scanlines (linear byte-stream corruption).
//
// PORTING-GUIDE notes:
//  * Single render pass (definition.js passes.length == 1, program "corrupt").
//  * Single-input FILTER: samples only inputTex (definition.js inputs.inputTex).
//  * pcg/prng come from NMCore (nm_pcg/nm_prng) — the ONLY shared primitives.
//    rowTime/lineHash/pixelSort/byteShift/bitCorrupt/meltDisplace/scatterDisplace
//    are this effect's OWN helpers, ported VERBATIM inline (golden rule 2).
//  * Coordinate parity: WGSL divides by the INPUT TEXTURE's own dimensions, NOT
//    fullResolution. resolution = textureDimensions(inputTex); resX = resolution.x;
//    uv = pos.xy / resolution. The WGSL does NOT scale by renderScale (that is a
//    GLSL-only tiling concession). WGSL is canonical, so NO renderScale here.
//  * fragCoord = pos.xy (top-left, +0.5) -> NM_FragCoord(i). tileOffset does NOT
//    enter any coordinate (WGSL omits it). H8 handled by NMFullscreen top-left UV.
//  * select / atan2: none in this effect. Ternaries copied literally.
//  * prng arg order copied literally; note scatterDisplace builds vec3 from
//    (floor(fragCoord) [vec2], scalar) — a 2+1 splice, reproduced exactly.
//  * textureSampleLevel(...,0.0) -> inputTex.SampleLevel(ss, uv, 0) (explicit mip,
//    no derivatives — needed because branches depend on per-pixel values).
//  * Float modulo: none used (only frac/floor/clamp). nm_mod not required here.
//  * Full 32-bit float (PCG is bit-sensitive). Linear, clamp-to-edge, non-sRGB
//    sampler (H7) — supplied by Corrupt.shader / the Shader Graph node.
// =============================================================================

#include "../../Include/NMFullscreen.hlsl"

// ---- Per-effect named uniforms (definition.js globals[*].uniform) -----------
// Bound by the runtime via MaterialPropertyBlock under these exact names.
float intensity;    // globals.intensity.uniform    "intensity",    default 50
float bandHeight;   // globals.bandHeight.uniform   "bandHeight",   default 10
float sort;         // globals.sort.uniform         "sort",         default 50
float shift;        // globals.shift.uniform         "shift",        default 50
float channelShift; // globals.channelShift.uniform "channelShift", default 0
float melt;         // globals.melt.uniform         "melt",         default 0
float scatter;      // globals.scatter.uniform      "scatter",      default 0
float bits;         // globals.bits.uniform         "bits",         default 0
int   speed;        // globals.speed.uniform        "speed",        default 1  (int)
int   seed;         // globals.seed.uniform         "seed",         default 1  (int)

#define NM_CORRUPT_PI  3.14159265359
#define NM_CORRUPT_TAU 6.28318530718

// -----------------------------------------------------------------------------
// rowTime — WGSL: per-row staggered time. prng arg order copied literally.
// -----------------------------------------------------------------------------
float3 nm_corrupt_prng_i32(int3 p)
{
    uint3 folded = uint3(
        p.x >= 0 ? (uint)p.x * 2u : (uint)(-p.x) * 2u + 1u,
        p.y >= 0 ? (uint)p.y * 2u : (uint)(-p.y) * 2u + 1u,
        p.z >= 0 ? (uint)p.z * 2u : (uint)(-p.z) * 2u + 1u);
    uint3 h = nm_pcg3d(folded);
    return float3(nm_hash_to_unorm(h.x), nm_hash_to_unorm(h.y), nm_hash_to_unorm(h.z));
}

// Periodic staggered discrete step over unit loop time in [0, 1),
// anchored to floor(phase * 8.0) at t = 0.
int nm_corrupt_staggeredStep(float loopT, float phase, int spdI)
{
    if (spdI <= 0) return (int)floor(phase * 8.0);
    int totalSteps = spdI * 50;
    int raw = (int)floor(loopT * (float)totalSteps + phase * 8.0);
    return ((raw % totalSteps) + totalSteps) % totalSteps;
}

int nm_corrupt_rowTime(int row, int seedI, float loopT, int spdI)
{
    float phase = nm_corrupt_prng_i32(int3(row, seedI + 777, 0)).x;
    return nm_corrupt_staggeredStep(loopT, phase, spdI);
}

float3 nm_corrupt_lineHash(int line, int seedI, int rt)
{
    return nm_corrupt_prng_i32(int3(line, seedI, rt));
}

float2 nm_corrupt_pixelSort(float2 uv_in, int row, float sortAmt, int rt, int seedI, float resX)
{
    float2 uv = uv_in;
    float3 rh = nm_corrupt_lineHash(row, seedI, rt);
    float threshold = lerp(0.8, 0.2, sortAmt);
    float regionSize = 3.0 + rh.y * 20.0;
    int region = (int)floor(uv.x * resX / regionSize);
    float3 regionHash = nm_corrupt_prng_i32(int3(region, row, seedI + rt));
    float regionPos = frac(uv.x * resX / regionSize);
    float sortShift = regionPos * regionHash.x * sortAmt * 0.15;
    if (regionHash.y > threshold) {
        uv.x = frac(uv.x + sortShift);
    }
    return uv;
}

float2 nm_corrupt_byteShift(float2 uv_in, int row, float shiftAmt, int rt, int seedI, float resX)
{
    float2 uv = uv_in;
    float3 rh = nm_corrupt_lineHash(row, seedI, rt);
    float chunkWidth = 8.0 + rh.x * 80.0;
    int chunk = (int)floor(uv.x * resX / chunkWidth);
    float3 ch = nm_corrupt_prng_i32(int3(chunk, row + 200, seedI + rt));
    float shiftPx = (ch.x - 0.5) * 2.0 * shiftAmt * resX * 0.15;
    float sparsity = lerp(0.85, 0.3, shiftAmt);
    if (ch.y > sparsity) {
        uv.x = frac(uv.x + shiftPx / resX);
    }
    return uv;
}

float3 nm_corrupt_bitCorrupt(float3 color_in, float2 uv, int row, float bitAmt, int rt, int seedI, float resX)
{
    float3 color = color_in;
    float3 bh = nm_corrupt_lineHash(row + 400, seedI, rt);
    float levels = lerp(256.0, 2.0, bitAmt * bitAmt);
    color = floor(color * levels + 0.5) / levels;
    if (bitAmt > 0.3) {
        float xorStrength = (bitAmt - 0.3) / 0.7;
        int px = (int)floor(uv.x * resX);
        float3 xorHash = nm_corrupt_prng_i32(int3(px, row, seedI + rt + 500));
        float3 mask = step(float3(1.0 - xorStrength * 0.5, 1.0 - xorStrength * 0.5, 1.0 - xorStrength * 0.5), xorHash);
        color = lerp(color, 1.0 - color, mask);
    }
    if (bitAmt > 0.6) {
        float shiftStr = (bitAmt - 0.6) / 0.4;
        float bitShift = floor(bh.x * 4.0) + 1.0;
        float scale = pow(2.0, bitShift);
        color = frac(color * lerp(1.0, scale, shiftStr));
    }
    return color;
}

float2 nm_corrupt_meltDisplace(float2 uv_in, float meltAmt, float loopT, float angleT, int spdI, int seedI, float resX)
{
    float2 uv = uv_in;
    int col = (int)floor(uv.x * resX / 3.0);
    float colPhase = nm_corrupt_prng_i32(int3(col, seedI + 601, 0)).x;
    int dripStep = nm_corrupt_staggeredStep(loopT, colPhase, spdI);
    float3 dripHash = nm_corrupt_prng_i32(int3(col, seedI + 600, dripStep));
    float gravity = (1.0 - uv.y) * (1.0 - uv.y);
    float dripAmt = dripHash.x * meltAmt * gravity * 0.4;
    float dripProb = lerp(0.9, 0.2, meltAmt);
    if (dripHash.y > dripProb) {
        float wobble = sin(uv.y * 20.0 + dripHash.z * NM_CORRUPT_TAU + angleT) * meltAmt * 0.02;
        uv.y = clamp(uv.y + dripAmt, 0.0, 1.0);
        uv.x = frac(uv.x + wobble);
    }
    return uv;
}

float2 nm_corrupt_scatterDisplace(float2 uv_in, float scatterAmt, float loopT, int spdI, int seedI, float rs, float2 tileOff, float2 fragCoord)
{
    float2 uv = uv_in;
    // GLSL: scaledCoord = ivec2(floor((gl_FragCoord.xy + tileOff) / rs))
    int2 scaledCoord = (int2)floor((fragCoord + tileOff) / rs);
    float3 phaseHash = nm_corrupt_prng_i32(int3(scaledCoord, seedI + 700));
    int pixTime = nm_corrupt_staggeredStep(loopT, phaseHash.x, spdI);
    float3 pixHash = nm_corrupt_prng_i32(int3(scaledCoord, pixTime + seedI));
    float threshold = lerp(0.98, 0.1, scatterAmt * scatterAmt);
    if (pixHash.x > threshold) {
        float3 dirHash = nm_corrupt_prng_i32(int3(scaledCoord + int2(1000, 1000), pixTime + seedI));
        float dist = scatterAmt * 0.15 * (0.5 + pixHash.y * 0.5);
        uv.x = frac(uv.x + (dirHash.x - 0.5) * dist);
        uv.y = clamp(uv.y + (dirHash.y - 0.5) * dist, 0.0, 1.0);
    }
    return uv;
}

// -----------------------------------------------------------------------------
float4 nm_corrupt(Texture2D inputTex, SamplerState ss, float2 fragCoord)
{
    int seedI = (int)round((float)seed);
    int spdI = max((int)round((float)speed), 0);

    uint tw, th;
    inputTex.GetDimensions(tw, th);
    float2 tileDims = float2(tw, th);
    // local (NOT macro `resolution`); GLSL: fullResolution, tile size fallback
    float2 res = fullResolution.x > 0.0 ? fullResolution : tileDims;
    float2 globalCoord = fragCoord + tileOffset;
    float2 uv = globalCoord / res;
    // GLSL: scale pixel-space coordinates so patterns keep their visual size
    float rs = max(renderScale, 1.0);
    float resX = res.x / rs;
    float loopT = frac(time);
    float angleT = loopT * NM_CORRUPT_TAU * (float)spdI;

    // Scanline grouping - GLSL scales band rows by rs
    float rawRow = globalCoord.y / rs;
    float bh = max(1.0, floor(bandHeight * 0.32));
    int row = (int)floor(rawRow / bh);

    // Per-row staggered time - rows change state independently
    int rt = nm_corrupt_rowTime(row, seedI, loopT, spdI);

    // Per-scanline corruption probability
    float3 rowHash = nm_corrupt_lineHash(row, seedI, rt);
    float prob = intensity / 100.0;
    bool isCorrupt = rowHash.x < prob;

    float2 sampleUv = uv;

    // 2D effects (not band-based)
    float meltAmt = melt / 100.0;
    if (meltAmt > 0.0) {
        sampleUv = nm_corrupt_meltDisplace(sampleUv, meltAmt, loopT, angleT, spdI, seedI, resX);
    }
    float scatterAmt = scatter / 100.0;
    if (scatterAmt > 0.0) {
        sampleUv = nm_corrupt_scatterDisplace(sampleUv, scatterAmt, loopT, spdI, seedI, rs, tileOffset, fragCoord);
    }

    // Band-based corruption to UV
    if (isCorrupt) {
        float sortAmt = sort / 100.0;
        float shiftAmt = shift / 100.0;
        if (sortAmt > 0.0) {
            sampleUv = nm_corrupt_pixelSort(sampleUv, row, sortAmt, rt, seedI, resX);
        }
        if (shiftAmt > 0.0) {
            sampleUv = nm_corrupt_byteShift(sampleUv, row, shiftAmt, rt, seedI, resX);
        }
    }

    // Sample color from input. Explicit mip 0 (no derivatives) because the
    // branches below depend on per-pixel values (WGSL textureSampleLevel).
    float3 color = inputTex.SampleLevel(ss, sampleUv, 0).rgb;

    // Channel separation
    if (channelShift > 0.0 && isCorrupt) {
        float chAmt = channelShift / 100.0;
        float3 chHash = nm_corrupt_lineHash(row + 300, seedI, rt);
        float rShift = (chHash.x - 0.5) * chAmt * 0.08;
        float bShift = (chHash.y - 0.5) * chAmt * 0.08;
        float2 rUv = float2(frac(sampleUv.x + rShift), sampleUv.y);
        float2 bUv = float2(frac(sampleUv.x + bShift), sampleUv.y);
        color.r = inputTex.SampleLevel(ss, rUv, 0).r;
        color.b = inputTex.SampleLevel(ss, bUv, 0).b;
    }

    // Bit corruption
    if (bits > 0.0 && isCorrupt) {
        color = nm_corrupt_bitCorrupt(color, uv, row, bits / 100.0, rt, seedI, resX);
    }

    return float4(color, 1.0);
}

#endif // NM_CORRUPT_INCLUDED
