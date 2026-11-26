using System;
using UnityEngine;
using VLat.Core.Evaluation;

namespace KeyformGpuMin
{
    /// <summary>
    /// Independent CPU reference in double precision: x = sum_i w_i (B_i P_i)(p + e + D), and the object-space
    /// skinning gradient G = L_M^-1 A_j for the attribute checks. Reads only Transform matrices, Mesh data and
    /// BlendShape weights; never the GPU or the skinned output.
    /// </summary>
    public sealed class KfReference
    {
        private readonly KfRig rig;
        private readonly Vector3[] p, n;
        private readonly Vector3[][] dp, dn, dt;   // per blendshape (single frame at weight 100)
        private readonly float[] w;
        private readonly Vector4[] t;
        private readonly BoneWeight[] bw;
        private readonly DMat[] bind;
        public DMat[] Skin;       // per bone, current pose
        public DMat[] Blend;      // per vertex blended skin matrix, current pose
        public float WPos, WFull; // ExprPos / ExprFull weights / 100 (for logging)

        public KfReference(KfRig rig)
        {
            this.rig = rig;
            Mesh m = rig.Mesh;
            p = m.vertices; n = m.normals; t = m.tangents; bw = m.boneWeights;
            int c = p.Length;
            int shapes = m.blendShapeCount;
            dp = new Vector3[shapes][]; dn = new Vector3[shapes][]; dt = new Vector3[shapes][]; w = new float[shapes];
            for (int s = 0; s < shapes; ++s)
            {
                if (m.GetBlendShapeFrameCount(s) != 1 || m.GetBlendShapeFrameWeight(s, 0) != 100) throw new InvalidOperationException("single 100% frame expected");
                dp[s] = new Vector3[c]; dn[s] = new Vector3[c]; dt[s] = new Vector3[c];
                m.GetBlendShapeFrameVertices(s, 0, dp[s], dn[s], dt[s]);
            }
            Matrix4x4[] bp = m.bindposes;
            bind = new DMat[bp.Length];
            for (int i = 0; i < bp.Length; ++i) bind[i] = DMat.From(bp[i]);
            Blend = new DMat[c];
        }

        public int Count => p.Length;

        /// <summary>Capture the current pose (bone matrices and blendshape weights).</summary>
        public void Capture()
        {
            Skin = new DMat[rig.Bones.Length];
            for (int i = 0; i < Skin.Length; ++i) Skin[i] = DMat.From(rig.Bones[i].localToWorldMatrix) * bind[i];
            for (int s = 0; s < w.Length; ++s) w[s] = rig.Smr.GetBlendShapeWeight(s) / 100f;
            WPos = w[rig.ExprPos]; WFull = w[rig.ExprFull];
            for (int j = 0; j < p.Length; ++j)
            {
                DMat s = DMat.Zero();
                BoneWeight bj = bw[j];
                if (bj.weight0 != 0) s.AddScaled(Skin[bj.boneIndex0], bj.weight0);
                if (bj.weight1 != 0) s.AddScaled(Skin[bj.boneIndex1], bj.weight1);
                if (bj.weight2 != 0) s.AddScaled(Skin[bj.boneIndex2], bj.weight2);
                if (bj.weight3 != 0) s.AddScaled(Skin[bj.boneIndex3], bj.weight3);
                Blend[j] = s;
            }
        }

        private D3 Sum(int j, Vector3[][] deltas, D3 start)
        {
            D3 r = start;
            for (int s = 0; s < w.Length; ++s) if (w[s] != 0) r = r + (double)w[s] * D3.From(deltas[s][j]);
            return r;
        }

        public D3 PreSkin(int j) => Sum(j, dp, D3.From(p[j]));
        public D3 NormalIn(int j) => Sum(j, dn, D3.From(n[j]));
        public D3 TangentIn(int j) => Sum(j, dt, new D3(t[j].x, t[j].y, t[j].z));
        public float TangentW(int j) => t[j].w;
        public D3 BindNormal(int j) => D3.From(n[j]);
        public D3 BindTangent(int j) => new D3(t[j].x, t[j].y, t[j].z);

        /// <summary>World position with the Keyform delta applied BEFORE skinning (the definition).</summary>
        public D3 World(int j, Float3 d) => Blend[j].Point(PreSkin(j) + new D3(d.X, d.Y, d.Z));

        public D3 World(int j) => Blend[j].Point(PreSkin(j));

        /// <summary>G_j = L_M^-1 A_j as a DMat (linear part only meaningful).</summary>
        public DMat Gradient(int j, DMat modelInverse) => modelInverse * Blend[j];

        /// <summary>Bone matrix of bone `bone` (world) times its bindpose, current pose.</summary>
        public DMat BoneSkin(int bone) => Skin[bone];
    }
}
