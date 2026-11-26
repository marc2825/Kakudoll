Shader "KeyformGpuMin/Draw"
{
    // Triangle draw used for timing and visual checks. KD_OFF compiles the Keyform code out (baseline).
    Properties
    {
        _KdMethod ("Keyform method", Float) = 1
        _KdFetch ("Fetch", Float) = 0
        _KdIndexMode ("Index mode", Float) = 2
        _KdConstScale ("Constant scale", Float) = 1
        _KdDelta ("Delta texture", 2D) = "black" {}
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "DisableBatching"="True" }
        Pass
        {
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_local _ KD_OFF
            #include "UnityCG.cginc"
            #include "KeyformCore.cginc"
            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float4 tangent : TANGENT; float4 uv3 : TEXCOORD3; uint id : SV_VertexID; };
            struct v2f { float4 pos : SV_POSITION; float3 n : TEXCOORD0; };
            v2f vert(appdata v)
            {
                v2f o;
                float collapsed;
                float3 p = KdDeform(v.vertex.xyz, v.normal, v.tangent, v.uv3, v.id, collapsed);
                o.pos = collapsed > 0.5 ? float4(0, 0, -1, 1) : UnityObjectToClipPos(float4(p, 1));
                o.n = UnityObjectToWorldNormal(v.normal);
                return o;
            }
            float4 frag(v2f i) : SV_Target { return float4(normalize(i.n) * 0.5 + 0.5, 1); }
            ENDCG
        }
    }
    Fallback Off
}
