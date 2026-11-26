// Keyform GPU minimal experiment: view-dependent vertex delta applied AFTER skinning (experiment code, not product).
// The Yaw evaluation mirrors VLat.Core YawKeyformEvaluator (support unwrap, smoothstep, virtual zero keys).
#ifndef KEYFORM_GPU_MIN_CORE_INCLUDED
#define KEYFORM_GPU_MIN_CORE_INCLUDED

Texture2D<float4> _KdDelta;
SamplerState kd_linear_clamp_sampler;

float4 _KdFrameRow0, _KdFrameRow1, _KdFrameRow2; // rest calibration: object -> canonical head frame (S1 measurement)
float4 _KdKeys0, _KdKeys1, _KdKeys2, _KdKeys3;    // key yaws (unwrapped, ascending), up to 16
float4 _KdSupport;  // x supportStart, y supportEnd, z key count, w affected (compact) count
float4 _KdLayout;   // x tile width, y rows per tile (keys + 2), z texture width, w texture height
float _KdMethod;    // 0 off, 1 S1 (|n'| scale), 2 constant scale, 3 S2, 4 TBN (+scale), 5 S3 transport
float _KdFetch;     // 0 two Loads + lerp, 1 one bilinear sample
float _KdIndexMode; // 0 vertex id (dense), 1 uv3.x compact index, 2 vertex id < affected (reordered mesh)
float _KdConstScale;

float KdKey(int i)
{
    float4 v = i < 4 ? _KdKeys0 : (i < 8 ? _KdKeys1 : (i < 12 ? _KdKeys2 : _KdKeys3));
    int c = i & 3;
    return c == 0 ? v.x : (c == 1 ? v.y : (c == 2 ? v.z : v.w));
}

float3 KdViewCenterWS()
{
#if defined(USING_STEREO_MATRICES)
    return 0.5 * (unity_StereoWorldSpaceCameraPos[0] + unity_StereoWorldSpaceCameraPos[1]);
#else
    return _WorldSpaceCameraPos;
#endif
}

float KdYaw(out float valid)
{
    float4 c = mul(unity_WorldToObject, float4(KdViewCenterWS(), 1));
    float3 h = float3(dot(_KdFrameRow0, c), dot(_KdFrameRow1, c), dot(_KdFrameRow2, c));
    valid = dot(h, h) > 1e-12 ? 1 : 0;
    return degrees(atan2(h.x, h.z));
}

// Interval k uses texture rows k and k+1 (row 0 and row keys+1 are the virtual zero keys).
bool KdInterval(float yaw, out int k, out float s)
{
    float start = _KdSupport.x, end = _KdSupport.y;
    int keys = (int)(_KdSupport.z + 0.5);
    float offset = fmod(fmod(yaw, 360.0) - start, 360.0);
    if (offset < 0) offset += 360.0;
    float a = start + offset;
    k = 0; s = 0;
    if (a <= start || a >= end) return false;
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

float4 KdFetch(uint c, int k, float s)
{
    int2 t = KdTexel(c, k);
    if (_KdFetch < 0.5)
    {
        float4 a = _KdDelta.Load(int3(t, 0));
        float4 b = _KdDelta.Load(int3(t.x, t.y + 1, 0));
        return a + s * (b - a);
    }
    float2 uv = float2((t.x + 0.5) / _KdLayout.z, (t.y + 0.5 + s) / _KdLayout.w);
    return _KdDelta.SampleLevel(kd_linear_clamp_sampler, uv, 0);
}

bool KdCompact(uint id, float4 uv3, out uint c)
{
    c = id;
    if (_KdIndexMode > 1.5) return id < (uint)(_KdSupport.w + 0.5);
    if (_KdIndexMode > 0.5) { c = (uint)max(uv3.x, 0); return uv3.x >= 0; }
    return true;
}

// Returns the object-space position after the Keyform delta. valid: 0 when the view direction is undefined.
float3 KdDeform(float3 positionOS, float3 normalOS, float4 tangentOS, float4 uv3, uint id, out float collapsed)
{
    collapsed = 0;
#if defined(KD_OFF)
    return positionOS;
#else
    if (_KdMethod < 0.5) return positionOS;
    float valid;
    float yaw = KdYaw(valid);
    int k; float s;
    bool inside = valid > 0.5 && KdInterval(yaw, k, s);
    if (_KdMethod > 4.5)
    {
        // S3: one mesh holds all interval variants; uv3.y is the variant's interval. Only the active one is kept.
        int variant = (int)(uv3.y + 0.5);
        if (!inside) { k = 0; s = 0; }       // interval 0 starts at the zero key: the base shape
        if (variant != k) { collapsed = 1; return positionOS; }
        return positionOS + s * tangentOS.xyz;
    }
    uint c;
    if (!inside || !KdCompact(id, uv3, c)) return positionOS;
    float4 d = KdFetch(c, k, s);
    if (_KdMethod < 1.5) return positionOS + length(normalOS) * d.xyz;
    if (_KdMethod < 2.5) return positionOS + _KdConstScale * d.xyz;
    if (_KdMethod < 3.5)
    {
        // S2: d = (alpha, gamma, beta * sqrt|n x t|); delta = a t' + g n' + b' (n' x t') / sqrt|n' x t'|
        float3 b = cross(normalOS, tangentOS.xyz);
        float bl = length(b);
        float inv = bl > 1e-30 ? rsqrt(bl) : 0;
        return positionOS + d.x * tangentOS.xyz + d.y * normalOS + d.z * b * inv;
    }
    // TBN: orthonormal frame of the skinned (n', t'); d.xyz are rest-frame coefficients divided by |n'_rest|
    float3 nn = normalize(normalOS);
    float3 tt = normalize(tangentOS.xyz - dot(tangentOS.xyz, nn) * nn);
    float3 bb = cross(nn, tt);
    return positionOS + length(normalOS) * (d.x * tt + d.y * nn + d.z * bb);
#endif
}

#endif
