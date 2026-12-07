#ifndef NM_CORE_INCLUDED
#define NM_CORE_INCLUDED

// =============================================================================
// NMCore.hlsl — bit-exact shared primitives for the Noisemaker for Unity engine.
//
// These are the ONLY math primitives that are genuinely invariant across all
// reference effects and may be shared. Reference spec 08 (math-primitives)
// established that most same-named helpers (hsv2rgb, distance metrics, rotate2D)
// are subtly DIFFERENT per effect — those MUST be ported inline per-effect and
// must NOT be hoisted here. Only PCG/prng/random + a few exact utilities live
// here, because they are algorithmically identical in all 76 reference copies.
//
// Source of truth: shaders/effects/synth/noise/wgsl/noise.wgsl (and the
// riccardoscalco PCG-3D, MIT). WGSL is the canonical reference (top-left/D3D,
// matching Unity HLSL). See PORTING-GUIDE.md for the full translation rulebook.
//
// PARITY: compile everything as full 32-bit float. Do NOT let Unity downgrade
// to half/min16float (#pragma below). uint arithmetic wraps mod 2^32 in HLSL,
// matching GLSL `uint`/WGSL `u32`.
// =============================================================================

// Forbid half-precision promotion of these computations.
// (Effects that include this also declare `#pragma exclude_renderers gles` etc.
//  in their .shader where appropriate.)

#define NM_PI  3.14159265359
#define NM_TAU 6.28318530718

// -----------------------------------------------------------------------------
// PCG 3D PRNG (riccardoscalco/glsl-pcg-prng, MIT). Identical in all references.
//   uvec3 pcg(uvec3 v){ v=v*1664525u+1013904223u; v.x+=v.y*v.z; ...; v^=v>>16u; ... }
// All ops are unsigned 32-bit wraparound. HLSL `uint` matches GLSL/WGSL exactly.
// -----------------------------------------------------------------------------
uint3 nm_pcg(uint3 v)
{
    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    v ^= v >> 16u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    return v;
}

// prng(vec3 p): sign-fold each component into magnitude, hash, normalise by
// 0xffffffff (= 4294967295.0, NOT 2^32). `uint3(p)` is float->uint TRUNCATION
// toward zero (HLSL (uint3) cast), NOT asuint (bit-reinterpret).
float3 nm_prng(float3 p)
{
    // Select per component, like the WGSL select(): a software rasterizer
    // builds each float ternary as a branch, and loops of them build for minutes.
    float3 t = step(0.0, p); // greaterThanEqual(p, vec3(0.0)) as a 0/1 mask
    p = (-p * 2.0 + 1.0) * (1.0 - t) + (p * 2.0) * t;
    return float3(nm_pcg((uint3)p)) / 4294967295.0;
}

// random(vec2 st) = prng(vec3(st, 0.0)).x
float nm_random(float2 st)
{
    return nm_prng(float3(st, 0.0)).x;
}

// -----------------------------------------------------------------------------
// Bit-exact 32-bit unsigned integer hash, random, and lattice primitives.
// Matches shared/hash.glsl and hash-bitexact.json bit-for-bit in HLSL uint.
// -----------------------------------------------------------------------------
uint nm_hash_u32(uint u)
{
    uint state = u * 747796405u + 2891336453u;
    uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return (word >> 22u) ^ word;
}

uint nm_hash_uvec2(uint2 v)
{
    return nm_hash_u32(v.x ^ nm_hash_u32(v.y));
}

uint nm_hash_uvec3(uint3 v)
{
    return nm_hash_u32(v.x ^ nm_hash_u32(v.y ^ nm_hash_u32(v.z)));
}

uint nm_hash_uvec4(uint4 v)
{
    return nm_hash_u32(v.x ^ nm_hash_u32(v.y ^ nm_hash_u32(v.z ^ nm_hash_u32(v.w))));
}

uint3 nm_pcg3d(uint3 v)
{
    return nm_pcg(v);
}

float nm_hash_to_unorm(uint h)
{
    return float(h >> 8u) * (1.0 / 16777216.0);
}

uint nm_seed_u32(int seed)
{
    return (uint)seed;
}

uint nm_rand_u32(uint seed, uint index)
{
    return nm_hash_uvec2(uint2(seed, index));
}

float nm_rand_f32(uint seed, uint index)
{
    return nm_hash_to_unorm(nm_rand_u32(seed, index));
}

int nm_lattice_i32(float x)
{
    return (int)floor(x);
}

int2 nm_lattice_ivec2(float2 p)
{
    return (int2)floor(p);
}

int3 nm_lattice_ivec3(float3 p)
{
    return (int3)floor(p);
}

uint nm_cell_hash2(int2 cell, uint seed)
{
    return nm_hash_uvec3(uint3((uint)cell.x, (uint)cell.y, seed));
}

uint nm_cell_hash3(int3 cell, uint seed)
{
    return nm_hash_uvec4(uint4((uint)cell.x, (uint)cell.y, (uint)cell.z, seed));
}

// -----------------------------------------------------------------------------
// Exact float modulo matching GLSL `mod` (result has sign of divisor).
// NEVER use HLSL `fmod` for ported `mod()` calls — fmod truncates toward zero
// and yields the wrong sign (PORTING-GUIDE H6).
// -----------------------------------------------------------------------------
float  nm_mod(float a,  float b)  { return a - b * floor(a / b); }
float2 nm_mod(float2 a, float2 b) { return a - b * floor(a / b); }
float3 nm_mod(float3 a, float3 b) { return a - b * floor(a / b); }
float4 nm_mod(float4 a, float4 b) { return a - b * floor(a / b); }

// -----------------------------------------------------------------------------
// Accurate atan2(y, x) for ported GLSL `atan(y, x)` calls whose result must
// match the reference closely. The HLSL atan2 intrinsic is low precision on
// this toolchain (measured on Metal: off by up to ~1.4e-5 rad), while the
// reference WebGL atan is accurate; where the angle picks a texel of a
// nearest-filtered surface, that error moves samples across texel edges.
// Single-precision Cephes atanf (octant reduction plus a degree-9 odd
// polynomial, about 2 ulp), extended to atan2 by quadrant. Returns pi for
// (+-0, x<0) and 0 for (0, 0).
// -----------------------------------------------------------------------------
float nm_atan2(float y, float x)
{
    float ax = abs(x);
    float ay = abs(y);
    float mx = max(ax, ay);
    float mn = min(ax, ay);
    float t  = (mx > 0.0) ? mn / mx : 0.0;            // [0, 1]
    float base = 0.0;
    if (t > 0.41421356237309503)                       // tan(pi/8)
    {
        base = 0.78539816339744831;                    // pi/4
        t = (t - 1.0) / (t + 1.0);
    }
    float z = t * t;
    float r = (((8.05374449538e-2 * z - 1.38776856032e-1) * z
              + 1.99777106478e-1) * z - 3.33329491539e-1) * z * t + t;
    r = base + r;
    if (ay > ax) r = (1.5707963705062866 - r) - 4.371139000186241e-8;   // pi/2 - r
    if (x < 0.0) r = (3.1415927410125732 - r) - 8.742278000372482e-8;   // pi - r
    return (y < 0.0) ? -r : r;
}

// positiveModulo on ints: GLSL/WGSL/HLSL `%` all truncate toward zero, then
// the +modulus fix makes negatives positive. modulus==0 returns 0.
int nm_positiveModulo(int value, int modulus)
{
    if (modulus == 0) return 0;
    int r = value % modulus;
    return r < 0 ? r + modulus : r;
}

// map(v,inMin,inMax,outMin,outMax) — affine remap (no clamp), as in references.
float nm_map(float v, float inMin, float inMax, float outMin, float outMax)
{
    return outMin + (outMax - outMin) * (v - inMin) / (inMax - inMin);
}

// periodicFunction(p) = map(cos(p*TAU), -1, 1, 0, 1) = (cos(p*TAU)+1)*0.5
float nm_periodicFunction(float p)
{
    return (cos(p * NM_TAU) + 1.0) * 0.5;
}

// =============================================================================
// Coordinate convention helpers. CANONICAL ORIGIN = WGSL/WebGPU (top-left),
// which matches Unity/D3D SV_Position. Effects ported from WGSL therefore need
// NO per-effect Y flip. The single Y reconciliation happens at the present blit
// (see NMBlit.shader) exactly where the reference WGSL blit does (1.0 - uv.y).
//
// _NM_Resolution / _NM_FullResolution / _NM_TileOffset are bound by the runtime
// (see UniformPacker). Effects compute fragCoord from the fullscreen UV so the
// orientation is controlled in ONE place (NMFullscreen.hlsl), not via the
// platform-dependent SV_Position.
//
// NM_FLIP_Y: set 1 to mirror vertically if the parity harness reveals a flip on
// a given Unity graphics API. Default 0 (port-from-WGSL, top-left).
// =============================================================================
#ifndef NM_FLIP_Y
#define NM_FLIP_Y 0
#endif

#endif // NM_CORE_INCLUDED
