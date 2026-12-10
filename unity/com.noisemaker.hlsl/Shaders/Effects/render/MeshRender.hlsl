#ifndef NM_EFFECT_MESHRENDER_INCLUDED
#define NM_EFFECT_MESHRENDER_INCLUDED

// =============================================================================
// MeshRender.hlsl — render/meshRender (func: "meshRender") — rasterize an OBJ
// mesh with Blinn-Phong lighting.  3D / RENDER tier (geometry rasterization).
//
// Ported PIXEL-IDENTICALLY from the canonical WGSL sources (top-left clip space,
// D3D-oriented exactly like Unity HLSL; golden rule #1):
//   wgsl/clear.wgsl    progName "clear"   (frag_clear)             fullscreen
//   wgsl/render.wgsl   progName "render"  (vert_render/frag_render) geometry
//
// PASS ORDER per frame (2) — from definition.js passes[]:
//   1. clear  (program "clear",  fullscreen)  fill output with bg color (premult).
//   2. render (program "render", drawMode:"triangles", count:'input') rasterize
//             mesh triangles.  The VS reads vertex attributes from the mesh data
//             textures by SV_VertexID (DrawProcedural over vertex indices) and
//             projects to clip space; the FS does Blinn-Phong + rim + gamma.
//
// MESH SURFACES (per reference 04 §8 / §10.3) — the global mesh0 surface is a
// TRIPLET of 256x256 rgba32f textures uploaded CPU-side by render/meshLoader
// (uploadMeshData / loadOBJ); NOT ping-ponged, static data:
//   global_mesh0_positions (rgba32f, 256x256) — xyz = world position, w = valid
//   global_mesh0_normals   (rgba32f, 256x256) — xyz = normal,         w unused
//   (global_mesh0_uvs exists in the surface record but this effect reads only
//    positions + normals; the VS derives its own uv from the texel coordinate.)
// count:'input' resolves to width*height of meshPositions = 256*256 = 65536
// vertices (the runtime issues DrawProcedural(Triangles, count)). Each group of
// 3 consecutive vertices forms one triangle; meshLoader lays out indexed faces
// as expanded vertex runs in the textures.
//
// DEPTH / CULL (reference webgl2 backend triangles branch): the render pass runs
// with DEPTH_TEST (gl.LESS), depthMask on, CULL_FACE BACK, frontFace CCW, and
// CLEARS the depth buffer for the pass. The .shader mirrors this: ZWrite On,
// ZTest LEqual, Cull Back, Clear depth on the geometry pass. clipPos.y is flipped
// in the VS exactly as the WGSL does (D3D/WebGPU top-left clip); orthographic
// depth maps Z in [-10,10] to NDC [0,1].
//
// NOTE: 3D / multi-pass / geometry effect → ships as a runtime-rendered Texture2D.
// NO Shader Graph Custom Function wrapper is provided (per PORTING-GUIDE: geometry
// & multi-pass excluded). The C# runtime drives the 2 passes in order, rebinding
// inputs/outputs and setting named uniforms (and the mesh-data textures) via
// MaterialPropertyBlock by reference name.
//
// PORTING-GUIDE / parity notes:
//  * WGSL textureLoad(meshPositions, vec2i(x,y), 0) → meshPositions.Load(int3(x,y,0))
//    — integer texel fetch, point, no filtering, in the VERTEX stage (SM4.5). rgba32f.
//  * WGSL textureDimensions(meshPositions,0) → meshPositions.GetDimensions(w,h).
//  * mat3x3 rotations ported verbatim (column-major construction; HLSL float3x3
//    rows below are written so that mul(rotation, v) reproduces the WGSL
//    `rotation * vector` exactly — see vert_render).
//  * deg2rad literal 3.14159265 / 180.0 reproduced verbatim.
//  * gamma: pow(color, 1.0/2.2) per component (WGSL pow(color, vec3(1.0/2.2))).
//  * Wireframe: WGSL render.wgsl uses a SIMPLIFIED flat-color wireframe (no
//    derivative edge detection / discard — that exists only in the GLSL render.frag).
//    We port the WGSL (canonical) behavior: wireframe==1 → flat u.meshColor.
//  * No NMCore helpers used; this effect has no PRNG. nm_mod / fmod NOT used.
// =============================================================================

#include "../../Include/NMFullscreen.hlsl"

// ---- Mesh data textures (runtime rebinds per definition.js inputs{}) --------
// clear:  (no inputs)
// render: meshPositions, meshNormals (Load, in the VERTEX stage); inputTex is
//         declared by the definition for chainability but is NOT sampled by the
//         WGSL/GLSL render shader (kept for parity of the binding list).
Texture2D meshPositions;  SamplerState sampler_meshPositions;
Texture2D meshNormals;    SamplerState sampler_meshNormals;
Texture2D inputTex;       SamplerState sampler_inputTex;

// ---- Per-effect named uniforms (match definition.js globals[*].uniform) -----
// clear pass:
float3 bgColor;           // globals.bgColor          default (0.1, 0.1, 0.15)
float  bgAlpha;           // globals.bgAlpha          default 1.0

// Mesh model transforms.
float meshScale;
float3 meshOffset;
float3 rotation;
float3 translation;
float zoom;
// render pass — lighting / material:
float3 lightDirection;    // globals.lightDirection   default (0.5, 0.7, 0.5)
float3 diffuseColor;      // globals.diffuseColor     default (1, 1, 1)
float  diffuseIntensity;  // globals.diffuseIntensity default 0.7
float3 specularColor;     // globals.specularColor    default (1, 1, 1)
float  specularIntensity; // globals.specularIntensity default 0.3
float  shininess;         // globals.shininess        default 32.0
float3 ambientColor;      // globals.ambientColor     default (0.1, 0.1, 0.1)
float  rimIntensity;      // globals.rimIntensity     default 0.15
float  rimPower;          // globals.rimPower         default 3.0
float3 meshColor;         // globals.meshColor        default (0.8, 0.8, 0.8)
int    wireframe;         // globals.wireframe        default 0 (0 solid / 1 wireframe)

// =============================================================================
// PASS 1: clear — fill output with background color (premultiplied alpha).
// Pass name "clear".  WGSL: return vec4(u.bgColor * u.bgAlpha, u.bgAlpha).
// =============================================================================
float4 frag_clear(NMVaryings i) : SV_Target
{
    return float4(bgColor * bgAlpha, bgAlpha);
}

// =============================================================================
// PASS 2: render — rasterize mesh triangles (vert_render / frag_render).
//
// Custom vertex stage: one vertex per SV_VertexID (count = meshPositions
// width*height = 65536, DrawProcedural(Triangles, count)). Reads mesh attributes
// in the VERTEX stage via Texture2D.Load (SM4.5). Ported verbatim from
// render.wgsl vs_main (including the WebGPU Y flip and ortho depth mapping).
// =============================================================================
struct MeshRenderVaryings
{
    float4 positionCS : SV_POSITION;
    float3 normal     : TEXCOORD0;
    float2 uv         : TEXCOORD1;
    float3 worldPos   : TEXCOORD2;
    float3 viewDir    : TEXCOORD3;
};

MeshRenderVaryings vert_render(uint vertexID : SV_VertexID)
{
    MeshRenderVaryings o;

    // Texture dimensions (== 256x256 mesh data atlas). WGSL: textureDimensions(meshPositions,0).
    uint tw, th;
    meshPositions.GetDimensions(tw, th);
    int texWidth = (int)tw;

    // Texel coordinate from vertex ID.  WGSL: x = id % texWidth, y = id / texWidth.
    // WINDING RECONCILIATION: the GLSL golden (webgl2) renders with
    // gl.frontFace(CCW) + cullFace(BACK), so outward (near, +z-normal) triangles
    // are front faces. This VS applies the WGSL-style manual clip-Y flip, which
    // inverts the projected winding on Metal/Unity: with Cull Back the
    // rasterizer culls the near hemisphere and shades the far one (visible
    // normals point -z; the image collapses to flat ambient+rim, exactly 131/255
    // here). Reversing each triangle's vertex order — swap the slot-1 and slot-2
    // attribute reads — restores the golden's front-face orientation without
    // touching the packed atlas or the cull state: geometry and per-corner
    // attributes are unchanged, only the loop order flips.
    uint slot = vertexID % 3u;
    uint triBase = vertexID - slot;
    uint logicalID = (slot == 1u) ? (triBase + 2u)
                   : (slot == 2u) ? (triBase + 1u)
                   : vertexID;
    int vertexIDi = (int)logicalID;
    int x = vertexIDi % texWidth;
    int y = vertexIDi / texWidth;

    // Read vertex data (rgba32f, point fetch in the VS).
    float4 posData    = meshPositions.Load(int3(int2(x, y), 0));
    float4 normalData = meshNormals.Load(int3(int2(x, y), 0));

    float3 position = posData.xyz * meshScale + meshOffset;
    float3 worldPos = NMViewRotateDegrees(position, rotation) + translation;
    float3 worldNormal = NMViewRotateDegrees(normalData.xyz, rotation);
    float3 viewPos = mul(_NM_ViewMatrix, float4(worldPos, 1.0)).xyz;
    float2 ndc = (2.0 * viewPos.xy / (max(_NM_ViewOrthoHeight, 0.0001) * float2(aspectRatio, 1.0))) * zoom;
    float4 clip = NMViewImageClip(ndc);
    float zGL = (-2.0 * viewPos.z - (_NM_ViewFar + _NM_ViewNear)) / max(_NM_ViewFar - _NM_ViewNear, 0.0001);

    o.positionCS = float4(clip.xy, NMViewClipDepth(zGL * clip.w, clip.w), clip.w);
    o.normal = worldNormal;
    o.uv = float2((float)x / (float)texWidth, (float)y / (float)((int)th));
    o.worldPos = worldPos;
    o.viewDir = normalize(_NM_ViewMatrix[2].xyz);
    return o;
}

float4 frag_render(MeshRenderVaryings i) : SV_Target
{
    // Normalize inputs.
    float3 normal   = normalize(i.normal);
    float3 lightDir = dot(lightDirection, lightDirection) > 0.000001
        ? normalize(lightDirection)
        : float3(0.0, 1.0, 0.0);

    // View direction (camera looking down -Z in orthographic).
    float3 viewDir = normalize(i.viewDir);

    // Ambient lighting.
    float3 ambient = ambientColor * meshColor;

    // Diffuse lighting (Lambertian).
    float diffuseFactor = max(dot(normal, lightDir), 0.0);
    float3 diffuse = diffuseColor * diffuseFactor * meshColor * diffuseIntensity;

    // Specular lighting (Blinn-Phong).
    float3 halfVector = lightDir + viewDir;
    float specularFactor = 0.0;
    if (dot(halfVector, halfVector) > 0.000001)
    {
        float specAngle = max(dot(normalize(halfVector), normal), 0.0);
        if (specAngle > 0.0) specularFactor = pow(specAngle, shininess);
    }
    float3 specular = specularColor * specularFactor * specularIntensity;

    // Fresnel rim lighting.
    float rimBase = max(1.0 - max(dot(normal, viewDir), 0.0), 0.0);
    float rim = rimBase > 0.0 ? pow(rimBase, rimPower) : 0.0;
    float3 rimLight = float3(rim, rim, rim) * rimIntensity;

    // Combine lighting.
    float3 color = ambient + diffuse + specular + rimLight;

    // Wireframe mode (WGSL canonical: simplified flat color, no edge detection).
    if (wireframe == 1)
    {
        color = meshColor;
    }

    // Gamma correction.  WGSL: pow(color, vec3(1.0 / 2.2)).
    color = pow(color, float3(1.0 / 2.2, 1.0 / 2.2, 1.0 / 2.2));

    return float4(color, 1.0);
}

#endif // NM_EFFECT_MESHRENDER_INCLUDED
