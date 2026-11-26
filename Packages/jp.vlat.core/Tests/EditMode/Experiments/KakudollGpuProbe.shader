// 試験専用: 製品のKdDeform・KdLut・KdVisibleを点トポロジーで読み戻す（docs/experiments/APPEARANCE_GPU_VALIDATION.md §3）。
// _ProbeMode 0: 頂点IDのtexelに変形後のworld位置（a = id + 1）。1: 頂点iを行iのLUT値（bilinear）。2: 行iの可視性（最近傍）。
Shader "Hidden/Kakudoll/Tests/GpuProbe"
{
    Properties
    {
        _ProbeMode ("Probe mode", Float) = 0
        _ProbeSide ("Probe side", Float) = 64
        [HideInInspector] _KdDelta ("Delta", 2D) = "black" {}
        [HideInInspector] _KdLut ("LUT", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "DisableBatching" = "True" }
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "Packages/jp.vlat.core/Runtime/Shaders/KakudollViewDependent.cginc"
            float _ProbeMode, _ProbeSide;
            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float4 tangent : TANGENT; float4 kdIndex : TEXCOORD4; uint id : SV_VertexID; };
            struct v2f { float4 pos : SV_POSITION; float4 value : TEXCOORD0; };
            v2f vert(appdata v)
            {
                v2f o;
                uint side = (uint)(_ProbeSide + 0.5);
                float2 pixel = float2(v.id % side, v.id / side);
                o.pos = float4((pixel + 0.5) / _ProbeSide * 2 - 1, 0.5, 1);
                float valid;
                float yaw = KdYaw(valid);
                int mode = (int)(_ProbeMode + 0.5);
                if (mode == 0)
                {
                    float3 p = KdDeform(v.vertex.xyz, v.normal, v.tangent, v.kdIndex, v.id, yaw, valid);
                    o.value = float4(mul(unity_ObjectToWorld, float4(p, 1)).xyz, v.id + 1);
                }
                else if (mode == 1) o.value = KdLut((float)v.id, yaw, valid, float4(-7, -7, -7, -7));
                else o.value = KdLutNearest((float)v.id, yaw, valid, -7).xxxx;
                return o;
            }
            float4 frag(v2f i) : SV_Target { return i.value; }
            ENDCG
        }
    }
    Fallback Off
}
