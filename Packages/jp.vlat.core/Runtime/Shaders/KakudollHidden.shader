// 外観トラックのvisibilityでslotを描画しないときに差し替えるShader。色・深度・影（ShadowCaster passなし）を出さない。
Shader "Hidden/Kakudoll/Hidden"
{
    SubShader
    {
        Tags { "Queue" = "Geometry" "RenderType" = "Opaque" "IgnoreProjector" = "True" }
        Pass
        {
            Tags { "LightMode" = "Always" }
            ZWrite Off
            ZTest Never
            ColorMask 0
            Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            struct appdata { float4 vertex : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct v2f { float4 pos : SV_POSITION; UNITY_VERTEX_OUTPUT_STEREO };
            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                // 視錐台の外へ置き、ラスタライズ自体を起こさない。
                o.pos = float4(0, 0, -2, 1);
                return o;
            }
            fixed4 frag(v2f i) : SV_Target { discard; return 0; }
            ENDCG
        }
    }
    Fallback Off
}
