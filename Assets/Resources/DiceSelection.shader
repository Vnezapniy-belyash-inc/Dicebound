Shader "Dicebound/SelectionEdges"
{
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Offset -1, -1
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            float4 vert(float3 position : POSITION) : SV_POSITION
            {
                return TransformObjectToHClip(position);
            }
            half4 frag() : SV_Target { return half4(1,1,1,.5); }
            ENDHLSL
        }
    }
}
