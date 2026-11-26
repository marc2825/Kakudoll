Shader "KeyformGpuMin/Probe"
{
    // Point-topology readback: each vertex writes one texel at its vertex id.
    // _ProbeMode 0: world position after the Keyform delta. 1: positionOS. 2: normalOS. 3: tangentOS.xyz.
    // 4: (tangent.w, |normalOS|, |tangentOS.xyz|, -). 5..8: model matrix columns 0..3. Alpha = vertex id + 1.
    Properties
    {
        _ProbeMode ("Probe mode", Float) = 0
        _ProbeSide ("Probe texture side", Float) = 128
        _KdMethod ("Keyform method", Float) = 0
        _KdFetch ("Fetch", Float) = 0
        _KdIndexMode ("Index mode", Float) = 0
        _KdConstScale ("Constant scale", Float) = 1
        _KdDelta ("Delta texture", 2D) = "black" {}
    }
    SubShader
    {
        Tags { "DisableBatching"="True" }
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "KeyformCore.cginc"
            float _ProbeMode, _ProbeSide;
            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float4 tangent : TANGENT; float4 uv3 : TEXCOORD3; uint id : SV_VertexID; };
            struct v2f { float4 pos : SV_POSITION; float4 value : TEXCOORD0; };
            v2f vert(appdata v)
            {
                v2f o;
                uint side = (uint)(_ProbeSide + 0.5);
                float2 pixel = float2(v.id % side, v.id / side);
                o.pos = float4((pixel + 0.5) / _ProbeSide * 2 - 1, 0.5, 1);
                float collapsed;
                float3 p = KdDeform(v.vertex.xyz, v.normal, v.tangent, v.uv3, v.id, collapsed);
                float3 value = 0;
                int mode = (int)(_ProbeMode + 0.5);
                if (mode == 0) value = mul(unity_ObjectToWorld, float4(p, 1)).xyz;
                else if (mode == 1) value = v.vertex.xyz;
                else if (mode == 2) value = v.normal;
                else if (mode == 3) value = v.tangent.xyz;
                else if (mode == 4) value = float3(v.tangent.w, length(v.normal), length(v.tangent.xyz));
                else
                {
                    int c = mode - 5;
                    value = float3(unity_ObjectToWorld[0][c], unity_ObjectToWorld[1][c], unity_ObjectToWorld[2][c]);
                }
                o.value = float4(value, v.id + 1);
                if (collapsed > 0.5) o.pos = float4(4, 4, 0.5, 1); // outside the viewport: not written
                return o;
            }
            float4 frag(v2f i) : SV_Target { return i.value; }
            ENDCG
        }
    }
    Fallback Off
}
