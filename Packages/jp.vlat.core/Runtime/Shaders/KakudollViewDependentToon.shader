// Kakudoll GPU Runtime の参照Shader（一般Unity・Built-in RP）。簡単なトゥーン陰影、輪郭線、影に、
// 形状（S1 + delta texture）と外観LUT（可視性・不透明度・主色・影色・発光色・輪郭線の幅と色）を載せる。
// 他のShader（lilToonなど）への組み込みはKakudollViewDependent.cgincの関数を使う（docs/product/APPEARANCE_RUNTIME_DESIGN.md）。
Shader "Kakudoll/View-Dependent Toon"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Color ("Color", Color) = (1, 1, 1, 1)
        _ShadeColor ("Shade Color", Color) = (0.6, 0.55, 0.6, 1)
        _ShadeShift ("Shade Shift", Range(-1, 1)) = 0
        _EmissionColor ("Emission", Color) = (0, 0, 0, 1)
        _OutlineWidth ("Outline Width", Range(0, 0.05)) = 0.004
        _OutlineColor ("Outline Color", Color) = (0.1, 0.08, 0.1, 1)
        [Enum(Blend,0,Dither,1)] _KdOpacityMode ("Opacity Mode", Float) = 0
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Src Blend", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst Blend", Float) = 0
        [Toggle] _ZWrite ("ZWrite", Float) = 1
        [HideInInspector] _KdDelta ("Kakudoll Delta", 2D) = "black" {}
        [HideInInspector] _KdLut ("Kakudoll LUT", 2D) = "white" {}
        [HideInInspector] _KdGeometry ("Kakudoll Geometry", Float) = 0
        [HideInInspector] _KdEnabled ("Kakudoll Enabled", Float) = 1
        [HideInInspector] _KdSupport ("Kakudoll Support", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdLayout ("Kakudoll Layout", Vector) = (1, 2, 0, 0)
        [HideInInspector] _KdLutSize ("Kakudoll LUT Size", Vector) = (1, 1, 0, 0)
        [HideInInspector] _KdRowsA ("Kakudoll Rows A", Vector) = (-1, -1, -1, -1)
        [HideInInspector] _KdRowsB ("Kakudoll Rows B", Vector) = (-1, -1, -1, -1)
    }

    CGINCLUDE
    #include "UnityCG.cginc"
    #include "KakudollViewDependent.cginc"
    #pragma multi_compile_local KD_INDEX_UV4 KD_INDEX_UV5 KD_INDEX_UV6 KD_INDEX_UV7 KD_INDEX_VERTEXID

    #if defined(KD_INDEX_UV5)
        #define KD_INDEX_SEMANTIC TEXCOORD5
    #elif defined(KD_INDEX_UV6)
        #define KD_INDEX_SEMANTIC TEXCOORD6
    #elif defined(KD_INDEX_UV7)
        #define KD_INDEX_SEMANTIC TEXCOORD7
    #else
        #define KD_INDEX_SEMANTIC TEXCOORD4
    #endif

    sampler2D _MainTex;
    float4 _MainTex_ST;
    float4 _Color, _ShadeColor, _EmissionColor, _OutlineColor;
    float _ShadeShift, _OutlineWidth, _KdOpacityMode;

    struct KdAppData
    {
        float4 vertex : POSITION;
        float3 normal : NORMAL;
        float4 tangent : TANGENT;
        float2 uv : TEXCOORD0;
        float4 kdIndex : KD_INDEX_SEMANTIC;
        uint id : SV_VertexID;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    // 形状と可視性を適用した位置。hidden=1なら描かない。
    float3 KdVertex(inout KdAppData v, out float yaw, out float valid, out float hidden)
    {
        yaw = KdYaw(valid);
        hidden = KdVisible(yaw, valid) < 0.5 ? 1 : 0;
        return KdDeform(v.vertex.xyz, v.normal, v.tangent, v.kdIndex, v.id, yaw, valid);
    }

    float KdBayer4(float2 pixel)
    {
        uint2 p = (uint2)pixel & 3;
        uint i = p.x + p.y * 4;
        const float m[16] = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
        return (m[i] + 0.5) / 16.0;
    }
    ENDCG

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "DisableBatching" = "True" }

        Pass
        {
            Name "FORWARD"
            Tags { "LightMode" = "ForwardBase" }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fwdbase
            #pragma multi_compile_instancing
            #include "Lighting.cginc"
            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                nointerpolation float4 color : TEXCOORD2;
                nointerpolation float4 shade : TEXCOORD3;
                nointerpolation float4 emission : TEXCOORD4;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            v2f vert(KdAppData v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float yaw, valid, hidden;
                float3 p = KdVertex(v, yaw, valid, hidden);
                o.pos = hidden > 0.5 ? KD_HIDDEN_CLIP : UnityObjectToClipPos(float4(p, 1));
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.normalWS = UnityObjectToWorldNormal(v.normal);
                o.color = KdLut(_KdRowsA.z, yaw, valid, _Color);
                o.color.a *= KdLut(_KdRowsA.y, yaw, valid, float4(1, 1, 1, 1)).x;
                o.shade = KdLut(_KdRowsA.w, yaw, valid, _ShadeColor);
                o.emission = KdLut(_KdRowsB.x, yaw, valid, _EmissionColor);
                return o;
            }
            float4 frag(v2f i) : SV_Target
            {
                float4 albedo = tex2D(_MainTex, i.uv) * i.color;
                if (_KdOpacityMode > 0.5)
                {
                    clip(albedo.a - KdBayer4(i.pos.xy));
                    albedo.a = 1;
                }
                float ndl = dot(normalize(i.normalWS), normalize(_WorldSpaceLightPos0.xyz));
                float lit = saturate((ndl - _ShadeShift) * 8 + 0.5);
                float3 rgb = albedo.rgb * lerp(i.shade.rgb, 1, lit) * _LightColor0.rgb + i.emission.rgb;
                return float4(rgb, albedo.a);
            }
            ENDCG
        }

        Pass
        {
            Name "OUTLINE"
            Tags { "LightMode" = "Always" }
            Cull Front
            ZWrite [_ZWrite]
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            struct v2f { float4 pos : SV_POSITION; nointerpolation float4 color : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };
            v2f vert(KdAppData v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float yaw, valid, hidden;
                float3 p = KdVertex(v, yaw, valid, hidden);
                // LUTの行は輪郭線幅の最終値（元の値に合成済み）。行がなければMaterialの値。
                float width = KdLut(_KdRowsB.y, yaw, valid, _OutlineWidth.xxxx).x;
                float3 n = normalize(v.normal);
                o.pos = hidden > 0.5 || width <= 0 ? KD_HIDDEN_CLIP : UnityObjectToClipPos(float4(p + n * width, 1));
                o.color = KdLut(_KdRowsB.z, yaw, valid, _OutlineColor);
                o.color.a *= KdLut(_KdRowsA.y, yaw, valid, float4(1, 1, 1, 1)).x;
                return o;
            }
            float4 frag(v2f i) : SV_Target
            {
                if (_KdOpacityMode > 0.5) clip(i.color.a - KdBayer4(i.pos.xy));
                return i.color;
            }
            ENDCG
        }

        Pass
        {
            Name "SHADOWCASTER"
            Tags { "LightMode" = "ShadowCaster" }
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_shadowcaster
            #pragma multi_compile_instancing
            struct v2f { V2F_SHADOW_CASTER; UNITY_VERTEX_OUTPUT_STEREO };
            v2f vert(KdAppData v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float yaw, valid, hidden;
                v.vertex.xyz = KdVertex(v, yaw, valid, hidden);
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                if (hidden > 0.5) o.pos = KD_HIDDEN_CLIP;
                return o;
            }
            float4 frag(v2f i) : SV_Target { SHADOW_CASTER_FRAGMENT(i) }
            ENDCG
        }
    }
    Fallback Off
}
