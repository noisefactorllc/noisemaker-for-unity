Shader "Noisemaker/tiles/twillShift"
{
    // tiles/twillShift — woven twill courses with a moving fold. Single pass.
    // Runtime binds params via MaterialPropertyBlock by the names declared in
    // TwillShift.hlsl (zoom, angle, phase, shape, relief, motion, hue).

    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        ZWrite Off ZTest Always Cull Off Blend Off

        // program "tileTwillShift" (definition passes[0].program)
        Pass
        {
            Name "tileTwillShift"
            HLSLPROGRAM
            #pragma vertex NMVertFullscreen
            #pragma fragment frag
            #pragma target 4.5
            #pragma exclude_renderers gles
            #include "TwillShift.hlsl"

            float4 frag(NMVaryings i) : SV_Target
            {
                float2 p = (2.0 * NM_GlobalCoord(i) - fullResolution) / (fullResolution.y * zoom);
                float  t = NM_TWILL_TAU * frac(time + phase);
                if (motion == 0.0) { t = NM_TWILL_TAU * frac(phase); }
                float3 color = nm_twill_pattern(nm_twill_rot(p, -angle * NM_TWILL_TAU), t);
                // Rotate chroma around the neutral axis without changing the grays.
                float3 axis = float3(0.57735026919, 0.57735026919, 0.57735026919);
                float  a = NM_TWILL_TAU * hue;
                float3 shifted = color * cos(a) + cross(axis, color) * sin(a) + axis * dot(axis, color) * (1.0 - cos(a));
                return float4(clamp(shifted, 0.0, 1.0), 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
