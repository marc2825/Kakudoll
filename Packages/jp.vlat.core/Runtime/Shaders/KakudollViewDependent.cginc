// Kakudoll View-Dependent GPU Runtime（一般Unity向け）の頂点・外観フック。Kakudoll Toonと、lilToonの拡張Shaderが共有する。
// 形状: S1（‖normalOS‖ × Q × D/‖n_bind‖）+ S5（RGBAHalfのdelta texture、Load 2回・Pitchの格子は4回）。Qと頭部の行列はC#（KakudollGpuRenderer）が毎フレーム渡す。
// 法線差分（v0.4）: 同じ配置のdelta textureで n += σ × Q × Δn/‖n_bind‖。σは編集前の法線（または接線）から取り、接線は新しい法線に直交させる（wは保つ）。
// 外観: Appearance LUT（行=適用先、列=Yaw 0〜360°の標本。Pitchを使う文書では各行がPitchの標本を縦に持つ）。値は焼いた時点の元の値に対する最終値。
// Yaw・Pitchの区間・smoothstepはVLat.Core ViewKeyGridと同じ規則。視点はCameraごと（VRではステレオの中点）。
#ifndef KAKUDOLL_VIEW_DEPENDENT_INCLUDED
#define KAKUDOLL_VIEW_DEPENDENT_INCLUDED

Texture2D<float4> _KdDelta;
Texture2D<float4> _KdNormalDelta;
Texture2D<float4> _KdLut;
SamplerState kd_linear_repeat_sampler;

float4x4 _KdHeadFromWorld;          // world -> Head local（Transform.InverseTransformPointと同じ）
float4 _KdQ0, _KdQ1, _KdQ2;         // Qの行（object <- head bind の直交部）
float4 _KdKeys0, _KdKeys1, _KdKeys2, _KdKeys3;   // Yawの列（格子でも段ごとに同じ）
float4 _KdSupport;                  // x Yaw支持開始, y Yaw支持終了, z Yawの列数, w 影響頂点数（compact）
float4 _KdPitch;                    // x Pitch支持開始, y Pitch支持終了, z Pitchの段数（0: Yawだけ）, w 法線差分あり(1)
float4 _KdPitchKeys;                // Pitchの段（最大4）
float4 _KdLayout;                   // x タイル幅, y 段あたりの行（列数+2）
float _KdGeometry;                  // 1: このMaterialで形状を適用する
float4 _KdLutSize;                  // x Yaw標本数, y 行数, z Pitch標本数（1: Yawだけ）
float4 _KdRowsA;                    // x 可視性, y 不透明度, z 主色, w 影色（-1: なし）
float4 _KdRowsB;                    // x 発光色, y 輪郭線幅, z 輪郭線色, w 輪郭線の表示
float4 _KdRowsC;                    // x 陰影の境界, y 陰影のぼかし, z 光の向き, w 深度オフセット
float4 _KdRowsD;                    // x 主テクスチャ, y 影テクスチャ, z 発光テクスチャ（重み: 元, 1, 2, 3）, w 予約
float4 _KdTexBlend;                 // x 主, y 影, z 発光: 1ならcrossfade（重みを補間）、0ならswitch（最近傍）
float _KdEnabled;                   // 0: すべて元のまま（C#が適用を止めたとき）
#if defined(KD_INDEX_RUNTIME)
float _KdIndexSource;               // 頂点番号の場所（0〜3: UV4〜UV7、4: 頂点ID）。キーワードを足せないlilToonの拡張版で使う
#endif

struct KdViewAngles
{
    float yaw;
    float pitch;
    float valid;
};

float3 KdViewCenterWS()
{
#if defined(USING_STEREO_MATRICES)
    return 0.5 * (unity_StereoWorldSpaceCameraPos[0] + unity_StereoWorldSpaceCameraPos[1]);
#else
    return _WorldSpaceCameraPos;
#endif
}

// 視点のYaw・Pitch（度）。CPUのAngleEvaluatorと同じく、視点が頭部原点に重なるときだけvalid=0（すべて中立）。
// 真上・真下（x=z=0）のYawはCPUのMath.Atan2(0,0)=0に合わせて0°とする。Pitchは視点が上で正。
KdViewAngles KdView()
{
    KdViewAngles v;
    float3 h = mul(_KdHeadFromWorld, float4(KdViewCenterWS(), 1)).xyz;
    float len2 = dot(h, h);
    v.valid = len2 > 1e-12 && _KdEnabled > 0.5 ? 1 : 0;
    v.yaw = (h.x * h.x + h.z * h.z) > 0 ? degrees(atan2(h.x, h.z)) : 0;
    v.pitch = len2 > 0 ? degrees(asin(clamp(h.y * rsqrt(len2), -1, 1))) : 0;
    return v;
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
    s = t * t * (3 - 2 * t);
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
    s = t * t * (3 - 2 * t);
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

// 段jのYaw補間した差分（posとnormal）。段が範囲外（中立）なら0。alphaは接線長をσにする頂点の印。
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

// 形状（と法線差分）を適用する。σは編集前の法線長（delta textureのA=1の頂点は接線長）。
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
    float sigma = d.w > 0.5 ? length(tangentOS.xyz) : length(normalOS);
    positionOS += sigma * float3(dot(_KdQ0.xyz, d.xyz), dot(_KdQ1.xyz, d.xyz), dot(_KdQ2.xyz, d.xyz));
    if (_KdPitch.w > 0.5 && dot(dn, dn) > 0)
    {
        normalOS += sigma * float3(dot(_KdQ0.xyz, dn), dot(_KdQ1.xyz, dn), dot(_KdQ2.xyz, dn));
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

// LUTの縦の座標（行rowのPitch標本の位置）。Pitchの標本jは -90 + 180 j/(P-1) 度。
float KdLutV(float row, float pitch)
{
    float p = max(_KdLutSize.z, 1);
    float pc = p > 1.5 ? clamp((pitch + 90.0) / 180.0 * (p - 1), 0, p - 1) : 0;
    return (row * p + pc + 0.5) / (_KdLutSize.y * p);
}

// LUTの値（YawとPitchでbilinear）。行が負なら fallback。
float4 KdLutView(float row, KdViewAngles v, float4 fallback)
{
    if (row < 0 || v.valid < 0.5) return fallback;
    float u = frac((v.yaw + 180.0) / 360.0);
    return _KdLut.SampleLevel(kd_linear_repeat_sampler, float2(u, KdLutV(row, v.pitch)), 0);
}

// 最近傍の標本（補間しない）。可視性の0/1・切り替えを途中の値にしない。
float4 KdLutNearestView4(float row, KdViewAngles v, float4 fallback)
{
    if (row < 0 || v.valid < 0.5) return fallback;
    float n = _KdLutSize.x;
    int i = clamp((int)floor(frac((v.yaw + 180.0) / 360.0) * n), 0, (int)n - 1);
    float p = max(_KdLutSize.z, 1);
    int j = p > 1.5 ? clamp((int)round((v.pitch + 90.0) / 180.0 * (p - 1)), 0, (int)p - 1) : 0;
    return _KdLut.Load(int3(i, (int)(row * p) + j, 0));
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
