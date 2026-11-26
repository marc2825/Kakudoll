using System;
using System.Collections;
using System.Collections.Generic;
using System.Security.Cryptography;
using UnityEngine;
using VLat.Core.Evaluation;

namespace KeyformGpuMin
{
    public sealed class KfVariant
    {
        public string Name, Class;        // Class: main / control / extra
        public KfContent Content;
        public bool ScaleContentByCBind;  // literal sketch: K including the bind-time object scale
        public TextureFormat Format = TextureFormat.RGBAFloat;
        public KfLayout Layout = KfLayout.Dense;
        public int Fetch;                  // 0 Load x2, 1 bilinear
        public int Method = 1;             // 1 S1 |n'| scale, 2 constant scale
        public KfBaked Baked;
    }

    public struct KfYaw
    {
        public string Region; public double Target; public string Pair;
        public KfYaw(string r, double t, string pair = "") { Region = r; Target = t; Pair = pair; }
    }

    public sealed class KfAccuracySpec
    {
        public string Name;
        public KfRigOptions Rig;
        public double[] Keys; public double Start, End;
        public string DeltaStyle = "smooth"; public float Amplitude = 0.010f; public float AffectedFraction = 1f;
        public KfPose[] Poses; public KfPose[] ExtraPoses = Array.Empty<KfPose>();
        public KfYaw[] Yaws;
        public List<KfVariant> Variants;
        public bool MultiCamera, BilinearPairs;
    }

    /// <summary>E1: GPU S1 + delta texture vs the independent CPU reference, per pose, variant and view yaw.</summary>
    public static class KfE1
    {
        public const string AggHeader = "context,spec,fixture_vertices,variant,class,content,format,layout,fetch,method,pose,pose_class,region,yaw_count," +
            "max_err_affected_m,mean_err_affected_m,max_err_unaffected_m,max_off_diff_m,affected,texture_w,texture_h,texture_bytes,texture_runtime_bytes";
        public const string PairHeader = "context,spec,variant,pose,pair,yaw_minus,yaw_plus,max_gpu_jump_m,max_ref_jump_m";
        public const string CamHeader = "context,spec,variant,pose,yaw_a,yaw_b,err_a_m,err_b_m,ref_a_vs_b_max_m,gpu_a_vs_b_max_m,gpu_minus_ref_separation_m";
        public const string BilinearHeader = "context,spec,format,pose,yaw,smoothstep_s,max_diff_bilinear_vs_load_m,max_adjacent_key_delta_m,max_ratio_diff_over_delta,max_diff_where_delta_le_10mm_m";

        public static KfYaw[] StandardYaws()
        {
            var y = new List<KfYaw>();
            foreach (double k in new[] { -120.0, -60, 0, 45, 100 }) y.Add(new KfYaw("key", k));
            foreach (double m in new[] { -135.0, -90, -30, 22.5, 72.5, 125 }) y.Add(new KfYaw("mid", m));
            // non-midpoint positions: smoothstep values that are not multiples of 1/256 (bilinear weight quantisation)
            foreach (double m in new[] { -141.3, -103.9, -51.7, -8.8, 13.1, 36.4, 61.9, 112.6 }) y.Add(new KfYaw("mid_generic", m));
            foreach (double b in new[] { -60.0, 45, 150, -150 })
            {
                y.Add(new KfYaw("boundary", b - 0.001, "b" + b)); y.Add(new KfYaw("boundary", b + 0.001, "b" + b));
            }
            foreach (double o in new[] { 170.0, -170, 180 }) y.Add(new KfYaw("outside", o));
            return y.ToArray();
        }

        public static IEnumerator Run(string context, KfAccuracySpec spec, string keyformFolder, Csv agg, Csv pairs, Csv cams, Csv bil, List<string> log)
        {
            using (var rig = new KfRig(spec.Rig))
            {
                var source = new Material(Shader.Find("Unlit/Color")) { name = "KfSource", color = new Color(0.8f, 0.7f, 0.6f) };
                rig.Smr.sharedMaterial = source;
                string fingerprintBefore = Fingerprint(rig.Mesh, source);
                int n = rig.Mesh.vertexCount;
                var reference = new KfReference(rig);
                Camera cam = KfProbe.MakeCamera("KfViewer"), camB = KfProbe.MakeCamera("KfViewerB");
                var probe = new KfProbe(rig, n);
                try
                {
                    probe.Attach(rig.Mesh);
                    probe.Material.SetFloat("_KdMethod", 0);
                    cam.transform.position = rig.HeadProxy.position + Vector3.forward;
                    yield return null; yield return null;
                    Matrix4x4 m0 = probe.ModelMatrix(cam, n);
                    Vector4[] frame = KfBake.FrameRows(m0, rig.HeadProxy);
                    DMat q = KfBake.HeadQ(rig, m0, out double cBind);
                    reference.Capture();
                    DMat minvRest = DMat.From(m0).AffineInverse();
                    var select = new bool[n];
                    int rigidCount = 0;
                    for (int i = 0; i < n; ++i) if (rig.Rigid[i]) ++rigidCount;
                    int take = Mathf.RoundToInt(spec.AffectedFraction * rigidCount), taken = 0;
                    for (int i = 0; i < n && taken < take; ++i) if (rig.Rigid[i]) { select[i] = true; ++taken; }
                    Float3[][] deltas = KfKeyform.MakeDeltas(rig, spec.Keys.Length, select, spec.Amplitude, spec.DeltaStyle, 7);
                    var kf = new KfKeyform(rig.Mesh, spec.Keys, spec.Start, spec.End, deltas, keyformFolder, spec.Name);
                    log.Add($"{context} {spec.Name}: n={n} affected={kf.AffectedCount} keys={spec.Keys.Length} c_bind={cBind:G6} bin={kf.BinBytes}B json={System.IO.Path.GetFileName(kf.JsonPath)} model0 col lengths {DMat.From(m0).Column(0).Length:G6}");
                    var contents = new Dictionary<KfContent, Vector4[][]>();
                    foreach (KfVariant v in spec.Variants)
                    {
                        if (!contents.ContainsKey(v.Content)) contents[v.Content] = KfBake.Content(rig, kf, v.Content, q, minvRest);
                        Vector4[][] c = contents[v.Content];
                        if (v.ScaleContentByCBind)
                        {
                            var s = new Vector4[c.Length][];
                            for (int k = 0; k < c.Length; ++k) { s[k] = new Vector4[n]; for (int i = 0; i < n; ++i) s[k][i] = c[k][i] * (float)cBind; }
                            c = s;
                        }
                        v.Baked = KfBake.Pack(rig, kf, c, v.Layout, v.Format);
                    }
                    var allPoses = new List<KfPose>(spec.Poses);
                    allPoses.AddRange(spec.ExtraPoses);
                    foreach (KfPose pose in allPoses)
                    {
                        string poseClass = Array.IndexOf(spec.Poses, pose) >= 0 ? "main" : "extra";
                        rig.SetPose(pose);
                        yield return null; yield return null;
                        reference.Capture();
                        // CPU reference per yaw (independent of every GPU variant)
                        var refs = new D3[spec.Yaws.Length][];
                        var camPos = new Vector3[spec.Yaws.Length];
                        var cpuYaw = new double[spec.Yaws.Length];
                        for (int y = 0; y < spec.Yaws.Length; ++y)
                        {
                            camPos[y] = ViewPosition(rig, spec.Yaws[y].Target, 10);
                            cpuYaw[y] = rig.CpuYaw(camPos[y]);
                            Float3[] d = kf.Evaluate(cpuYaw[y]);
                            refs[y] = new D3[n];
                            for (int s = 0; s < n; ++s) refs[y][s] = reference.World(s, d[s]);
                        }
                        // OFF output (no Keyform) per yaw
                        probe.Attach(rig.Mesh);
                        probe.Material.SetFloat("_KdMethod", 0);
                        yield return null;
                        var off = new Vector3[spec.Yaws.Length][];
                        for (int y = 0; y < spec.Yaws.Length; ++y) { cam.transform.position = camPos[y]; off[y] = probe.Read(cam, 0, n, out _); }
                        foreach (KfVariant v in spec.Variants)
                        {
                            probe.Attach(v.Baked.GpuMesh);
                            v.Baked.Apply(probe.Material, kf, frame, v.Method, v.Fetch, (float)cBind);
                            yield return null;
                            var gpu = new Vector3[spec.Yaws.Length][];
                            for (int y = 0; y < spec.Yaws.Length; ++y)
                            {
                                cam.transform.position = camPos[y];
                                gpu[y] = ToSource(probe.Read(cam, 0, n, out _), v.Baked.GpuToSource);
                            }
                            foreach (string region in new[] { "key", "mid", "mid_generic", "boundary", "outside" })
                            {
                                double maxA = 0, sumA = 0, maxU = 0, maxOff = 0; int cntA = 0, yawCount = 0;
                                for (int y = 0; y < spec.Yaws.Length; ++y)
                                {
                                    if (spec.Yaws[y].Region != region) continue;
                                    ++yawCount;
                                    for (int s = 0; s < n; ++s)
                                    {
                                        double e = (D3.From(gpu[y][s]) - refs[y][s]).Length;
                                        if (kf.Affected[s]) { maxA = Math.Max(maxA, e); sumA += e; ++cntA; } else maxU = Math.Max(maxU, e);
                                        if (region == "outside") maxOff = Math.Max(maxOff, (gpu[y][s] - off[y][s]).magnitude);
                                    }
                                }
                                if (yawCount == 0) continue;
                                agg.Row(context, spec.Name, n, v.Name, v.Class, v.Content + (v.ScaleContentByCBind ? "*c_bind" : ""), v.Format, v.Layout, v.Fetch == 0 ? "load2" : "bilinear",
                                    v.Method == 1 ? "S1_normal_length" : "constant_c_bind", pose, poseClass, region, yawCount, maxA, cntA > 0 ? sumA / cntA : 0, maxU,
                                    region == "outside" ? maxOff : double.NaN, kf.AffectedCount, v.Baked.Texture.width, v.Baked.Texture.height, v.Baked.TextureBytesFormula,
                                    UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(v.Baked.Texture));
                            }
                            // continuity across boundaries
                            for (int y = 0; y < spec.Yaws.Length; ++y)
                            {
                                if (spec.Yaws[y].Pair == "" || spec.Yaws[y].Target > Center(spec.Yaws[y])) continue;
                                for (int z = 0; z < spec.Yaws.Length; ++z)
                                {
                                    if (z == y || spec.Yaws[z].Pair != spec.Yaws[y].Pair) continue;
                                    double jump = 0, refJump = 0;
                                    for (int s = 0; s < n; ++s)
                                    {
                                        jump = Math.Max(jump, (gpu[z][s] - gpu[y][s]).magnitude);
                                        refJump = Math.Max(refJump, (refs[z][s] - refs[y][s]).Length);
                                    }
                                    pairs.Row(context, spec.Name, v.Name, pose, spec.Yaws[y].Pair, cpuYaw[y], cpuYaw[z], jump, refJump);
                                }
                            }
                            if (spec.MultiCamera && v.Class == "main" && v.Format == TextureFormat.RGBAFloat && v.Fetch == 0 && v.Layout == KfLayout.Dense)
                                MultiCamera(context, spec, v, rig, reference, kf, probe, cam, camB, pose, cams);
                        }
                        if (spec.BilinearPairs) BilinearCompare(context, spec, rig, reference, kf, probe, cam, frame, cBind, pose, camPos, cpuYaw, bil);
                    }
                    string fingerprintAfter = Fingerprint(rig.Mesh, source);
                    log.Add($"{context} {spec.Name}: source mesh+material fingerprint {(fingerprintBefore == fingerprintAfter ? "UNCHANGED" : "CHANGED")} {fingerprintBefore.Substring(0, 16)}");
                    agg.Row(context, spec.Name, n, "non_destructive", "check", "fingerprint", "", "", "", "", "", "", fingerprintBefore == fingerprintAfter ? "UNCHANGED" : "CHANGED",
                        0, 0, 0, 0, double.NaN, 0, 0, 0, 0, 0);
                }
                finally
                {
                    probe.Dispose();
                    foreach (KfVariant v in spec.Variants) v.Baked?.Dispose();
                    UnityEngine.Object.DestroyImmediate(cam.gameObject);
                    UnityEngine.Object.DestroyImmediate(camB.gameObject);
                    UnityEngine.Object.DestroyImmediate(source);
                }
            }
        }

        private static double Center(KfYaw y) => double.Parse(y.Pair.Substring(1), System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>Camera 1 m from the canonical head pivot at a head-local yaw/pitch (world distance, independent of scale).</summary>
        public static Vector3 ViewPosition(KfRig rig, double yaw, double pitch)
        {
            double a = yaw * Math.PI / 180, p = pitch * Math.PI / 180;
            var dir = new Vector3((float)(Math.Sin(a) * Math.Cos(p)), (float)Math.Sin(p), (float)(Math.Cos(a) * Math.Cos(p)));
            return rig.HeadProxy.position + rig.HeadProxy.rotation * dir;
        }

        private static Vector3[] ToSource(Vector3[] gpu, int[] gpuToSource)
        {
            var r = new Vector3[gpu.Length];
            for (int g = 0; g < gpu.Length; ++g) r[gpuToSource[g]] = gpu[g];
            return r;
        }

        private static void MultiCamera(string context, KfAccuracySpec spec, KfVariant v, KfRig rig, KfReference reference, KfKeyform kf,
            KfProbe probe, Camera camA, Camera camB, KfPose pose, Csv cams)
        {
            int n = rig.Mesh.vertexCount;
            double ya = 30, yb = -100;
            camA.transform.position = ViewPosition(rig, ya, 10);
            camB.transform.position = ViewPosition(rig, yb, -5);
            // both cameras render the same renderer and material in the same frame; nothing is changed in between
            Vector3[] ga = ToSource(probe.Read(camA, 0, n, out _), v.Baked.GpuToSource);
            Vector3[] gb = ToSource(probe.Read(camB, 0, n, out _), v.Baked.GpuToSource);
            Float3[] da = (Float3[])kf.Evaluate(rig.CpuYaw(camA.transform.position)).Clone();
            Float3[] db = kf.Evaluate(rig.CpuYaw(camB.transform.position));
            double ea = 0, eb = 0, rsep = 0, gsep = 0, mis = 0;
            for (int s = 0; s < n; ++s)
            {
                D3 ra = reference.World(s, da[s]), rb = reference.World(s, db[s]);
                ea = Math.Max(ea, (D3.From(ga[s]) - ra).Length);
                eb = Math.Max(eb, (D3.From(gb[s]) - rb).Length);
                double r = (ra - rb).Length, g = (ga[s] - gb[s]).magnitude;
                rsep = Math.Max(rsep, r); gsep = Math.Max(gsep, g); mis = Math.Max(mis, Math.Abs(g - r));
            }
            cams.Row(context, spec.Name, v.Name, pose, ya, yb, ea, eb, rsep, gsep, mis);
        }

        private static void BilinearCompare(string context, KfAccuracySpec spec, KfRig rig, KfReference reference, KfKeyform kf, KfProbe probe,
            Camera cam, Vector4[] frame, double cBind, KfPose pose, Vector3[] camPos, double[] cpuYaw, Csv bil)
        {
            int n = rig.Mesh.vertexCount;
            foreach (TextureFormat fmt in new[] { TextureFormat.RGBAFloat, TextureFormat.RGBAHalf })
            {
                KfVariant load = null, lin = null;
                foreach (KfVariant v in spec.Variants)
                    if (v.Class == "main" && v.Format == fmt && v.Layout == KfLayout.Dense && v.Content == KfContent.S1)
                    {
                        if (v.Fetch == 0) load = v; else lin = v;
                    }
                if (load == null || lin == null) continue;
                for (int y = 0; y < camPos.Length; ++y)
                {
                    if (spec.Yaws[y].Region != "mid" && spec.Yaws[y].Region != "key" && spec.Yaws[y].Region != "mid_generic") continue;
                    cam.transform.position = camPos[y];
                    probe.Attach(load.Baked.GpuMesh); load.Baked.Apply(probe.Material, kf, frame, 1, 0, (float)cBind);
                    Vector3[] a = probe.Read(cam, 0, n, out _);
                    probe.Attach(lin.Baked.GpuMesh); lin.Baked.Apply(probe.Material, kf, frame, 1, 1, (float)cBind);
                    Vector3[] b = probe.Read(cam, 0, n, out _);
                    Interval(kf, cpuYaw[y], out int lo, out int hi, out double sv);
                    double maxDiff = 0, maxDelta = 0, maxRatio = 0, maxSmall = 0;
                    for (int s = 0; s < n; ++s)
                    {
                        if (!kf.Affected[s]) continue;
                        Float3 dl = lo < 0 ? new Float3(0, 0, 0) : kf.KeyDeltas[lo][s];
                        Float3 dh = hi < 0 ? new Float3(0, 0, 0) : kf.KeyDeltas[hi][s];
                        double dd = reference.Blend[s].Vector(new D3(dh.X - dl.X, dh.Y - dl.Y, dh.Z - dl.Z)).Length;
                        double diff = (a[s] - b[s]).magnitude;
                        maxDiff = Math.Max(maxDiff, diff); maxDelta = Math.Max(maxDelta, dd);
                        if (dd > 1e-6) maxRatio = Math.Max(maxRatio, diff / dd);
                        if (dd <= 0.010) maxSmall = Math.Max(maxSmall, diff);
                    }
                    bil.Row(context, spec.Name, fmt, pose, cpuYaw[y], sv, maxDiff, maxDelta, maxRatio, maxSmall);
                }
            }
        }

        /// <summary>CPU copy of the YawKeyformEvaluator interval rule (key index -1 = virtual zero key).</summary>
        public static void Interval(KfKeyform kf, double yaw, out int lo, out int hi, out double s)
        {
            double offset = ((yaw % 360) - kf.SupportStart) % 360;
            if (offset < 0) offset += 360;
            double a = kf.SupportStart + offset;
            lo = -1; hi = -1; s = 0;
            if (a <= kf.SupportStart || a >= kf.SupportEnd) return;
            double l = kf.SupportStart, h = kf.Yaws[0];
            int k = kf.Yaws.Length;
            for (int i = 0; i < kf.Yaws.Length; ++i) { h = kf.Yaws[i]; if (a <= h) { k = i; break; } l = h; }
            if (k == kf.Yaws.Length) { l = kf.Yaws[k - 1]; h = kf.SupportEnd; }
            lo = k - 1; hi = k < kf.Yaws.Length ? k : -1;
            double t = (a - l) / (h - l);
            s = t * t * (3 - 2 * t);
        }

        public static string Fingerprint(Mesh mesh, Material material)
        {
            var sb = new System.Text.StringBuilder();
            foreach (Vector3 v in mesh.vertices) sb.Append(v.x.ToString("R")).Append(v.y.ToString("R")).Append(v.z.ToString("R"));
            foreach (Vector3 v in mesh.normals) sb.Append(v.x.ToString("R")).Append(v.y.ToString("R")).Append(v.z.ToString("R"));
            foreach (Vector4 v in mesh.tangents) sb.Append(v.ToString("R"));
            foreach (BoneWeight w in mesh.boneWeights) sb.Append(w.boneIndex0).Append(w.weight0.ToString("R")).Append(w.boneIndex1).Append(w.weight1.ToString("R"));
            foreach (Matrix4x4 b in mesh.bindposes) sb.Append(b.ToString("R"));
            foreach (int i in mesh.triangles) sb.Append(i).Append(',');
            var dp = new Vector3[mesh.vertexCount]; var dn = new Vector3[mesh.vertexCount]; var dt = new Vector3[mesh.vertexCount];
            for (int s = 0; s < mesh.blendShapeCount; ++s)
            {
                mesh.GetBlendShapeFrameVertices(s, 0, dp, dn, dt);
                for (int i = 0; i < dp.Length; ++i) sb.Append(dp[i].ToString("R")).Append(dn[i].ToString("R")).Append(dt[i].ToString("R"));
            }
            var uv3 = new List<Vector4>();
            mesh.GetUVs(3, uv3);
            foreach (Vector4 u in uv3) sb.Append(u.ToString("R"));
            sb.Append(material.shader.name).Append(material.color.ToString("R")).Append(material.renderQueue);
            foreach (string kw in material.shaderKeywords) sb.Append(kw);
            return KfKeyform.Hex(KfKeyform.Sha(System.Text.Encoding.UTF8.GetBytes(sb.ToString())));
        }
    }
}
