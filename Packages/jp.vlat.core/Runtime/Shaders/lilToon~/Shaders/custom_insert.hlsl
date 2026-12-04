// Kakudoll View-Dependent: lilToonのカスタムShaderの関数（lil_common.hlslの後、各passのinclude前に挿入される）。
// lilToonのプロパティは、ここでマクロとして包み直す（宣言は済んでいて、使う箇所はこの後に展開される）。
// LUTの行がない（-1）ときは元の値をそのまま返すので、Kakudollの効果がない状態では元のlilToonと同じ値になる。
#define KD_INDEX_RUNTIME
#include "Packages/jp.vlat.core/Runtime/Shaders/KakudollViewDependent.cginc"

float _KdDepthOffset;

// その呼び出しの視点。頂点ではLIL_CUSTOM_VERTEX_OS、fragmentではBEFORE_UNPACK_V2F（custom.hlsl）で1回だけ計算し、
// 包み直したプロパティはこれを読む（プロパティを使う箇所ごとに行列の積・atan2・asinを計算し直さない）。
// どちらのフックも呼ばれないpass（lilToonのfakeshadow）では0のまま = 無効なので、元の値になる。
static KdViewAngles kdLilView = { 0, 0, 0 };
// この頂点を描かない（可視性の行、輪郭線のpassでは輪郭線の表示の行）。
static bool kdLilHidden = false;

void KdLilBeginFragment()
{
    kdLilView = KdView();
}

float4 KdLilIndexUv(float2 uv4, float2 uv5, float2 uv6, float2 uv7)
{
    int source = (int)(_KdIndexSource + 0.5);
    float2 uv = source == 1 ? uv5 : (source == 2 ? uv6 : (source == 3 ? uv7 : uv4));
    return float4(uv, 0, 0);
}

void KdLilVertexOS(inout float4 positionOS, inout float3 normalOS, inout float4 tangentOS,
    float2 uv4, float2 uv5, float2 uv6, float2 uv7, uint vertexID)
{
    kdLilView = KdView();
    float3 p = positionOS.xyz;
    KdDeformView(p, normalOS, tangentOS, KdLilIndexUv(uv4, uv5, uv6, uv7), vertexID, kdLilView);
    positionOS.xyz = p;
    bool hidden = KdVisibleView(kdLilView) < 0.5;
    #if defined(LIL_OUTLINE)
        hidden = hidden || KdLutNearestView(_KdRowsB.w, kdLilView, 1) < 0.5;
    #endif
    kdLilHidden = hidden;
    // 非表示: 全頂点を1点に集める（面積0の三角形はどのpassでも描かれない）。輪郭線の幅は0にする（KdLilOutlineWidth）。
    // 法線は変えない（0にするとlilToonの normalize(cross(n, t)) がNaNになる）。
    // furだけは幾何Shaderが殻を法線の向きに押し出すので、法線も0にする（furの殻はNaNの三角形として捨てられる。GPUに依存する）。
    if (hidden)
    {
        positionOS.xyz = 0;
        #if defined(LIL_FUR)
            normalOS = 0;
        #endif
    }
}

void KdLilVertexWS(inout lilVertexPositionInputs vertexInput)
{
    #if !defined(LIL_PASS_SHADOWCASTER) && !defined(LIL_PASS_META)
        float offset = KdLutView(_KdRowsC.w, kdLilView, _KdDepthOffset.xxxx).x;
        vertexInput.positionWS = KdDepthOffsetWS(vertexInput.positionWS, offset);
    #endif
}

float4 KdLilColor4(float row, float4 base)
{
    if (row < 0) return base;
    return KdLutView(row, kdLilView, base);
}

float KdLilFloat(float row, float base)
{
    if (row < 0) return base;
    return KdLutView(row, kdLilView, base.xxxx).x;
}

// 輪郭線の幅: 非表示の頂点では0（押し出さない）。
float KdLilOutlineWidth(float row, float base)
{
    if (kdLilHidden) return 0;
    return KdLilFloat(row, base);
}

// 主色: 色の行（row）と、不透明度の行（alphaに掛ける）。
float4 KdLilMainColor(float row, float4 base)
{
    if (row < 0 && _KdRowsA.y < 0) return base;
    float4 c = KdLutView(row, kdLilView, base);
    c.a *= KdLutView(_KdRowsA.y, kdLilView, float4(1, 1, 1, 1)).x;
    return c;
}

void KdLilMainTexture(inout lilFragData fd)
{
    if (_KdRowsD.x < 0) return;
    float4 w = KdTextureWeights(_KdRowsD.x, _KdTexBlend.x, kdLilView);
    if (w.x >= 1) return;
    float4 c = w.x > 0 ? w.x * fd.col : 0;
    if (w.y > 0) c += w.y * LIL_SAMPLE_2D(_KdMainTex1, sampler_MainTex, fd.uvMain);
    if (w.z > 0) c += w.z * LIL_SAMPLE_2D(_KdMainTex2, sampler_MainTex, fd.uvMain);
    if (w.w > 0) c += w.w * LIL_SAMPLE_2D(_KdMainTex3, sampler_MainTex, fd.uvMain);
    fd.col = c;
}

// lilToonのプロパティの包み直し。これより後のlilToonのコードは、視点に応じた値を読む。
// lilToonのビルド時最適化（VRChatのアバタービルド）は、アバター内で値が一定のプロパティを「#define 名前 定数」に置き換える。
// そのときは、元の定数を関数に写してから定義し直す（同名のマクロの中の名前は再展開されず、宣言のない名前になるため）。
// 置き換えられていない（uniformの）ときは、従来どおり同名のマクロで包む（宣言のないShaderの変種では使われないので展開されない）。
// 一覧と行のuniformは、Compilerの KakudollGpuCompiler.LilToonWrappedProperties と一致することを試験で確かめる。
#if defined(_Color)
    float4 KdOrig_Color() { return _Color; }
    #undef _Color
    #define _Color KdLilMainColor(_KdRowsA.z, KdOrig_Color())
#else
    #define _Color KdLilMainColor(_KdRowsA.z, _Color)
#endif
#if defined(_ShadowColor)
    float4 KdOrig_ShadowColor() { return _ShadowColor; }
    #undef _ShadowColor
    #define _ShadowColor KdLilColor4(_KdRowsA.w, KdOrig_ShadowColor())
#else
    #define _ShadowColor KdLilColor4(_KdRowsA.w, _ShadowColor)
#endif
#if defined(_EmissionColor)
    float4 KdOrig_EmissionColor() { return _EmissionColor; }
    #undef _EmissionColor
    #define _EmissionColor KdLilColor4(_KdRowsB.x, KdOrig_EmissionColor())
#else
    #define _EmissionColor KdLilColor4(_KdRowsB.x, _EmissionColor)
#endif
#if defined(_OutlineWidth)
    float KdOrig_OutlineWidth() { return _OutlineWidth; }
    #undef _OutlineWidth
    #define _OutlineWidth KdLilOutlineWidth(_KdRowsB.y, KdOrig_OutlineWidth())
#else
    #define _OutlineWidth KdLilOutlineWidth(_KdRowsB.y, _OutlineWidth)
#endif
#if defined(_OutlineColor)
    float4 KdOrig_OutlineColor() { return _OutlineColor; }
    #undef _OutlineColor
    #define _OutlineColor KdLilColor4(_KdRowsB.z, KdOrig_OutlineColor())
#else
    #define _OutlineColor KdLilColor4(_KdRowsB.z, _OutlineColor)
#endif
#if defined(_ShadowBorder)
    float KdOrig_ShadowBorder() { return _ShadowBorder; }
    #undef _ShadowBorder
    #define _ShadowBorder KdLilFloat(_KdRowsC.x, KdOrig_ShadowBorder())
#else
    #define _ShadowBorder KdLilFloat(_KdRowsC.x, _ShadowBorder)
#endif
#if defined(_ShadowBlur)
    float KdOrig_ShadowBlur() { return _ShadowBlur; }
    #undef _ShadowBlur
    #define _ShadowBlur KdLilFloat(_KdRowsC.y, KdOrig_ShadowBlur())
#else
    #define _ShadowBlur KdLilFloat(_KdRowsC.y, _ShadowBlur)
#endif
#if defined(_LightDirectionOverride)
    float4 KdOrig_LightDirectionOverride() { return _LightDirectionOverride; }
    #undef _LightDirectionOverride
    #define _LightDirectionOverride KdLilColor4(_KdRowsC.z, KdOrig_LightDirectionOverride())
#else
    #define _LightDirectionOverride KdLilColor4(_KdRowsC.z, _LightDirectionOverride)
#endif
