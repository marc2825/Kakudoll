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

namespace VLat.Tests.Edit
{
    /// <summary>
    /// GPU Runtime（一般Unity）の形状の頑健性の試験。docs/experiments/GPU_ROBUSTNESS.md の事前登録どおり、
    /// スケール・回転・rootBone・頂点番号の置き方を変えた条件で、製品のShader関数（KdView・KdVisibleView・KdDeformView）の結果を
    /// double の参照（Σ w (B P)(p + D)）と比べる。わざと壊した実装（負対照）が検出されることも確かめる。
    /// 読み戻しは点トポロジー（KakudollGpuIndexProbe.shader。製品の参照Shaderと同じ頂点入力・頂点番号のキーワード）。
    /// </summary>
    [Category("Experiment")]
    public sealed class KakudollGpuRobustnessTests
    {
        private const int Layer = 27;
        // 読み戻しのRendererだけが載るLayer。同時にある試験体の描画が読み戻しに写り込まないようにする（1回目の実行で写り込んだ）。
        private const int ProbeLayer = 26;
        private static readonly string Out = Environment.GetEnvironmentVariable("KAKUDOLL_EXPERIMENT_OUT");

        // 事前登録の閾値（測定の前に固定し、測定の後で変えない。docs/experiments/GPU_ROBUSTNESS.md §2）。
        internal const double AbsoluteThreshold = 1e-4;          // 頭部剛体の誤差: 0.1 mm
        internal const double RelativeThreshold = 2e-3;          // 頭部剛体の誤差: 2e-3 × |δ|（halfの丸め 4.9e-4 の約4倍）
        internal const double NegativeControlMinimum = 1e-3;     // 負対照: 1 mm を超える誤差として検出されること
        internal const double RigidMotionThreshold = 1e-5;       // MT1: 頭部局所の位置の差
        internal const double DistanceScaleRelative = 1e-4;      // MT2: 変位が s 倍になること（相対）
        internal const double CameraInvarianceThreshold = 1e-6;  // MT3: Cameraの向き・FOV・頭部への線上の移動で変わらないこと
        internal const double LayoutThreshold = 1e-6;            // MT4: 頂点番号の置き方・タイル幅で位置が変わらないこと
        internal const double MirrorThreshold = 1e-5;            // MT5: 左右反転
        internal const double CpuGpuThreshold = 1e-4;            // MT7: CPU Runtime（BlendShape）・GPU・doubleの参照
        internal const double LutThreshold = 2e-3;               // MT8: LUTとVlatAppearanceBinderの値（A1と同じ）
        internal const int CoverageThresholdPixels = 5;          // 製品のpassの被覆（XOR）
        internal const int PropertySeeds = 200;

        /// <summary>v0.5 の実キー間の直線補間、両端の中立への遷移、視点の枠を D3D11 の読み戻しで検証します。</summary>
        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void LinearKeyformsAndViewFrame_MatchReference(bool pitchGrid, bool staticHead)
        {
            var spec = RigSpec.Fixed();
            if (!pitchGrid) spec.Pitches = null;
            spec.Linear = true;
            spec.RootScale = 1.2f;
            var angle = Math.PI / 12;
            spec.Frame = new ViewFrame(new[] { 0, Math.Sin(angle), 0, Math.Cos(angle) },
                staticHead ? new double[3] : new[] { 0.03, 0.08, -0.04 });
            using var rig = new Rig(spec);
            var options = new KakudollGpuCompileOptions { HeadSource = staticHead ? KakudollHeadSource.ObjectMatrix : KakudollHeadSource.Component };
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers, options);
            Assert.That(build.Report.unsupported.Any(s => s.Contains("viewFrame") || s.Contains("直線")), Is.False);
            Assert.That(build.Materials[rig.Face][0].GetFloat("_KdGeometryLinear"), Is.EqualTo(1f));
            if (staticHead) KakudollGpuCompiler.ApplyStatic(build, rig.Head);
            using var probe = new IndexProbe(rig, build);
            if (staticHead) probe.RemoveDriver();
            var eligible = Eligible(build, rig.Mesh.vertexCount);
            Assert.That(eligible.Any(e => e), Is.True);
            var result = new Check();
            foreach (var yaw in new[] { -135d, -75, -45, 15, 45, 75 })
                foreach (var pitch in new[] { -50d, -20, -7.5, 17.5, 30, 60 })
                    result.Add(Measure(rig, probe, eligible, rig.CameraAtHeadLocal(yaw, pitch, 0.8)));
            Debug.Log($"[KakudollGpu] linear pitch={pitchGrid} static={staticHead} max {result.MaxError * 1000:F5} mm");
            Assert.That(result.NaN, Is.Zero);
            Assert.That(result.MaxRatio, Is.LessThanOrEqualTo(1), $"max {result.MaxError * 1000:F5} mm");
        }

        /// <summary>静的経路の行列に頭部スケールがない場合も枠の回転を使い、原点の制約を報告します。</summary>
        [Test]
        public void StaticViewFrame_ReportsUnsupportedOriginOnly()
        {
            var spec = RigSpec.Fixed();
            spec.Frame = new ViewFrame(new[] { 0d, 1, 0, 0 }, new[] { 0, 0.08, 0.02 });
            using var rig = new Rig(spec);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers,
                new KakudollGpuCompileOptions { HeadSource = KakudollHeadSource.ObjectMatrix });
            Assert.That(build.Report.unsupported.Count(s => s.Contains("viewFrame") && s.Contains("原点")), Is.EqualTo(1));
            var material = build.Materials[rig.Face][0];
            Assert.That(material.GetVector("_KdViewRotation"), Is.EqualTo(new Vector4(0, 1, 0, 0)));
            Assert.That(material.GetVector("_KdViewOrigin"), Is.EqualTo(Vector4.zero));
        }

        // ---------------------------------------------------------------------------------------------------------
        // 性質試験

        /// <summary>200個の固定seedで、ルートのTRS・Armature・Rendererのスケール、Boneのrest回転、rootBone、体と頭の姿勢、
        /// 頭部を向かないCamera、Yaw 1〜16列 × Pitch 0〜4段、±180°をまたぐ支持区間を変え、頭部剛体の誤差が
        /// max(0.1 mm, 2e-3·|δ|) 以内、対象外の頂点が動かない、NaNがないことを検証します。</summary>
        [Test]
        public void Property_HeadRigidVerticesMatchReference()
        {
            var csv = new StringBuilder("seed,root_scale,armature_scale,renderer_scale,root_bone,columns,levels,support_start,support_end,cameras,eligible,max_error_mm,max_ratio,nan,eligibility_mismatch\n");
            var failures = new List<string>();
            for (var seed = 1; seed <= PropertySeeds; seed++)
            {
                var spec = RigSpec.Random(seed);
                using var rig = new Rig(spec);
                using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
                if (build.GeometryMesh == null) { failures.Add($"seed {seed}: 形状を生成できない ({string.Join("; ", build.Report.unsupported)})"); continue; }
                using var probe = new IndexProbe(rig, build);
                var eligible = Eligible(build, rig.Mesh.vertexCount);
                var mismatch = EligibilityMismatch(rig, eligible);
                var random = new System.Random(seed * 7919);
                rig.Pose(random);
                var result = new Check();
                for (var c = 0; c < 2; c++)
                {
                    var camera = rig.RandomCamera(random);
                    result.Add(Measure(rig, probe, eligible, camera));
                }
                csv.AppendLine(string.Join(",", seed, F(spec.RootScale), F(spec.ArmatureScale), F(spec.RendererScale), spec.RootBone, spec.Yaws.Length,
                    spec.Pitches?.Length ?? 0, F(spec.SupportStart), F(spec.SupportEnd), 2, eligible.Count(e => e), F(result.MaxError * 1000), F(result.MaxRatio), result.NaN, mismatch));
                if (result.NaN > 0 || result.MaxRatio > 1 || mismatch > 0)
                    failures.Add($"seed {seed}: max {result.MaxError * 1000:F4} mm (ratio {result.MaxRatio:F3}), NaN {result.NaN}, eligibility mismatch {mismatch}; {spec}");
            }
            Write("robustness-property.csv", csv.ToString());
            Debug.Log("[KakudollGpuRobustness] property: " + (PropertySeeds - failures.Count) + "/" + PropertySeeds + " seeds pass");
            Assert.That(failures, Is.Empty, string.Join("\n", failures.Take(20)));
        }

        // ---------------------------------------------------------------------------------------------------------
        // 負対照（わざと壊した実装が、上の判定で検出されること）

        /// <summary>NC1: Pushの後で頭部の行列の回転を転置する（向きの取り違え）。頭部の回転0では見逃し（≤ 0.1 mm）、20°以上では検出（> 1 mm）。</summary>
        [Test]
        public void NC1_TransposedQ_IsDetectedOnlyWithRotation()
        {
            // rest回転なし: 姿勢を変えなければ Q = I（転置しても同じ）。
            var spec = RigSpec.Fixed();
            spec.RestRotations = null;
            using var rig = new Rig(spec);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            using var probe = new IndexProbe(rig, build) { AfterPush = TransposeHeadRotation };
            var eligible = Eligible(build, rig.Mesh.vertexCount);
            var still = Measure(rig, probe, eligible, rig.CameraAtHeadLocal(30, 10, 0.8));
            rig.Head.localRotation = Quaternion.Euler(10, 30, -15);
            var rotated = Measure(rig, probe, eligible, rig.CameraAtHeadLocal(30, 10, 0.8));
            Debug.Log($"[KakudollGpuRobustness] NC1 still {still.MaxError * 1000:F4} mm, rotated {rotated.MaxError * 1000:F4} mm");
            Assert.That(still.NaN + rotated.NaN, Is.Zero);
            Assert.That(still.MaxError, Is.LessThanOrEqualTo(AbsoluteThreshold), "NC1: 回転0では転置を見逃す（今の試験が通る理由）");
            Assert.That(rotated.MaxError, Is.GreaterThan(NegativeControlMinimum), "NC1: 回転があれば転置を検出する");
        }

        /// <summary>NC2: アバタースケール2・0.5で、GPU用Meshの法線を1/sにする（σ = ‖normalOS‖ を使わない実装の模擬）。S1（法線長）の方式で確かめる。</summary>
        [TestCase(2f)]
        [TestCase(0.5f)]
        public void NC2_MissingSigma_IsDetectedWithScale(float scale)
        {
            var spec = RigSpec.Fixed();
            spec.RootScale = scale;
            using var rig = new Rig(spec);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers,
                new KakudollGpuCompileOptions { GeometryMethod = KakudollGeometryMethod.NormalLength });
            var eligible = Eligible(build, rig.Mesh.vertexCount);
            Check honest, broken;
            using (var probe = new IndexProbe(rig, build)) honest = Measure(rig, probe, eligible, rig.CameraAtHeadLocal(20, 5, 0.8));
            using (var probe = new IndexProbe(rig, build, normalScale: 1f / scale)) broken = Measure(rig, probe, eligible, rig.CameraAtHeadLocal(20, 5, 0.8));
            Debug.Log($"[KakudollGpuRobustness] NC2 scale {scale}: honest {honest.MaxError * 1000:F4} mm, broken {broken.MaxError * 1000:F4} mm");
            Assert.That(honest.NaN + broken.NaN, Is.Zero);
            Assert.That(honest.MaxRatio, Is.LessThanOrEqualTo(1), "製品の経路はスケールでも合格");
            Assert.That(broken.MaxError, Is.GreaterThan(NegativeControlMinimum), "NC2: σなしを検出する");
        }

        /// <summary>NC3: 頭部の行列のx軸の符号を反転する（Yawの符号の誤り）。±60°で検出。</summary>
        [Test]
        public void NC3_FlippedHeadMatrix_IsDetected()
        {
            using var rig = new Rig(RigSpec.Fixed());
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            using var probe = new IndexProbe(rig, build) { AfterPush = FlipHeadX };
            var eligible = Eligible(build, rig.Mesh.vertexCount);
            var plus = Measure(rig, probe, eligible, rig.CameraAtHeadLocal(60, 0, 0.8));
            var minus = Measure(rig, probe, eligible, rig.CameraAtHeadLocal(-60, 0, 0.8));
            Debug.Log($"[KakudollGpuRobustness] NC3 +60 {plus.MaxError * 1000:F4} mm, -60 {minus.MaxError * 1000:F4} mm");
            Assert.That(plus.MaxError, Is.GreaterThan(NegativeControlMinimum), "NC3 +60°");
            Assert.That(minus.MaxError, Is.GreaterThan(NegativeControlMinimum), "NC3 −60°");
        }

        /// <summary>NC5: delta textureのキーの行を1つずらす。NC7: delta textureにNaNのtexelを入れる。</summary>
        [Test]
        public void NC5_NC7_CorruptedDeltaTexture_IsDetected()
        {
            using var rig = new Rig(RigSpec.Fixed());
            // delta textureを読んで壊した複製を作るので、CPU側の写しを残す。
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers,
                new KakudollGpuCompileOptions { ReleaseTextureCpuCopy = false });
            var eligible = Eligible(build, rig.Mesh.vertexCount);
            var camera = rig.CameraAtHeadLocal(25, 10, 0.8);
            var shifted = CorruptedCopy(build.DeltaTexture, shiftRows: true, nan: false);
            var nan = CorruptedCopy(build.DeltaTexture, shiftRows: false, nan: true);
            try
            {
                Check a, b;
                using (var probe = new IndexProbe(rig, build, deltaOverride: shifted)) a = Measure(rig, probe, eligible, camera);
                using (var probe = new IndexProbe(rig, build, deltaOverride: nan)) b = Measure(rig, probe, eligible, camera);
                Debug.Log($"[KakudollGpuRobustness] NC5 {a.MaxError * 1000:F4} mm; NC7 NaN {b.NaN}");
                Assert.That(a.MaxError, Is.GreaterThan(NegativeControlMinimum), "NC5: 行のずれを検出する");
                Assert.That(b.NaN, Is.GreaterThan(0), "NC7: NaNを検出する");
            }
            finally { Object.DestroyImmediate(shifted); Object.DestroyImmediate(nan); }
        }

        // ---------------------------------------------------------------------------------------------------------
        // Metamorphic 試験

        /// <summary>MT1: アバターとCameraに同じ剛体変換を掛けても、頭部局所の結果が同じ。</summary>
        [Test]
        public void MT1_RigidMotionOfAvatarAndCamera_KeepsHeadLocalResult()
        {
            var a = RigSpec.Fixed();
            var b = RigSpec.Fixed();
            b.RootPosition = new Vector3(3, -1, 7);
            b.RootRotation = Quaternion.Euler(20, 130, -40);
            using var ra = new Rig(a);
            using var rb = new Rig(b);
            var ha = HeadLocalResult(ra, 35, 15, 0.9);
            var hb = HeadLocalResult(rb, 35, 15, 0.9);
            var max = MaxDifference(ha, hb);
            Debug.Log($"[KakudollGpuRobustness] MT1 {max:E3}");
            Assert.That(double.IsNaN(max), Is.False);
            Assert.That(max, Is.LessThanOrEqualTo(RigidMotionThreshold), "MT1");
        }

        /// <summary>MT2: アバターとCameraの距離をs倍にすると、変位がs倍（ルートのスケールの意味をH1・σで確かめる）。</summary>
        [TestCase(3f)]
        [TestCase(0.25f)]
        public void MT2_ScalingAvatarAndDistance_ScalesDisplacement(float s)
        {
            var a = RigSpec.Fixed();
            var b = RigSpec.Fixed();
            b.RootScale = s;
            using var ra = new Rig(a);
            using var rb = new Rig(b);
            var da = Displacement(ra, 40, -10, 0.8);
            var db = Displacement(rb, 40, -10, 0.8);   // CameraAtHeadLocal が RootScale を掛けるので、world の距離は s 倍
            double worst = 0;
            var nan = 0;
            for (var i = 0; i < da.Length; i++)
            {
                var expected = new Vector3d { X = da[i].X * s, Y = da[i].Y * s, Z = da[i].Z * s };
                var e = (db[i] - expected).Magnitude;
                if (double.IsNaN(e)) { nan++; continue; }
                var allowed = DistanceScaleRelative * expected.Magnitude + 1e-6 * s;
                worst = Math.Max(worst, e / allowed);
            }
            Debug.Log($"[KakudollGpuRobustness] MT2 s={s}: worst ratio {worst:F4}");
            Assert.That(nan, Is.Zero);
            Assert.That(worst, Is.LessThanOrEqualTo(1), "MT2");
        }

        /// <summary>MT3: Cameraをその場で回す・FOVを変える・頭部への線上を動かしても、結果が変わらない（Yawを向きから取る実装を落とす）。</summary>
        [Test]
        public void MT3_CameraOrientationFovAndDistanceAlongLine_DoNotChangeResult()
        {
            using var rig = new Rig(RigSpec.Fixed());
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            using var probe = new IndexProbe(rig, build);
            var reference = probe.Read(rig.CameraAtHeadLocal(50, 20, 0.8), 0);
            var variants = new List<(string name, Camera camera)>();
            var turned = rig.CameraAtHeadLocal(50, 20, 0.8);
            turned.transform.rotation = Quaternion.Euler(70, -30, 110);
            variants.Add(("turned", turned));
            var narrow = rig.CameraAtHeadLocal(50, 20, 0.8);
            narrow.fieldOfView = 10;
            variants.Add(("fov10", narrow));
            var wide = rig.CameraAtHeadLocal(50, 20, 0.8);
            wide.fieldOfView = 120;
            variants.Add(("fov120", wide));
            variants.Add(("near", rig.CameraAtHeadLocal(50, 20, 0.3)));
            variants.Add(("far", rig.CameraAtHeadLocal(50, 20, 6.0)));
            foreach (var (name, camera) in variants)
            {
                var max = MaxDifference(reference, probe.Read(camera, 0));
                Debug.Log($"[KakudollGpuRobustness] MT3 {name}: {max:E3}");
                Assert.That(double.IsNaN(max), Is.False, name);
                Assert.That(max, Is.LessThanOrEqualTo(CameraInvarianceThreshold), "MT3 " + name);
            }
        }

        /// <summary>MT4: 頂点番号をUV4・UV5・UV6・UV7・頂点ID（並べ替え）のどれに置いても、タイル幅を64にしても、位置が同じ。</summary>
        [Test]
        public void MT4_IndexChannelReorderAndTileWidth_GiveSamePositions()
        {
            Vector3d[] baseline;
            bool[] baselineEligible;
            var camera = new Vector3(35, 10, 0.8f);
            using (var rig = new Rig(RigSpec.Fixed()))
            using (var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers))
            using (var probe = new IndexProbe(rig, build))
            {
                Assert.That(build.Report.indexChannel, Is.EqualTo("uv4"));
                baseline = probe.Read(rig.CameraAtHeadLocal(camera.x, camera.y, camera.z), 0);
                baselineEligible = Eligible(build, rig.Mesh.vertexCount);
            }
            foreach (var occupied in new[] { 1, 2, 3 })
            {
                var spec = RigSpec.Fixed();
                spec.OccupiedUvChannels = occupied;
                using var rig = new Rig(spec);
                using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
                Assert.That(build.Report.indexChannel, Is.EqualTo("uv" + (4 + occupied)));
                using var probe = new IndexProbe(rig, build);
                var max = MaxDifference(baseline, probe.Read(rig.CameraAtHeadLocal(camera.x, camera.y, camera.z), 0));
                Debug.Log($"[KakudollGpuRobustness] MT4 uv{4 + occupied}: {max:E3}");
                Assert.That(max, Is.LessThanOrEqualTo(LayoutThreshold), "MT4 uv" + (4 + occupied));
            }
            using (var rig = new Rig(RigSpec.Fixed()))
            using (var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers, new KakudollGpuCompileOptions { TileWidth = 64 }))
            using (var probe = new IndexProbe(rig, build))
            {
                Assert.That(build.Report.deltaTextureHeight / ((rig.Spec.Yaws.Length + 2) * Math.Max(1, rig.Spec.Pitches?.Length ?? 0)), Is.GreaterThan(1), "複数のタイル");
                var max = MaxDifference(baseline, probe.Read(rig.CameraAtHeadLocal(camera.x, camera.y, camera.z), 0));
                Debug.Log($"[KakudollGpuRobustness] MT4 tile 64: {max:E3}");
                Assert.That(max, Is.LessThanOrEqualTo(LayoutThreshold), "MT4 tile 64");
            }
            using (var rig = new Rig(RigSpec.Fixed()))
            using (var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers, new KakudollGpuCompileOptions { ReorderVertices = true }))
            using (var probe = new IndexProbe(rig, build))
            {
                Assert.That(build.Report.indexChannel, Is.EqualTo("vertex-id"));
                // 並べ替えの順: 影響頂点（元の番号順）→ 残り（元の番号順）。
                var order = Enumerable.Range(0, baselineEligible.Length).Where(i => baselineEligible[i])
                    .Concat(Enumerable.Range(0, baselineEligible.Length).Where(i => !baselineEligible[i])).ToArray();
                var permuted = probe.Read(rig.CameraAtHeadLocal(camera.x, camera.y, camera.z), 0);
                var back = new Vector3d[permuted.Length];
                for (var p = 0; p < order.Length; p++) back[order[p]] = permuted[p];
                var max = MaxDifference(baseline, back);
                Debug.Log($"[KakudollGpuRobustness] MT4 vertex-id: {max:E3}");
                Assert.That(max, Is.LessThanOrEqualTo(LayoutThreshold), "MT4 vertex-id");
            }
        }

        /// <summary>MT4（属性）: 並べ替えたMeshが、元のMeshの頂点属性（UV0〜UV3・色）を同じ順で全部持つこと。</summary>
        // 2026-12-02 の main（3390829）では FAIL だった（uv1・uv2・uv3 が失われる。KakudollGpuCompiler.Permute が UV0 しか写さなかった）。W10 で修正。
        [Test]
        public void MT4_ReorderKeepsAllVertexAttributes()
        {
            var spec = RigSpec.Fixed();
            spec.ExtraUvChannels = true;
            using var rig = new Rig(spec);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers, new KakudollGpuCompileOptions { ReorderVertices = true });
            var src = rig.Mesh;
            var dst = build.GeometryMesh;
            var missing = new List<string>();
            for (var c = 0; c <= 3; c++)
            {
                var a = new List<Vector4>(); var b = new List<Vector4>();
                src.GetUVs(c, a); dst.GetUVs(c, b);
                if (a.Count != 0 && b.Count != a.Count) { missing.Add("uv" + c); continue; }
                if (a.Count == 0) continue;
                var attribute = (UnityEngine.Rendering.VertexAttribute)((int)UnityEngine.Rendering.VertexAttribute.TexCoord0 + c);
                if (src.GetVertexAttributeDimension(attribute) != dst.GetVertexAttributeDimension(attribute)) missing.Add("uv" + c + "（次元が違う）");
                var srcSet = new HashSet<Vector4>(a);
                if (!b.All(srcSet.Contains)) missing.Add("uv" + c + "（値が違う）");
            }
            if (src.colors.Length != 0 && dst.colors.Length != src.colors.Length) missing.Add("color");
            Assert.That(missing, Is.Empty, "並べ替えで失われた頂点属性: " + string.Join(", ", missing));
        }

        /// <summary>MT5: キーとCameraを左右反転すると、結果が左右反転する。</summary>
        [Test]
        public void MT5_MirroredKeysAndCamera_MirrorResult()
        {
            var a = RigSpec.Fixed();
            a.RestRotations = null;
            var b = RigSpec.Fixed();
            b.RestRotations = null;
            b.Mirror = true;
            using var ra = new Rig(a);
            using var rb = new Rig(b);
            foreach (var (yaw, pitch) in new[] { (30.0, 10.0), (-75.0, -20.0), (5.0, 35.0) })
            {
                var pa = Read(ra, yaw, pitch, 0.8);
                var pb = Read(rb, -yaw, pitch, 0.8);
                double max = 0;
                for (var i = 0; i < pa.Length; i++) max = Math.Max(max, (new Vector3d { X = -pa[i].X, Y = pa[i].Y, Z = pa[i].Z } - pb[i]).Magnitude);
                Debug.Log($"[KakudollGpuRobustness] MT5 yaw {yaw}: {max:E3}");
                Assert.That(double.IsNaN(max), Is.False);
                Assert.That(max, Is.LessThanOrEqualTo(MirrorThreshold), "MT5 yaw " + yaw);
            }
        }

        /// <summary>MT7: CPU Runtime（BlendShapeとBakeMesh）・GPUの読み戻し・doubleの参照の3者が、頭部剛体の頂点で0.1 mm以内。</summary>
        [Test]
        public void MT7_CpuRuntimeGpuAndReference_Agree()
        {
            var spec = RigSpec.Fixed();
            using var rig = new Rig(spec);
            rig.Head.localRotation = Quaternion.Euler(-10, 25, 5);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            var eligible = Eligible(build, rig.Mesh.vertexCount);
            var camera = rig.CameraAtHeadLocal(-40, 15, 0.8);
            Vector3d[] gpu;
            using (var probe = new IndexProbe(rig, build)) gpu = probe.Read(camera, 0);
            rig.HeadAngles(camera, out var yaw, out var pitch);
            var reference = rig.Reference(yaw, pitch, eligible);
            var player = rig.Root.AddComponent<KakudollViewDependentPlayer>();
            var baked = new Mesh();
            try
            {
                Assert.That(player.Initialize(rig.Root.transform, rig.Head, camera, rig.Document, rig.Buffers), Is.True,
                    string.Join("\n", player.Diagnostics.Select(d => d.Message)));
                Assert.That(player.EvaluateNow(), Is.True);
                rig.Face.BakeMesh(baked, true);
                var cpuLocal = baked.vertices;
                double cpuRef = 0, gpuRef = 0, cpuGpu = 0;
                for (var i = 0; i < cpuLocal.Length; i++)
                {
                    // 頭部剛体の頂点（行列で厳密）。局所枠の頂点（Neckとのblend）は頭を回した姿勢で近似になるので、KakudollGpuNonRigidTests で扱う。
                    if (!eligible[i] || !rig.HeadRigid[i]) continue;
                    var w = rig.Face.transform.TransformPoint(cpuLocal[i]);
                    var cpu = new Vector3d { X = w.x, Y = w.y, Z = w.z };
                    cpuRef = Math.Max(cpuRef, (cpu - reference[i]).Magnitude);
                    gpuRef = Math.Max(gpuRef, (gpu[i] - reference[i]).Magnitude);
                    cpuGpu = Math.Max(cpuGpu, (cpu - gpu[i]).Magnitude);
                }
                Debug.Log($"[KakudollGpuRobustness] MT7 cpu-ref {cpuRef * 1000:F5} mm, gpu-ref {gpuRef * 1000:F5} mm, cpu-gpu {cpuGpu * 1000:F5} mm");
                Assert.That(double.IsNaN(cpuRef) || double.IsNaN(gpuRef) || double.IsNaN(cpuGpu), Is.False);
                Assert.That(cpuRef, Is.LessThanOrEqualTo(CpuGpuThreshold), "MT7 CPU − 参照");
                Assert.That(gpuRef, Is.LessThanOrEqualTo(CpuGpuThreshold), "MT7 GPU − 参照");
                Assert.That(cpuGpu, Is.LessThanOrEqualTo(CpuGpuThreshold), "MT7 CPU − GPU");
            }
            finally
            {
                player.ApplicationEnabled = false;
                Object.DestroyImmediate(player);
                Object.DestroyImmediate(baked);
            }
        }

        /// <summary>MT8・NC4: LUTの最終値（GPUの読み戻し）を、VlatAppearanceBinderがMaterialPropertyBlockに書く値（Compilerと独立した経路）と比べる。
        /// LUTの行の対応を1つずらすと（NC4）、少なくとも1つの適用先で2e-3を超えて検出される。</summary>
        [Test]
        public void MT8_NC4_LutMatchesBinderValues()
        {
            var spec = RigSpec.Fixed();
            spec.Tracks = true;
            using var rig = new Rig(spec);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            Assert.That(build.Lut, Is.Not.Null, string.Join("\n", build.Report.unsupported));
            var material = build.Materials[rig.Face][0];
            var rowsA = material.GetVector("_KdRowsA");
            var rowsC = material.GetVector("_KdRowsC");
            var rowsB = material.GetVector("_KdRowsB");
            var hooks = new (string property, int row, bool color)[]
            {
                ("_Color", (int)rowsA.z, true), ("_ShadeColor", (int)rowsA.w, true), ("_ShadeShift", (int)rowsC.x, false), ("_OutlineWidth", (int)rowsB.y, false),
            };
            Assert.That(hooks.All(h => h.row >= 0), Is.True, "全てのフックに行がある");
            var linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            using var lut = new LutProbe(rig, build);
            using var binder = new VlatAppearanceBinder();
            var renderers = new Renderer[] { rig.Face };
            Assert.That(binder.Initialize(rig.Document.AppearanceTracks, renderers), Is.True);
            var block = new MaterialPropertyBlock();
            double worst = 0, shiftedWorst = 0;
            var nan = 0;
            var csv = new StringBuilder("yaw,pitch,property,gpu,binder,error\n");
            foreach (var (yawTarget, pitchTarget) in new[] { (-100.0, 0.0), (-30.0, 20.0), (0.0, -15.0), (45.0, 0.0), (80.0, 30.0), (150.0, -10.0) })
            {
                var camera = rig.CameraAtHeadLocal(yawTarget, pitchTarget, 0.8);
                rig.HeadAngles(camera, out var yaw, out var pitch);
                var gpu = lut.Read(camera, build.Report.lutRows);
                binder.Apply(yaw, pitch);
                rig.Face.GetPropertyBlock(block, 0);
                foreach (var (property, row, color) in hooks)
                {
                    var expected = BinderValue(block, rig.Materials[0], property, color, linear);
                    var error = Max4(gpu[row], expected);
                    // NC4: 隣の行（行の対応を1つずらした実装）。
                    var other = gpu[(row + 1) % gpu.Length];
                    var shifted = Max4(other, expected);
                    if (double.IsNaN(error)) nan++;
                    worst = Math.Max(worst, error);
                    shiftedWorst = Math.Max(shiftedWorst, shifted);
                    csv.AppendLine(string.Join(",", F(yaw), F(pitch), property, F(gpu[row].x), F(expected.x), F(error)));
                }
            }
            binder.ResetToBase();
            Write("robustness-lut-binder.csv", csv.ToString());
            Debug.Log($"[KakudollGpuRobustness] MT8 worst {worst:E3}, NC4 shifted worst {shiftedWorst:E3}");
            Assert.That(nan, Is.Zero, "NaN");
            Assert.That(worst, Is.LessThanOrEqualTo(LutThreshold), "MT8");
            Assert.That(shiftedWorst, Is.GreaterThan(LutThreshold), "NC4: 行のずれを検出する");
        }

        // ---------------------------------------------------------------------------------------------------------
        // 製品のpassを通る試験（被覆）

        /// <summary>製品の参照Shaderの描画（形状のフックあり）の被覆が、CPU Runtime（同じShader、BlendShape）の被覆とXOR 5画素以内。
        /// 形状のフックを止めると（_KdGeometry = 0）5画素を超えて検出される。</summary>
        [Test]
        public void ProductToonPass_CoverageMatchesCpuRuntime()
        {
            var spec = RigSpec.Fixed();
            spec.AllHead = true;
            spec.RestRotations = null;
            const double yaw = 30;
            bool[] cpu, gpu, off, plain;
            using (var rig = new Rig(spec))
            {
                var camera = rig.ViewCamera(yaw, 0, 0.7);
                plain = rig.Coverage(camera);
                var player = rig.Root.AddComponent<KakudollViewDependentPlayer>();
                Assert.That(player.Initialize(rig.Root.transform, rig.Head, camera, rig.Document, rig.Buffers), Is.True);
                rig.Face.forceMatrixRecalculationPerRender = true;
                Assert.That(player.EvaluateNow(), Is.True);
                cpu = rig.Coverage(camera);
                player.ApplicationEnabled = false;
                Object.DestroyImmediate(player);
            }
            using (var rig = new Rig(spec))
            using (var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers))
            {
                var camera = rig.ViewCamera(yaw, 0, 0.7);
                KakudollGpuCompiler.Apply(build, rig.Head);
                try
                {
                    rig.Face.forceMatrixRecalculationPerRender = true;
                    gpu = rig.Coverage(camera);
                    foreach (var m in rig.Face.sharedMaterials) m.SetFloat("_KdGeometry", 0);
                    off = rig.Coverage(camera);
                }
                finally { KakudollGpuCompiler.Revert(build); }
            }
            var effect = Xor(plain, cpu);
            var agree = Xor(cpu, gpu);
            var broken = Xor(cpu, off);
            Debug.Log($"[KakudollGpuRobustness] Toon coverage: effect {effect} px, cpu-gpu {agree} px, hook off {broken} px");
            Assert.That(effect, Is.GreaterThan(CoverageThresholdPixels * 4), "効果が被覆に出ている（試験体の前提）");
            Assert.That(agree, Is.LessThanOrEqualTo(CoverageThresholdPixels), "製品のpass: CPUとGPUの被覆");
            Assert.That(broken, Is.GreaterThan(CoverageThresholdPixels), "負対照: 形状のフックなしを検出する");
        }

        /// <summary>頭部のスケールが非一様 (1, 1.5, 0.7)（bindの後で頭部を伸ばすアニメーション）でも、頭部剛体の誤差が判定以内であること。
        /// S1（σ = ‖normalOS‖ と Q = G / det(G)^(1/3)）は一様スケールを前提にするため満たさない（main 3390829 で 2.91 mm）。行列の方式（既定）で満たすこと。</summary>
        [Test]
        public void NonUniformHeadScale_HeadRigidMatchesReference()
        {
            using var rig = new Rig(RigSpec.Fixed());
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            using var probe = new IndexProbe(rig, build);
            var eligible = Eligible(build, rig.Mesh.vertexCount);
            rig.Head.localScale = new Vector3(1f, 1.5f, 0.7f);
            rig.Head.localRotation *= Quaternion.Euler(10, 25, 0);
            var result = new Check();
            foreach (var (yaw, pitch) in new[] { (30.0, 10.0), (-50.0, -15.0), (80.0, 40.0) })
                result.Add(Measure(rig, probe, eligible, rig.CameraAtHeadLocal(yaw, pitch, 0.8)));
            Debug.Log($"[KakudollGpuRobustness] non-uniform head scale: max {result.MaxError * 1000:F4} mm (ratio {result.MaxRatio:F3}), NaN {result.NaN}");
            Assert.That(result.NaN, Is.Zero);
            Assert.That(result.MaxRatio, Is.LessThanOrEqualTo(1), "非一様スケールの頭部");
        }

        /// <summary>NC8: Materialに焼いた頭部のbindpose（_KdHeadBind）を転置する。頭部Boneのrest回転があれば検出（> 1 mm）。</summary>
        [Test]
        public void NC8_TransposedHeadBind_IsDetected()
        {
            using var rig = new Rig(RigSpec.Fixed());
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            var eligible = Eligible(build, rig.Mesh.vertexCount);
            Check honest, broken;
            var camera = rig.CameraAtHeadLocal(30, 10, 0.8);
            using (var probe = new IndexProbe(rig, build)) honest = Measure(rig, probe, eligible, camera);
            using (var probe = new IndexProbe(rig, build))
            {
                probe.TransposeHeadBind();
                broken = Measure(rig, probe, eligible, camera);
            }
            Debug.Log($"[KakudollGpuRobustness] NC8 honest {honest.MaxError * 1000:F4} mm, broken {broken.MaxError * 1000:F4} mm");
            Assert.That(honest.MaxRatio, Is.LessThanOrEqualTo(1));
            Assert.That(broken.MaxError, Is.GreaterThan(NegativeControlMinimum), "NC8: bindposeの取り違えを検出する");
        }

        /// <summary>視点の選び方（VRChatのShaderのglobalを模擬）: 鏡と撮影のflagが同時（mirror 2 + camera 3、mirror 1 + camera 1）でも効果を止めず
        /// そのpassの投影中心を使う。VRの鏡（mirror 1 + camera 0）では _VRChatMirrorCameraPos を使う。globalが0（一般Unity）なら投影中心。</summary>
        [Test]
        public void ViewCenter_FollowsMirrorAndCameraRule()
        {
            using var rig = new Rig(RigSpec.Fixed());
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            using var probe = new IndexProbe(rig, build);
            var eligible = Eligible(build, rig.Mesh.vertexCount);
            var camera = rig.CameraAtHeadLocal(30, 10, 0.8);
            var mirror = rig.CameraAtHeadLocal(-70, -15, 1.2).transform.position;   // 鏡の中の視点（別の角度）
            var cases = new (string name, float mirrorMode, float cameraMode, bool usesMirrorPoint)[]
            {
                ("none", 0, 0, false), ("desktop-mirror+screenshot", 2, 3, false), ("vr-mirror", 1, 0, true), ("vr-mirror+handheld", 1, 1, false), ("desktop-mirror", 2, 0, false),
            };
            try
            {
                foreach (var (name, mirrorMode, cameraMode, usesMirrorPoint) in cases)
                {
                    Shader.SetGlobalFloat("_VRChatMirrorMode", mirrorMode);
                    Shader.SetGlobalFloat("_VRChatCameraMode", cameraMode);
                    Shader.SetGlobalVector("_VRChatMirrorCameraPos", mirror);
                    var result = Measure(rig, probe, eligible, camera, viewpoint: usesMirrorPoint ? mirror : (Vector3?)null);
                    var other = Measure(rig, probe, eligible, camera, viewpoint: usesMirrorPoint ? (Vector3?)null : mirror);
                    Debug.Log($"[KakudollGpuRobustness] view centre {name}: expected point {result.MaxError * 1000:F5} mm, other point {other.MaxError * 1000:F4} mm");
                    Assert.That(result.NaN, Is.Zero, name);
                    Assert.That(result.MaxRatio, Is.LessThanOrEqualTo(1), name + ": 選ぶべき点で評価している");
                    Assert.That(other.MaxError, Is.GreaterThan(NegativeControlMinimum), name + ": もう一方の点とは区別できる");
                }
            }
            finally
            {
                Shader.SetGlobalFloat("_VRChatMirrorMode", 0);
                Shader.SetGlobalFloat("_VRChatCameraMode", 0);
                Shader.SetGlobalVector("_VRChatMirrorCameraPos", Vector4.zero);
            }
        }

        // ---------------------------------------------------------------------------------------------------------
        // 負荷・退化

        /// <summary>頭部のスケール0・1e-4でNaNを出さず、頭部剛体の判定を満たすこと。</summary>
        [TestCase(0f)]
        [TestCase(1e-4f)]
        public void DegenerateHeadScale_ProducesNoNaN(float scale)
        {
            using var rig = new Rig(RigSpec.Fixed());
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            using var probe = new IndexProbe(rig, build);
            var eligible = Eligible(build, rig.Mesh.vertexCount);
            rig.Head.localScale = Vector3.one * scale;
            var camera = rig.CameraFixedWorld(rig.Head.position + new Vector3(0.3f, 0.1f, 0.7f));
            var result = Measure(rig, probe, eligible, camera, allowInvalidView: true);
            Debug.Log($"[KakudollGpuRobustness] head scale {scale}: max {result.MaxError * 1000:F5} mm, NaN {result.NaN}");
            Assert.That(result.NaN, Is.Zero, "NaN");
            Assert.That(result.MaxRatio, Is.LessThanOrEqualTo(1));
        }

        /// <summary>約20万頂点 × Yaw 4列 × Pitch 4段（16キー、複数タイル）で、頭部剛体の判定を満たすこと。</summary>
        [Test]
        public void Load_200kVertices16Keys()
        {
            var spec = RigSpec.Fixed();
            spec.Segments = 512;
            // 形式の上限（疎な差分 16 MiB = 16キー × 約6.5万頂点 × 16 byte）に収まるよう、差分のある領域を前面の約3割にする。
            // 20万頂点すべてに16キーの差分を持つ文書は、形式の上限のため作れない（事前登録の負荷条件を、この上限に合わせて記録する）。
            spec.DeltaRegionZ = 0.45f;
            spec.Yaws = new[] { -70.0, -20, 25, 80 };
            spec.Pitches = new[] { -40.0, -10, 15, 45 };
            spec.PitchStart = -70; spec.PitchEnd = 75;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            using var rig = new Rig(spec);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            var compile = watch.Elapsed.TotalSeconds;
            Assert.That(rig.Mesh.vertexCount, Is.GreaterThan(190000));
            Assert.That(build.Report.deltaTextureHeight / ((4 + 2) * 4), Is.GreaterThan(1), "複数のタイル");
            using var probe = new IndexProbe(rig, build);
            var eligible = Eligible(build, rig.Mesh.vertexCount);
            rig.Head.localRotation = Quaternion.Euler(15, -20, 5);
            var result = Measure(rig, probe, eligible, rig.CameraAtHeadLocal(10, 5, 0.8));
            Debug.Log($"[KakudollGpuRobustness] load {rig.Mesh.vertexCount} vertices, affected {build.Report.affectedVertices}, texture {build.Report.deltaTextureWidth}x{build.Report.deltaTextureHeight}, " +
                      $"build {compile:F2} s: max {result.MaxError * 1000:F5} mm (ratio {result.MaxRatio:F3}), NaN {result.NaN}");
            Assert.That(result.NaN, Is.Zero);
            Assert.That(result.MaxRatio, Is.LessThanOrEqualTo(1));
        }

        /// <summary>表情BlendShape 50%。行列の方式（既定）: 表情が法線・接線を変える頂点も対象で、判定を満たす（対象外0）。
        /// S1（法線長）の方式: 法線だけを変える表情の頂点は接線長をσにして判定を満たし、法線と接線の両方を変える表情の頂点は対象外として報告され、動かない。</summary>
        [TestCase(true)]
        [TestCase(false)]
        public void Expression50Percent_MatrixOrTangentSigma(bool matrix)
        {
            foreach (var kind in new[] { ExpressionKind.NormalOnly, ExpressionKind.NormalAndTangent })
            {
                var spec = RigSpec.Fixed();
                spec.Expression = kind;
                using var rig = new Rig(spec);
                using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers, new KakudollGpuCompileOptions
                    { GeometryMethod = matrix ? KakudollGeometryMethod.Matrix : KakudollGeometryMethod.NormalLength });
                using var probe = new IndexProbe(rig, build);
                probe.SetShapeWeight(50);
                rig.ShapeWeight = 50;
                var eligible = Eligible(build, rig.Mesh.vertexCount);
                rig.Head.localRotation = Quaternion.Euler(5, 20, 0);
                var result = Measure(rig, probe, eligible, rig.CameraAtHeadLocal(20, 0, 0.8));
                Debug.Log($"[KakudollGpuRobustness] expression {kind} ({build.Report.geometryMethod}): tangent sigma {build.Report.tangentSigmaVertices}, " +
                          $"excluded {build.Report.excludedExpressionVertices}, degenerate {build.Report.excludedDegenerateVertices}, max {result.MaxError * 1000:F5} mm (ratio {result.MaxRatio:F3})");
                Assert.That(result.NaN, Is.Zero);
                Assert.That(result.MaxRatio, Is.LessThanOrEqualTo(1), kind.ToString());
                if (matrix)
                {
                    Assert.That(build.Report.excludedExpressionVertices, Is.Zero, "行列の方式は表情で除外しない");
                    Assert.That(build.Report.excludedDegenerateVertices, Is.Zero, "行列の方式は法線長0で除外しない");
                    Assert.That(EligibilityMismatch(rig, eligible), Is.Zero);
                }
                else if (kind == ExpressionKind.NormalOnly) Assert.That(build.Report.tangentSigmaVertices, Is.GreaterThan(0));
                else Assert.That(build.Report.excludedExpressionVertices, Is.GreaterThan(0));
            }
        }

        // =========================================================================================================
        // 判定

        internal sealed class Check
        {
            internal double MaxError;   // m（頭部剛体と対象外の全頂点）
            internal double MaxRatio;   // 誤差 / 許容
            internal int NaN;

            internal void Add(Check other)
            {
                MaxError = Math.Max(MaxError, other.MaxError);
                MaxRatio = Math.Max(MaxRatio, other.MaxRatio);
                NaN += other.NaN;
            }
        }

        // GPUの読み戻しと参照を比べる。対象（eligible）の頂点は差分あり、それ以外は差分なしの参照と比べる。
        internal static Check Measure(Rig rig, IndexProbe probe, bool[] eligible, Camera camera, bool allowInvalidView = false, Vector3? viewpoint = null)
        {
            var gpu = probe.Read(camera, 0);
            var local = rig.Head.InverseTransformPoint(viewpoint ?? camera.transform.position);
            double yaw = 0, pitch = 0;
            var valid = AngleEvaluator.TryCalculateAngles(new Float3(local.x, local.y, local.z), rig.Document.Metadata.TargetAvatar.ViewFrame, out var angles) &&
                        !float.IsNaN(local.x) && !float.IsInfinity(local.x);
            if (valid) { yaw = angles.Yaw; pitch = angles.Pitch; }
            else Assert.That(allowInvalidView, Is.True, "視点が頭部の原点にある");
            var withDelta = valid ? eligible : new bool[eligible.Length];
            var reference = rig.Reference(yaw, pitch, withDelta);
            var neutral = rig.Reference(yaw, pitch, new bool[eligible.Length]);
            var check = new Check();
            for (var i = 0; i < gpu.Length; i++)
            {
                if (!rig.HeadRigid[i] && eligible[i]) continue;   // 頭部剛体でない対象（W5以降）は別の試験で扱う。
                var e = (gpu[i] - reference[i]).Magnitude;
                if (double.IsNaN(e) || double.IsInfinity(e)) { check.NaN++; continue; }
                var allowed = Math.Max(AbsoluteThreshold, RelativeThreshold * (reference[i] - neutral[i]).Magnitude);
                check.MaxError = Math.Max(check.MaxError, e);
                check.MaxRatio = Math.Max(check.MaxRatio, e / allowed);
            }
            return check;
        }

        // 期待する対象（行列の方式・局所枠の既定）: どれかのキーで差分が0でなく、頭部剛体か、局所枠を作れる頂点
        // （この試験体の非剛体の頂点はHeadとNeckのblendで、表情を持たない）。
        private static int EligibilityMismatch(Rig rig, bool[] eligible)
        {
            var mismatch = 0;
            for (var i = 0; i < eligible.Length; i++)
            {
                var expected = rig.HasDelta[i] && (rig.HeadRigid[i] || rig.FrameUsable[i]);
                if (expected != eligible[i]) mismatch++;
            }
            return mismatch;
        }

        // ビルドが形状を適用する頂点（頂点番号が0以上）。
        internal static bool[] Eligible(KakudollGpuBuild build, int n)
        {
            var result = new bool[n];
            if (build.GeometryMesh == null) return result;
            if (build.Report.indexChannel == "vertex-id")
            {
                for (var i = 0; i < build.Report.affectedVertices && i < n; i++) result[i] = true;
                return result;
            }
            var channel = int.Parse(build.Report.indexChannel.Substring(2), CultureInfo.InvariantCulture);
            var uvs = new List<Vector4>();
            build.GeometryMesh.GetUVs(channel, uvs);
            for (var i = 0; i < n; i++) result[i] = uvs[i].x >= 0;
            return result;
        }

        private static Vector3d[] Read(Rig rig, double yaw, double pitch, double distance)
        {
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            using var probe = new IndexProbe(rig, build);
            return probe.Read(rig.CameraAtHeadLocal(yaw, pitch, distance), 0);
        }

        private static Vector3d[] HeadLocalResult(Rig rig, double yaw, double pitch, double distance)
        {
            var world = Read(rig, yaw, pitch, distance);
            var m = rig.Head.worldToLocalMatrix;
            return world.Select(p => Transform(m, p)).ToArray();
        }

        private static Vector3d[] Displacement(Rig rig, double yaw, double pitch, double distance)
        {
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            using var probe = new IndexProbe(rig, build);
            var camera = rig.CameraAtHeadLocal(yaw, pitch, distance);
            var on = probe.Read(camera, 0);
            probe.Geometry = false;
            var off = probe.Read(camera, 0);
            return on.Select((p, i) => p - off[i]).ToArray();
        }

        private static Vector3d Transform(Matrix4x4 m, Vector3d p) => new Vector3d
        {
            X = m.m00 * p.X + m.m01 * p.Y + m.m02 * p.Z + m.m03,
            Y = m.m10 * p.X + m.m11 * p.Y + m.m12 * p.Z + m.m13,
            Z = m.m20 * p.X + m.m21 * p.Y + m.m22 * p.Z + m.m23,
        };

        private static double MaxDifference(Vector3d[] a, Vector3d[] b)
        {
            Assert.That(b.Length, Is.EqualTo(a.Length));
            double max = 0;
            for (var i = 0; i < a.Length; i++)
            {
                var e = (a[i] - b[i]).Magnitude;
                if (double.IsNaN(e)) return double.NaN;
                max = Math.Max(max, e);
            }
            return max;
        }

        private static int Xor(bool[] a, bool[] b)
        {
            var n = 0;
            for (var i = 0; i < a.Length; i++) if (a[i] != b[i]) n++;
            return n;
        }

        private static double Max4(Vector4 a, Vector4 b)
        {
            double m = 0;
            for (var k = 0; k < 4; k++)
            {
                var e = Math.Abs((double)a[k] - b[k]);
                if (double.IsNaN(e)) return double.NaN;
                m = Math.Max(m, e);
            }
            return m;
        }

        // binderがslotのMaterialPropertyBlockに書いた値（書いていなければMaterialの値）。色はLinearの色空間ならLUTと同じくlinearに直す。
        private static Vector4 BinderValue(MaterialPropertyBlock block, Material material, string property, bool color, bool linear)
        {
            if (color)
            {
                var c = block.HasColor(property) ? block.GetColor(property) : material.GetColor(property);
                var v = new Vector4(c.r, c.g, c.b, c.a);
                if (linear) for (var k = 0; k < 3; k++) v[k] = (float)KakudollGpuCompiler.GammaToLinear(v[k]);
                return v;
            }
            var f = block.HasFloat(property) ? block.GetFloat(property) : material.GetFloat(property);
            return new Vector4(f, f, f, f);
        }

        private static void TamperHead(MaterialPropertyBlock block, Func<Matrix4x4, Matrix4x4> change)
        {
            var matrices = block.GetMatrixArray(KakudollGpuRenderer.HeadMatrixArrayName);
            var last = matrices.Length - 1;
            matrices[last] = change(matrices[last]);
            block.SetMatrixArray(KakudollGpuRenderer.HeadMatrixArrayName, matrices);
        }

        // 線形部を転置する（平行移動は保つ）。回転だけなら逆回転。
        private static void TransposeHeadRotation(MaterialPropertyBlock block) => TamperHead(block, m =>
        {
            var t = m;
            for (var r = 0; r < 3; r++) for (var c = 0; c < 3; c++) t[r, c] = m[c, r];
            return t;
        });

        private static void FlipHeadX(MaterialPropertyBlock block) => TamperHead(block, m =>
        {
            m.SetColumn(0, -m.GetColumn(0));
            return m;
        });

        // delta textureの複製。shiftRows: 各行に次の行の値を入れる（キーの行のずれ）。nan: 影響頂点0のtexelの全行をNaNにする。
        private static Texture2D CorruptedCopy(Texture2D source, bool shiftRows, bool nan)
        {
            var w = source.width; var h = source.height;
            var data = source.GetPixelData<ushort>(0).ToArray();
            var copy = new ushort[data.Length];
            Array.Copy(data, copy, data.Length);
            if (shiftRows)
                for (var y = 0; y < h - 1; y++) Array.Copy(data, (y + 1) * w * 4, copy, y * w * 4, w * 4);
            if (nan)
                for (var y = 0; y < h; y++) for (var c = 0; c < 3; c++) copy[y * w * 4 + c] = 0x7E00;
            var texture = new Texture2D(w, h, TextureFormat.RGBAHalf, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave };
            texture.SetPixelData(copy, 0);
            texture.Apply(false, false);
            return texture;
        }

        private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);

        private static void Write(string name, string content)
        {
            if (string.IsNullOrEmpty(Out)) return;
            Directory.CreateDirectory(Out);
            File.WriteAllText(Path.Combine(Out, name), content);
        }

        internal struct Vector3d
        {
            internal double X, Y, Z;
            public static Vector3d operator -(Vector3d a, Vector3d b) => new Vector3d { X = a.X - b.X, Y = a.Y - b.Y, Z = a.Z - b.Z };
            internal double Magnitude => Math.Sqrt(X * X + Y * Y + Z * Z);
        }

        // =========================================================================================================
        // 試験体

        internal enum RootBoneChoice { Hips, Head, Proxy }

        internal enum ExpressionKind { None, NormalOnly, NormalAndTangent }

        internal sealed class RigSpec
        {
            internal int Seed = 1;
            internal Vector3 RootPosition = Vector3.zero;
            internal Quaternion RootRotation = Quaternion.identity;
            internal float RootScale = 1;
            internal float ArmatureScale = 1;
            internal float RendererScale = 1;
            internal Quaternion[] RestRotations;          // Hips, Spine, Neck, Head（nullなら単位）
            internal RootBoneChoice RootBone = RootBoneChoice.Hips;
            internal int Segments = 24;
            internal double[] Yaws = { -60, 0, 60 };
            internal double[] Pitches;                    // nullならYawだけ
            internal bool Linear;
            internal ViewFrame Frame;
            internal double SupportStart = -120, SupportEnd = 120;
            internal double PitchStart = -60, PitchEnd = 70;
            internal bool AllHead;                        // 首とのblendの頂点を作らない
            internal int OccupiedUvChannels;              // UV4から順に埋める（頂点番号の置き場所を変える）
            internal bool ExtraUvChannels;                // UV1〜UV3と色を持たせる
            internal bool Mirror;
            internal ExpressionKind Expression;
            internal bool Tracks;
            internal float DeltaRegionZ = -0.2f;          // 球のパラメータ z がこれ以上の頂点に差分を置く

            // NC・MTで使う固定の条件: 頭部のrest回転あり、Pitch 2段、Yaw 3列。
            internal static RigSpec Fixed() => new RigSpec
            {
                RestRotations = new[] { Quaternion.Euler(0, 10, 0), Quaternion.Euler(8, 0, 0), Quaternion.Euler(-5, 0, 3), Quaternion.Euler(12, -20, 6) },
                Pitches = new[] { -20.0, 30 },
            };

            internal static RigSpec Random(int seed)
            {
                var r = new System.Random(seed);
                double U(double a, double b) => a + (b - a) * r.NextDouble();
                Quaternion Rot(double max) => Quaternion.Euler((float)U(-max, max), (float)U(-max, max), (float)U(-max, max));
                var spec = new RigSpec
                {
                    Seed = seed,
                    RootPosition = new Vector3((float)U(-10, 10), (float)U(-3, 3), (float)U(-10, 10)),
                    RootRotation = Rot(180),
                    RootScale = (float)Math.Exp(U(Math.Log(0.25), Math.Log(4))),
                    ArmatureScale = r.Next(2) == 0 ? 1f : 100f,
                    RendererScale = new[] { 0.01f, 1f, 100f }[r.Next(3)],
                    RestRotations = new[] { Rot(30), Rot(30), Rot(30), Rot(45) },
                    RootBone = (RootBoneChoice)r.Next(3),
                };
                var levels = r.Next(5);
                var maxColumns = 16 / Math.Max(1, levels);
                var columns = 1 + r.Next(maxColumns);
                spec.SupportStart = Math.Floor(U(-180, 179));
                var width = U(60, 330);
                spec.SupportEnd = spec.SupportStart + width;
                var yaws = new SortedSet<double>();
                while (yaws.Count < columns)
                {
                    var y = Math.Round(U(spec.SupportStart + 3, spec.SupportEnd - 3), 1);
                    if (yaws.All(v => Math.Abs(v - y) >= 2)) yaws.Add(y);
                }
                spec.Yaws = yaws.ToArray();
                if (levels > 0)
                {
                    spec.PitchStart = Math.Round(U(-85, -30));
                    spec.PitchEnd = Math.Round(U(30, 85));
                    var pitches = new SortedSet<double>();
                    while (pitches.Count < levels)
                    {
                        var p = Math.Round(U(spec.PitchStart + 3, spec.PitchEnd - 3), 1);
                        if (pitches.All(v => Math.Abs(v - p) >= 5)) pitches.Add(p);
                    }
                    spec.Pitches = pitches.ToArray();
                }
                return spec;
            }

            public override string ToString() => string.Format(CultureInfo.InvariantCulture,
                "root {0} {1} ×{2:G4}, armature ×{3}, renderer ×{4}, rootBone {5}, yaw [{6}] support [{7},{8}], pitch [{9}] [{10},{11}]",
                RootPosition, RootRotation.eulerAngles, RootScale, ArmatureScale, RendererScale, RootBone,
                string.Join(" ", Yaws.Select(y => y.ToString("G4", CultureInfo.InvariantCulture))), SupportStart, SupportEnd,
                Pitches == null ? "-" : string.Join(" ", Pitches.Select(p => p.ToString("G4", CultureInfo.InvariantCulture))), PitchStart, PitchEnd);
        }

        // 頭部の球（前面に差分）。HeadとNeckのblendの頂点（下部）を含む。Boneの階層: Root → Armature → Hips → Spine → Neck → Head（→ Proxy）。
        internal sealed class Rig : IDisposable
        {
            internal readonly RigSpec Spec;
            internal readonly GameObject Root;
            internal readonly Transform Armature, Hips, Spine, Neck, Head, Proxy;
            internal readonly SkinnedMeshRenderer Face;
            internal readonly Mesh Mesh;
            internal readonly Material[] Materials;
            internal readonly VlatDocument Document;
            internal readonly IReadOnlyList<byte[]> Buffers;
            internal readonly bool[] HeadRigid;      // 頭部Boneにweight 100%（行列の方式の対象）
            internal readonly bool[] S1Eligible;     // 頭部剛体のうち、S1（法線長）の方式でも対象になる頂点（法線長 > 0、表情が法線と接線の両方は変えない）
            internal readonly bool[] FrameUsable;    // 局所枠（S2）を作れる頂点（法線・接線が平行でない）
            internal readonly bool[] HasDelta;
            internal float ShapeWeight;
            private readonly KeyformReferenceEvaluator _evaluator;
            private readonly Vector3[] _shapeDelta;
            private readonly List<Object> _owned = new List<Object>();

            internal Rig(RigSpec spec)
            {
                Spec = spec;
                Root = new GameObject("RobustRig");
                try { Build(spec, out Armature, out Hips, out Spine, out Neck, out Head, out Proxy, out Face, out Mesh, out Materials, out Document, out Buffers,
                    out HeadRigid, out S1Eligible, out FrameUsable, out HasDelta, out _evaluator, out _shapeDelta); }
                catch
                {
                    // 途中で失敗しても、作ったObjectを残さない（残ると後の試験の描画に写り込む）。
                    Dispose();
                    throw;
                }
            }

            private void Build(RigSpec spec, out Transform Armature, out Transform Hips, out Transform Spine, out Transform Neck, out Transform Head, out Transform Proxy,
                out SkinnedMeshRenderer Face, out Mesh Mesh, out Material[] Materials, out VlatDocument Document, out IReadOnlyList<byte[]> Buffers,
                out bool[] HeadRigid, out bool[] S1Eligible, out bool[] FrameUsable, out bool[] HasDelta, out KeyformReferenceEvaluator _evaluator, out Vector3[] _shapeDelta)
            {
                _shapeDelta = null;
                Root.transform.SetPositionAndRotation(spec.RootPosition, spec.RootRotation);
                Root.transform.localScale = Vector3.one * spec.RootScale;
                Armature = Bone("Armature", Root.transform, Vector3.zero, Quaternion.identity);
                Armature.localScale = Vector3.one * spec.ArmatureScale;
                var u = 1f / spec.ArmatureScale;
                var rest = spec.RestRotations ?? new[] { Quaternion.identity, Quaternion.identity, Quaternion.identity, Quaternion.identity };
                Hips = Bone("Hips", Armature, new Vector3(0, 1.0f, 0) * u, rest[0]);
                Spine = Bone("Spine", Hips, new Vector3(0, 0.2f, 0) * u, rest[1]);
                Neck = Bone("Neck", Spine, new Vector3(0, 0.25f, 0) * u, rest[2]);
                Head = Bone("Head", Neck, new Vector3(0, 0.1f, 0.01f) * u, rest[3]);
                Proxy = Bone("HeadProxy", Head, new Vector3(0.03f, 0.05f, 0) * u, Quaternion.Euler(10, 20, 30));
                var faceObject = new GameObject("Face") { layer = Layer };
                faceObject.transform.SetParent(Root.transform, false);
                faceObject.transform.localScale = Vector3.one * spec.RendererScale;
                Face = faceObject.AddComponent<SkinnedMeshRenderer>();
                Face.enabled = false;   // 完成するまで描かない

                var segments = spec.Segments;
                var rings = segments * 3 / 4;
                var mirror = spec.Mirror ? -1f : 1f;
                var vertices = new List<Vector3>(); var weights = new List<BoneWeight>(); var uvs = new List<Vector2>();
                var param = new List<Vector3>();
                for (var r = 0; r <= rings; r++)
                    for (var s = 0; s <= segments; s++)
                    {
                        var theta = Math.PI * r / rings; var phi = 2 * Math.PI * s / segments;
                        var v = new Vector3((float)(Math.Sin(theta) * Math.Sin(phi)), (float)Math.Cos(theta), (float)(Math.Sin(theta) * Math.Cos(phi)));
                        param.Add(v);
                        // 頭部の局所座標（Armatureの単位）で球を置き、Rendererの局所座標へ直す。
                        var headLocal = new Vector3(mirror * v.x * 0.09f, v.y * 0.11f + 0.08f, v.z * 0.1f + 0.02f) * u;
                        vertices.Add(faceObject.transform.InverseTransformPoint(Head.TransformPoint(headLocal)));
                        uvs.Add(new Vector2((float)s / segments, (float)r / rings));
                        weights.Add(!spec.AllHead && v.y < -0.55f
                            ? new BoneWeight { boneIndex0 = 3, weight0 = 0.6f, boneIndex1 = 2, weight1 = 0.4f }
                            : new BoneWeight { boneIndex0 = 3, weight0 = 1f });
                    }
                var front = new List<int>(); var back = new List<int>();
                for (var r = 0; r < rings; r++)
                    for (var s = 0; s < segments; s++)
                    {
                        int a = r * (segments + 1) + s, b = a + segments + 1;
                        (param[a].z < -0.3f ? back : front).AddRange(new[] { a, b, a + 1, a + 1, b, b + 1 });
                    }
                Mesh = new Mesh { name = "RobustFace", indexFormat = IndexFormat.UInt32 };
                _owned.Add(Mesh);
                Mesh.SetVertices(vertices);
                Mesh.SetUVs(0, uvs);
                Mesh.subMeshCount = 2;
                Mesh.SetTriangles(front, 0); Mesh.SetTriangles(back, 1);
                Mesh.boneWeights = weights.ToArray();
                Mesh.RecalculateNormals(); Mesh.RecalculateTangents(); Mesh.RecalculateBounds();
                for (var c = 0; c < spec.OccupiedUvChannels; c++)
                    Mesh.SetUVs(4 + c, Enumerable.Range(0, vertices.Count).Select(i => new Vector4(i * 0.5f, c, 0, 0)).ToList());
                if (spec.ExtraUvChannels)
                {
                    for (var c = 1; c <= 3; c++) Mesh.SetUVs(c, Enumerable.Range(0, vertices.Count).Select(i => new Vector2(i, c)).ToList());
                    Mesh.colors = Enumerable.Range(0, vertices.Count).Select(i => new Color(i % 7 / 7f, 0.5f, 0.25f, 1)).ToArray();
                }
                var n = vertices.Count;
                var normals = Mesh.normals;
                var tangents = Mesh.tangents;
                if (spec.Expression != ExpressionKind.None)
                {
                    _shapeDelta = new Vector3[n];
                    var dn = new Vector3[n]; var dt = new Vector3[n];
                    for (var i = 0; i < n; i++)
                    {
                        if (param[i].z < 0.2f || weights[i].weight0 != 1f) continue;
                        _shapeDelta[i] = new Vector3(0, 0.002f, 0.001f) * (1f / spec.RendererScale);
                        dn[i] = Vector3.Cross(normals[i], Vector3.up) * 0.35f;   // 法線を約20°回す（長さも変わる）
                        if (spec.Expression == ExpressionKind.NormalAndTangent) dt[i] = new Vector3(0, 0.2f, 0);
                    }
                    Mesh.AddBlendShapeFrame("Expression", 100, _shapeDelta, dn, dt);
                }
                var bones = new[] { Hips, Spine, Neck, Head };
                Mesh.bindposes = bones.Select(b => b.worldToLocalMatrix * faceObject.transform.localToWorldMatrix).ToArray();
                Face.sharedMesh = Mesh; Face.bones = bones;
                Face.rootBone = spec.RootBone == RootBoneChoice.Head ? Head : spec.RootBone == RootBoneChoice.Proxy ? Proxy : Hips;
                Face.updateWhenOffscreen = true;
                var shader = Shader.Find(KakudollGpuCompiler.ShaderName);
                Materials = new[] { new Material(shader) { name = "RobustFaceMat" }, new Material(shader) { name = "RobustBackMat" } };
                Materials[0].SetColor("_Color", new Color(0.9f, 0.8f, 0.7f, 1));
                Materials[0].SetColor("_ShadeColor", new Color(0.6f, 0.5f, 0.55f, 1));
                Materials[0].SetFloat("_ShadeShift", 0.1f);
                Materials[0].SetFloat("_OutlineWidth", 0.004f);
                Materials[1].SetColor("_Color", new Color(0.3f, 0.2f, 0.15f, 1));
                Face.sharedMaterials = Materials;
                _owned.AddRange(Materials);

                HeadRigid = new bool[n];
                S1Eligible = new bool[n];
                FrameUsable = new bool[n];
                HasDelta = new bool[n];
                var random = new System.Random(spec.Seed * 104729 + 17);
                double U(double a, double b) => a + (b - a) * random.NextDouble();
                var columns = spec.Yaws.Length;
                var levels = spec.Pitches?.Length ?? 0;
                var keyCount = columns * Math.Max(1, levels);
                var dirA = new Float3[keyCount]; var dirB = new Float3[keyCount];
                for (var k = 0; k < keyCount; k++)
                {
                    dirA[k] = new Float3(U(-1, 1), U(-1, 1), U(-1, 1));
                    dirB[k] = new Float3(U(-1, 1), U(-1, 1), U(-1, 1));
                }
                var amount = U(0.005, 0.01) / spec.RendererScale;   // Rendererの局所単位。world では RootScale × 5〜10 mm
                var keyYaws = new List<double>(); var keyPitches = new List<double?>(); var deltas = new List<Float3[]>();
                for (var j = 0; j < Math.Max(1, levels); j++)
                    for (var c = 0; c < columns; c++)
                    {
                        // 左右反転: 列の順を逆にし、Yawの符号とxの符号を変える（同じ列の差分を写す）。
                        var source = j * columns + (spec.Mirror ? columns - 1 - c : c);
                        var yaw = spec.Mirror ? -spec.Yaws[columns - 1 - c] : spec.Yaws[c];
                        keyYaws.Add(yaw);
                        keyPitches.Add(levels > 0 ? spec.Pitches[j] : (double?)null);
                        var d = new Float3[n];
                        for (var i = 0; i < n; i++)
                        {
                            var p = param[i];
                            if (p.z < spec.DeltaRegionZ) continue;
                            var a = amount * (0.5 + 0.5 * p.z);
                            var x = a * (dirA[source].X + dirB[source].X * p.y);
                            d[i] = new Float3(mirror * x, a * (dirA[source].Y + dirB[source].Y * p.y), a * (dirA[source].Z + dirB[source].Z * p.y));
                        }
                        deltas.Add(d);
                    }
                for (var i = 0; i < n; i++)
                {
                    var rigid = weights[i].weight0 == 1f;
                    var degenerate = !(normals[i].magnitude > 1e-6f);
                    var both = spec.Expression == ExpressionKind.NormalAndTangent && _shapeDelta != null && _shapeDelta[i] != Vector3.zero;
                    HeadRigid[i] = rigid;
                    S1Eligible[i] = rigid && !degenerate && !both;
                    var tangent = (Vector3)tangents[i];
                    FrameUsable[i] = normals[i].sqrMagnitude > 0 && tangent.sqrMagnitude > 0 &&
                                     Vector3.Cross(normals[i], tangent).magnitude > 1e-3 * normals[i].magnitude * tangent.magnitude;
                    HasDelta[i] = deltas.Any(d => !d[i].Equals(default(Float3)));
                }
                var supportStart = spec.Mirror ? -spec.SupportEnd : spec.SupportStart;
                var supportEnd = spec.Mirror ? -spec.SupportStart : spec.SupportEnd;
                var binding = new MeshBinding("Face", Mesh.name, n, PositionHashUtility.Calculate(Mesh),
                    new[] { new VlatMaterialSlot(0, "RobustFaceMat", shader.name), new VlatMaterialSlot(1, "RobustBackMat", shader.name) });
                var built = KeyformDocumentBuilder.CreateView(binding, VlatBlendShapeKeyformImporter.CalculateTopologyHash(Mesh), keyYaws, keyPitches, deltas, null,
                    supportStart, supportEnd, levels > 0 ? spec.PitchStart : (double?)null, levels > 0 ? spec.PitchEnd : (double?)null);
                Assert.That(built.Success, Is.True, spec + "\n" + string.Join("\n", built.Diagnostics.Select(x => x.Path + " " + x.Message)));
                var doc = built.Document;
                var tracks = new List<AppearanceTrack>();
                if (spec.Tracks)
                {
                    tracks.Add(new AppearanceTrack("col", null, AppearanceTrackKinds.Color, true, new AppearanceTarget(0, 0), "_Color", AppearanceBlendModes.Multiply,
                        ViewInterpolations.Yaw, -150, 120, new[] { new AppearanceKey(-60, new[] { 0.6, 0.8, 1, 1 }), new AppearanceKey(40, new[] { 1, 0.5, 0.4, 1 }) }));
                    tracks.Add(new AppearanceTrack("shade", null, AppearanceTrackKinds.Color, true, new AppearanceTarget(0, 0), "_ShadeColor", AppearanceBlendModes.Override,
                        ViewInterpolations.Yaw, -40, 170, new[] { new AppearanceKey(70, new[] { 0.2, 0.1, 0.3, 1 }) }));
                    tracks.Add(new AppearanceTrack("shift", null, AppearanceTrackKinds.Float, true, new AppearanceTarget(0, 0), "_ShadeShift", AppearanceBlendModes.Add,
                        ViewInterpolations.Yaw, -170, 30, new[] { new AppearanceKey(-90, new[] { 0.3 }), new AppearanceKey(-10, new[] { -0.2 }) }));
                    tracks.Add(new AppearanceTrack("outline", null, AppearanceTrackKinds.Float, true, new AppearanceTarget(0, 0), "_OutlineWidth", AppearanceBlendModes.Multiply,
                        ViewInterpolations.Yaw, -10, 175, new[] { new AppearanceKey(80, new[] { 2.5 }) }));
                }
                var group = doc.KeyformGroups[0];
                if (spec.Linear)
                    group = new KeyformGroup(group.Id, group.MeshBinding, group.TopologyHash, group.CoordinateSpace,
                        levels > 0 ? ViewInterpolations.YawPitchLinear : ViewInterpolations.YawLinear,
                        group.SupportStart, group.SupportEnd, group.Keys, group.PitchSupportStart, group.PitchSupportEnd);
                var avatar = doc.Metadata.TargetAvatar;
                if (spec.Frame != null) avatar = new TargetAvatar(avatar.Name, avatar.VrmVersion, avatar.MeshBindings, spec.Frame);
                var version = spec.Linear || spec.Frame != null ? "0.5.0" : levels > 0 || tracks.Count > 0 ? "0.4.0" : "0.2.0";
                Document = new VlatDocument(new VlatMetadata(version, "KakudollGpuRobustness", avatar),
                    doc.Buffers, doc.BufferViews, doc.Textures, doc.AngleBands, doc.Layers, new[] { group }, tracks);
                Buffers = built.Buffers;
                var errors = VlatValidator.Validate(Document, Buffers).Where(x => x.Severity == VlatDiagnosticSeverity.Error).ToArray();
                Assert.That(errors, Is.Empty, string.Join("\n", errors.Select(x => x.Path + " " + x.Message)));
                _evaluator = new KeyformReferenceEvaluator(Document, Buffers);
                Face.enabled = true;
            }

            private static Transform Bone(string name, Transform parent, Vector3 local, Quaternion rotation)
            {
                var t = new GameObject(name).transform;
                t.SetParent(parent, false);
                t.localPosition = local;
                t.localRotation = rotation;
                return t;
            }

            // 体と頭の姿勢（bindの後）。
            internal void Pose(System.Random r)
            {
                Quaternion Rot(double max) => Quaternion.Euler((float)((r.NextDouble() * 2 - 1) * max), (float)((r.NextDouble() * 2 - 1) * max), (float)((r.NextDouble() * 2 - 1) * max));
                Hips.localRotation *= Rot(40);
                Spine.localRotation *= Rot(40);
                Neck.localRotation *= Rot(40);
                Head.localRotation *= Rot(60);
            }

            // 頭部を向かないCamera（頭部から0.1〜10 mのランダムな方向）。
            internal Camera RandomCamera(System.Random r)
            {
                var direction = new Vector3((float)(r.NextDouble() * 2 - 1), (float)(r.NextDouble() * 2 - 1), (float)(r.NextDouble() * 2 - 1));
                if (direction.sqrMagnitude < 1e-4f) direction = Vector3.forward;
                var distance = (float)Math.Exp(Math.Log(0.1) + (Math.Log(10) - Math.Log(0.1)) * r.NextDouble());
                var camera = NewCamera();
                camera.transform.position = Head.position + direction.normalized * distance;
                camera.transform.rotation = Quaternion.Euler((float)(r.NextDouble() * 360), (float)(r.NextDouble() * 360), (float)(r.NextDouble() * 360));
                return camera;
            }

            // 頭部の局所座標のYaw・Pitch・距離（Armatureの単位に関係なく world の距離 × RootScale）に置いたCamera（頭部を向く）。
            internal Camera CameraAtHeadLocal(double yaw, double pitch, double distance)
            {
                var camera = NewCamera();
                var direction = Quaternion.Euler(-(float)pitch, (float)yaw, 0) * Vector3.forward;
                var world = Head.TransformDirection(direction).normalized;
                camera.transform.position = Head.position + world * (float)distance * Spec.RootScale;
                camera.transform.LookAt(Head.position, Head.up);
                return camera;
            }

            internal Camera CameraFixedWorld(Vector3 position)
            {
                var camera = NewCamera();
                camera.transform.position = position;
                return camera;
            }

            // 被覆の試験用: 球の中心を向き、画角に収めるCamera。
            internal Camera ViewCamera(double yaw, double pitch, double distance)
            {
                var camera = CameraAtHeadLocal(yaw, pitch, distance);
                var center = Head.TransformPoint(new Vector3(0, 0.08f, 0.02f) / Spec.ArmatureScale);
                camera.transform.position = center + (camera.transform.position - Head.position);
                camera.transform.LookAt(center, Head.up);
                camera.fieldOfView = 30;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0, 0, 0, 0);
                return camera;
            }

            internal void HeadAngles(Camera camera, out double yaw, out double pitch)
            {
                var local = Head.InverseTransformPoint(camera.transform.position);
                Assert.That(AngleEvaluator.TryCalculateAngles(new Float3(local.x, local.y, local.z), out var angles), Is.True);
                yaw = angles.Yaw;
                pitch = angles.Pitch;
            }

            private Camera NewCamera()
            {
                var go = new GameObject("RobustCamera");
                _owned.Add(go);
                var camera = go.AddComponent<Camera>();
                camera.enabled = false;
                camera.cullingMask = 1 << Layer;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.clear;
                camera.nearClipPlane = 0.01f;
                camera.farClipPlane = 1000f;
                return camera;
            }

            // Σ w (B P)(p + s·dp + D)（double）。Dは withDelta の頂点だけに足す。
            internal Vector3d[] Reference(double yaw, double pitch, bool[] withDelta)
            {
                var n = Mesh.vertexCount;
                var delta = new Float3[n];
                _evaluator.Evaluate(yaw, pitch, delta);
                var bones = Face.bones;
                var bind = Mesh.bindposes;
                var matrices = new Matrix4x4[bones.Length];
                for (var b = 0; b < bones.Length; b++) matrices[b] = bones[b].localToWorldMatrix * bind[b];
                var vertices = Mesh.vertices; var bw = Mesh.boneWeights;
                var result = new Vector3d[n];
                var shape = ShapeWeight / 100.0;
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

            // 製品のMaterialでの描画の被覆（alpha > 0.5 の画素）。192×192。
            internal bool[] Coverage(Camera camera)
            {
                const int size = 192;
                var target = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                var previous = RenderTexture.active;
                var texture = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
                try
                {
                    camera.targetTexture = target;
                    camera.Render();
                    RenderTexture.active = target;
                    texture.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                    texture.Apply();
                    return texture.GetPixels32().Select(p => p.a > 127).ToArray();
                }
                finally
                {
                    camera.targetTexture = null;
                    RenderTexture.active = previous;
                    target.Release();
                    Object.DestroyImmediate(target);
                    Object.DestroyImmediate(texture);
                }
            }

            public void Dispose()
            {
                Object.DestroyImmediate(Root);
                foreach (var o in _owned) if (o != null) Object.DestroyImmediate(o);
            }
        }

        // 点トポロジーの読み戻し（製品のMaterialの値・キーワードを写したKakudollGpuIndexProbe）。
        internal sealed class IndexProbe : IDisposable
        {
            private readonly Material _material;
            private readonly Mesh _points;
            private readonly SkinnedMeshRenderer _renderer;
            private readonly KakudollGpuRenderer _driver;
            private readonly int _side;
            private readonly List<Object> _owned = new List<Object>();
            private readonly MaterialPropertyBlock _block = new MaterialPropertyBlock();
            private readonly SkinnedMeshRenderer _face;

            /// <summary>Pushの後でMaterialPropertyBlockを書き換える（負対照）。</summary>
            internal Action<MaterialPropertyBlock> AfterPush;

            internal bool Geometry = true;

            internal IndexProbe(Rig rig, KakudollGpuBuild build, float normalScale = 1f, Texture2D deltaOverride = null)
                : this(rig.Face, rig.Head, rig.Mesh, build, normalScale, deltaOverride)
            {
            }

            internal IndexProbe(SkinnedMeshRenderer face, Transform head, Mesh sourceMesh, KakudollGpuBuild build, float normalScale = 1f, Texture2D deltaOverride = null)
                : this(face, head, build.GeometryMesh ?? sourceMesh, build.Materials[face][0], normalScale, deltaOverride)
            {
            }

            // 焼いたMeshとMaterial（そのslotのKakudollのMaterial）を直接渡す（NDMFのビルドの結果など、KakudollGpuBuildがないとき）。
            internal IndexProbe(SkinnedMeshRenderer face, Transform head, Mesh mesh, Material source, float normalScale = 1f, Texture2D deltaOverride = null)
            {
                _face = face;
                _material = new Material(Shader.Find("Hidden/Kakudoll/Tests/GpuIndexProbe")) { hideFlags = HideFlags.DontSave };
                _owned.Add(_material);
                _material.CopyPropertiesFromMaterial(source);
                _material.shaderKeywords = source.shaderKeywords;
                // lilToon 版は同じ番号をキーワードではなく数値で保持する。試験 Shader の入力に変換する。
                if (KakudollLilToonVariants.IsVariant(source.shader))
                {
                    int channel = Mathf.RoundToInt(source.GetFloat("_KdIndexSource"));
                    _material.EnableKeyword(channel == 4 ? "KD_INDEX_VERTEXID" : "KD_INDEX_UV" + (4 + channel));
                }
                if (deltaOverride != null) _material.SetTexture("_KdDelta", deltaOverride);
                _points = Object.Instantiate(mesh);
                _points.hideFlags = HideFlags.DontSave;
                _owned.Add(_points);
                if (normalScale != 1f) _points.normals = _points.normals.Select(v => v * normalScale).ToArray();
                _points.subMeshCount = 1;
                _points.SetIndices(Enumerable.Range(0, _points.vertexCount).ToArray(), MeshTopology.Points, 0, false);
                _side = (int)Math.Ceiling(Math.Sqrt(_points.vertexCount));
                var go = new GameObject("IndexProbe") { layer = ProbeLayer };
                go.transform.SetParent(face.transform.parent, false);
                go.transform.localPosition = face.transform.localPosition;
                go.transform.localRotation = face.transform.localRotation;
                go.transform.localScale = face.transform.localScale;
                _renderer = go.AddComponent<SkinnedMeshRenderer>();
                _renderer.sharedMesh = _points; _renderer.bones = face.bones; _renderer.rootBone = face.rootBone;
                // 頭部を向かないCameraでもカリングされないよう、boundsを十分大きくする。
                _renderer.updateWhenOffscreen = false;
                _renderer.localBounds = new Bounds(Vector3.zero, Vector3.one * 1e5f);
                _renderer.forceMatrixRecalculationPerRender = true;
                _renderer.sharedMaterial = _material;
                _driver = go.AddComponent<KakudollGpuRenderer>();
                _driver.Configure(_renderer, head, true, KakudollGpuCompiler.HeadBindpose(face, head));
                face.enabled = false;
            }

            internal void SetShapeWeight(float weight) => _renderer.SetBlendShapeWeight(0, weight);

            private bool _driverRemoved;

            // 頭部の行列を渡す部品がない状態（ビルドの結果で、対象のRendererに KakudollGpuRenderer がないとき）を再現する。
            internal void RemoveDriver()
            {
                Object.DestroyImmediate(_driver);
                _renderer.SetPropertyBlock(null);
                _driverRemoved = true;
            }

            // 負対照: Materialの頭部のbindposeの行を列と入れ替える。
            internal void TransposeHeadBind()
            {
                var r0 = _material.GetVector("_KdHeadBind0"); var r1 = _material.GetVector("_KdHeadBind1"); var r2 = _material.GetVector("_KdHeadBind2");
                _material.SetVector("_KdHeadBind0", new Vector4(r0.x, r1.x, r2.x, 0));
                _material.SetVector("_KdHeadBind1", new Vector4(r0.y, r1.y, r2.y, 0));
                _material.SetVector("_KdHeadBind2", new Vector4(r0.z, r1.z, r2.z, 0));
            }

            internal Vector3d[] Read(Camera camera, int mode)
            {
                _material.SetFloat("_ProbeMode", mode);
                _material.SetFloat("_ProbeSide", _side);
                _material.SetFloat("_KdGeometry", Geometry ? 1 : 0);
                if (!_driverRemoved) _driver.Push();
                if (AfterPush != null)
                {
                    _renderer.GetPropertyBlock(_block);
                    AfterPush(_block);
                    _renderer.SetPropertyBlock(_block);
                }
                var target = new RenderTexture(_side, _side, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point };
                target.Create();
                var previousTarget = camera.targetTexture;
                var previousMask = camera.cullingMask;
                camera.targetTexture = target;
                camera.cullingMask = 1 << ProbeLayer;
                camera.Render();
                camera.targetTexture = previousTarget;
                camera.cullingMask = previousMask;
                var pixels = ReadPixels(target);
                target.Release(); Object.DestroyImmediate(target);
                var values = new Vector3d[_points.vertexCount];
                var seen = 0;
                foreach (var p in pixels)
                {
                    if (!(p.a >= 0.5f)) continue;
                    var id = (int)Math.Round(p.a) - 1;
                    if (id < 0 || id >= values.Length) continue;
                    values[id] = new Vector3d { X = p.r, Y = p.g, Z = p.b };
                    seen++;
                }
                Assert.That(seen, Is.EqualTo(values.Length), "INCONCLUSIVE: 読み戻せない頂点があります");
                return values;
            }

            internal static Color[] ReadPixels(RenderTexture target)
            {
                var previous = RenderTexture.active;
                var texture = new Texture2D(target.width, target.height, TextureFormat.RGBAFloat, false, true);
                try
                {
                    RenderTexture.active = target;
                    texture.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                    texture.Apply();
                    return texture.GetPixels();
                }
                finally { RenderTexture.active = previous; Object.DestroyImmediate(texture); }
            }

            public void Dispose()
            {
                _face.enabled = true;
                Object.DestroyImmediate(_renderer.gameObject);
                foreach (var o in _owned) if (o != null) Object.DestroyImmediate(o);
            }
        }

        // LUTの行の読み戻し（既存のGpuProbeのmode 1。頂点iに行iのbilinearの値）。
        internal sealed class LutProbe : IDisposable
        {
            private readonly Material _material;
            private readonly Mesh _points;
            private readonly MeshRenderer _renderer;
            private readonly Rig _rig;

            internal LutProbe(Rig rig, KakudollGpuBuild build)
            {
                _rig = rig;
                _material = new Material(Shader.Find("Hidden/Kakudoll/Tests/GpuProbe")) { hideFlags = HideFlags.DontSave };
                var source = build.Materials[rig.Face][0];
                foreach (var name in new[] { "_KdLutSize", "_KdRowsA", "_KdRowsB", "_KdRowsC", "_KdRowsD", "_KdTexBlend", "_KdViewRotation", "_KdViewOrigin" })
                    _material.SetVector(name, source.GetVector(name));
                _material.SetTexture("_KdLut", build.Lut);
                var rows = build.Report.lutRows;
                _points = new Mesh { vertices = new Vector3[rows], bounds = new Bounds(Vector3.zero, Vector3.one * 1e5f), hideFlags = HideFlags.DontSave };
                _points.SetIndices(Enumerable.Range(0, rows).ToArray(), MeshTopology.Points, 0, false);
                var go = new GameObject("LutProbe") { layer = ProbeLayer };
                go.transform.SetParent(rig.Root.transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = _points;
                _renderer = go.AddComponent<MeshRenderer>();
                _renderer.sharedMaterial = _material;
                rig.Face.enabled = false;
            }

            // 行 row のLUT値を、元の値 baseValue（実行中に変わった値の模擬）に作用させた最終値（製品と同じ KdLutView）。
            internal Vector4 ReadLive(Camera camera, int rows, int row, Vector4 baseValue)
            {
                _material.SetFloat("_ProbeRow", row);
                _material.SetVector("_ProbeBase", baseValue);
                return Read(camera, rows, 6)[0];
            }

            internal Vector4[] Read(Camera camera, int rows, int mode = 1)
            {
                _material.SetFloat("_ProbeMode", mode);
                _material.SetFloat("_ProbeSide", rows);
                var block = new MaterialPropertyBlock();
                KakudollGpuRenderer.WriteHeadMatrix(block, _rig.Head.localToWorldMatrix);
                block.SetFloat("_KdEnabled", 1);
                _renderer.SetPropertyBlock(block);
                var target = new RenderTexture(rows, rows, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point };
                target.Create();
                var previousMask = camera.cullingMask;
                camera.targetTexture = target;
                camera.cullingMask = 1 << ProbeLayer;
                camera.Render();
                camera.targetTexture = null;
                camera.cullingMask = previousMask;
                var pixels = IndexProbe.ReadPixels(target);
                target.Release(); Object.DestroyImmediate(target);
                var row0 = pixels.Take(rows).ToArray();
                var rowLast = pixels.Skip((rows - 1) * rows).Take(rows).ToArray();
                var chosen = row0.Any(p => p != Color.clear) ? row0 : rowLast;
                var result = chosen.Select(p => new Vector4(p.r, p.g, p.b, p.a)).ToArray();
                Assert.That(result.Any(v => v.x != -7), Is.True, "INCONCLUSIVE: LUTを読み戻せません");
                return result;
            }

            public void Dispose()
            {
                _rig.Face.enabled = true;
                Object.DestroyImmediate(_renderer.gameObject);
                Object.DestroyImmediate(_points);
                Object.DestroyImmediate(_material);
            }
        }
    }
}
