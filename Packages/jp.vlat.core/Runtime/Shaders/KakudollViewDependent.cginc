// Kakudoll View-Dependent GPU Runtime（一般Unity向け）の頂点・外観フック。Kakudoll Toonと、lilToonの拡張Shaderが共有する。
// 頭部の行列は2通り（_KdHeadSource）。0: world 行列を _VRChatContact_Transforms_KdHead[8] で受ける。一般UnityではC#（KakudollGpuRenderer）が
// 毎フレーム書き、Material Contacts（Write to Shaders）が同じ名前の配列を書く想定（VRChatクライアントでは未確認）。
// 1: 静的経路（VRChat向け、C#なし）。ビルドでRendererのrootBoneを頭部にし、描画のObject行列（unity_ObjectToWorld）を頭部の枠として使う。
// このObject行列は TRS(頭部の位置, 頭部の回転, 1) でスケールを持たない（Editor 280/280、VRChat Desktop P4 の H1・P1）ため、形状は S1（法線長）で運ぶ。
// 形状: delta textureのAが方式の番号。0: 行列（G = M⁻¹·H·B で差分を運ぶ。スケール・非一様スケールも厳密）、
// 1: S1・法線長（σ = ‖normalOS‖、Q = G / |det G|^(1/3)、texelは D/‖n_bind‖）、2: S1・接線長、
// 3・4: 局所枠（S2、skinning後の法線・接線の枠で運ぶ。4 は 2 Bone 用）。delta textureはRGBAHalf、Load 2回（Pitchの格子は4回）。
// 法線差分（v0.4）: 位置と同じ方式で n に足し、接線は新しい法線に直交させる（wは保つ）。
// 外観: Appearance LUT（論理行=適用先、列=Yaw 0〜360°の標本）。色・数値・ベクトルは元の値へのアフィン作用（M·b + N）で、実行中の元の値に追従する。
// Pitchは論理行ごとに持ち方を選ぶ（Yawだけ・解析・密）。header行に論理行ごとの位置と持ち方を置く。
// Yaw・Pitch の区間と補間は VLat.Core ViewKeyGrid と同じ規則。視点は描いている画像の投影中心（ステレオなら左右の中点）。
#ifndef KAKUDOLL_VIEW_DEPENDENT_INCLUDED
#define KAKUDOLL_VIEW_DEPENDENT_INCLUDED

Texture2D<float4> _KdDelta;
Texture2D<float4> _KdNormalDelta;
Texture2D<float4> _KdLut;
SamplerState kd_linear_repeat_sampler;

float4x4 _VRChatContact_Transforms_KdHead[9];   // [8]: 頭部のworld行列（Transform.localToWorldMatrix）。未設定（0）なら効果なし
float4 _KdHeadBind0, _KdHeadBind1, _KdHeadBind2; // 頭部Boneのbindpose（Meshのbindposes[頭部]）の線形部の行。Compilerが焼く
float4 _KdViewRotation;             // 視点の枠（頭部局所 → 視点の枠）の回転（四元数 xyzw）。0なら単位（頭部Boneの軸そのまま）
float4 _KdViewOrigin;               // 視点の原点（頭部局所、xyz）。0なら頭部Boneの原点
// VRChatのShaderのglobal（一般Unityでは未設定で0）。視点の選び方だけに使う。
float _VRChatMirrorMode;            // 0: 鏡でない、1: VRの鏡、2: Desktopの鏡
float _VRChatCameraMode;            // 0: 通常、1: VRの手持ちCamera、2: Desktopの手持ちCamera、3: スクリーンショット
float3 _VRChatMirrorCameraPos;      // 鏡の中の視点（VRでは左右の中点）
float4 _KdKeys0, _KdKeys1, _KdKeys2, _KdKeys3;   // Yawの列（格子でも段ごとに同じ）
float4 _KdSupport;                  // x Yaw支持開始, y Yaw支持終了, z Yawの列数, w 影響頂点数（compact）
float4 _KdPitch;                    // x Pitch支持開始, y Pitch支持終了, z Pitchの段数（0: Yawだけ）, w 法線差分あり(1)
float4 _KdPitchKeys;                // Pitchの段（最大4）
float4 _KdLayout;                   // x タイル幅, y 段あたりの行（列数+2）
float _KdGeometry;                  // 1: このMaterialで形状を適用する
float _KdGeometryLinear;            // 1: 形状の実キー同士の間だけ直線で補間する
float4 _KdLutSize;                  // x Yaw標本数, y 高さ（texelの行）, z headerの行数, w 論理行の数
float4 _KdRowsA;                    // x 可視性, y 不透明度, z 主色, w 影色（-1: なし）
float4 _KdRowsB;                    // x 発光色, y 輪郭線幅, z 輪郭線色, w 輪郭線の表示
float4 _KdRowsC;                    // x 陰影の境界, y 陰影のぼかし, z 光の向き, w 深度オフセット
float4 _KdRowsD;                    // x 主テクスチャ, y 影テクスチャ, z 発光テクスチャ（重み: 元, 1, 2, 3）, w 予約
float4 _KdTexBlend;                 // x 主, y 影, z 発光: 1ならcrossfade（重みを補間）、0ならswitch（最近傍）
float _KdEnabled;                   // 0: すべて元のまま（C#が適用を止めたとき）
float _KdHeadSource;                // 1: 頭部の行列は描画のObject行列（静的経路、rootBone = 頭部）。0: _VRChatContact_Transforms_KdHead[8]
#if defined(KD_INDEX_RUNTIME)
float _KdIndexSource;               // 頂点番号の場所（0〜3: UV4〜UV7、4: 頂点ID）。キーワードを足せないlilToonの拡張版で使う
#endif

struct KdViewAngles
{
    float yaw;
    float pitch;
    float valid;
};

// 評価に使う視点: いま描いている画像の投影中心。ただしステレオの片方なら左右の中点（左右で別々に評価すると奥行きが歪む）。
// VRの鏡（mirror 1）は左右の目ごとにmonoのpassで描かれるため、VRChatが渡す中点（_VRChatMirrorCameraPos）を使う。
// 撮影Camera・スクリーンショット（camera ≠ 0）はmonoの画像なので、鏡の中でもそのpassの投影中心が正しい（鏡と撮影のflagが同時でも止めない）。
float3 KdViewCenterWS()
{
#if defined(USING_STEREO_MATRICES)
    return 0.5 * (unity_StereoWorldSpaceCameraPos[0] + unity_StereoWorldSpaceCameraPos[1]);
#else
    if (_VRChatMirrorMode > 0.5 && _VRChatMirrorMode < 1.5 && _VRChatCameraMode < 0.5 && dot(_VRChatMirrorCameraPos, _VRChatMirrorCameraPos) > 0)
        return _VRChatMirrorCameraPos;
    return _WorldSpaceCameraPos;
#endif
}

// 静的経路は行列にスケールがないため、Compiler が _KdViewOrigin を 0 にする。
float4x4 KdHeadMatrix() { return _KdHeadSource > 0.5 ? unity_ObjectToWorld : _VRChatContact_Transforms_KdHead[8]; }

// 視点の枠の回転（四元数）。全成分0なら単位として扱う（値のないMaterialでも頭部Boneの軸のまま）。
float3 KdRotateView(float3 v)
{
    float4 q = _KdViewRotation;
    if (dot(q, q) < 1e-12) return v;
    q *= rsqrt(dot(q, q));
    float3 t = 2 * cross(q.xyz, v);
    return v + q.w * t + cross(q.xyz, t);
}

// 視点のYaw・Pitch（度）。頭部局所の視点の位置 L⁻¹(c − o) の向きを、余因子（列の外積）で求める（割り算なし、スケール → 0 でも安全）。
// CPUの Transform.InverseTransformPoint と同じ向き（非一様スケールの頭部でも一致する）。
// 視点が頭部原点に重なるときと、頭部の行列が届いていない・潰れている（det ≈ 0）ときは valid=0（すべて中立）。
// 真上・真下（x=z=0）のYawはCPUのMath.Atan2(0,0)=0に合わせて0°とする。Pitchは視点が上で正。
KdViewAngles KdView()
{
    KdViewAngles v;
    float4x4 H = KdHeadMatrix();
    float3 c0 = H._m00_m10_m20, c1 = H._m01_m11_m21, c2 = H._m02_m12_m22;
    float3 r0 = cross(c1, c2), r1 = cross(c2, c0), r2 = cross(c0, c1);   // 行: det × L⁻¹ の行
    float det = dot(c0, r0);
    float3 d = KdViewCenterWS() - mul(H, float4(_KdViewOrigin.xyz, 1)).xyz;
    float3 h = KdRotateView(float3(dot(r0, d), dot(r1, d), dot(r2, d)) * (det < 0 ? -1.0 : 1.0));
    float len2 = dot(h, h);
    // |L⁻¹(c − o)|² > 1e-12 と同じ（hは|det|倍）。
    v.valid = abs(det) > 1e-30 && len2 > 1e-12 * det * det && _KdEnabled > 0.5 ? 1 : 0;
    v.yaw = (h.x * h.x + h.z * h.z) > 0 ? degrees(atan2(h.x, h.z)) : 0;
    v.pitch = len2 > 0 ? degrees(asin(clamp(h.y * rsqrt(len2), -1, 1))) : 0;
    return v;
}

// 頭部剛体の頂点の差分を object 空間へ運ぶ線形変換 G = M⁻¹·H·B（M: object → world、H: 頭部のworld行列、B: 頭部のbindpose）。
// 静的経路では H = M なので G = B（丸めを避けて直接返す）。スケールはskinning後の法線の長さ（S1のσ）が運ぶ。
float3x3 KdHeadG()
{
    float3x3 bind = float3x3(_KdHeadBind0.xyz, _KdHeadBind1.xyz, _KdHeadBind2.xyz);
    if (_KdHeadSource > 0.5) return bind;
    return mul((float3x3)unity_WorldToObject, mul((float3x3)KdHeadMatrix(), bind));
}

// 従来のAPI（Yawだけ）。
float KdYaw(out float valid)
{
    KdViewAngles v = KdView();
    valid = v.valid;
    return v.yaw;
}

float KdKey(int i)
{
    float4 v = i < 4 ? _KdKeys0 : (i < 8 ? _KdKeys1 : (i < 12 ? _KdKeys2 : _KdKeys3));
    int c = i & 3;
    return c == 0 ? v.x : (c == 1 ? v.y : (c == 2 ? v.z : v.w));
}

float KdPitchKey(int j)
{
    return j == 0 ? _KdPitchKeys.x : (j == 1 ? _KdPitchKeys.y : (j == 2 ? _KdPitchKeys.z : _KdPitchKeys.w));
}

// 区間 0 と keyCount は両端の中立への遷移。直線補間を指定した場合もここは smoothstep。
float KdIntervalWeight(float t, int interval, int keyCount, bool linearBetweenKeys)
{
    return linearBetweenKeys && interval > 0 && interval < keyCount ? t : t * t * (3 - 2 * t);
}

// Yawの区間kは段の中の行kとk+1（行0と行 列数+1 は中立）。
bool KdInterval(float yaw, out int k, out float s)
{
    float start = _KdSupport.x, end = _KdSupport.y;
    int keys = (int)(_KdSupport.z + 0.5);
    float offset = fmod(fmod(yaw, 360.0) - start, 360.0);
    if (offset < 0) offset += 360.0;
    float a = start + offset;
    k = 0; s = 0;
    if (keys < 1 || a <= start || a >= end) return false;
    float lo = start, hi = KdKey(0);
    k = keys;
    [loop] for (int i = 0; i < keys; i++)
    {
        hi = KdKey(i);
        if (a <= hi) { k = i; break; }
        lo = hi;
    }
    if (k == keys) { lo = KdKey(keys - 1); hi = end; }
    float t = (a - lo) / (hi - lo);
    s = KdIntervalWeight(t, k, keys, _KdGeometryLinear > 0.5);
    return true;
}

// Pitchの区間。段ja・jbの間で、jbへの重みs。-1と段数は中立（差分0）。Yawだけの文書では段0の重み1。
bool KdPitchInterval(float pitch, out int ja, out int jb, out float s)
{
    int levels = (int)(_KdPitch.z + 0.5);
    ja = 0; jb = 0; s = 0;
    if (levels < 1) return true;
    float start = _KdPitch.x, end = _KdPitch.y;
    if (pitch <= start || pitch >= end) return false;
    float lo = start;
    ja = levels - 1; jb = levels;
    float hi = end;
    [loop] for (int j = 0; j < levels; j++)
    {
        float key = KdPitchKey(j);
        if (pitch <= key) { ja = j - 1; jb = j; hi = key; break; }
        lo = key;
    }
    float t = (pitch - lo) / (hi - lo);
    s = KdIntervalWeight(t, jb, levels, _KdGeometryLinear > 0.5);
    return true;
}

int2 KdTexel(uint c, int row)
{
    uint w = (uint)(_KdLayout.x + 0.5);
    uint tile = c / w;
    uint levels = (uint)max(_KdPitch.z + 0.5, 1);
    return int2((int)(c - tile * w), (int)(tile * (uint)(_KdLayout.y + 0.5) * levels) + row);
}

// 影響頂点の番号（compact index）。並べ替えた Mesh では頂点ID、そうでなければUVチャンネルに書いた値。-1は対象外。
bool KdCompact(uint id, float4 indexUv, out uint c)
{
#if defined(KD_INDEX_RUNTIME)
    if (_KdIndexSource > 3.5)
    {
        c = id;
        return id < (uint)(_KdSupport.w + 0.5);
    }
    c = (uint)max(indexUv.x, 0);
    return indexUv.x >= 0;
#elif defined(KD_INDEX_VERTEXID)
    c = id;
    return id < (uint)(_KdSupport.w + 0.5);
#else
    c = (uint)max(indexUv.x, 0);
    return indexUv.x >= 0;
#endif
}

// 段jのYaw補間した差分（posとnormal）。段が範囲外（中立）なら0。alphaは方式の番号（中立の行は0なので max で取る）。
void KdLevel(uint c, int j, int k, float sy, out float4 pos, out float3 nrm)
{
    pos = 0; nrm = 0;
    int levels = (int)max(_KdPitch.z + 0.5, 1);
    if (j < 0 || j >= levels) return;
    int rows = (int)(_KdLayout.y + 0.5);
    int2 t = KdTexel(c, j * rows + k);
    float4 a = _KdDelta.Load(int3(t, 0));
    float4 b = _KdDelta.Load(int3(t.x, t.y + 1, 0));
    pos = float4(a.xyz + sy * (b.xyz - a.xyz), max(a.w, b.w));
    if (_KdPitch.w > 0.5)
    {
        float3 na = _KdNormalDelta.Load(int3(t, 0)).xyz;
        float3 nb = _KdNormalDelta.Load(int3(t.x, t.y + 1, 0)).xyz;
        nrm = na + sy * (nb - na);
    }
}

// 差分（位置または法線、bind-mesh-local）を object 空間へ運ぶ。method: 0 行列、1 S1・法線長、2 S1・接線長、3・4 局所枠。
// σ・n・tは編集前（法線差分を足す前）のskinning後の値。
// 局所枠: δ = α t′ + γ n′ + β′ b′/s′（b′ = n′ × t′）。3 は s′ = √‖b′‖、4 は [n′ t′] の最小特異値。
// 静止姿勢（skinningが相似変換）で厳密。枠が潰れる（‖b′‖ → 0、Head Chop・スケール0）ときはβの項を捨て、NaNを出さない。
float3 KdCarry(float3 d, float method, float3x3 G, float sigma, float3 n, float3 t)
{
    if (method < 0.5) return mul(G, d);
    if (method > 2.5)
    {
        float3 b = cross(n, t);
        float b2 = dot(b, b);
        float3 delta = d.x * t + d.y * n;
        if (b2 <= 1e-30) return delta;
        if (method < 3.5) return delta + d.z * (b * pow(b2, -0.25));

        // 2 Bone。外積方向の長さに [n t] の最大特異値を使う。直交等長の bind 枠では
        // 相対回転の軸にかかわらず、外積方向の成分に対する誤差率が 1 − ρ になる。
        float nn = dot(n, n), tt = dot(t, t);
        float maxSquared = 0.5 * (nn + tt + length(float2(nn - tt, 2 * dot(n, t))));
        // 2 本が逆向きに近づき枠が潰れたときは、σ_min に σ_max / 2 の下限を置き、外積の項を連続的に 0 へ戻す。
        float invMin = sqrt(maxSquared / max(b2, 0.25 * maxSquared * maxSquared));
        return delta + d.z * (b * invMin);
    }
    float c = pow(abs(determinant(G)), 1.0 / 3.0);
    return c > 0 ? sigma * mul(G, d) / c : 0;
}

// 形状（と法線差分）を適用する。
void KdDeformView(inout float3 positionOS, inout float3 normalOS, inout float4 tangentOS, float4 indexUv, uint id, KdViewAngles v)
{
    if (_KdGeometry < 0.5 || v.valid < 0.5) return;
    int k; float sy; uint c; int ja, jb; float sp;
    if (!KdInterval(v.yaw, k, sy) || !KdCompact(id, indexUv, c) || !KdPitchInterval(v.pitch, ja, jb, sp)) return;
    float4 pa, pb; float3 na, nb;
    KdLevel(c, ja, k, sy, pa, na);
    float4 d = pa;
    float3 dn = na;
    if (_KdPitch.z > 0.5)
    {
        KdLevel(c, jb, k, sy, pb, nb);
        d = float4(pa.xyz + sp * (pb.xyz - pa.xyz), max(pa.w, pb.w));
        dn = na + sp * (nb - na);
    }
    float3x3 G = KdHeadG();
    float3 n0 = normalOS, t0 = tangentOS.xyz;
    float sigma = d.w > 1.5 ? length(t0) : length(n0);
    positionOS += KdCarry(d.xyz, d.w, G, sigma, n0, t0);
    if (_KdPitch.w > 0.5 && dot(dn, dn) > 0)
    {
        normalOS += KdCarry(dn, d.w, G, sigma, n0, t0);
        float3 nn = normalize(normalOS);
        float tl = length(tangentOS.xyz);
        float3 to = tangentOS.xyz - nn * dot(nn, tangentOS.xyz);
        if (dot(to, to) > 1e-12 && tl > 0) tangentOS.xyz = normalize(to) * tl;
    }
}

// 従来のAPI（位置だけ、Yawだけの視点）。
float3 KdDeform(float3 positionOS, float3 normalOS, float4 tangentOS, float4 indexUv, uint id, float yaw, float valid)
{
    KdViewAngles v = KdView();
    v.yaw = yaw;
    v.valid = valid;
    float3 p = positionOS, n = normalOS;
    float4 t = tangentOS;
    KdDeformView(p, n, t, indexUv, id, v);
    return p;
}

// ---- Appearance LUT ----
// 先頭の header 行に、論理行ごとに 4 texel: t0 (先頭の行 = x·256 + y, 持ち方, 段の数か標本数), t1 (Pitchの支持区間の開始・終了, アフィン, sRGBで作用),
// t2 (Pitchの段 4 つ), t3 (焼いた時点の元の値。試験・診断用)。
// 持ち方: 0 = Yawだけ（1行）、1 = 解析（両端の中立 + 段。段数の符号が負なら段の間は直線）、2 = 密（Pitchの標本の行、bilinear）。
// アフィンの行（色・数値・ベクトル）は係数 M のブロックと切片 N のブロックを続けて持ち、最終値 = M·元の値 + N（元の値は実行中のMaterialの値）。
// sRGBで作用させる行（Linearの色空間の色）は、元の値を sRGB に直して作用させ、linear に戻す（キーの値は sRGB の数値で定義されている）。
// アフィンでない行（不透明度の係数・crossfadeの重み）は値そのもの。最近傍の行（可視性・switch）は KdLutNearestView4。

struct KdLutRowInfo
{
    float start;        // 最初のブロックの先頭のtexel行
    float kind;         // 0 Yawだけ、1 解析、2 密
    float count;        // 解析: 段の数、密: Pitchの標本数
    bool linearPitch;
    float pitchStart, pitchEnd;
    float affine;       // 1: M と N のブロック
    float convert;      // 1: sRGBで作用させる
    float4 pitchKeys;
    float4 baked;       // 焼いた時点の元の値（sRGBの数値）
};

float4 KdLutHeader(float row, uint j)
{
    uint w = (uint)(_KdLutSize.x + 0.5);
    uint i = (uint)(row + 0.5) * 4 + j;
    return _KdLut.Load(int3(i % w, i / w, 0));
}

KdLutRowInfo KdLutRow(float row)
{
    float4 t0 = KdLutHeader(row, 0), t1 = KdLutHeader(row, 1);
    KdLutRowInfo r;
    r.start = t0.x * 256 + t0.y;
    r.kind = t0.z;
    r.count = abs(t0.w);
    r.linearPitch = t0.w < 0;
    r.pitchStart = t1.x; r.pitchEnd = t1.y;
    r.affine = t1.z; r.convert = t1.w;
    r.pitchKeys = KdLutHeader(row, 2);
    r.baked = KdLutHeader(row, 3);
    return r;
}

float KdLutBlockRows(KdLutRowInfo r) { return r.kind < 0.5 ? 1 : (r.kind < 1.5 ? r.count + 2 : r.count); }

float4 KdLutAt(float physicalRow, float u)
{
    return _KdLut.SampleLevel(kd_linear_repeat_sampler, float2(u, (physicalRow + 0.5) / _KdLutSize.y), 0);
}

float KdLutKey(float4 keys, int j) { return j == 0 ? keys.x : (j == 1 ? keys.y : (j == 2 ? keys.z : keys.w)); }

// 論理行のブロック（0: 値か係数M、1: 切片N）を、視点のYaw（bilinear）とPitch（持ち方ごと）で読む。
float4 KdLutBlock(KdLutRowInfo r, float block, KdViewAngles v)
{
    float u = frac((v.yaw + 180.0) / 360.0);
    float base = r.start + block * KdLutBlockRows(r);
    if (r.kind < 0.5) return KdLutAt(base, u);
    if (r.kind < 1.5)
    {
        // 解析: 行0 = 支持区間の開始（中立）、行 j+1 = 段 j、行 L+1 = 支持区間の終了（中立）。
        int levels = (int)(r.count + 0.5);
        if (v.pitch <= r.pitchStart) return KdLutAt(base, u);
        if (v.pitch >= r.pitchEnd) return KdLutAt(base + levels + 1, u);
        int ia = levels;
        float lo = levels > 0 ? KdLutKey(r.pitchKeys, levels - 1) : r.pitchStart, hi = r.pitchEnd;
        float previous = r.pitchStart;
        [loop] for (int j = 0; j < levels; j++)
        {
            float key = KdLutKey(r.pitchKeys, j);
            if (v.pitch <= key) { ia = j; lo = previous; hi = key; break; }
            previous = key;
        }
        float t = (v.pitch - lo) / (hi - lo);
        float s = KdIntervalWeight(t, ia, levels, r.linearPitch);
        return lerp(KdLutAt(base + ia, u), KdLutAt(base + ia + 1, u), s);
    }
    // 密: Pitchの標本（−90〜90°、両端を含む等間隔）を縦の bilinear で。
    float pc = clamp((v.pitch + 90.0) / 180.0 * (r.count - 1), 0, r.count - 1);
    return _KdLut.SampleLevel(kd_linear_repeat_sampler, float2(u, (base + pc + 0.5) / _KdLutSize.y), 0);
}

// sRGB ↔ linear（UnityのColor.linear・gammaと同じ区分の式。負の値は符号を保つ）。
float3 KdLinearToSrgb(float3 c)
{
    float3 a = abs(c);
    float3 g = a <= 0.0031308 ? a * 12.92 : 1.055 * pow(a, 1.0 / 2.4) - 0.055;
    return c < 0 ? -g : g;
}

float3 KdSrgbToLinear(float3 c)
{
    float3 a = abs(c);
    float3 l = a <= 0.04045 ? a / 12.92 : pow((a + 0.055) / 1.055, 2.4);
    return c < 0 ? -l : l;
}

// M·b + N（sRGBで作用させる行は、b を sRGB に直してから作用させ、結果を linear に戻す）。
float4 KdLutAffine(KdLutRowInfo r, KdViewAngles v, float4 b)
{
    float4 m = KdLutBlock(r, 0, v), n = KdLutBlock(r, 1, v);
#if !defined(UNITY_COLORSPACE_GAMMA)
    if (r.convert > 0.5)
    {
        b.rgb = KdLinearToSrgb(b.rgb);
        float4 o = m * b + n;
        o.rgb = KdSrgbToLinear(o.rgb);
        return o;
    }
#endif
    return m * b + n;
}

// LUTの値。アフィンの行は実行中の元の値 base に作用させた最終値、アフィンでない行は値そのもの。行が負・視点が無効なら base。
float4 KdLutView(float row, KdViewAngles v, float4 base)
{
    if (row < 0 || v.valid < 0.5) return base;
    KdLutRowInfo r = KdLutRow(row);
    return r.affine > 0.5 ? KdLutAffine(r, v, base) : KdLutBlock(r, 0, v);
}

// 焼いた時点の元の値に作用させた最終値（試験・診断用。製品のShaderは KdLutView で実行中の値を使う）。sRGBで作用させる行は linear で返す。
float4 KdLutBaked(float row, KdViewAngles v, float4 fallback)
{
    if (row < 0 || v.valid < 0.5) return fallback;
    KdLutRowInfo r = KdLutRow(row);
    if (r.affine < 0.5) return KdLutBlock(r, 0, v);
    float4 b = r.baked;
#if !defined(UNITY_COLORSPACE_GAMMA)
    if (r.convert > 0.5) b.rgb = KdSrgbToLinear(b.rgb);
#endif
    return KdLutAffine(r, v, b);
}

// 最近傍の標本（補間しない）。可視性の0/1・切り替えを途中の値にしない。
float4 KdLutNearestView4(float row, KdViewAngles v, float4 fallback)
{
    if (row < 0 || v.valid < 0.5) return fallback;
    KdLutRowInfo r = KdLutRow(row);
    float n = _KdLutSize.x;
    int i = clamp((int)floor(frac((v.yaw + 180.0) / 360.0) * n), 0, (int)n - 1);
    int j = r.kind > 1.5 ? clamp((int)round((v.pitch + 90.0) / 180.0 * (r.count - 1)), 0, (int)r.count - 1) : 0;
    return _KdLut.Load(int3(i, (int)(r.start + 0.5) + j, 0));
}

float KdLutNearestView(float row, KdViewAngles v, float fallback)
{
    return KdLutNearestView4(row, v, fallback.xxxx).x;
}

// 従来のAPI（Yawだけ）。Pitchは今の視点から取る。
float4 KdLut(float row, float yaw, float valid, float4 fallback)
{
    KdViewAngles v = KdView();
    v.yaw = yaw;
    v.valid = valid;
    return KdLutView(row, v, fallback);
}

float KdLutNearest(float row, float yaw, float valid, float fallback)
{
    KdViewAngles v = KdView();
    v.yaw = yaw;
    v.valid = valid;
    return KdLutNearestView(row, v, fallback);
}

float KdVisibleView(KdViewAngles v) { return KdLutNearestView(_KdRowsA.x, v, 1); }

float KdVisible(float yaw, float valid) { return KdLutNearest(_KdRowsA.x, yaw, valid, 1); }

// テクスチャの重み（元, 差し替え1, 2, 3）。crossfadeは補間した重み、switchは最近傍（1つだけ1）。行がなければ元だけ。
float4 KdTextureWeights(float row, float crossfade, KdViewAngles v)
{
    if (row < 0 || v.valid < 0.5) return float4(1, 0, 0, 0);
    return crossfade > 0.5 ? KdLutView(row, v, float4(1, 0, 0, 0)) : KdLutNearestView4(row, v, float4(1, 0, 0, 0));
}

// 深度オフセット: World空間の位置を、視点へ向かう線の上で近づける。画面上の位置は変わらず、深度テストの結果だけが変わる。
float3 KdDepthOffsetWS(float3 positionWS, float offset)
{
    if (offset == 0) return positionWS;
    float3 toCamera = _WorldSpaceCameraPos - positionWS;
    float distance = length(toCamera);
    if (distance <= 1e-6) return positionWS;
    return positionWS + toCamera * (min(offset, distance * 0.999) / distance);
}

// 非表示の頂点は視錐台の外へ置き、どのpass（影・輪郭線を含む）でもラスタライズしない。
#define KD_HIDDEN_CLIP float4(0, 0, -2, 1)

#endif
