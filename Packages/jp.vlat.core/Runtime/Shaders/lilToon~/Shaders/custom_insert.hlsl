// Kakudoll View-Dependent: lilToonのカスタムShaderの関数（lil_common.hlslの後、各passのinclude前に挿入される）。
// lilToonのプロパティは、ここでマクロとして包み直す（宣言は済んでいて、使う箇所はこの後に展開される）。
// LUTの行がない（-1）ときは元の値をそのまま返すので、Kakudollの効果がない状態では元のlilToonと同じ値になる。
#define KD_INDEX_RUNTIME
#include "Packages/jp.vlat.core/Runtime/Shaders/KakudollViewDependent.cginc"

float _KdDepthOffset;

float4 KdLilIndexUv(float2 uv4, float2 uv5, float2 uv6, float2 uv7)
{
    int source = (int)(_KdIndexSource + 0.5);
    float2 uv = source == 1 ? uv5 : (source == 2 ? uv6 : (source == 3 ? uv7 : uv4));
    return float4(uv, 0, 0);
}

void KdLilVertexOS(inout float4 positionOS, inout float3 normalOS, inout float4 tangentOS,
    float2 uv4, float2 uv5, float2 uv6, float2 uv7, uint vertexID)
{
    KdViewAngles view = KdView();
    float3 p = positionOS.xyz;
    KdDeformView(p, normalOS, tangentOS, KdLilIndexUv(uv4, uv5, uv6, uv7), vertexID, view);
    positionOS.xyz = p;
    // 非表示: 全頂点を1点に集め、法線も0にする（輪郭線の押し出しも0）。どのpassでも面積0になり描かれない。
    bool hidden = KdVisibleView(view) < 0.5;
    #if defined(LIL_OUTLINE)
        hidden = hidden || KdLutNearestView(_KdRowsB.w, view, 1) < 0.5;
    #endif
    if (hidden)
    {
        positionOS.xyz = 0;
        normalOS = 0;
    }
}

void KdLilVertexWS(inout lilVertexPositionInputs vertexInput)
{
    #if !defined(LIL_PASS_SHADOWCASTER) && !defined(LIL_PASS_META)
        KdViewAngles view = KdView();
        float offset = KdLutView(_KdRowsC.w, view, _KdDepthOffset.xxxx).x;
        vertexInput.positionWS = KdDepthOffsetWS(vertexInput.positionWS, offset);
    #endif
}

float4 KdLilColor4(float row, float4 base)
{
    if (row < 0) return base;
    return KdLutView(row, KdView(), base);
}

float KdLilFloat(float row, float base)
{
    if (row < 0) return base;
    return KdLutView(row, KdView(), base.xxxx).x;
}

// 主色: 色の行と、不透明度の行（alphaに掛ける）。
float4 KdLilMainColor(float4 base)
{
    if (_KdRowsA.z < 0 && _KdRowsA.y < 0) return base;
    KdViewAngles view = KdView();
    float4 c = KdLutView(_KdRowsA.z, view, base);
    c.a *= KdLutView(_KdRowsA.y, view, float4(1, 1, 1, 1)).x;
    return c;
}

void KdLilMainTexture(inout lilFragData fd)
{
    if (_KdRowsD.x < 0) return;
    float4 w = KdTextureWeights(_KdRowsD.x, _KdTexBlend.x, KdView());
    if (w.x >= 1) return;
    float4 c = w.x > 0 ? w.x * fd.col : 0;
    if (w.y > 0) c += w.y * LIL_SAMPLE_2D(_KdMainTex1, sampler_MainTex, fd.uvMain);
    if (w.z > 0) c += w.z * LIL_SAMPLE_2D(_KdMainTex2, sampler_MainTex, fd.uvMain);
    if (w.w > 0) c += w.w * LIL_SAMPLE_2D(_KdMainTex3, sampler_MainTex, fd.uvMain);
    fd.col = c;
}

// lilToonのプロパティの包み直し。これより後のlilToonのコードは、視点に応じた値を読む。
#define _Color KdLilMainColor(_Color)
#define _ShadowColor KdLilColor4(_KdRowsA.w, _ShadowColor)
#define _EmissionColor KdLilColor4(_KdRowsB.x, _EmissionColor)
#define _OutlineWidth KdLilFloat(_KdRowsB.y, _OutlineWidth)
#define _OutlineColor KdLilColor4(_KdRowsB.z, _OutlineColor)
#define _ShadowBorder KdLilFloat(_KdRowsC.x, _ShadowBorder)
#define _ShadowBlur KdLilFloat(_KdRowsC.y, _ShadowBlur)
#define _LightDirectionOverride KdLilColor4(_KdRowsC.z, _LightDirectionOverride)
