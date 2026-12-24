Shader "Dicebound/Contact"
{
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct V { float4 position : SV_POSITION; float2 radial : TEXCOORD0; };
            V vert(float3 position : POSITION)
            {
                V o;
                o.position = TransformObjectToHClip(position);
                o.radial = position.xz;
                return o;
            }
            half4 frag(V i) : SV_Target
            {
                half a = saturate(1 - dot(i.radial, i.radial));
                return half4(.035,.024,.016,.32 * a * a);
            }
            ENDHLSL
        }
    }
}
