using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using VLat.Core.Evaluation;

namespace KeyformGpuMin
{
    /// <summary>
    /// C3: S1 (head-frame approximation on non-rigid vertices), S2, TBN and S3 on a 2-bone hair strand. Besides the
    /// GPU-vs-CPU errors it dumps the per-vertex inputs so experiments/KeyformGpuMin/crosscheck_e0.py can predict the
    /// same errors with the E0 NumPy reference.
    /// </summary>
    public static class KfC3
    {
        public const string Header = "context,pose,phi_deg,axis,yaw,method,max_err_m,mean_err_m,max_err_rigid_m,max_err_two_bone_head_m,max_err_hair_chain_m,collapsed_ok";

        public static IEnumerator Run(string context, string outDir, string keyformFolder, Csv csv, List<string> log)
        {
            using (var rig = new KfRig(new KfRigOptions { Cylinder = true, MisalignedHead = true }))
            {
                int n = rig.Mesh.vertexCount;
                var reference = new KfReference(rig);
                Camera cam = KfProbe.MakeCamera("KfC3Camera");
                var probe = new KfProbe(rig, n * 4);
                var s3 = new List<Mesh>();
                try
                {
                    probe.Attach(rig.Mesh);
                    cam.transform.position = rig.HeadProxy.position + Vector3.forward;
                    yield return null; yield return null;
                    Matrix4x4 m0 = probe.ModelMatrix(cam, n);
                    Vector4[] frame = KfBake.FrameRows(m0, rig.HeadProxy);
                    DMat q = KfBake.HeadQ(rig, m0, out double cBind);
                    reference.Capture();
                    DMat minvRest = DMat.From(m0).AffineInverse();
                    var all = new bool[n];
                    for (int i = 0; i < n; ++i) all[i] = true;
                    var kf = new KfKeyform(rig.Mesh, new[] { -60.0, 0, 60 }, -150, 150, KfKeyform.MakeDeltas(rig, 3, all, 0.010f, "smooth", 11), keyformFolder, "strand");
                    var bakedS1 = KfBake.Pack(rig, kf, KfBake.Content(rig, kf, KfContent.S1, q, minvRest), KfLayout.Dense, TextureFormat.RGBAFloat);
                    var bakedS2 = KfBake.Pack(rig, kf, KfBake.Content(rig, kf, KfContent.S2, q, minvRest), KfLayout.Dense, TextureFormat.RGBAFloat);
                    var bakedTbn = KfBake.Pack(rig, kf, KfBake.Content(rig, kf, KfContent.Tbn, q, minvRest), KfLayout.Dense, TextureFormat.RGBAFloat);
                    var rnd = new System.Random(5);
                    var morph = new Vector3[n];
                    for (int i = 0; i < n; ++i) morph[i] = new Vector3((float)rnd.NextDouble() - 0.5f, (float)rnd.NextDouble() - 0.5f, (float)rnd.NextDouble() - 0.5f) * 0.4f;
                    Mesh s3Mesh = KfBake.S3Variants(rig, kf, false, null), s3Bad = KfBake.S3Variants(rig, kf, true, morph);
                    s3.Add(s3Mesh); s3.Add(s3Bad);
                    // rest data for the cross-check (G at rest for TBN, Q, c_bind)
                    var dump = new BinaryWriter(File.Create(Path.Combine(outDir, "c3_dump.bin")));
                    var poses = new List<(string name, float phi, Vector3 axis, bool scale2)>
                    {
                        ("Rest", 0, Vector3.right, false), ("Phi10x", 10, Vector3.right, false), ("Phi30x", 30, Vector3.right, false),
                        ("Phi60x", 60, Vector3.right, false), ("Phi30z", 30, Vector3.forward, false), ("Phi60z", 60, Vector3.forward, false),
                        ("Phi30x_Scale2", 30, Vector3.right, true)
                    };
                    double[] yaws = { 0, 30, -40, 100 };
                    WriteHeader(dump, rig, reference, minvRest, q, cBind, kf, poses.Count * yaws.Length);
                    foreach (var pose in poses)
                    {
                        rig.SetPose(KfPose.HairPhi, pose.phi, pose.axis);
                        if (pose.scale2) rig.Root.transform.localScale = Vector3.one * 2;
                        yield return null; yield return null;
                        reference.Capture();
                        foreach (double target in yaws)
                        {
                            Vector3 camPos = KfE1.ViewPosition(rig, target, 5);
                            cam.transform.position = camPos;
                            double yaw = rig.CpuYaw(camPos);
                            Float3[] d = (Float3[])kf.Evaluate(yaw).Clone();
                            var refs = new D3[n];
                            for (int s = 0; s < n; ++s) refs[s] = reference.World(s, d[s]);
                            // raw skinned attributes of the source mesh (input to the prediction)
                            probe.Attach(rig.Mesh); probe.Material.SetFloat("_KdMethod", 0);
                            Vector3[] yg = probe.Read(cam, 1, n, out _), ng = probe.Read(cam, 2, n, out _), tg = probe.Read(cam, 3, n, out _);
                            Matrix4x4 model = probe.ModelMatrix(cam, n);
                            var outputs = new Dictionary<string, Vector3[]>();
                            foreach (var (name, baked, method) in new[] { ("S1_headframe", bakedS1, 1), ("S2", bakedS2, 3), ("TBN_scaled", bakedTbn, 4) })
                            {
                                probe.Attach(baked.GpuMesh);
                                baked.Apply(probe.Material, kf, frame, method, 0, (float)cBind);
                                outputs[name] = probe.Read(cam, 0, n, out _);
                            }
                            foreach (var (name, mesh, morphWeight) in new[] { ("S3", s3Mesh, 0f), ("S3_tangent_morph_kept", s3Bad, 100f) })
                            {
                                probe.Attach(mesh);
                                bakedS1.Apply(probe.Material, kf, frame, 5, 0, (float)cBind);
                                probe.Renderer.SetBlendShapeWeight(rig.ExprFull, morphWeight);
                                if (morphWeight > 0)
                                {
                                    // Timing record: read in the same frame as the weight change, then after two editor updates.
                                    Vector3[] now = probe.Read(cam, 0, mesh.vertexCount, out _, true);
                                    double immediate = 0;
                                    for (int j = 0; j < now.Length; ++j)
                                        if (!float.IsNaN(now[j].x)) immediate = Math.Max(immediate, (D3.From(now[j]) - refs[j % n]).Length);
                                    csv.Row(context, pose.name, pose.phi, pose.axis == Vector3.right ? "x" : "z", yaw, name + "_same_frame_as_weight_change", immediate, double.NaN, double.NaN, double.NaN, double.NaN, "");
                                }
                                yield return null; yield return null;
                                Vector3[] raw = probe.Read(cam, 0, mesh.vertexCount, out int seen, true);
                                var o = new Vector3[n];
                                int valid = 0;
                                for (int j = 0; j < raw.Length; ++j)
                                    if (!float.IsNaN(raw[j].x)) { o[j % n] = raw[j]; ++valid; }
                                outputs[name] = o;
                                if (valid != n) log.Add($"C3 {pose.name} yaw {target} {name}: {valid} active vertices (expected {n})");
                            }
                            foreach (var kv in outputs)
                            {
                                double max = 0, sum = 0, rigid = 0, head = 0, chain = 0;
                                for (int s = 0; s < n; ++s)
                                {
                                    double e = (D3.From(kv.Value[s]) - refs[s]).Length;
                                    max = Math.Max(max, e); sum += e;
                                    if (rig.Rigid[s]) rigid = Math.Max(rigid, e);
                                    else if (s < 10 * 24) head = Math.Max(head, e);
                                    else chain = Math.Max(chain, e);
                                }
                                csv.Row(context, pose.name, pose.phi, pose.axis == Vector3.right ? "x" : "z", yaw, kv.Key, max, sum / n, rigid, head, chain, "");
                            }
                            WriteSample(dump, pose.name, yaw, model, reference, d, refs, yg, ng, tg, outputs);
                        }
                    }
                    dump.Close();
                    log.Add($"C3: strand n={n}, c_bind={cBind:G6}, dump written");
                    bakedS1.Dispose(); bakedS2.Dispose(); bakedTbn.Dispose();
                }
                finally
                {
                    probe.Dispose();
                    foreach (Mesh m in s3) UnityEngine.Object.DestroyImmediate(m);
                    UnityEngine.Object.DestroyImmediate(cam.gameObject);
                }
            }
        }

        private static void W(BinaryWriter w, D3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }

        private static void WriteHeader(BinaryWriter w, KfRig rig, KfReference rest, DMat minvRest, DMat q, double cBind, KfKeyform kf, int samples)
        {
            int n = rig.Mesh.vertexCount;
            w.Write(0x4B463343); // "KF3C"
            w.Write(n); w.Write(samples); w.Write(cBind);
            for (int i = 0; i < 9; ++i) w.Write(q.M[(i / 3) * 4 + i % 3]);
            BoneWeight[] bw = rig.Mesh.boneWeights;
            for (int s = 0; s < n; ++s)
            {
                W(w, rest.BindNormal(s)); W(w, rest.BindTangent(s)); w.Write((double)rest.TangentW(s));
                DMat g = minvRest * rest.Blend[s];
                for (int i = 0; i < 9; ++i) w.Write(g.M[(i / 3) * 4 + i % 3]);
                w.Write(bw[s].boneIndex0); w.Write((double)bw[s].weight0); w.Write(bw[s].boneIndex1); w.Write((double)bw[s].weight1);
                w.Write(rig.Rigid[s] ? 1 : 0);
            }
        }

        private static void WriteSample(BinaryWriter w, string pose, double yaw, Matrix4x4 model, KfReference reference, Float3[] d, D3[] refs,
            Vector3[] yg, Vector3[] ng, Vector3[] tg, Dictionary<string, Vector3[]> outputs)
        {
            int n = d.Length;
            var nameBytes = System.Text.Encoding.ASCII.GetBytes(pose.PadRight(16).Substring(0, 16));
            w.Write(nameBytes); w.Write(yaw);
            DMat m = DMat.From(model);
            for (int i = 0; i < 16; ++i) w.Write(m.M[i]);
            DMat minv = m.AffineInverse();
            string[] order = { "S1_headframe", "S2", "TBN_scaled", "S3", "S3_tangent_morph_kept" };
            for (int s = 0; s < n; ++s)
            {
                w.Write(d[s].X); w.Write(d[s].Y); w.Write(d[s].Z);
                W(w, refs[s]);
                DMat g = minv * reference.Blend[s];
                for (int i = 0; i < 9; ++i) w.Write(g.M[(i / 3) * 4 + i % 3]);
                W(w, minv.Point(reference.World(s)));
                W(w, D3.From(yg[s])); W(w, D3.From(ng[s])); W(w, D3.From(tg[s]));
                foreach (string name in order) W(w, D3.From(outputs[name][s]));
            }
        }
    }
}
