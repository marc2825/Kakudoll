// Kakudoll View-Dependent: lilToonの公式カスタムShader機構（lilToon本体は変更しない）のフック定義。
// 構成はlilToonの公式テンプレート（MIT、Copyright (c) 2020-present lilxyzw）に従う。
// このファイルはlilToonの各passの最初（HLSLINCLUDE）に読み込まれる。関数の本体はcustom_insert.hlsl（lil_common.hlslの後）。
// 中立（KakudollのLUTの行なし・形状なし）では、元のlilToonと同じ計算になる。

// Kakudollの差し替え主テクスチャ（重みで混ぜる。samplerは_MainTexのものを使う）。
#define LIL_CUSTOM_TEXTURES \
    TEXTURE2D(_KdMainTex1); \
    TEXTURE2D(_KdMainTex2); \
    TEXTURE2D(_KdMainTex3);

#define LIL_CUSTOM_PROPERTIES

// 形状（S1 + delta texture）には法線・接線・頂点番号（UV4〜7か頂点ID）が要る。
#define LIL_REQUIRE_APP_POSITION
#define LIL_REQUIRE_APP_NORMAL
#define LIL_REQUIRE_APP_TANGENT
#define LIL_REQUIRE_APP_TEXCOORD4
#define LIL_REQUIRE_APP_TEXCOORD5
#define LIL_REQUIRE_APP_TEXCOORD6
#define LIL_REQUIRE_APP_TEXCOORD7
#define LIL_REQUIRE_APP_VERTEXID

// 頂点のobject空間（全pass。輪郭線の押し出しはこの後なので、変形と法線差分が輪郭線にも効く）。
// appdataはpassのincludeで定義されるため、custom_insert.hlslの関数には各成分を渡す。
#define LIL_CUSTOM_VERTEX_OS \
    KdLilVertexOS(positionOS, input.normalOS, input.tangentOS, input.uv4, input.uv5, input.uv6, input.uv7, input.vertexID);

// 頂点のworld空間（深度オフセット。lilToonはこの後positionWSからclip空間の位置を計算し直す）。
#define LIL_CUSTOM_VERTEX_WS \
    KdLilVertexWS(vertexInput);

// fragmentの最初（v2fを読む前）に、視点を1回だけ計算する。包み直したプロパティはこの値を読む（custom_insert.hlsl）。
#define BEFORE_UNPACK_V2F \
    KdLilBeginFragment();

// 主テクスチャ: 元の取得の後に差し替え画像を重みで混ぜる（重みが元だけなら何もしない）。続きはlilToonの既定と同じ。
#define OVERRIDE_MAIN \
    LIL_GET_MAIN_TEX \
    KdLilMainTexture(fd); \
    LIL_APPLY_MAIN_TONECORRECTION \
    fd.col *= _Color;
