#ifndef NM_FULLSCREEN_INCLUDED
#define NM_FULLSCREEN_INCLUDED

// =============================================================================
// NMFullscreen.hlsl — fullscreen-triangle vertex stage, engine-provided
// uniforms, and coordinate helpers shared by every render-type effect pass.
//
// The runtime drives passes with DrawProcedural(Triangles, 3), mirroring the
// reference FULLSCREEN_TRIANGLE (3 verts, NDC -1..3). UVs are generated here so
// the coordinate orientation is controlled in ONE place (see NMCore NM_FLIP_Y).
//
// UNIFORM MODEL: we bind per-effect parameters as INDIVIDUAL NAMED uniforms
// (mirroring the GLSL backend), NOT the WGSL packed `array<vec4,N> data[]`.
// Values are identical (reference spec 07 §3 confirms parity); named uniforms
// are Unity-idiomatic and map 1:1 to Shader Graph Custom Function inputs.
// The runtime sets them via MaterialPropertyBlock by their reference `uniform`
// name. Engine-provided globals are prefixed `_NM_` and #define-aliased to the
// reference names so ported shader bodies stay close to the WGSL/GLSL source.
// =============================================================================

#include "NMCore.hlsl"

// ---- Engine-provided per-frame globals (set by NMPipeline each frame) -------
float4 _NM_Resolution;      // .xy = current render target size (px)
float4 _NM_FullResolution;  // .xy = full (untiled) size; denominator for `st`
float4 _NM_TileOffset;      // .xy = tiled-render pixel offset (0,0 untiled)
float  _NM_Time;            // normalized 0..1 animation time
float  _NM_DeltaTime;       // normalized delta
float  _NM_RenderScale;     // 1.0 untiled
float  _NM_AspectRatio;     // fullResolution.x / fullResolution.y
float  _NM_AspectInv;       // correctly-rounded 1.0 / aspect (noisemaker a7ba29d7)
float2 _NM_InvFullRes;      // correctly-rounded 1.0/fullResolution per component
int    _NM_Frame;           // integer frame index
float4x4 _NM_ViewMatrix;
float4x4 _NM_ProjectionMatrix;
float4x4 _NM_InverseViewProjection;
float3 _NM_ViewPosition;
float _NM_ViewNear;
float _NM_ViewFar;
float _NM_ViewTanHalfFov;
float _NM_ViewOrthoHeight;
float _NM_ViewClipDepthScale;

// Reference-name aliases so ported bodies can use bare `resolution`, `time`...
#define resolution      (_NM_Resolution.xy)
#define fullResolution  (_NM_FullResolution.xy)
#define tileOffset      (_NM_TileOffset.xy)
#define time            (_NM_Time)
#define deltaTime       (_NM_DeltaTime)
#define renderScale     (_NM_RenderScale)
#define aspectRatio     (_NM_FullResolution.x / _NM_FullResolution.y)
#define aspectInv       (_NM_AspectInv)
#define invFullResolution (_NM_InvFullRes)

struct NMVaryings
{
    float4 positionCS : SV_POSITION;
    float2 uv         : TEXCOORD0;   // (0,0)=canonical origin (top-left, WGSL)
};

// Unity built-in: _ProjectionParams.x = -1 when the active render target's Y is
// flipped (i.e. rendering INTO a RenderTexture on Metal/D3D). Each DrawProcedural
// into an RT would otherwise flip Y once, so textures of odd-vs-even render depth end
// up in OPPOSITE orientations — invisible for single-input chains (consistent parity
// to present) but exposed when a mixer samples two differently-rendered inputs
// together (blendMode: inputTex was 1 render, tex/o0 was 2). Counter-flipping clip.y
// by _ProjectionParams.x makes EVERY pass store the SAME orientation regardless of
// render depth, so all downstream sampling is consistent.
#if !defined(BUILTIN_SHADER_VARIABLES_INCLUDED) && \
    !defined(UNIVERSAL_SHADER_VARIABLES_INCLUDED) && \
    !defined(UNITY_SHADER_VARIABLES_INCLUDED) && \
    !defined(SHADERVARIABLESGLOBAL_CS_HLSL)
float4 _ProjectionParams;
#endif

float3 NMRotateWorld(float3 p, float3 degrees)
{
    float3 a = radians(degrees);
    float3 c = cos(a);
    float3 s = sin(a);
    p = float3(p.x, p.y * c.x - p.z * s.x, p.y * s.x + p.z * c.x);
    p = float3(p.x * c.y + p.z * s.y, p.y, -p.x * s.y + p.z * c.y);
    return float3(p.x * c.z - p.y * s.z, p.x * s.z + p.y * c.z, p.z);
}

float NMViewPin(float x) {
    float bound = 1e30 * resolution.x;
    return min(max(x, -bound), bound);
}

float3 NMViewPin3(float3 v) {
    float3 bound = 1e30 * resolution.x;
    return min(max(v, -bound), bound);
}

// Sine and cosine of an angle in degrees, matching across GLSL and WGSL.
float2 NMViewSinCosDegrees(float degrees) {
    float q = floor(NMViewPin(degrees * 0.011111111111111112) + 0.5);
    float x = NMViewPin(NMViewPin(degrees - NMViewPin(q * 90.0)) * 0.017453292519943295);
    float z = NMViewPin(x * x);
    float p = NMViewPin(NMViewPin(-1.9515295891e-4 * z) + 8.3321608736e-3);
    p = NMViewPin(NMViewPin(p * z) - 1.6666654611e-1);
    float s = NMViewPin(NMViewPin(p * NMViewPin(z * x)) + x);
    p = NMViewPin(NMViewPin(2.443315711809948e-5 * z) - 1.388731625493765e-3);
    p = NMViewPin(NMViewPin(p * z) + 4.166664568298827e-2);
    float c = NMViewPin(NMViewPin(NMViewPin(p * NMViewPin(z * z)) - NMViewPin(0.5 * z)) + 1.0);
    int quarter = int(q) - 4 * int(floor(q * 0.25));
    if (quarter == 1) return float2(c, -s);
    if (quarter == 2) return float2(-s, -c);
    if (quarter == 3) return float2(-c, s);
    return float2(s, c);
}

// Rigid model rotation about X, then Y, then Z (R = Rz * Ry * Rx), in degrees.
float3 NMViewRotateDegrees(float3 p, float3 rotation) {
    float2 ax = NMViewSinCosDegrees(rotation.x);
    float2 ay = NMViewSinCosDegrees(rotation.y);
    float2 az = NMViewSinCosDegrees(rotation.z);
    float3 s = float3(ax.x, ay.x, az.x);
    float3 c = float3(ax.y, ay.y, az.y);
    p = NMViewPin3(float3(p.x, NMViewPin(p.y * c.x) - NMViewPin(p.z * s.x), NMViewPin(p.y * s.x) + NMViewPin(p.z * c.x)));
    p = NMViewPin3(float3(NMViewPin(p.x * c.y) + NMViewPin(p.z * s.y), p.y, NMViewPin(p.z * c.y) - NMViewPin(p.x * s.y)));
    return NMViewPin3(float3(NMViewPin(p.x * c.z) - NMViewPin(p.y * s.z), NMViewPin(p.x * s.z) + NMViewPin(p.y * c.z), p.z));
}

float3 NMViewInverseRotateDegrees(float3 p, float3 rotation) {
    float2 ax = NMViewSinCosDegrees(rotation.x);
    float2 ay = NMViewSinCosDegrees(rotation.y);
    float2 az = NMViewSinCosDegrees(rotation.z);
    float3 s = float3(ax.x, ay.x, az.x);
    float3 c = float3(ax.y, ay.y, az.y);
    p = NMViewPin3(float3(NMViewPin(p.x * c.z) + NMViewPin(p.y * s.z), NMViewPin(p.y * c.z) - NMViewPin(p.x * s.z), p.z));
    p = NMViewPin3(float3(NMViewPin(p.x * c.y) - NMViewPin(p.z * s.y), p.y, NMViewPin(p.x * s.y) + NMViewPin(p.z * c.y)));
    return NMViewPin3(float3(p.x, NMViewPin(p.y * c.x) + NMViewPin(p.z * s.x), NMViewPin(p.z * c.x) - NMViewPin(p.y * s.x)));
}

// A view-space direction in world space: the transpose of the view matrix's rotation.
float3 NMViewToWorld(float3 v) {
    return NMViewPin3(float3(
        NMViewPin(NMViewPin(_NM_ViewMatrix[0][0] * v.x) + NMViewPin(_NM_ViewMatrix[1][0] * v.y)) + NMViewPin(_NM_ViewMatrix[2][0] * v.z),
        NMViewPin(NMViewPin(_NM_ViewMatrix[0][1] * v.x) + NMViewPin(_NM_ViewMatrix[1][1] * v.y)) + NMViewPin(_NM_ViewMatrix[2][1] * v.z),
        NMViewPin(NMViewPin(_NM_ViewMatrix[0][2] * v.x) + NMViewPin(_NM_ViewMatrix[1][2] * v.y)) + NMViewPin(_NM_ViewMatrix[2][2] * v.z)));
}

float4 NMViewImageClip(float2 ndc)
{
    float4 clip = mul(_NM_ProjectionMatrix,
        float4(ndc * float2(aspectRatio, 1.0) * _NM_ViewTanHalfFov, -1.0, 1.0));
    return float4(clip.x, clip.y * _ProjectionParams.x, 0.0, clip.w);
}

float NMViewClipDepth(float glDepth, float clipW)
{
#if defined(SHADER_API_GLCORE) || defined(SHADER_API_GLES3)
    return glDepth;
#else
    return glDepth * _NM_ViewClipDepthScale + 0.5 * clipW;
#endif
}

// Fullscreen triangle from SV_VertexID. Matches reference positions:
//   id 0 -> uv(0,0) clip(-1,-1)   id 1 -> uv(2,0) clip(3,-1)   id 2 -> uv(0,2) clip(-1,3)
// uv == reference `pos*0.5+0.5`.
NMVaryings NMVertFullscreen(uint vertexID : SV_VertexID)
{
    float2 uv   = float2((vertexID << 1) & 2, vertexID & 2);  // (0,0),(2,0),(0,2)
    float2 clip = uv * 2.0 - 1.0;                             // (-1,-1),(3,-1),(-1,3)

    NMVaryings o;
    o.positionCS = float4(clip.x, clip.y * _ProjectionParams.x, 0.0, 1.0);
#if NM_FLIP_Y
    o.uv = float2(uv.x, 1.0 - uv.y);
#else
    o.uv = uv;
#endif
    return o;
}

// gl_FragCoord / WGSL position.xy analog: pixel-centered (+0.5) target coords.
// uv*resolution at a pixel center is (px+0.5) only up to interpolation error, so
// snap it to the exact pixel center the way gl_FragCoord reports it. Effects that
// land exactly on texel boundaries (nearest-filtered surfaces) depend on this.
float2 NM_FragCoord(NMVaryings i)  { return floor(i.uv * _NM_Resolution.xy) + 0.5; }

// globalCoord = fragCoord + tileOffset (the reference's per-tile shift).
float2 NM_GlobalCoord(NMVaryings i){ return NM_FragCoord(i) + _NM_TileOffset.xy; }

#endif // NM_FULLSCREEN_INCLUDED
