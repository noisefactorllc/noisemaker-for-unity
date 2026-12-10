Shader "Noisemaker/filter/strayHair"
{
    // filter/strayHair — fully procedural stray-hair overlay. Single render
    // pass (program "strayHair"): up to two hashed strand anchors per frame,
    // each drawing one thin curved dark hair. The runtime binds inputTex +
    // the density/seed/alpha uniforms via MaterialPropertyBlock using the
    // reference uniform names.

    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        ZWrite Off ZTest Always Cull Off Blend Off

        // progName "strayHair" (definition.js passes[0].program)
        Pass
        {
            Name "strayHair"
            HLSLPROGRAM
            #pragma vertex NMVertFullscreen
            #pragma fragment NMFrag_strayHair
            #pragma target 4.5
            // Full 32-bit float; no half/min16float promotion (parity requirement).
            #pragma exclude_renderers gles
            #include "StrayHair.hlsl"
            ENDHLSL
        }
    }
    Fallback Off
}
