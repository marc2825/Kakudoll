Shader "KeyformGpuMin/BilinearWeightProbe"
{
    // Measures the hardware bilinear weight quantisation: a 2x1 (or 1x2 with _Vertical) texture holding 0 and 1 is
    // sampled at (0.5 + f) / 2 for f = pixel / _Count. The returned value is the weight the sampler actually used.
    Properties { _KdDelta ("2x1 ramp", 2D) = "black" {} _Count ("Samples", Float) = 4096 _Vertical ("Sample along v", Float) = 0 }
    SubShader
    {
        Pass
        {
            ZTest Always Cull Off ZWrite Off
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            Texture2D<float4> _KdDelta;
            SamplerState kd_linear_clamp_sampler;
            float _Count, _Vertical;
            float4 frag(v2f_img i) : SV_Target
            {
                float f = floor(i.pos.x) / _Count;
                float2 uv = _Vertical > 0.5 ? float2(0.5, (0.5 + f) / 2) : float2((0.5 + f) / 2, 0.5);
                float v = _KdDelta.SampleLevel(kd_linear_clamp_sampler, uv, 0).x;
                return float4(v, f, 0, 1);
            }
            ENDCG
        }
    }
}
