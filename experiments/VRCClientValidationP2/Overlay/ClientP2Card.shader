Shader "VLat/Experiments/ClientP2Card"
{
    Properties
    {
        _Font ("Diagnostic font", 2D) = "white" {}
        _FrameRow0 ("Fixed frame X", Vector) = (1,0,0,0)
        _FrameRow1 ("Fixed frame Y", Vector) = (0,1,0,0)
        _FrameRow2 ("Fixed frame Z", Vector) = (0,0,1,0)
        _S1Vector ("S1 baked vector", Vector) = (0,0,0,0)
        _S2Coef ("S2 baked coefficients", Vector) = (0,0,0,0)
        _Effect ("Visual S1 marker enabled", Float) = 1
        _RequireStereoCenter ("Strict stereo center", Float) = 0
        _Card ("Telemetry card", Float) = 1
        _CardId ("10 rigid / 11 blend / 12 x100 / 13 marker", Float) = 10
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "DisableBatching"="True" }
        Pass
        {
            Cull Off
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "ClientP2Card.cginc"
            ENDCG
        }
    }
    Fallback Off
}
