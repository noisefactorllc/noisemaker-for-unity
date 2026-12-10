Shader "Noisemaker/filter/scratches"
{
    // filter/scratches — fully procedural film-scratch overlay. Single render
    // pass (program "scratches"): hashed cell spawning draws thin dark
    // scratches along a rotated diagonal grid. The runtime binds inputTex +
    // the density/seed/alpha uniforms via MaterialPropertyBlock using the
    // reference uniform names.

    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        ZWrite Off ZTest Always Cull Off Blend Off

        // progName "scratches" (definition.js passes[0].program)
        Pass
        {
            Name "scratches"
            HLSLPROGRAM
            #pragma vertex   NMVertFullscreen
            #pragma fragment NMFrag_scratches
            #pragma target 4.5
            // Full 32-bit float; no half/min16float promotion (parity requirement).
            #pragma exclude_renderers gles

            #include "Scratches.hlsl"
            ENDHLSL
        }
    }
    Fallback Off
}
