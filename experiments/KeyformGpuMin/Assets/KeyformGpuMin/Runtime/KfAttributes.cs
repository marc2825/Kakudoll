using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace KeyformGpuMin
{
    /// <summary>E2: what the vertex shader receives after Unity's skinning (positionOS, normalOS, tangentOS, model matrix).</summary>
    public static class KfAttributes
    {
        public static readonly KfPose[] Poses =
        {
            KfPose.Rest, KfPose.HeadPitchYawRoll, KfPose.NeckHead, KfPose.BodyYaw63, KfPose.ExprFull100, KfPose.ExprFull50,
            KfPose.ExprNormalOnly100, KfPose.ExprTangentOnly100,
            KfPose.Scale05, KfPose.Scale2, KfPose.Scale1e4, KfPose.HeadScale0, KfPose.HairPhi
        };

        public static IEnumerable<(string name, KfRigOptions options)> Fixtures()
        {
            yield return ("canonical", new KfRigOptions { SphereVertices = 4000 });
            yield return ("misaligned", new KfRigOptions { MisalignedHead = true, SphereVertices = 4000 });
            yield return ("fbx_scale100", new KfRigOptions { MisalignedHead = true, ArmatureScale = 100, RendererScale = 100, SphereVertices = 4000 });
            yield return ("mesh_scale100", new KfRigOptions { MisalignedHead = true, RendererScale = 100, SphereVertices = 4000 });
            yield return ("strand", new KfRigOptions { Cylinder = true });
        }

        public const string Header = "context,fixture,pose,vertices,model_vs_H1,model_vs_H2,model_col_len_x,model_col_len_y,model_col_len_z," +
            "pos_err_max_m,normal_same_rel_max,normal_normalized_rel_max,normal_invT_rel_max,normal_invTnorm_rel_max," +
            "tangent_same_rel_max,tangent_normalized_rel_max,tangent_w_mismatch,normal_len_ratio_single_min,normal_len_ratio_single_max," +
            "normal_len_ratio_rigid_min,normal_len_ratio_rigid_max,normal_len_gpu_rigid_mean,nonfinite,skinned_buffer,skinned_buffer_normal_rel_max";

        /// <summary>Runs all fixtures and poses with the current skinning setting; appends rows to csv.</summary>
        public static IEnumerator Run(string context, Csv csv, List<string> log)
        {
            foreach (var (name, options) in Fixtures())
            {
                using (var rig = new KfRig(options))
                using (var probe = new KfProbe(rig, rig.Mesh.vertexCount))
                {
                    Camera cam = KfProbe.MakeCamera("KfAttrCamera");
                    try
                    {
                        probe.Attach(rig.Mesh);
                        probe.Renderer.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
                        var reference = new KfReference(rig);
                        foreach (KfPose pose in Poses)
                        {
                            if (pose == KfPose.HairPhi && !options.Cylinder) continue;
                            rig.SetPose(pose, 30, new Vector3(1, 0, 1));
                            probe.SyncBlendShapes();
                            cam.transform.position = rig.HeadProxy.position + new Vector3(0, 0, 1);
                            yield return null;
                            yield return null;
                            Row(context, name, pose, rig, probe, cam, reference, csv, log);
                        }
                    }
                    finally { UnityEngine.Object.DestroyImmediate(cam.gameObject); }
                }
            }
        }

        private static void Row(string context, string fixture, KfPose pose, KfRig rig, KfProbe probe, Camera cam, KfReference reference, Csv csv, List<string> log)
        {
            int n = rig.Mesh.vertexCount;
            Vector3[] pos = probe.Read(cam, 1, n, out _);
            Vector3[] nor = probe.Read(cam, 2, n, out _);
            Vector3[] tan = probe.Read(cam, 3, n, out _);
            Vector3[] misc = probe.Read(cam, 4, n, out _);
            Matrix4x4 model = probe.ModelMatrix(cam, n);
            reference.Capture();
            DMat m = DMat.From(model), minv;
            DMat h1 = DMat.Trs(rig.HeadProxy.position, rig.HeadProxy.rotation), h2 = DMat.From(rig.HeadProxy.localToWorldMatrix);
            int nonfinite = 0;
            bool singular = Math.Abs(m.Det3()) < 1e-30;
            minv = singular ? DMat.From(Matrix4x4.identity) : m.AffineInverse();
            double posErr = 0, nSame = 0, nNorm = 0, nInvT = 0, nInvTN = 0, tSame = 0, tNorm = 0;
            int wMismatch = 0;
            double rSingleMin = double.MaxValue, rSingleMax = 0, rRigidMin = double.MaxValue, rRigidMax = 0, rigidLenSum = 0;
            int rigidCount = 0;
            for (int j = 0; j < n; ++j)
            {
                if (!Finite(pos[j]) || !Finite(nor[j]) || !Finite(tan[j]) || !Finite(misc[j])) { ++nonfinite; continue; }
                DMat g = minv * reference.Blend[j];
                D3 y = minv.Point(reference.World(j));
                posErr = Math.Max(posErr, (D3.From(pos[j]) - y).Length);
                D3 nIn = reference.NormalIn(j), tIn = reference.TangentIn(j);
                D3 ng = D3.From(nor[j]), tg = D3.From(tan[j]);
                D3 same = g.Vector(nIn);
                nSame = Math.Max(nSame, Rel(ng, same));
                nNorm = Math.Max(nNorm, Rel(ng, Unit(same)));
                if (Math.Abs(g.Det3()) > 1e-30)
                {
                    D3 invT = InvTranspose(g, nIn);
                    nInvT = Math.Max(nInvT, Rel(ng, invT));
                    nInvTN = Math.Max(nInvTN, Rel(ng, Unit(invT)));
                }
                D3 tsame = g.Vector(tIn);
                tSame = Math.Max(tSame, Rel(tg, tsame));
                tNorm = Math.Max(tNorm, Rel(tg, Unit(tsame)));
                if (misc[j].x != reference.TangentW(j)) ++wMismatch;
                double c = Math.Pow(Math.Abs(g.Det3()), 1.0 / 3.0);
                double ratio = c > 0 ? ng.Length / (c * nIn.Length) : double.NaN;
                if (rig.SingleBone[j] && rig.Rigid[j] && !double.IsNaN(ratio)) { rSingleMin = Math.Min(rSingleMin, ratio); rSingleMax = Math.Max(rSingleMax, ratio); }
                if (rig.Rigid[j] && !double.IsNaN(ratio)) { rRigidMin = Math.Min(rRigidMin, ratio); rRigidMax = Math.Max(rRigidMax, ratio); rigidLenSum += ng.Length; ++rigidCount; }
            }
            string buffer = "none"; double bufferRel = double.NaN;
            using (GraphicsBuffer vb = probe.Renderer.GetVertexBuffer())
            {
                if (vb != null)
                {
                    buffer = "stride" + vb.stride + "x" + vb.count;
                    if (vb.stride == 40 && vb.count >= n)
                    {
                        var data = new float[vb.count * 10];
                        vb.GetData(data);
                        bufferRel = 0;
                        for (int j = 0; j < n; ++j)
                        {
                            var bn = new D3(data[j * 10 + 3], data[j * 10 + 4], data[j * 10 + 5]);
                            bufferRel = Math.Max(bufferRel, Rel(bn, D3.From(nor[j])));
                        }
                    }
                }
            }
            csv.Row(context, fixture, pose, n, m.MaxAbsDiff(h1), m.MaxAbsDiff(h2), m.Column(0).Length, m.Column(1).Length, m.Column(2).Length,
                posErr, nSame, nNorm, nInvT, nInvTN, tSame, tNorm, wMismatch,
                rSingleMin == double.MaxValue ? double.NaN : rSingleMin, rSingleMax == 0 ? double.NaN : rSingleMax,
                rRigidMin == double.MaxValue ? double.NaN : rRigidMin, rRigidMax == 0 ? double.NaN : rRigidMax,
                rigidCount > 0 ? rigidLenSum / rigidCount : double.NaN, nonfinite, buffer, bufferRel);
            log.Add($"{context} {fixture} {pose}: model-H1 {m.MaxAbsDiff(h1):G3}, normal(same) rel {nSame:G3}, invT {nInvT:G3}, normalized {nNorm:G3}, len ratio single [{rSingleMin:G6},{rSingleMax:G6}], |n'| rigid mean {(rigidCount > 0 ? rigidLenSum / rigidCount : double.NaN):G6}, nonfinite {nonfinite}, buffer {buffer}");
        }

        private static bool Finite(Vector3 v) => !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));

        private static double Rel(D3 gpu, D3 cpu) => (gpu - cpu).Length / Math.Max(1.0, cpu.Length);

        private static D3 Unit(D3 v) { double l = v.Length; return l > 0 ? (1.0 / l) * v : v; }

        private static D3 InvTranspose(DMat g, D3 v)
        {
            // (G^-1)^T v
            DMat inv = g.AffineInverse();
            return new D3(inv.M[0] * v.X + inv.M[4] * v.Y + inv.M[8] * v.Z, inv.M[1] * v.X + inv.M[5] * v.Y + inv.M[9] * v.Z,
                inv.M[2] * v.X + inv.M[6] * v.Y + inv.M[10] * v.Z);
        }
    }
}
