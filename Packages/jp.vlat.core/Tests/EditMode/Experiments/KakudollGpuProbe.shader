// 試験専用: 製品のKdDeform・KdLut・KdVisibleを点トポロジーで読み戻す（docs/experiments/APPEARANCE_GPU_VALIDATION.md §3）。
// _ProbeMode 0: 頂点IDのtexelに変形後のworld位置（a = id + 1）。1: 頂点iを行iのLUT値（bilinear）。2: 行iの可視性（最近傍）。
// 3: 法線差分を適用した後のworld法線（正規化、a = id + 1）。4: 適用後のworld接線（長さを保つ、a = id + 1、法線との内積の確認用）。
// 5: 行iのLUT値（最近傍、4成分。テクスチャの切り替えの重み）。
// 1 のLUT値は、アフィンの行（色・数値・ベクトル）では焼いた時点の元の値に作用させた最終値（KdLutBaked）。
// 6: 行 _ProbeRow のLUT値を、元の値 _ProbeBase（実行中に変わった値の模擬）に作用させた最終値（製品と同じ KdLutView）。
Shader "Hidden/Kakudoll/Tests/GpuProbe"
{
    Properties
    {
        _ProbeMode ("Probe mode", Float) = 0
        _ProbeSide ("Probe side", Float) = 64
        _ProbeRow ("Probe row", Float) = 0
        _ProbeBase ("Probe base", Vector) = (0, 0, 0, 0)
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
            float _ProbeMode, _ProbeSide, _ProbeRow;
            float4 _ProbeBase;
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
                else if (mode == 1)
                {
                    KdViewAngles view = KdView();
                    view.yaw = yaw;
                    view.valid = valid;
                    o.value = KdLutBaked((float)v.id, view, float4(-7, -7, -7, -7));
                }
                else if (mode == 6) o.value = KdLutView(_ProbeRow, KdView(), _ProbeBase);
                else if (mode == 3 || mode == 4)
                {
                    KdViewAngles view = KdView();
                    float3 p = v.vertex.xyz, n = v.normal;
                    float4 t = v.tangent;
                    KdDeformView(p, n, t, v.kdIndex, v.id, view);
                    float3 w = mode == 3 ? normalize(mul((float3x3)unity_ObjectToWorld, n)) : mul((float3x3)unity_ObjectToWorld, t.xyz);
                    o.value = float4(w, v.id + 1);
                }
                else if (mode == 5) o.value = KdLutNearestView4((float)v.id, KdView(), float4(-7, -7, -7, -7));
                else o.value = KdLutNearest((float)v.id, yaw, valid, -7).xxxx;
                return o;
            }
            float4 frag(v2f i) : SV_Target { return i.value; }
            ENDCG
        }
    }
    Fallback Off
}
