// Kakudoll GPU Runtime の参照Shader（一般Unity・Built-in RP）。簡単なトゥーン陰影、輪郭線、影に、
// 形状（S1 + delta texture、Pitchの格子、法線差分）と外観LUT（可視性・不透明度・主色・影色・発光色・輪郭線の幅・色・表示、
// 陰影の境界・ぼかし・光の向き、深度オフセット、主・影・発光テクスチャの切り替えとcrossfade）を載せる。
// 既定値（LUTの行なし・_ShadeSoftness 0.125）では、v0.3までの参照Shaderと同じ式になる。
// lilToonへの組み込みは Runtime/Shaders/lilToon/（docs/product/LILTOON_INTEGRATION.md）。
Shader "Kakudoll/View-Dependent Toon"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Color ("Color", Color) = (1, 1, 1, 1)
        _ShadeTex ("Shade Texture", 2D) = "white" {}
        _ShadeColor ("Shade Color", Color) = (0.6, 0.55, 0.6, 1)
        _ShadeShift ("Shade Shift", Range(-1, 1)) = 0
        _ShadeSoftness ("Shade Softness", Range(0.001, 1)) = 0.125
        _EmissionMap ("Emission Map", 2D) = "white" {}
        _EmissionColor ("Emission", Color) = (0, 0, 0, 1)
        _OutlineWidth ("Outline Width", Range(0, 0.05)) = 0.004
        _OutlineColor ("Outline Color", Color) = (0.1, 0.08, 0.1, 1)
        _KdLightDirection ("Light Direction Override (xyz, w = weight)", Vector) = (0, 1, 0, 0)
        _KdDepthOffset ("Depth Offset (m)", Float) = 0
        [Enum(Blend,0,Dither,1)] _KdOpacityMode ("Opacity Mode", Float) = 0
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Src Blend", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst Blend", Float) = 0
        [Toggle] _ZWrite ("ZWrite", Float) = 1
        [HideInInspector] _KdMainTex1 ("Kakudoll Main 1", 2D) = "white" {}
        [HideInInspector] _KdMainTex2 ("Kakudoll Main 2", 2D) = "white" {}
        [HideInInspector] _KdMainTex3 ("Kakudoll Main 3", 2D) = "white" {}
        [HideInInspector] _KdShadeTex1 ("Kakudoll Shade 1", 2D) = "white" {}
        [HideInInspector] _KdShadeTex2 ("Kakudoll Shade 2", 2D) = "white" {}
        [HideInInspector] _KdShadeTex3 ("Kakudoll Shade 3", 2D) = "white" {}
        [HideInInspector] _KdEmissionTex1 ("Kakudoll Emission 1", 2D) = "white" {}
        [HideInInspector] _KdEmissionTex2 ("Kakudoll Emission 2", 2D) = "white" {}
        [HideInInspector] _KdEmissionTex3 ("Kakudoll Emission 3", 2D) = "white" {}
        [HideInInspector] _KdDelta ("Kakudoll Delta", 2D) = "black" {}
        [HideInInspector] _KdNormalDelta ("Kakudoll Normal Delta", 2D) = "black" {}
        [HideInInspector] _KdLut ("Kakudoll LUT", 2D) = "white" {}
        [HideInInspector] _KdGeometry ("Kakudoll Geometry", Float) = 0
        [HideInInspector] _KdGeometryLinear ("Kakudoll Linear Between Keys", Float) = 0
        [HideInInspector] _KdEnabled ("Kakudoll Enabled", Float) = 1
        [HideInInspector] _KdHeadSource ("Kakudoll Head Source", Float) = 0
        [HideInInspector] _KdIndexSource ("Kakudoll Index Source", Float) = 0
        // Properties にない値は、Materialをアセットとして保存すると失われる（NDMFのビルドで Yaw の列が0になっていた。W10 で発見）。
        [HideInInspector] _KdKeys0 ("Kakudoll Yaw Keys 0", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdKeys1 ("Kakudoll Yaw Keys 1", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdKeys2 ("Kakudoll Yaw Keys 2", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdKeys3 ("Kakudoll Yaw Keys 3", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdSupport ("Kakudoll Support", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdPitch ("Kakudoll Pitch", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdPitchKeys ("Kakudoll Pitch Keys", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdLayout ("Kakudoll Layout", Vector) = (1, 2, 0, 0)
        [HideInInspector] _KdLutSize ("Kakudoll LUT Size", Vector) = (1, 1, 1, 0)
        [HideInInspector] _KdRowsA ("Kakudoll Rows A", Vector) = (-1, -1, -1, -1)
        [HideInInspector] _KdRowsB ("Kakudoll Rows B", Vector) = (-1, -1, -1, -1)
        [HideInInspector] _KdRowsC ("Kakudoll Rows C", Vector) = (-1, -1, -1, -1)
        [HideInInspector] _KdRowsD ("Kakudoll Rows D", Vector) = (-1, -1, -1, -1)
        [HideInInspector] _KdTexBlend ("Kakudoll Texture Blend", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdHeadBind0 ("Kakudoll Head Bind 0", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdHeadBind1 ("Kakudoll Head Bind 1", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdHeadBind2 ("Kakudoll Head Bind 2", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdViewRotation ("Kakudoll View Rotation", Vector) = (0, 0, 0, 0)
        [HideInInspector] _KdViewOrigin ("Kakudoll View Origin", Vector) = (0, 0, 0, 0)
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

    sampler2D _MainTex, _ShadeTex, _EmissionMap;
    sampler2D _KdMainTex1, _KdMainTex2, _KdMainTex3;
    sampler2D _KdShadeTex1, _KdShadeTex2, _KdShadeTex3;
    sampler2D _KdEmissionTex1, _KdEmissionTex2, _KdEmissionTex3;
    float4 _MainTex_ST;
    float4 _Color, _ShadeColor, _EmissionColor, _OutlineColor, _KdLightDirection;
    float _ShadeShift, _ShadeSoftness, _OutlineWidth, _KdOpacityMode, _KdDepthOffset;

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

    // 形状（法線差分を含む）と可視性を適用する。hidden=1なら描かない。
    KdViewAngles KdVertex(inout KdAppData v, out float hidden)
    {
        KdViewAngles view = KdView();
        hidden = KdVisibleView(view) < 0.5 ? 1 : 0;
        float3 p = v.vertex.xyz;
        KdDeformView(p, v.normal, v.tangent, v.kdIndex, v.id, view);
        v.vertex.xyz = p;
        return view;
    }

    // 深度オフセットを適用したclip空間の位置（画面上の位置は変えない）。
    float4 KdClip(float3 positionOS, KdViewAngles view)
    {
        float offset = KdLutView(_KdRowsC.w, view, _KdDepthOffset.xxxx).x;
        float3 ws = mul(unity_ObjectToWorld, float4(positionOS, 1)).xyz;
        return UnityWorldToClipPos(KdDepthOffsetWS(ws, offset));
    }

    // 重み（元, 1, 2, 3）で4枚を混ぜる。重みが0の画像は読まない。
    float4 KdMix(float4 w, sampler2D t0, sampler2D t1, sampler2D t2, sampler2D t3, float2 uv)
    {
        float4 c = w.x > 0 ? w.x * tex2D(t0, uv) : 0;
        if (w.y > 0) c += w.y * tex2D(t1, uv);
        if (w.z > 0) c += w.z * tex2D(t2, uv);
        if (w.w > 0) c += w.w * tex2D(t3, uv);
        return c;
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
                nointerpolation float4 shading : TEXCOORD5;   // x 境界, y ぼかし
                nointerpolation float4 light : TEXCOORD6;     // xyz 光の向き, w 混ぜる割合
                nointerpolation float4 mainW : TEXCOORD7;
                nointerpolation float4 shadeW : TEXCOORD8;
                nointerpolation float4 emissionW : TEXCOORD9;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            v2f vert(KdAppData v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float hidden;
                KdViewAngles view = KdVertex(v, hidden);
                o.pos = hidden > 0.5 ? KD_HIDDEN_CLIP : KdClip(v.vertex.xyz, view);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.normalWS = UnityObjectToWorldNormal(v.normal);
                o.color = KdLutView(_KdRowsA.z, view, _Color);
                o.color.a *= KdLutView(_KdRowsA.y, view, float4(1, 1, 1, 1)).x;
                o.shade = KdLutView(_KdRowsA.w, view, _ShadeColor);
                o.emission = KdLutView(_KdRowsB.x, view, _EmissionColor);
                o.shading = float4(KdLutView(_KdRowsC.x, view, _ShadeShift.xxxx).x, KdLutView(_KdRowsC.y, view, _ShadeSoftness.xxxx).x, 0, 0);
                o.light = KdLutView(_KdRowsC.z, view, _KdLightDirection);
                o.mainW = KdTextureWeights(_KdRowsD.x, _KdTexBlend.x, view);
                o.shadeW = KdTextureWeights(_KdRowsD.y, _KdTexBlend.y, view);
                o.emissionW = KdTextureWeights(_KdRowsD.z, _KdTexBlend.z, view);
                return o;
            }
            float4 frag(v2f i) : SV_Target
            {
                float4 albedo = KdMix(i.mainW, _MainTex, _KdMainTex1, _KdMainTex2, _KdMainTex3, i.uv) * i.color;
                if (_KdOpacityMode > 0.5)
                {
                    clip(albedo.a - KdBayer4(i.pos.xy));
                    albedo.a = 1;
                }
                float3 l = normalize(_WorldSpaceLightPos0.xyz);
                if (i.light.w > 0 && dot(i.light.xyz, i.light.xyz) > 0) l = normalize(lerp(l, normalize(i.light.xyz), saturate(i.light.w)));
                float ndl = dot(normalize(i.normalWS), l);
                float lit = saturate((ndl - i.shading.x) / max(i.shading.y, 1e-4) + 0.5);
                float3 shade = i.shade.rgb * KdMix(i.shadeW, _ShadeTex, _KdShadeTex1, _KdShadeTex2, _KdShadeTex3, i.uv).rgb;
                float3 emission = i.emission.rgb * KdMix(i.emissionW, _EmissionMap, _KdEmissionTex1, _KdEmissionTex2, _KdEmissionTex3, i.uv).rgb;
                float3 rgb = albedo.rgb * lerp(shade, 1, lit) * _LightColor0.rgb + emission;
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
                float hidden;
                KdViewAngles view = KdVertex(v, hidden);
                // LUTの行は輪郭線幅の最終値（元の値に合成済み）。行がなければMaterialの値。輪郭線の表示（最近傍）が0なら描かない。
                float width = KdLutView(_KdRowsB.y, view, _OutlineWidth.xxxx).x;
                float outlineVisible = KdLutNearestView(_KdRowsB.w, view, 1);
                float3 n = normalize(v.normal);
                o.pos = hidden > 0.5 || width <= 0 || outlineVisible < 0.5 ? KD_HIDDEN_CLIP : KdClip(v.vertex.xyz + n * width, view);
                o.color = KdLutView(_KdRowsB.z, view, _OutlineColor);
                o.color.a *= KdLutView(_KdRowsA.y, view, float4(1, 1, 1, 1)).x;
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
                float hidden;
                KdVertex(v, hidden);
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
