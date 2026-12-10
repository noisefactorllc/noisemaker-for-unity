#ifndef NM_ROTATE_INCLUDED
#define NM_ROTATE_INCLUDED

// =============================================================================
// Rotate.hlsl — filter/rotate, ported PIXEL-IDENTICALLY from the canonical WGSL:
//   shaders/effects/filter/rotate/wgsl/rot.wgsl
//
// Rotates the input texture by a specified angle (degrees), with aspect-correct
// centering and three wrap modes (mirror=0, repeat=1, clamp=2).
//
// WGSL main() summary:
//   let texSize = vec2<f32>(textureDimensions(inputTex));
//   var uv = pos.xy / texSize;
//   var angle = uniforms.rotation;
//   if (uniforms.speed != 0) { angle = angle + uniforms.time * 360.0 * f32(uniforms.speed); }
//   let aspect = texSize.x / texSize.y;
//   uv -= vec2<f32>(0.5);
//   uv.x = uv.x * aspect;
//   uv = rotate2D(-angle * TAU / 360.0, uv);
//   uv.x = uv.x / aspect;
//   uv += vec2<f32>(0.5);
//   // wrap modes ...
//   return textureSample(inputTex, inputSampler, uv);
//
// PORTING-GUIDE notes:
//  * uv = fragCoord / textureDimensions(inputTex) — divides by the INPUT texture's
//    own size, NOT fullResolution. This is the canonical WGSL form.
//  * Rotate the input coordinates with the WebGL2 matrix orientation.
//  * WebGL2 GLSL uses floor-based mod for mirror wrap and fract for repeat.
//  * time comes from NMFullscreen.hlsl. speed and wrap are integer uniforms.
// =============================================================================

#include "../../Include/NMFullscreen.hlsl"

// Per-effect named uniforms (definition.js globals)
float rotation;   // degrees, default 45, min -180, max 180
int   wrap;       // 0=mirror 1=repeat 2=clamp, default 1
int   speed;      // integer -4..4, default 0

static const float NM_ROT_TAU = 6.283185307179586;

float2 nm_rotate2D(float angle, float2 uv)
{
    float c = cos(angle);
    float s = sin(angle);
    return mul(float2x2(c, s, -s, c), uv);
}

// nm_rotate — core per-pixel evaluation.
// texSize: dimensions of inputTex (used for uv construction AND aspect).
// uv: pos.xy / texSize (already computed in the shader pass).
// Returns rotated sample UV (caller must sample inputTex at the returned UV).
float2 nm_rotate_uv(float2 uv, float2 texSize)
{
    // Animate rotation
    float angle = rotation;
    [branch]
    if (speed != 0)
    {
        // WGSL: angle = angle + uniforms.time * 360.0 * f32(uniforms.speed);
        angle = angle + time * 360.0 * (float)speed;
    }

    // Center, correct aspect, rotate, uncorrect, uncenter
    float aspect = texSize.x / texSize.y;
    float2 center = float2(0.5, 0.5);
    uv -= center;
    uv.x = uv.x * aspect;
    uv = nm_rotate2D(-angle * NM_ROT_TAU / 360.0, uv);
    uv.x = uv.x / aspect;
    uv += center;

    // Apply wrap mode
    // WebGL2 GLSL: mirror = abs(mod(uv + 1.0, 2.0) - 1.0), repeat = fract(uv).
    // nm_mod(a,b) = a - b*floor(a/b), matching GLSL mod for mirror.
    [branch]
    if (wrap == 0)
    {
        // mirror
        uv = abs(nm_mod(uv + float2(1.0, 1.0), float2(2.0, 2.0)) - float2(1.0, 1.0));
    }
    else if (wrap == 1)
    {
        // repeat
        uv = frac(uv);
    }
    else
    {
        // clamp
        uv = clamp(uv, float2(0.0, 0.0), float2(1.0, 1.0));
    }

    return uv;
}

#endif // NM_ROTATE_INCLUDED
