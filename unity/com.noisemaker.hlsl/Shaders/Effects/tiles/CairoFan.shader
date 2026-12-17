Shader "Noisemaker/tiles/cairoFan"
{

    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        ZWrite Off ZTest Always Cull Off Blend Off

        Pass
        {
            Name "tileCairoFan"
            HLSLPROGRAM
            #pragma vertex NMVertFullscreen
            #pragma fragment frag
            #pragma target 4.5
            #pragma exclude_renderers gles
            #include "CairoFan.hlsl"

            float4 frag(NMVaryings i) : SV_Target
            {
                float2 p = (2.0 * NM_GlobalCoord(i) - fullResolution) / (fullResolution.y * zoom);
                float  t = NM_CAIRO_TAU * frac(time + phase);
                if (motion == 0.0) { t = NM_CAIRO_TAU * frac(phase); }
                float3 color = nm_cairo_pattern(nm_cairo_rot(p, -angle * NM_CAIRO_TAU), t);
                float3 axis = float3(0.57735026919, 0.57735026919, 0.57735026919);
                // Rotate chroma around the neutral axis without changing the grays.
                float  a = NM_CAIRO_TAU * hue;
                float3 shifted = color * cos(a) + cross(axis, color) * sin(a) + axis * dot(axis, color) * (1.0 - cos(a));
                return float4(clamp(shifted, 0.0, 1.0), 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
