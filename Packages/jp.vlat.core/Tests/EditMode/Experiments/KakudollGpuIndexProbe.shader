// 試験専用（W2）: 製品の参照Shader（Kakudoll/View-Dependent Toon）と同じ頂点入力・同じ頂点番号のキーワード（UV4〜UV7・頂点ID）で、
// 製品のKdView・KdVisibleView・KdDeformViewを通した結果を点トポロジーで読み戻す。既存のGpuProbe（TEXCOORD4固定）では通らない経路を通す。
// _ProbeMode 0: 変形後のworld位置（a = id + 1）。1: 適用後のworld法線（正規化、a = id + 1）。2: 適用後のworld接線（長さを保つ、a = id + 1）。
// 3: 可視性（x = 1 表示、0 非表示、a = id + 1）。
// 4: 白に主色のトラックを作用させた RGB。
Shader "Hidden/Kakudoll/Tests/GpuIndexProbe"
{
    Properties
    {
        _ProbeMode ("Probe mode", Float) = 0
        _ProbeSide ("Probe side", Float) = 64
        [HideInInspector] _KdDelta ("Delta", 2D) = "black" {}
        [HideInInspector] _KdNormalDelta ("Normal Delta", 2D) = "black" {}
        [HideInInspector] _KdLut ("LUT", 2D) = "white" {}
        [HideInInspector] _KdGeometry ("Geometry", Float) = 0
        [HideInInspector] _KdGeometryLinear ("Linear Between Keys", Float) = 0
        [HideInInspector] _KdEnabled ("Enabled", Float) = 1
        [HideInInspector] _KdHeadSource ("Head Source", Float) = 0
        [HideInInspector] _KdSupport ("Support", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdPitch ("Pitch", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdPitchKeys ("Pitch Keys", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdLayout ("Layout", Vector) = (1, 2, 0, 0)
        [HideInInspector] _KdLutSize ("LUT Size", Vector) = (1, 1, 1, 0)
        [HideInInspector] _KdKeys0 ("Keys 0", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdKeys1 ("Keys 1", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdKeys2 ("Keys 2", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdKeys3 ("Keys 3", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdRowsA ("Rows A", Vector) = (-1, -1, -1, -1)
        [HideInInspector] _KdRowsB ("Rows B", Vector) = (-1, -1, -1, -1)
        [HideInInspector] _KdRowsC ("Rows C", Vector) = (-1, -1, -1, -1)
        [HideInInspector] _KdRowsD ("Rows D", Vector) = (-1, -1, -1, -1)
        [HideInInspector] _KdTexBlend ("Texture Blend", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdHeadBind0 ("Head Bind 0", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdHeadBind1 ("Head Bind 1", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdHeadBind2 ("Head Bind 2", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdViewRotation ("View Rotation", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdViewOrigin ("View Origin", Vector) = (0, 0, 0, 0)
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
            #pragma multi_compile_local KD_INDEX_UV4 KD_INDEX_UV5 KD_INDEX_UV6 KD_INDEX_UV7 KD_INDEX_VERTEXID
            #include "UnityCG.cginc"
            #include "Packages/jp.vlat.core/Runtime/Shaders/KakudollViewDependent.cginc"

            // 製品の参照Shaderと同じ選び方（KakudollViewDependentToon.shader の CGINCLUDE）。
            #if defined(KD_INDEX_UV5)
                #define KD_INDEX_SEMANTIC TEXCOORD5
            #elif defined(KD_INDEX_UV6)
                #define KD_INDEX_SEMANTIC TEXCOORD6
            #elif defined(KD_INDEX_UV7)
                #define KD_INDEX_SEMANTIC TEXCOORD7
            #else
                #define KD_INDEX_SEMANTIC TEXCOORD4
            #endif

            float _ProbeMode, _ProbeSide;
            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float4 tangent : TANGENT; float4 kdIndex : KD_INDEX_SEMANTIC; uint id : SV_VertexID; };
            struct v2f { float4 pos : SV_POSITION; float4 value : TEXCOORD0; };

            v2f vert(appdata v)
            {
                v2f o;
                uint side = (uint)(_ProbeSide + 0.5);
                float2 pixel = float2(v.id % side, v.id / side);
                o.pos = float4((pixel + 0.5) / _ProbeSide * 2 - 1, 0.5, 1);
                // 製品のKdVertexと同じ順: 視点 → 可視性 → 形状（法線差分を含む）。
                KdViewAngles view = KdView();
                float visible = KdVisibleView(view) < 0.5 ? 0 : 1;
                float3 p = v.vertex.xyz, n = v.normal;
                float4 t = v.tangent;
                KdDeformView(p, n, t, v.kdIndex, v.id, view);
                int mode = (int)(_ProbeMode + 0.5);
                if (mode == 0) o.value = float4(mul(unity_ObjectToWorld, float4(p, 1)).xyz, v.id + 1);
                else if (mode == 1) o.value = float4(normalize(mul((float3x3)unity_ObjectToWorld, n)), v.id + 1);
                else if (mode == 2) o.value = float4(mul((float3x3)unity_ObjectToWorld, t.xyz), v.id + 1);
                else if (mode == 4) o.value = float4(KdLutView(_KdRowsA.z, view, float4(1, 1, 1, 1)).rgb, v.id + 1);
                else o.value = float4(visible, 0, 0, v.id + 1);
                return o;
            }
            float4 frag(v2f i) : SV_Target { return i.value; }
            ENDCG
        }
    }
    Fallback Off
}
