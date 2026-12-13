using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using VLat.Core.Evaluation;
using VLat.Core.Model;
using VLat.Core.Serialization;
using VLat.Core.Validation;
using VLat.Editor.Authoring;
using VLat.Runtime;
using Object = UnityEngine.Object;
using Vector3d = VLat.Tests.Edit.KakudollGpuRobustnessTests.Vector3d;

namespace VLat.Tests.Edit
{
    /// <summary>
    /// 頭部剛体でない頂点（髪・首の境界）の形状（局所枠 = S2、K-065）の試験。docs/experiments/GPU_NONRIGID.md の事前登録どおり。
    /// N-1: 髪束（2 Bone、関節の相対回転 φ）で数理実験 X1 の予測と一致、N-3: 髪の Mesh で影響頂点の割合、N-4: 首の境界で段差なし、
    /// N-5: 表情が法線を変える頂点は局所枠に入らない。参照は double の LBS（Σ w (B P)(p + D)）。
    /// </summary>
    [Category("Experiment")]
    public sealed class KakudollGpuNonRigidTests
    {
        private const int Layer = 25;
        private static readonly string Out = Environment.GetEnvironmentVariable("KAKUDOLL_EXPERIMENT_OUT");

        // 事前登録の閾値（測定の前に固定し、測定の後で変えない。docs/experiments/GPU_NONRIGID.md §2）。
        internal const double Nominal = 0.010;                 // 差分の公称の大きさ（10 mm）
        internal const double RestThreshold = 1e-5;            // 静止姿勢: 0.01 mm
        internal const double PredictedMax30 = 3.5e-4;         // 2 Bone・φ = 30° の最大誤差（X1: 公称の 0.035）
        internal const double PredictionTolerance = 0.2;       // ±20%
        internal const double NegativeControlMinimum = 4e-3;   // 負対照（S1・頭部の枠に固定）: 4 mm 以上
        internal const double NeckStepThreshold = 5e-5;        // 首の境界の隣り合う頂点の変位の差: 0.05 mm
        internal const double NeckNegativeMinimum = 5e-3;      // 負対照（対象外）の跳び: 5 mm 以上
        internal const double HairShareMinimum = 0.95;         // 髪の Mesh: 影響頂点 / 差分のある頂点
        internal const double ExpressionNegativeMinimum = 1e-3;// 負対照（表情の頂点を局所枠に強制）: 1 mm 以上
        private static readonly double[] EvalYaws = { -90, -60, -30, 0, 30, 60 };   // キー単独・隣のキーと半々・最初のキーの半分（X1と同じ組）

        /// <summary>N-1: 局所枠（S2）が、静止姿勢で厳密、2 Bone・φ = 30° で X1 の予測（公称 10 mm の 0.035 ± 20%）に一致。
        /// 負対照: 動くBoneを静的とみなす（頭部の枠に固定 = S1 を全頂点に）と 4 mm 以上。</summary>
        [TestCase(CloudTopology.HeadChild)]
        [TestCase(CloudTopology.Chain2)]
        public void N1_LocalFrameMatchesPrediction(CloudTopology topology)
        {
            var csv = new StringBuilder("topology,phi,dynamic,affected,local_frame,max_mm,mean_mm\n");
            double rest, moved, broken;
            using (var rig = new CloudRig(topology, seed: 11))
            {
                using var build = rig.Compile(dynamic: true);
                Assert.That(build.Report.localFrameVertices, Is.GreaterThan(0), string.Join("\n", build.Report.warnings));
                rest = rig.MaxError(build, 0, out var restMean);
                csv.AppendLine(Row(topology, 0, true, build, rest, restMean));
                moved = rig.MaxError(build, 30, out var movedMean);
                csv.AppendLine(Row(topology, 30, true, build, moved, movedMean));
            }
            using (var rig = new CloudRig(topology, seed: 11))
            {
                using var build = rig.Compile(dynamic: false);
                broken = rig.MaxError(build, 30, out var brokenMean);
                csv.AppendLine(Row(topology, 30, false, build, broken, brokenMean));
            }
            Write("nonrigid-n1-" + topology + ".csv", csv.ToString());
            Debug.Log($"[KakudollGpuNonRigid] N-1 {topology}: rest {rest * 1000:F5} mm, phi 30 {moved * 1000:F4} mm (predicted {PredictedMax30 * 1000:F2} ± 20%), static-bone control {broken * 1000:F3} mm");
            Assert.That(double.IsNaN(rest) || double.IsNaN(moved) || double.IsNaN(broken), Is.False, "NaN");
            Assert.That(rest, Is.LessThanOrEqualTo(RestThreshold), "N-1: 静止姿勢で厳密");
            Assert.That(moved, Is.InRange(PredictedMax30 * (1 - PredictionTolerance), PredictedMax30 * (1 + PredictionTolerance)), "N-1: φ = 30° で X1 の予測");
            Assert.That(broken, Is.GreaterThanOrEqualTo(NegativeControlMinimum), "N-1 負対照: 頭部の枠に固定すると大きくずれる");
        }

        /// <summary>N-3: 髪の Mesh（全頂点が髪の Bone だけ、頭部の weight なし）で、差分のある頂点の 95% 以上が GPU で適用され、
        /// 関節を 0・15・30° 回したときの最大誤差が N-1 の範囲（静止 0.01 mm、30° で予測の上限以下）。</summary>
        [Test]
        public void N3_HairMeshIsCovered()
        {
            using var rig = new CloudRig(CloudTopology.Chain2, seed: 23, vertices: 2997, groups: 111);
            using var build = rig.Compile(dynamic: true);
            var share = (double)build.Report.affectedVertices / build.Report.keyformVertices;
            Assert.That(build.Report.localFrameBlendedVertices, Is.EqualTo(build.Report.localFrameVertices));
            Assert.That(build.Report.localFrameTwoBoneVertices, Is.EqualTo(build.Report.localFrameBlendedVertices));
            var errors = new Dictionary<double, double>();
            foreach (var phi in new[] { 0.0, 15, 30 }) errors[phi] = rig.MaxError(build, phi, out _);
            Debug.Log($"[KakudollGpuNonRigid] N-3 hair mesh: affected {build.Report.affectedVertices}/{build.Report.keyformVertices} ({share:P1}), " +
                      $"local frame {build.Report.localFrameVertices}, excluded {build.Report.excludedNonRigidVertices}; max error 0° {errors[0] * 1000:F5} mm, " +
                      $"15° {errors[15] * 1000:F4} mm, 30° {errors[30] * 1000:F4} mm");
            Assert.That(share, Is.GreaterThanOrEqualTo(HairShareMinimum), "N-3: 影響頂点の割合");
            Assert.That(errors[0], Is.LessThanOrEqualTo(RestThreshold), "N-3: 静止姿勢");
            Assert.That(errors[30], Is.LessThanOrEqualTo(PredictedMax30 * (1 + PredictionTolerance)), "N-3: 30°");
            Assert.That(errors[15], Is.LessThanOrEqualTo(errors[30]), "N-3: 回転が小さいほど誤差が小さい");
        }

        /// <summary>N-4: 首の境界（Neck → Head の weight が連続に変わる帯）に同じ差分を置くと、静止姿勢で隣り合う頂点の変位の差が
        /// 参照（差 0）と 0.05 mm 以内。負対照: 以前の規則（非剛体を対象外）では差分の大きさの跳び（5 mm 以上）が出る。</summary>
        [Test]
        public void N4_NeckBoundaryHasNoStep()
        {
            double step, excludedStep, turned;
            using (var rig = new NeckRig())
            {
                using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
                Assert.That(build.Report.localFrameVertices, Is.GreaterThan(0));
                var blended = rig.Mesh.boneWeights.Count(w => w.weight0 > 0 && w.weight1 > 0);
                Assert.That(build.Report.localFrameBlendedVertices, Is.EqualTo(blended).And.LessThan(build.Report.localFrameVertices));
                step = rig.MaxStep(build, 0);
                turned = rig.MaxStep(build, 40);
            }
            using (var rig = new NeckRig())
            {
                using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers,
                    new KakudollGpuCompileOptions { NonRigid = KakudollNonRigidPolicy.Exclude });
                excludedStep = rig.MaxStep(build, 0);
            }
            Debug.Log($"[KakudollGpuNonRigid] N-4 neck: rest step {step * 1000:F5} mm, head turned 40° step {turned * 1000:F4} mm (recorded), excluded-policy step {excludedStep * 1000:F3} mm");
            Assert.That(double.IsNaN(step) || double.IsNaN(excludedStep), Is.False, "NaN");
            Assert.That(step, Is.LessThanOrEqualTo(NeckStepThreshold), "N-4: 段差なし");
            Assert.That(excludedStep, Is.GreaterThanOrEqualTo(NeckNegativeMinimum), "N-4 負対照: 対象外では段差が測れる");
        }

        /// <summary>N-5: 表情 BlendShape が法線を変える頂点は局所枠に入らず（頭部の枠で近似）、表情 50% で局所枠の頂点の誤差が N-1 の範囲（静止 0.01 mm）。
        /// 負対照: 表情の頂点を局所枠に強制すると 1 mm 以上の誤差（1 次の誤差）。</summary>
        [Test]
        public void N5_ExpressionVerticesStayOutOfLocalFrame()
        {
            double honest, forced;
            int localFrame, approximation;
            using (var rig = new CloudRig(CloudTopology.HeadChild, seed: 31, vertices: 1998, groups: 111, expression: true))
            {
                using var build = rig.Compile(dynamic: true);
                localFrame = build.Report.localFrameVertices;
                approximation = build.Report.headApproximationVertices;
                honest = rig.MaxError(build, 0, out _, shapeWeight: 50);
            }
            using (var rig = new CloudRig(CloudTopology.HeadChild, seed: 31, vertices: 1998, groups: 111, expression: true))
            {
                using var build = rig.Compile(dynamic: true, forceLocalFrame: true);
                forced = rig.MaxError(build, 0, out _, shapeWeight: 50);
            }
            Debug.Log($"[KakudollGpuNonRigid] N-5 expression 50%: local frame {localFrame}, head approximation {approximation}, max {honest * 1000:F5} mm; forced local frame {forced * 1000:F3} mm");
            Assert.That(approximation, Is.GreaterThan(0), "表情の頂点は頭部の枠の近似へ");
            Assert.That(localFrame, Is.GreaterThan(0), "表情のない頂点は局所枠");
            Assert.That(honest, Is.LessThanOrEqualTo(RestThreshold), "N-5: 表情 50% で局所枠の頂点の誤差が N-1 の範囲");
            Assert.That(forced, Is.GreaterThanOrEqualTo(ExpressionNegativeMinimum), "N-5 負対照: 表情の頂点を局所枠に強制すると 1 次の誤差");
        }

        /// <summary>2 Bone 用の計算は等長直交の枠に限り、1 本や 3 本以上、歪んだ枠には適用しない。</summary>
        [Test]
        public void TwoBoneFrame_RequiresTwoWeightsAndOrthogonalEqualLengths()
        {
            var pair = new BoneWeight { boneIndex0 = 1, weight0 = .65f, boneIndex1 = 2, weight1 = .35f };
            bool Accept(Vector3 n, Vector3 t) => KakudollGpuCompiler.UseTwoBoneFrame(pair, n, t);
            Assert.That(Accept(Vector3.up * 2, Vector3.left * 2), Is.True);
            Assert.That(Accept(Vector3.up * 2, Vector3.left), Is.False);
            Assert.That(Accept(Vector3.up, (Vector3.left + Vector3.up).normalized), Is.False);
            Assert.That(Accept(Vector3.zero, Vector3.zero), Is.False);
            pair.weight2 = .1f;
            pair.weight1 = .25f;
            Assert.That(Accept(Vector3.up, Vector3.left), Is.False);
            pair.weight0 = 1;
            pair.weight1 = pair.weight2 = 0;
            Assert.That(Accept(Vector3.up, Vector3.left), Is.False);
        }

        /// <summary>N-6。20° の相対回転で軸を振り、LBS との最大誤差を GPU で測る。旧版の方式 3 も同じ頂点で比較する。</summary>
        [Test]
        public void N6_TwoBoneFrame_BoundsWorstAxisWithoutReducingTheAuthoredDelta()
        {
            const int count = 21;
            const float weight = .35f, distance = .007f;
            using var rig = new CloudRig(CloudTopology.HeadChild, 42, count, count);
            rig.Mesh.normals = Enumerable.Repeat(Vector3.up, count).ToArray();
            rig.Mesh.tangents = Enumerable.Repeat(new Vector4(-1, 0, 0, 1), count).ToArray();
            rig.Mesh.boneWeights = Enumerable.Range(0, count).Select(i =>
                new BoneWeight { boneIndex0 = 3, weight0 = 1 - weight, boneIndex1 = 4 + i, weight1 = weight }).ToArray();
            var delta = Enumerable.Repeat(new Float3(0, 0, distance), count).ToArray();
            var built = KeyformDocumentBuilder.Create(rig.Document.Metadata.TargetAvatar.MeshBindings.Single(),
                VlatBlendShapeKeyformImporter.CalculateTopologyHash(rig.Mesh), new[] { 0d }, new[] { delta }, -90, 90);
            Assert.That(built.Success, Is.True);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, built.Document, built.Buffers,
                new KakudollGpuCompileOptions { IsDynamicBone = b => b != rig.Head, ReleaseTextureCpuCopy = false });
            Assert.That(build.Report.localFrameTwoBoneVertices, Is.EqualTo(count));
            using var probe = new KakudollGpuRobustnessTests.IndexProbe(rig.Face, rig.Head, rig.Mesh, build);
            var camera = rig.Camera(0);
            var bones = rig.Face.bones;
            double Worst(float angle)
            {
                var expected = new Vector3[count];
                for (int i = 0; i < count; ++i)
                {
                    float tilt = i * Mathf.PI / (2 * (count - 1));
                    var axis = Mathf.Cos(tilt) * Vector3.forward + Mathf.Sin(tilt) * (Vector3.right + Vector3.up).normalized;
                    var rotation = Quaternion.AngleAxis(angle, axis);
                    bones[4 + i].localRotation = rotation;
                    expected[i] = distance * Vector3.Lerp(Vector3.forward, rotation * Vector3.forward, weight);
                }
                probe.Geometry = false;
                var rest = probe.Read(camera, 0);
                probe.Geometry = true;
                var posed = probe.Read(camera, 0);
                double worst = 0;
                for (int i = 0; i < count; ++i)
                {
                    var d = expected[i];
                    var error = posed[i] - rest[i] - new Vector3d { X = d.x, Y = d.y, Z = d.z };
                    worst = Math.Max(worst, 1000 * error.Magnitude);
                }
                return worst;
            }
            try
            {
                Assert.That(Worst(0), Is.LessThan(.01));
                var current = Worst(20);
                // 単位直交枠なので係数は共通。新しく生成したテスト用テクスチャの方式だけを戻す。
                var data = build.DeltaTexture.GetPixelData<ushort>(0);
                for (int i = 3; i < data.Length; i += 4)
                    if (data[i] == Mathf.FloatToHalf(4)) data[i] = Mathf.FloatToHalf(3);
                build.DeltaTexture.Apply(false, false);
                var legacy = Worst(20);
                Debug.Log($"[KakudollGpuNonRigid] N-6 max {current:F6} mm, legacy {legacy:F6} mm");
                Assert.That(current, Is.LessThanOrEqualTo(.1));
                Assert.That(legacy, Is.GreaterThan(.1));
            }
            finally { Object.DestroyImmediate(camera.gameObject); }
        }

        /// <summary>N-7。等しい重みで逆向きに回し、法線と外積がほぼ潰れたときに接線方向だけが残ることを確かめる。</summary>
        [Test]
        public void N7_TwoBoneFrame_FadesTheCrossProductAtRankLoss()
        {
            using var rig = new CloudRig(CloudTopology.HeadChild, 7, vertices: 3, groups: 1);
            rig.Mesh.normals = Enumerable.Repeat(Vector3.up, 3).ToArray();
            rig.Mesh.tangents = Enumerable.Repeat(new Vector4(1, 0, 0, 1), 3).ToArray();
            rig.Mesh.boneWeights = Enumerable.Repeat(new BoneWeight
                { boneIndex0 = 3, weight0 = .5f, boneIndex1 = 4, weight1 = .5f }, 3).ToArray();
            using var build = rig.Compile(dynamic: true);
            Assert.That(build.Report.localFrameTwoBoneVertices, Is.EqualTo(3));
            using var probe = new KakudollGpuRobustnessTests.IndexProbe(rig.Face, rig.Head, rig.Mesh, build);
            var delta = new Float3[3];
            new KeyformReferenceEvaluator(rig.Document, rig.Buffers).Evaluate(0, delta);
            var camera = rig.Camera(0);
            try
            {
                foreach (var rotation in new[] { Quaternion.AngleAxis(179.99f, Vector3.right), new Quaternion(1, 0, 0, 0) })
                {
                    rig.Face.bones[4].localRotation = rotation;
                    probe.Geometry = false;
                    var before = probe.Read(camera, 0);
                    probe.Geometry = true;
                    var after = probe.Read(camera, 0);
                    for (int i = 0; i < delta.Length; ++i)
                    {
                        var error = after[i] - before[i] - new Vector3d { X = delta[i].X };
                        Assert.That(double.IsNaN(error.Magnitude), Is.False);
                        Assert.That(error.Magnitude, Is.LessThan(RestThreshold));
                    }
                }
            }
            finally { Object.DestroyImmediate(camera.gameObject); }
        }

        private static string Row(CloudTopology topology, double phi, bool dynamic, KakudollGpuBuild build, double max, double mean) =>
            string.Join(",", topology, F(phi), dynamic, build.Report.affectedVertices, build.Report.localFrameVertices, F(max * 1000), F(mean * 1000));

        private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);

        private static void Write(string name, string content)
        {
            if (string.IsNullOrEmpty(Out)) return;
            Directory.CreateDirectory(Out);
            File.WriteAllText(Path.Combine(Out, name), content);
        }

        public enum CloudTopology { HeadChild, Chain2 }

        private static Transform Bone(string name, Transform parent, Vector3 local)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false);
            t.localPosition = local;
            return t;
        }

        private static Vector3 RandomUnit(System.Random r)
        {
            while (true)
            {
                var v = new Vector3((float)(r.NextDouble() * 2 - 1), (float)(r.NextDouble() * 2 - 1), (float)(r.NextDouble() * 2 - 1));
                var m = v.magnitude;
                if (m > 0.05f && m <= 1) return v / m;
            }
        }

        private static Vector3 RandomPerpendicular(System.Random r, Vector3 n)
        {
            while (true)
            {
                var p = Vector3.Cross(n, RandomUnit(r));
                if (p.sqrMagnitude > 1e-4f) return p.normalized;
            }
        }

        // 頂点ごとに独立な髪束の集まり（X1 と同じ分布: 法線・接線は乱数、差分は K = 3・広がり 10°・大きさ 0.3〜1.0 × 公称、weight は 0.05〜0.95）。
        // HeadChild: Head と髪の根元（Head の子）の 2 Bone。Chain2: 髪の根元と先端の 2 Bone（頭部の weight なし）。
        internal sealed class CloudRig : IDisposable
        {
            internal readonly GameObject Root;
            internal readonly Transform Head;
            internal readonly SkinnedMeshRenderer Face;
            internal readonly Mesh Mesh;
            internal readonly VlatDocument Document;
            internal readonly IReadOnlyList<byte[]> Buffers;
            private readonly Transform[] _roots, _tips;
            private readonly KeyformReferenceEvaluator _evaluator;
            private readonly Vector3[] _shapeDelta;
            private readonly Material _material;
            private readonly CloudTopology _topology;
            private readonly System.Random _poseRandom;
            private readonly List<Object> _owned = new List<Object>();

            internal CloudRig(CloudTopology topology, int seed, int vertices = 5997, int groups = 200, bool expression = false)
            {
                _topology = topology;
                var r = new System.Random(seed);
                _poseRandom = new System.Random(seed * 7 + 1);
                Root = new GameObject("CloudRig");
                try
                {
                    var hips = Bone("Hips", Root.transform, new Vector3(0, 1.0f, 0));
                    var spine = Bone("Spine", hips, new Vector3(0, 0.2f, 0));
                    var neck = Bone("Neck", spine, new Vector3(0, 0.25f, 0));
                    Head = Bone("Head", neck, new Vector3(0, 0.1f, 0.01f));
                    _roots = new Transform[groups]; _tips = new Transform[groups];
                    for (var g = 0; g < groups; g++)
                    {
                        var offset = new Vector3((float)(r.NextDouble() * 0.16 - 0.08), (float)(0.06 + r.NextDouble() * 0.08), (float)(r.NextDouble() * 0.16 - 0.08));
                        _roots[g] = Bone("HairRoot" + g, Head, offset);
                        _tips[g] = Bone("HairTip" + g, _roots[g], new Vector3(0, -0.04f, 0));
                    }
                    var faceObject = new GameObject("Face") { layer = Layer };
                    faceObject.transform.SetParent(Root.transform, false);
                    Face = faceObject.AddComponent<SkinnedMeshRenderer>();
                    Face.enabled = false;
                    var bones = new List<Transform> { hips, spine, neck, Head };
                    bones.AddRange(_roots); bones.AddRange(_tips);
                    var positions = new Vector3[vertices]; var normals = new Vector3[vertices]; var tangents = new Vector4[vertices];
                    var weights = new BoneWeight[vertices];
                    for (var i = 0; i < vertices; i++)
                    {
                        var g = i % groups;
                        var near = _roots[g].TransformPoint(new Vector3((float)(r.NextDouble() * 0.02 - 0.01), (float)(-r.NextDouble() * 0.04), (float)(r.NextDouble() * 0.02 - 0.01)));
                        positions[i] = faceObject.transform.InverseTransformPoint(near);
                        var n = RandomUnit(r);
                        normals[i] = n;
                        var t = RandomPerpendicular(r, n);
                        tangents[i] = new Vector4(t.x, t.y, t.z, 1);
                        var w = (float)(0.05 + 0.9 * r.NextDouble());
                        weights[i] = topology == CloudTopology.HeadChild
                            ? new BoneWeight { boneIndex0 = 3, weight0 = 1 - w, boneIndex1 = 4 + g, weight1 = w }
                            : new BoneWeight { boneIndex0 = 4 + g, weight0 = 1 - w, boneIndex1 = 4 + groups + g, weight1 = w };
                    }
                    Mesh = new Mesh { name = "Cloud", indexFormat = IndexFormat.UInt32 };
                    _owned.Add(Mesh);
                    Mesh.vertices = positions;
                    Mesh.triangles = Enumerable.Range(0, vertices / 3 * 3).ToArray();
                    Mesh.normals = normals;
                    Mesh.tangents = tangents;
                    Mesh.boneWeights = weights;
                    Mesh.bindposes = bones.Select(b => b.worldToLocalMatrix * faceObject.transform.localToWorldMatrix).ToArray();
                    if (expression)
                    {
                        // 半分の頂点で、表情が法線を約20°回す（接線は変えない）。位置も少し動かす。
                        _shapeDelta = new Vector3[vertices];
                        var dn = new Vector3[vertices];
                        for (var i = 0; i < vertices; i += 2)
                        {
                            _shapeDelta[i] = new Vector3(0, 0.001f, 0.0005f);
                            dn[i] = Vector3.Cross(tangents[i], normals[i]).normalized * 0.36f;
                        }
                        Mesh.AddBlendShapeFrame("Expression", 100, _shapeDelta, dn, null);
                    }
                    Mesh.RecalculateBounds();
                    Face.sharedMesh = Mesh; Face.bones = bones.ToArray(); Face.rootBone = hips; Face.updateWhenOffscreen = true;
                    _material = new Material(Shader.Find(KakudollGpuCompiler.ShaderName)) { name = "CloudMat" };
                    _owned.Add(_material);
                    Face.sharedMaterial = _material;

                    // 差分（X1 の make_deltas と同じ分布）。キーは Yaw −60・0・60（支持区間 −120〜120）。
                    var keys = 3;
                    var deltas = new List<Float3[]>();
                    for (var k = 0; k < keys; k++) deltas.Add(new Float3[vertices]);
                    for (var i = 0; i < vertices; i++)
                    {
                        var d0 = RandomUnit(r);
                        for (var k = 0; k < keys; k++)
                        {
                            var perp = RandomPerpendicular(r, d0);
                            var dir = (d0 + (float)(Math.Tan(10 * Math.PI / 180) * r.NextDouble()) * perp).normalized;
                            var mag = Nominal * (0.3 + 0.7 * r.NextDouble());
                            deltas[k][i] = new Float3(dir.x * mag, dir.y * mag, dir.z * mag);
                        }
                    }
                    var binding = new MeshBinding("Face", Mesh.name, vertices, PositionHashUtility.Calculate(Mesh), new[] { new VlatMaterialSlot(0, "CloudMat", KakudollGpuCompiler.ShaderName) });
                    var built = KeyformDocumentBuilder.Create(binding, VlatBlendShapeKeyformImporter.CalculateTopologyHash(Mesh), new[] { -60.0, 0, 60 }, deltas, -120, 120);
                    Assert.That(built.Success, Is.True, string.Join("\n", built.Diagnostics.Select(x => x.Message)));
                    Document = built.Document;
                    Buffers = built.Buffers;
                    _evaluator = new KeyformReferenceEvaluator(Document, Buffers);
                    Face.enabled = true;
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            internal KakudollGpuBuild Compile(bool dynamic, bool forceLocalFrame = false) =>
                KakudollGpuCompiler.Compile(Root.transform, Head, Document, Buffers, new KakudollGpuCompileOptions
                {
                    IsDynamicBone = dynamic ? (Func<Transform, bool>)(t => t.name.StartsWith("Hair", StringComparison.Ordinal)) : null,
                    ForceLocalFrameForExpressionVertices = forceLocalFrame,
                });

            // 関節の相対回転 φ（髪束ごとに乱数の軸）で姿勢を作り、6 つの視点で GPU と参照の差の最大（m）を返す。対象外の頂点は動かないことも確かめる。
            internal double MaxError(KakudollGpuBuild build, double phi, out double mean, float shapeWeight = 0)
            {
                for (var g = 0; g < _roots.Length; g++)
                {
                    _roots[g].localRotation = Quaternion.AngleAxis((float)phi, RandomUnit(_poseRandom));
                    _tips[g].localRotation = _topology == CloudTopology.Chain2 ? Quaternion.AngleAxis((float)phi, RandomUnit(_poseRandom)) : Quaternion.identity;
                }
                var eligible = KakudollGpuRobustnessTests.Eligible(build, Mesh.vertexCount);
                using var probe = new KakudollGpuRobustnessTests.IndexProbe(Face, Head, Mesh, build);
                if (shapeWeight > 0) probe.SetShapeWeight(shapeWeight);
                double max = 0, sum = 0;
                var count = 0;
                foreach (var yaw in EvalYaws)
                {
                    var camera = Camera(yaw);
                    try
                    {
                        var gpu = probe.Read(camera, 0);
                        var local = Head.InverseTransformPoint(camera.transform.position);
                        Assert.That(AngleEvaluator.TryCalculateAngles(new Float3(local.x, local.y, local.z), out var angles), Is.True);
                        var reference = Reference(angles.Yaw, eligible, shapeWeight / 100.0);
                        for (var i = 0; i < gpu.Length; i++)
                        {
                            var e = (gpu[i] - reference[i]).Magnitude;
                            if (double.IsNaN(e)) { mean = double.NaN; return double.NaN; }
                            if (!eligible[i]) { Assert.That(e, Is.LessThanOrEqualTo(RestThreshold), "対象外の頂点が動いた: " + i); continue; }
                            max = Math.Max(max, e); sum += e; count++;
                        }
                    }
                    finally { Object.DestroyImmediate(camera.gameObject); }
                }
                mean = count > 0 ? sum / count : 0;
                return max;
            }

            internal Camera Camera(double yaw)
            {
                var go = new GameObject("CloudCamera");
                var camera = go.AddComponent<Camera>();
                camera.enabled = false;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.clear;
                var direction = Head.TransformDirection(Quaternion.Euler(0, (float)yaw, 0) * Vector3.forward);
                go.transform.position = Head.position + direction * 0.8f;
                go.transform.LookAt(Head.position, Head.up);
                return camera;
            }

            // Σ w (B P)(p + s·dp + D)（double）。D は対象の頂点だけ。
            private Vector3d[] Reference(double yaw, bool[] withDelta, double shape)
            {
                var n = Mesh.vertexCount;
                var delta = new Float3[n];
                _evaluator.Evaluate(yaw, delta);
                var bones = Face.bones; var bind = Mesh.bindposes;
                var matrices = new Matrix4x4[bones.Length];
                for (var b = 0; b < bones.Length; b++) matrices[b] = bones[b].localToWorldMatrix * bind[b];
                var vertices = Mesh.vertices; var bw = Mesh.boneWeights;
                var result = new Vector3d[n];
                for (var i = 0; i < n; i++)
                {
                    double x = vertices[i].x, y = vertices[i].y, z = vertices[i].z;
                    if (_shapeDelta != null) { x += shape * _shapeDelta[i].x; y += shape * _shapeDelta[i].y; z += shape * _shapeDelta[i].z; }
                    if (withDelta[i]) { x += delta[i].X; y += delta[i].Y; z += delta[i].Z; }
                    var p = new Vector3d();
                    void Add(int bone, float w)
                    {
                        if (w == 0) return;
                        var m = matrices[bone];
                        p.X += w * (m.m00 * x + m.m01 * y + m.m02 * z + m.m03);
                        p.Y += w * (m.m10 * x + m.m11 * y + m.m12 * z + m.m13);
                        p.Z += w * (m.m20 * x + m.m21 * y + m.m22 * z + m.m23);
                    }
                    Add(bw[i].boneIndex0, bw[i].weight0); Add(bw[i].boneIndex1, bw[i].weight1);
                    result[i] = p;
                }
                return result;
            }

            public void Dispose()
            {
                Object.DestroyImmediate(Root);
                foreach (var o in _owned) if (o != null) Object.DestroyImmediate(o);
            }
        }

        // 首の境界: 円筒（Neck → Head）。weight は Neck 1 から Head 1 へ帯の中で連続に変わる。全頂点に同じ差分。
        internal sealed class NeckRig : IDisposable
        {
            internal readonly GameObject Root;
            internal readonly Transform Head, Neck;
            internal readonly SkinnedMeshRenderer Face;
            internal readonly Mesh Mesh;
            internal readonly VlatDocument Document;
            internal readonly IReadOnlyList<byte[]> Buffers;
            private const int Rings = 24, Segments = 24;
            private readonly Material _material;

            internal NeckRig()
            {
                Root = new GameObject("NeckRig");
                var hips = Bone("Hips", Root.transform, new Vector3(0, 1.0f, 0));
                var spine = Bone("Spine", hips, new Vector3(0, 0.2f, 0));
                Neck = Bone("Neck", spine, new Vector3(0, 0.25f, 0));
                Head = Bone("Head", Neck, new Vector3(0, 0.1f, 0.01f));
                var faceObject = new GameObject("Face") { layer = Layer };
                faceObject.transform.SetParent(Root.transform, false);
                Face = faceObject.AddComponent<SkinnedMeshRenderer>();
                var positions = new List<Vector3>(); var normals = new List<Vector3>(); var tangents = new List<Vector4>(); var weights = new List<BoneWeight>();
                var y0 = Head.position.y - 0.03f; var y1 = Head.position.y + 0.03f;
                for (var ring = 0; ring <= Rings; ring++)
                {
                    var y = Neck.position.y - 0.02f + (Head.position.y + 0.08f - (Neck.position.y - 0.02f)) * ring / Rings;
                    var head = Mathf.Clamp01((y - y0) / (y1 - y0));
                    for (var s = 0; s < Segments; s++)
                    {
                        var a = 2 * Mathf.PI * s / Segments;
                        var radial = new Vector3(Mathf.Sin(a), 0, Mathf.Cos(a));
                        positions.Add(new Vector3(0, y, 0.01f) + radial * 0.05f);
                        normals.Add(radial);
                        tangents.Add(new Vector4(Mathf.Cos(a), 0, -Mathf.Sin(a), 1));
                        weights.Add(head >= 1 ? new BoneWeight { boneIndex0 = 3, weight0 = 1 } : head <= 0 ? new BoneWeight { boneIndex0 = 2, weight0 = 1 }
                            : new BoneWeight { boneIndex0 = 3, weight0 = head, boneIndex1 = 2, weight1 = 1 - head });
                    }
                }
                var triangles = new List<int>();
                for (var ring = 0; ring < Rings; ring++)
                    for (var s = 0; s < Segments; s++)
                    {
                        int a = ring * Segments + s, b = ring * Segments + (s + 1) % Segments, c = a + Segments, d = b + Segments;
                        triangles.AddRange(new[] { a, c, b, b, c, d });
                    }
                Mesh = new Mesh { name = "NeckBand" };
                Mesh.SetVertices(positions); Mesh.SetTriangles(triangles, 0); Mesh.SetNormals(normals); Mesh.SetTangents(tangents);
                Mesh.boneWeights = weights.ToArray();
                var bones = new[] { hips, spine, Neck, Head };
                Mesh.bindposes = bones.Select(b => b.worldToLocalMatrix * faceObject.transform.localToWorldMatrix).ToArray();
                Mesh.RecalculateBounds();
                Face.sharedMesh = Mesh; Face.bones = bones; Face.rootBone = hips; Face.updateWhenOffscreen = true;
                _material = new Material(Shader.Find(KakudollGpuCompiler.ShaderName));
                Face.sharedMaterial = _material;
                var n = positions.Count;
                var deltas = new List<Float3[]>();
                foreach (var scale in new[] { 0.8, 1.0, 0.6 })
                    deltas.Add(Enumerable.Repeat(new Float3(0.006 * scale, 0.004 * scale, 0.006 * scale), n).ToArray());
                var binding = new MeshBinding("Face", Mesh.name, n, PositionHashUtility.Calculate(Mesh), new[] { new VlatMaterialSlot(0, "Neck", KakudollGpuCompiler.ShaderName) });
                var built = KeyformDocumentBuilder.Create(binding, VlatBlendShapeKeyformImporter.CalculateTopologyHash(Mesh), new[] { -60.0, 0, 60 }, deltas, -120, 120);
                Assert.That(built.Success, Is.True);
                Document = built.Document; Buffers = built.Buffers;
            }

            // 頭を回した姿勢で、正面の視点から読み、縦に隣り合う頂点の変位（形状あり − なし）の差の最大（m）。参照の差は 0（同じ差分・静止姿勢）。
            internal double MaxStep(KakudollGpuBuild build, double headTurn)
            {
                Head.localRotation = Quaternion.Euler(0, (float)headTurn, 0);
                using var probe = new KakudollGpuRobustnessTests.IndexProbe(Face, Head, Mesh, build);
                var go = new GameObject("NeckCamera");
                try
                {
                    var camera = go.AddComponent<Camera>();
                    camera.enabled = false;
                    camera.clearFlags = CameraClearFlags.SolidColor;
                    camera.backgroundColor = Color.clear;
                    go.transform.position = Head.position + Head.forward * 0.8f;
                    go.transform.LookAt(Head.position);
                    var on = probe.Read(camera, 0);
                    probe.Geometry = false;
                    var off = probe.Read(camera, 0);
                    double max = 0;
                    for (var ring = 0; ring < Rings; ring++)
                        for (var s = 0; s < Segments; s++)
                        {
                            int a = ring * Segments + s, b = a + Segments;
                            var da = on[a] - off[a]; var db = on[b] - off[b];
                            var e = (da - db).Magnitude;
                            if (double.IsNaN(e)) return double.NaN;
                            max = Math.Max(max, e);
                        }
                    return max;
                }
                finally { Object.DestroyImmediate(go); }
            }

            public void Dispose()
            {
                Object.DestroyImmediate(Root);
                Object.DestroyImmediate(Mesh);
                Object.DestroyImmediate(_material);
            }
        }
    }
}
