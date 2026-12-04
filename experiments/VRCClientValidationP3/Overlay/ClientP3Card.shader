Shader "VLat/Experiments/ClientP3Card"
{
    Properties
    {
        _CardId ("Card id (20 rigid, 21 H1/H2 x2 parent, 22 renderer x100, 23 blend, 24 Material Contacts)", Float) = 20
        _Role ("0 card / 1 long-arm marker / 2 aiming ring", Float) = 0
        _TestMode ("Preflight: encode the test fields", Float) = 0
        _TestColumns ("Test column lengths", Vector) = (1, 1, 1, 0)
        _TestAngles ("Test yaw, pitch, time", Vector) = (0, 0, 0, 0)
        _S1Vector ("S1 baked vector (xyz object, w world metres)", Vector) = (0, 0, 0, 0)
        _NegativeExpect ("Negative-control expected S1 ratio", Vector) = (1.5, 0, 0, 0)
        _AimRadius ("Aiming ring radius (m)", Float) = 0.03
        _ProofTex ("Proof texture (shows only with this shader)", 2D) = "white" {}
        [Toggle(KD_P3_MC)] _MaterialContacts ("Material Contacts head matrix (SDK 3.10.6+)", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "DisableBatching"="True" }
        Pass
        {
            Cull Off
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex vert
            #pragma geometry geom
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma shader_feature_local KD_P3_MC
            #include "ClientP3Card.cginc"
            ENDCG
        }
    }
    Fallback Off
}
