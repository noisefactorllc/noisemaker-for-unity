Shader "Noisemaker/tiles/abaloneSteps"
{
    // tiles/abaloneSteps — pearlescent stepped terraces. Single render pass.
    // No texture inputs (pure generator). Output: mono RGBA color.
    // Runtime binds params via MaterialPropertyBlock by the names declared in
    // AbaloneSteps.hlsl (zoom, angle, phase, shape, relief, motion, hue).

    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        ZWrite Off ZTest Always Cull Off Blend Off

        // program "tileAbaloneSteps" (definition passes[0].program)
        Pass
        {
            Name "tileAbaloneSteps"
            HLSLPROGRAM
            #pragma vertex NMVertFullscreen
            #pragma fragment frag
            #pragma target 4.5
            // Full 32-bit float; no half/min16float promotion (hash is bit-sensitive).
            #pragma exclude_renderers gles
            #include "AbaloneSteps.hlsl"

            // No texture inputs (generator).

            float4 frag(NMVaryings i) : SV_Target
            {
                // p = (2*(fragCoord + tileOffset) - fullResolution)
                //     / (fullResolution.y * zoom)
                float2 p = (2.0 * NM_GlobalCoord(i) - fullResolution) / (fullResolution.y * zoom);
                float  t = NM_ABALONE_TAU * frac(time + phase);
                if (motion == 0.0) { t = NM_ABALONE_TAU * frac(phase); }
                float3 color = nm_abalone_pattern(nm_abalone_rot(p, -angle * NM_ABALONE_TAU), t);
                // Rotate chroma around the neutral axis without changing the grays.
                float3 axis = float3(0.57735026919, 0.57735026919, 0.57735026919);
                float  a = NM_ABALONE_TAU * hue;
                float3 shifted = color * cos(a) + cross(axis, color) * sin(a) + axis * dot(axis, color) * (1.0 - cos(a));
                return float4(clamp(shifted, 0.0, 1.0), 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
