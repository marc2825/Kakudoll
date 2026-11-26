// P2 client diagnostic (protocol VLP2): what the avatar's vertex shader receives after VRChat/Unity skinning.
// New overlay; the frozen VRCClientValidation / VRCViewContext sources are included unchanged.
#include "UnityCG.cginc"
float4 _FrameRow0, _FrameRow1, _FrameRow2;   // fixed canonical calibration (identity for this synthetic rig)
float4 _S1Vector;   // bake: Q * D_test / |n_bind| (object units at rest); runtime S1 delta = |normalOS| * this
float4 _S2Coef;     // bake: (alpha, gamma, beta * sqrt|n x t|) of D_test in the bind (t, n, n x t) basis
float _Card, _CardId, _Effect, _RequireStereoCenter;
sampler2D _Font;
#include "ViewContextCore.cginc"
#include "ViewContextLive.cginc"

struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float4 tangent : TANGENT; float2 uv : TEXCOORD0; float4 color : COLOR; UNITY_VERTEX_INPUT_INSTANCE_ID };
struct v2f
{
    float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float4 color : COLOR;
    nointerpolation float4 nrm : TEXCOORD1;   // normalOS xyz, |normalOS|
    nointerpolation float4 tan : TEXCOORD2;   // tangentOS xyzw
    nointerpolation float4 pos0 : TEXCOORD3;  // S2 delta in world space xyz, |tangentOS.xyz| (identical on every card vertex)
    nointerpolation float3 s1 : TEXCOORD4;    // S1 delta, object space
    nointerpolation float3 s2 : TEXCOORD5;    // S2 delta, object space
    UNITY_VERTEX_OUTPUT_STEREO
};

float3 P2S1(float3 n) { return length(n) * _S1Vector.xyz; }
float3 P2S2(float3 n, float3 t)
{
    float3 b = cross(n, t); float bl = length(b);
    float inv = bl > 1e-30 ? rsqrt(bl) : 0;          // guard: Head Chop scale -> 0 must not produce NaN
    return _S2Coef.x * t + _S2Coef.y * n + _S2Coef.z * b * inv;
}

v2f vert(appdata v)
{
    v2f o; UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_OUTPUT(v2f, o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
    float3 s1 = P2S1(v.normal);
    float3 positionOS = v.vertex.xyz;
    if (_Card < 0.5 && _Effect > 0.5)
    {
        VLatViewResult r = VLatEvaluateView(VLatLiveInput(), _RequireStereoCenter, 0);
        if (r.status == 0) positionOS += r.weight * s1;   // visual S1 marker: moves with the view-dependent weight
    }
    o.pos = UnityObjectToClipPos(float4(positionOS, 1)); o.uv = v.uv; o.color = v.color;
    o.nrm = float4(v.normal, length(v.normal)); o.tan = v.tangent;
    // Only values that are identical on all card vertices go into the payload: the two triangles of a quad may use different
    // provoking vertices, so a per-vertex value (e.g. positionOS) would make the checksum disagree between triangles.
    o.s1 = s1; o.s2 = P2S2(v.normal, v.tangent.xyz);
    o.pos0 = float4(mul((float3x3)unity_ObjectToWorld, o.s2), length(v.tangent.xyz));
    return o;
}

// Canonical float bits: +0 and -0 both become 0. The checksum loop and the per-row branch may be compiled differently,
// and a value that is exactly zero (e.g. yaw of a camera straight in front) came out as +0 in one and -0 in the other
// (found in the Unity preflight). Integer logic cannot be folded away by fast-math optimisation.
uint P2U(float x) { uint u = asuint(x); return (u << 1) == 0u ? 0u : u; }

uint P2Word(uint row, VLatViewInput i, VLatViewResult r, v2f v)
{
    if (row == 0) return 0x564c5032u; // VLP2
    if (row == 1) return 1u;
    if (row == 2) return (uint)_CardId;
    if (row == 3) return (uint)i.stereoAvailable;
    if (row == 4)
    {
        #if defined(USING_STEREO_MATRICES)
            return unity_StereoEyeIndex;
        #else
            return 2u;
        #endif
    }
    if (row == 5) return P2U(i.mirrorMode);
    if (row == 6) return P2U(i.cameraMode);
    if (row == 7) return P2U(i.faceMode);
    if (row == 8) return P2U(r.status);
    if (row == 9) return P2U(r.context);
    if (row == 10) return P2U(r.weight);
    if (row == 11) return P2U(r.angles.x);
    if (row == 12) return P2U(r.angles.y);
    if (row <= 15) return P2U(r.position[row - 13]);
    if (row <= 18) return P2U(v.pos0[row - 16]);
    if (row <= 21) return P2U(v.nrm[row - 19]);
    if (row == 22) return P2U(v.nrm.w);
    if (row <= 25) return P2U(v.tan[row - 23]);
    if (row == 26) return P2U(v.tan.w);
    if (row == 27) return P2U(v.pos0.w);
    if (row <= 30) return P2U(v.s1[row - 28]);
    if (row <= 33) return P2U(mul((float3x3)unity_ObjectToWorld, v.s1)[row - 31]);
    if (row <= 36) return P2U(v.s2[row - 34]);
    if (row <= 39) return P2U(unity_ObjectToWorld[row - 37][3]);
    if (row <= 42) return P2U(unity_ObjectToWorld[row - 40][0]);
    if (row <= 45) return P2U(unity_ObjectToWorld[row - 43][1]);
    if (row <= 48) return P2U(unity_ObjectToWorld[row - 46][2]);
    if (row <= 51) return P2U(i.leftPosition[row - 49]);
    if (row <= 54) return P2U(i.rightPosition[row - 52]);
    return 0u;
}

float P2Glyph(uint code, float2 p)
{
    return tex2Dlod(_Font, float4((float2(code % 16, 7 - code / 16) + saturate(float2(p.x, 1 - p.y))) / float2(16, 8), 0, 0)).r;
}
uint P2Digit(float value, int place) { return 48u + (uint)(floor(abs(value) / pow(10.0, (float)place))) % 10u; }

float4 frag(v2f v) : SV_Target
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(v);
    VLatViewInput input = VLatLiveInput();
    VLatViewResult r = VLatEvaluateView(input, _RequireStereoCenter, 0);
    if (_Card < 0.5) return v.color;
    clip(min(min(v.uv.x, v.uv.y), min(1 - v.uv.x, 1 - v.uv.y)));   // the card is the unit square of one larger triangle
    float2 cell = float2(v.uv.x * 34, (1 - v.uv.y) * 64);
    if (cell.y < 7)
    {
        // Header: Y yaw, P pitch, W |normalOS| (x1), S status. Card id at the right.
        float2 text = float2(v.uv.x * 17, cell.y / 1.75); uint column = (uint)text.x, row = (uint)text.y;
        uint code = 32u;
        float value = row == 0 ? r.angles.x : (row == 1 ? r.angles.y : (row == 2 ? v.nrm.w : r.status));
        if (column == 0) code = row == 0 ? 89u : (row == 1 ? 80u : (row == 2 ? 87u : 83u));
        else if (column == 2) code = value < 0 ? 45u : 43u;
        else if (column >= 3 && column <= 5) code = P2Digit(value, 5 - (int)column);
        else if (column == 6) code = 46u;
        else if (column == 7) code = P2Digit(value * 10, 0);
        else if (column == 8) code = P2Digit(value * 100, 0);
        else if (column == 14) code = 48u + (uint)_CardId / 10u;
        else if (column == 15) code = 48u + (uint)_CardId % 10u;
        float3 bg = r.status > 0 ? float3(0.35, 0, 0.35) : float3(0.05, 0.2, 0.05);
        return float4(lerp(bg, float3(1, 1, 1), P2Glyph(code, frac(text))), 1);
    }
    if (cell.x < 1) return float4(0, 0.2, 1, 1);
    if (cell.x >= 33) return float4(1, 1, 0, 1);
    if (cell.y < 8 || cell.y >= 64) return float4(1, 0, 1, 1);
    uint row = (uint)floor(cell.y) - 8, column = (uint)floor(cell.x) - 1;
    uint data;
    [branch] if (row == 55)
    {
        data = 2166136261u;
        [loop] for (uint j = 0; j < 55; ++j) data = (data ^ P2Word(j, input, r, v)) * 16777619u;
    }
    else data = P2Word(row, input, r, v);
    float bit = (data >> column) & 1u;
    return float4(bit, bit, bit, 1);
}
