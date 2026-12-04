// P3 client diagnostic (protocol VLP3, specification: ../card_p3.py). New overlay; the frozen P2 / VRCClientValidation sources are not changed.
// One card = one large triangle whose unit square (in uv) is the card. A geometry stage computes the 240-bit payload and its CRC-32 once
// per triangle (so every pixel shows the same bits) and measures the world scale from a skinned edge against its rest length.
// Roles: 0 card, 1 long-arm S1 marker (sphere), 2 aiming ring on the head -> view-centre line, 3 static white geometry (target ring).
#include "UnityCG.cginc"

float _CardId, _Role, _TestMode, _AimRadius;
float4 _TestColumns;      // test mode: column lengths written as-is (x, y, z)
float4 _TestAngles;       // test mode: yaw, pitch (deg), time (s)
float4 _S1Vector;         // xyz: bake D_bind / |n_bind| (object units); w: |D| in world metres at avatar scale 1
float4 _NegativeExpect;   // x: deliberately wrong expected S1 ratio for the negative-control tile (1.5)
sampler2D _ProofTex;
float _VRChatMirrorMode, _VRChatCameraMode, _VRChatFaceMirrorMode;
float3 _VRChatMirrorCameraPos, _VRChatScreenCameraPos, _VRChatPhotoCameraPos;
#if defined(KD_P3_MC)
float4x4 _VRChatContact_Transforms_KdHead[9];   // Material Contacts (SDK 3.10.6+): [8] = the receiver's root Transform
#endif

struct appdata
{
    float4 vertex : POSITION; float3 normal : NORMAL; float4 tangent : TANGENT;
    float2 uv : TEXCOORD0; float3 rest : TEXCOORD2;   // rest: position in avatar-root metres at avatar scale 1 (world-scale reference)
    UNITY_VERTEX_INPUT_INSTANCE_ID
};
struct v2g
{
    float4 posOS : TEXCOORD0; float3 normal : TEXCOORD1; float4 tangent : TEXCOORD2; float2 uv : TEXCOORD3; float3 rest : TEXCOORD4;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};
struct g2f
{
    float4 pos : SV_POSITION; float2 uv : TEXCOORD0;
    nointerpolation uint4 w0 : TEXCOORD1; nointerpolation uint4 w1 : TEXCOORD2; nointerpolation uint4 w2 : TEXCOORD3;   // 272 bits
    nointerpolation float4 info : TEXCOORD4;   // mirror mode, camera mode, face mirror, eye index (header digits)
    nointerpolation float4 tiles : TEXCOORD5;  // s1 ratio, valid, -, -
    UNITY_VERTEX_OUTPUT_STEREO
};

// ---------------------------------------------------------------- quantisation (same formulas as card_p3.py)
uint P3Log14(float v) { return (v > 0 && v < 3.0e38) ? (uint)clamp(floor(log(v) / log(1.0027) + 0.5) + 8192.0, 1.0, 16383.0) : 0u; }
uint P3Yaw(float d) { return ((uint)floor((d + 180.0) / 360.0 * 4096.0 + 0.5)) % 4096u; }
uint P3Pitch(float d) { return (uint)clamp(floor((d + 90.0) / 180.0 * 4095.0 + 0.5), 0.0, 4095.0); }
uint P3Dist(float d) { return (d >= 1e-6 && d < 3.0e38) ? (uint)clamp(1.0 + floor(log(d / 1e-6) / log(1e8) * 4094.0 + 0.5), 1.0, 4095.0) : 0u; }
uint P3Time(float t) { return ((uint)floor(t * 16.0 + 0.5)) % 65536u; }

static uint p3w[9];
static uint p3off;
void P3Put(uint value, uint bits)
{
    [loop] for (uint i = 0; i < bits; ++i)
    {
        uint bit = (value >> (bits - 1u - i)) & 1u;
        uint at = p3off + i;
        p3w[at >> 5] |= bit << (31u - (at & 31u));
    }
    p3off += bits;
}
uint P3Crc()
{
    uint crc = 0xFFFFFFFFu;
    [loop] for (uint k = 0; k < 30u; ++k)
    {
        crc ^= (p3w[k >> 2] >> (24u - 8u * (k & 3u))) & 0xFFu;
        [unroll] for (uint j = 0; j < 8u; ++j) crc = (crc >> 1) ^ (0xEDB88320u & (0u - (crc & 1u)));
    }
    return ~crc;
}

// ---------------------------------------------------------------- view (product rule, docs K-063)
float3 P3ViewCenter()
{
#if defined(USING_STEREO_MATRICES)
    return 0.5 * (unity_StereoWorldSpaceCameraPos[0] + unity_StereoWorldSpaceCameraPos[1]);
#else
    if (_VRChatMirrorMode == 1 && _VRChatCameraMode == 0 && dot(_VRChatMirrorCameraPos, _VRChatMirrorCameraPos) > 0) return _VRChatMirrorCameraPos;
    return _WorldSpaceCameraPos;
#endif
}

float4x4 P3Head()
{
#if defined(KD_P3_MC)
    return _VRChatContact_Transforms_KdHead[8];
#else
    return unity_ObjectToWorld;
#endif
}

v2g vert(appdata v)
{
    v2g o;
    UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_OUTPUT(v2g, o); UNITY_TRANSFER_INSTANCE_ID(v, o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
    o.posOS = v.vertex; o.normal = v.normal; o.tangent = v.tangent; o.uv = v.uv; o.rest = v.rest;
    if (_Role > 0.5 && _Role < 1.5) o.posOS.xyz += length(v.normal) * _S1Vector.xyz;   // long-arm marker: S1 with weight 1
    return o;
}

[maxvertexcount(3)]
void geom(triangle v2g i[3], inout TriangleStream<g2f> stream)
{
    UNITY_SETUP_INSTANCE_ID(i[0]);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i[0]);
    g2f o; UNITY_INITIALIZE_OUTPUT(g2f, o);
    float4x4 h = P3Head();
    float3 c0 = h._m00_m10_m20, c1 = h._m01_m11_m21, c2 = h._m02_m12_m22, origin = h._m03_m13_m23;
    float3 centre = P3ViewCenter();
    // Head-local direction to the view centre via the adjugate (rows = cross products of the columns): no inverse, no scale division.
    float3 rel = centre - origin;
    float3 local = float3(dot(cross(c1, c2), rel), dot(cross(c2, c0), rel), dot(cross(c0, c1), rel));
    float det = dot(c0, cross(c1, c2));
    float len2 = dot(local, local);
    float s2 = dot(c0, c0);
    bool valid = s2 > 1e-6 && det > 0 && length(rel) > 0.15 * sqrt(s2);
    float yaw = degrees(atan2(local.x, local.z));
    float pitch = degrees(asin(clamp(local.y * rsqrt(max(len2, 1e-30)), -1, 1)));
    float worldEdge = length(mul(unity_ObjectToWorld, float4(i[1].posOS.xyz, 1)).xyz - mul(unity_ObjectToWorld, float4(i[0].posOS.xyz, 1)).xyz);
    float restEdge = length(i[1].rest - i[0].rest);
    float worldScale = restEdge > 1e-9 ? worldEdge / restEdge : 0;
    float3 s1World = mul((float3x3)unity_ObjectToWorld, length(i[0].normal) * _S1Vector.xyz);
    float s1Ratio = (_S1Vector.w > 0 && worldScale > 0) ? length(s1World) / (_S1Vector.w * worldScale) : 0;
    bool stereo = false;
    float eye = 2, dMid = 0, ipd = 0;
#if defined(USING_STEREO_MATRICES)
    stereo = true; eye = unity_StereoEyeIndex;
    float3 mid = 0.5 * (unity_StereoWorldSpaceCameraPos[0] + unity_StereoWorldSpaceCameraPos[1]);
    dMid = dot(_VRChatScreenCameraPos, _VRChatScreenCameraPos) > 0 ? length(mid - _VRChatScreenCameraPos) : 0;
    ipd = length(unity_StereoWorldSpaceCameraPos[0] - unity_StereoWorldSpaceCameraPos[1]);
#endif
    float3 camera = _WorldSpaceCameraPos;
    bool mirrorPos = dot(_VRChatMirrorCameraPos, _VRChatMirrorCameraPos) > 0;
    bool screenPos = dot(_VRChatScreenCameraPos, _VRChatScreenCameraPos) > 0;
    uint status = (stereo ? 1u : 0u) | (s2 > 1e-6 ? 2u : 0u) | (min(min(length(c0), length(c1)), length(c2)) < 0.01 ? 4u : 0u) | (valid ? 8u : 0u)
                | (mirrorPos ? 16u : 0u) | (screenPos ? 32u : 0u);
#if defined(KD_P3_MC)
    status |= 64u;
#endif
    [unroll] for (uint k = 0; k < 9u; ++k) p3w[k] = 0u;
    p3off = 0u;
    bool test = _TestMode > 0.5;
    P3Put(1u, 4u);                                    // version
    P3Put((uint)_CardId & 63u, 6u);
    P3Put(test ? 0u : (uint)clamp(round(_VRChatMirrorMode), 0, 3), 2u);
    P3Put(test ? 0u : (uint)clamp(round(_VRChatCameraMode), 0, 3), 2u);
    P3Put(test ? 0u : (_VRChatFaceMirrorMode > 0.5 ? 1u : 0u), 1u);
    P3Put(test ? 0u : (stereo ? 1u : 0u), 1u);
    P3Put(test ? 0u : (uint)eye, 2u);
    P3Put(test ? 0u : (valid ? 1u : 0u), 1u);
    P3Put(P3Log14(test ? _TestColumns.x : length(c0)), 14u);
    P3Put(P3Log14(test ? _TestColumns.y : length(c1)), 14u);
    P3Put(P3Log14(test ? _TestColumns.z : length(c2)), 14u);
    P3Put(test ? 0u : P3Log14(length(i[0].normal)), 14u);
    P3Put(test ? 0u : P3Log14(length(i[0].tangent.xyz)), 14u);
    P3Put(test ? 0u : P3Log14(worldScale), 14u);
    P3Put(test ? 0u : P3Log14(s1Ratio), 14u);
    P3Put(P3Yaw(test ? _TestAngles.x : yaw), 12u);
    P3Put(P3Pitch(test ? _TestAngles.y : pitch), 12u);
    P3Put(test ? 0u : (mirrorPos ? P3Dist(length(camera - _VRChatMirrorCameraPos)) : 0u), 12u);
    P3Put(test ? 0u : (screenPos ? P3Dist(length(camera - _VRChatScreenCameraPos)) : 0u), 12u);
    P3Put(test ? 0u : (dot(_VRChatPhotoCameraPos, _VRChatPhotoCameraPos) > 0 ? P3Dist(length(camera - _VRChatPhotoCameraPos)) : 0u), 12u);
    P3Put(test ? 0u : P3Dist(dMid), 12u);
    P3Put(test ? 0u : P3Dist(ipd), 12u);
    P3Put(test ? 0u : status, 8u);
    P3Put(P3Time(test ? _TestAngles.z : _Time.y), 16u);
    P3Put(0u, 15u);                                   // reserved
    P3Put(P3Crc(), 32u);
    o.w0 = uint4(p3w[0], p3w[1], p3w[2], p3w[3]);
    o.w1 = uint4(p3w[4], p3w[5], p3w[6], p3w[7]);
    o.w2 = uint4(p3w[8], 0u, 0u, 0u);
    o.info = float4(clamp(round(_VRChatMirrorMode), 0, 9), clamp(round(_VRChatCameraMode), 0, 9), _VRChatFaceMirrorMode > 0.5 ? 1 : 0, eye);
    o.tiles = float4(s1Ratio, valid ? 1 : 0, 0, 0);
    [unroll] for (uint n = 0; n < 3u; ++n)
    {
        float3 p = i[n].posOS.xyz;
        float4 clip = UnityObjectToClipPos(float4(p, 1));
        if (_Role > 1.5 && _Role < 2.5)
        {
            // Aiming ring: placed on the line head -> view centre at fraction rest.x, perpendicular to it (uv = ring coordinates).
            float3 axis = normalize(centre - origin + float3(0, 1e-6, 0));
            float3 side = normalize(cross(axis, abs(axis.y) < 0.95 ? float3(0, 1, 0) : float3(1, 0, 0)));
            float3 up = cross(side, axis);
            float3 world = origin + i[n].rest.x * (centre - origin) + (i[n].uv.x * side + i[n].uv.y * up) * _AimRadius * (1.0 - 0.6 * i[n].rest.x);
            clip = mul(UNITY_MATRIX_VP, float4(world, 1));
        }
        o.pos = clip; o.uv = i[n].uv;
        UNITY_TRANSFER_VERTEX_OUTPUT_STEREO(i[n], o);
        stream.Append(o);
    }
}

// ---------------------------------------------------------------- card drawing
uint P3Bit(g2f v, uint index)
{
    uint w = index >> 5;
    uint word = w < 4u ? v.w0[w] : (w < 8u ? v.w1[w - 4u] : v.w2.x);
    return (word >> (31u - (index & 31u))) & 1u;
}

// 7-segment digit in the unit square (segments a..g = bits 0..6).
float P3Digit(uint d, float2 p)
{
    static const uint masks[10] = { 0x3Fu, 0x06u, 0x5Bu, 0x4Fu, 0x66u, 0x6Du, 0x7Du, 0x07u, 0x7Fu, 0x6Fu };
    uint m = masks[min(d, 9u)];
    float t = 0.16;
    bool hTop = p.y > 1 - t, hMid = abs(p.y - 0.5) < t / 2, hBot = p.y < t;
    bool left = p.x < t, right = p.x > 1 - t, upper = p.y > 0.5, lower = p.y < 0.5;
    bool on = ((m & 1u) && hTop) || ((m & 2u) && right && upper) || ((m & 4u) && right && lower) || ((m & 8u) && hBot)
           || ((m & 16u) && left && lower) || ((m & 32u) && left && upper) || ((m & 64u) && hMid);
    return on ? 1 : 0;
}

float4 frag(g2f v) : SV_Target
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);
    if (_Role > 1.5) return float4(1, 1, 1, 1);                     // aiming ring
    if (_Role > 0.5) return float4(1, 0, 1, 1);                     // long-arm marker (magenta, not a corner colour)
    clip(min(min(v.uv.x, v.uv.y), min(1 - v.uv.x, 1 - v.uv.y)));   // the card is the unit square of one larger triangle
    float2 cell = float2(v.uv.x * 38.0, (1.0 - v.uv.y) * 34.0);     // 6 header rows above the 38 x 28 grid
    if (cell.y < 6)
    {
        // Header: four digit boxes (mirror mode on magenta, camera mode on cyan, face mirror on white, eye index on grey),
        // then tiles: S1 pass (cyan / magenta), negative control (must be magenta), blink (1 Hz), proof texture.
        uint box = (uint)(cell.x / 6.0);
        float2 local = float2(frac(cell.x / 6.0) * 6.0, cell.y);
        if (box < 4u)
        {
            float3 bg = box == 0 ? float3(1, 0, 1) : (box == 1 ? float3(0, 1, 1) : (box == 2 ? float3(1, 1, 1) : float3(0.5, 0.5, 0.5)));
            float2 dp = float2((local.x - 1.5) / 3.0, 1 - (local.y - 0.5) / 5.0);
            float on = (dp.x >= 0 && dp.x <= 1 && dp.y >= 0 && dp.y <= 1) ? P3Digit((uint)v.info[box], dp) : 0;
            return float4(lerp(bg, float3(0, 0, 0), on), 1);
        }
        bool s1Ok = abs(v.tiles.x - 1.0) < 0.01;
        bool negative = abs(v.tiles.x - _NegativeExpect.x) < 0.01;
        if (cell.x < 28) return s1Ok ? float4(0, 1, 1, 1) : float4(1, 0, 1, 1);
        if (cell.x < 32) return negative ? float4(0, 1, 1, 1) : float4(1, 0, 1, 1);
        if (cell.x < 35) return frac(_Time.y) < 0.5 ? float4(1, 1, 1, 1) : float4(0, 0, 0, 1);
        return float4(tex2D(_ProofTex, frac(cell / 3.0)).rgb, 1);
    }
    int x = (int)floor(cell.x), y = (int)floor(cell.y - 6.0);
    // Corner blocks (2 x 2): top-left red, top-right green, bottom-right blue, bottom-left yellow.
    bool l = x < 2, r = x >= 36, t = y < 2, b = y >= 26;
    if (l && t) return float4(1, 0, 0, 1);
    if (r && t) return float4(0, 1, 0, 1);
    if (r && b) return float4(0, 0, 1, 1);
    if (l && b) return float4(1, 1, 0, 1);
    int ring = min(min(x, y), min(37 - x, 27 - y));
    if (ring == 0) return float4(0, 0, 0, 1);
    if (ring == 1) return ((x + y) % 2 == 0) ? float4(1, 1, 1, 1) : float4(0, 0, 0, 1);
    uint index = (uint)((y - 2) * 34 + (x - 2));
    uint bit;
    if (index < 272u) bit = P3Bit(v, index);
    else if (index < 544u) bit = P3Bit(v, 543u - index);
    else bit = 1u - P3Bit(v, index - 544u);
    return float4(bit, bit, bit, 1);
}
