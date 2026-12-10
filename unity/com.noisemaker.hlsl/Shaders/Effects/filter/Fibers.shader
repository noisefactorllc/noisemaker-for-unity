Shader "Noisemaker/filter/fibers"
{
    // filter/fibers — fully procedural GPU fiber overlay. Single render pass
    // (program "fibers"): hashed cell spawning draws short curved fiber
    // strokes composited over the input. The runtime binds inputTex + the
    // density/seed/alpha uniforms via MaterialPropertyBlock using the
    // reference uniform names.

    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        ZWrite Off ZTest Always Cull Off Blend Off

        // progName "fibers" (definition.js passes[0].program)
        Pass
        {
            Name "fibers"
            HLSLPROGRAM
            #pragma vertex NMVertFullscreen
            #pragma fragment NMFrag_fibers
            #pragma target 4.5
            // Full 32-bit float; no half/min16float promotion (parity requirement).
            #pragma exclude_renderers gles
            #include "Fibers.hlsl"
            ENDHLSL
        }
    }
    Fallback Off
}
