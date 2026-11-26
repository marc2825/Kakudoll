// Kakudoll View-Dependent GPU Runtime（一般Unity向け）の頂点・外観フック。
// 形状: S1（‖normalOS‖ × Q × D/‖n_bind‖）+ S5（RGBAHalfのdelta texture、Load 2回）。Qと頭部の行列はC#（KakudollGpuRenderer）が毎フレーム渡す。
// 外観: Appearance LUT（行=適用先、列=Yaw 0〜360°の標本）。値は焼いた時点の元の値に対する最終値。
// Yawの展開・区間・smoothstepはVLat.Core YawKeyInterpolationと同じ規則。視点はCameraごと（VRではステレオの中点）。
#ifndef KAKUDOLL_VIEW_DEPENDENT_INCLUDED
#define KAKUDOLL_VIEW_DEPENDENT_INCLUDED

Texture2D<float4> _KdDelta;
Texture2D<float4> _KdLut;
SamplerState kd_linear_repeat_sampler;

float4x4 _KdHeadFromWorld;          // world -> Head local（Transform.InverseTransformPointと同じ）
float4 _KdQ0, _KdQ1, _KdQ2;         // Qの行（object <- head bind の直交部）
float4 _KdKeys0, _KdKeys1, _KdKeys2, _KdKeys3;
float4 _KdSupport;                  // x 支持開始, y 支持終了, z キー数, w 影響頂点数（compact）
float4 _KdLayout;                   // x タイル幅, y タイルあたりの行（キー数+2）
float _KdGeometry;                  // 1: このMaterialで形状を適用する
float4 _KdLutSize;                  // x Yaw標本数, y 行数
float4 _KdRowsA;                    // x 可視性, y 不透明度, z 主色, w 影色（-1: なし）
float4 _KdRowsB;                    // x 発光色, y 輪郭線幅, z 輪郭線色, w 予約（どの行も元の値に合成済みの最終値）
float _KdEnabled;                   // 0: すべて元のまま（C#が適用を止めたとき）

float3 KdViewCenterWS()
{
#if defined(USING_STEREO_MATRICES)
    return 0.5 * (unity_StereoWorldSpaceCameraPos[0] + unity_StereoWorldSpaceCameraPos[1]);
#else
    return _WorldSpaceCameraPos;
#endif
}

// 視点のYaw（度）。CPUのAngleEvaluatorと同じく、視点が頭部原点に重なるときだけvalid=0（すべて中立）。
// 真上・真下（x=z=0）はCPUのMath.Atan2(0,0)=0に合わせて0°とする。
float KdYaw(out float valid)
{
    float3 h = mul(_KdHeadFromWorld, float4(KdViewCenterWS(), 1)).xyz;
    valid = dot(h, h) > 1e-12 && _KdEnabled > 0.5 ? 1 : 0;
    return (h.x * h.x + h.z * h.z) > 0 ? degrees(atan2(h.x, h.z)) : 0;
}

float KdKey(int i)
{
    float4 v = i < 4 ? _KdKeys0 : (i < 8 ? _KdKeys1 : (i < 12 ? _KdKeys2 : _KdKeys3));
    int c = i & 3;
    return c == 0 ? v.x : (c == 1 ? v.y : (c == 2 ? v.z : v.w));
}

// 区間kはtextureの行kとk+1（行0と行キー数+1は中立）。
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

int2 KdTexel(uint c, int row)
{
    uint w = (uint)(_KdLayout.x + 0.5);
    uint tile = c / w;
    return int2((int)(c - tile * w), (int)(tile * (uint)(_KdLayout.y + 0.5)) + row);
}

// 影響頂点の番号（compact index）。並べ替えた Mesh では頂点ID、そうでなければUVチャンネルに書いた値。-1は対象外。
bool KdCompact(uint id, float4 indexUv, out uint c)
{
#if defined(KD_INDEX_VERTEXID)
    c = id;
    return id < (uint)(_KdSupport.w + 0.5);
#else
    c = (uint)max(indexUv.x, 0);
    return indexUv.x >= 0;
#endif
}

// 形状の差分を足したobject空間の位置。σは法線長（delta textureのA=1の頂点は接線長）。
float3 KdDeform(float3 positionOS, float3 normalOS, float4 tangentOS, float4 indexUv, uint id, float yaw, float valid)
{
    if (_KdGeometry < 0.5 || valid < 0.5) return positionOS;
    int k; float s; uint c;
    if (!KdInterval(yaw, k, s) || !KdCompact(id, indexUv, c)) return positionOS;
    int2 t = KdTexel(c, k);
    float4 a = _KdDelta.Load(int3(t, 0));
    float4 b = _KdDelta.Load(int3(t.x, t.y + 1, 0));
    float4 d = a + s * (b - a);
    float sigma = max(a.w, b.w) > 0.5 ? length(tangentOS.xyz) : length(normalOS);
    return positionOS + sigma * float3(dot(_KdQ0.xyz, d.xyz), dot(_KdQ1.xyz, d.xyz), dot(_KdQ2.xyz, d.xyz));
}

// LUTの値。行が負なら fallback。可視性は最近傍の標本（補間しない）。
float4 KdLut(float row, float yaw, float valid, float4 fallback)
{
    if (row < 0 || valid < 0.5) return fallback;
    float u = frac((yaw + 180.0) / 360.0);
    return _KdLut.SampleLevel(kd_linear_repeat_sampler, float2(u, (row + 0.5) / _KdLutSize.y), 0);
}

// 最近傍の標本（補間しない）。可視性の0/1を途中の値にしない。
float KdLutNearest(float row, float yaw, float valid, float fallback)
{
    if (row < 0 || valid < 0.5) return fallback;
    float n = _KdLutSize.x;
    int i = (int)floor(frac((yaw + 180.0) / 360.0) * n);
    i = clamp(i, 0, (int)n - 1);
    return _KdLut.Load(int3(i, (int)row, 0)).x;
}

float KdVisible(float yaw, float valid) { return KdLutNearest(_KdRowsA.x, yaw, valid, 1); }

// 非表示の頂点は視錐台の外へ置き、どのpass（影・輪郭線を含む）でもラスタライズしない。
#define KD_HIDDEN_CLIP float4(0, 0, -2, 1)

#endif
