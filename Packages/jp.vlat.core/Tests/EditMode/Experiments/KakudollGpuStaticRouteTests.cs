using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using VLat.Editor.Authoring;
using VLat.Runtime;
using Object = UnityEngine.Object;
using static VLat.Tests.Edit.KakudollGpuRobustnessTests;

namespace VLat.Tests.Edit
{
    /// <summary>
    /// 静的経路（VRChat向け、実行時のC#なし）の試験。<see cref="KakudollGpuCompiler.ApplyStatic"/>でrootBoneを頭部にし、KakudollGpuRendererなしで
    /// 描いた製品のShader関数（KdView・KdDeformView、_KdHeadSource = 1）の結果を、doubleの参照（Σ w (B P)(p + D)）と比べる。
    /// 閾値は docs/experiments/GPU_ROBUSTNESS.md §2 の事前登録（0.1 mm、2e-3·|δ|）と同じ。条件は同じ文書の §8（測定の前に書いた）。
    /// 一般Unity（Editor）での結果で、VRChatクライアントでの結果ではない。
    /// </summary>
    [Category("Experiment")]
    public sealed class KakudollGpuStaticRouteTests
    {
        internal const int StaticPropertySeeds = 60;

        private static KakudollGpuCompileOptions Static() => new KakudollGpuCompileOptions { HeadSource = KakudollHeadSource.ObjectMatrix };

        /// <summary>SR1: 一様スケール 1・1.2・2・0.5 で、頭部を向くCamera 4つと、体と頭の姿勢 3つ × 頭部を向かないCamera 2つで、頭部剛体の誤差が閾値以内。</summary>
        [TestCase(1f)]
        [TestCase(1.2f)]
        [TestCase(2f)]
        [TestCase(0.5f)]
        public void SR1_HeadRigidVerticesMatchReference_UniformScale(float scale)
        {
            var spec = RigSpec.Fixed();
            spec.RootScale = scale;
            using var rig = new Rig(spec);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers, Static());
            Assert.That(build.GeometryMesh, Is.Not.Null, string.Join("; ", build.Report.unsupported));
            Assert.That(build.Report.geometryMethod, Is.EqualTo("normal-length"), "静的経路は常にS1");
            Assert.That(build.Report.headSource, Is.EqualTo("object-matrix"));
            KakudollGpuCompiler.ApplyStatic(build, rig.Head);
            Assert.That(rig.Face.rootBone, Is.SameAs(rig.Head));
            Assert.That(rig.Face.GetComponent<KakudollGpuRenderer>(), Is.Null, "静的経路はC#の部品を付けない");
            var material = build.Materials[rig.Face][0];
            Assert.That(material.GetFloat("_KdHeadSource"), Is.EqualTo(1f));
            Assert.That(material.GetFloat("_KdEnabled"), Is.EqualTo(1f));
            var result = MeasureFixedAndPoses(rig, build, 4242 + (int)(scale * 100));
            Debug.Log($"[KakudollGpuStaticRoute] SR1 scale {scale}: max {result.MaxError * 1000:F4} mm, ratio {result.MaxRatio:F3}, NaN {result.NaN}");
            Assert.That(result.NaN, Is.Zero);
            Assert.That(result.MaxRatio, Is.LessThanOrEqualTo(1), $"max {result.MaxError * 1000:F4} mm");
        }

        /// <summary>
        /// HC4: SR1と同じ比較（スケール1.2）で、rootBoneを頭部の子の Kakudoll Head Frame（VRChatのビルドのrootBone。Head Chopで縮まない）にしても、
        /// 頭部剛体の誤差が閾値以内、NaNなし（局所の変換が単位なので描画のObject行列は変わらない）。条件は GPU_ROBUSTNESS.md §9。
        /// </summary>
        [Test]
        public void HC4_HeadFrameRootBoneMatchesReference()
        {
            var spec = RigSpec.Fixed();
            spec.RootScale = 1.2f;
            using var rig = new Rig(spec);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers, Static());
            Assert.That(build.GeometryMesh, Is.Not.Null, string.Join("; ", build.Report.unsupported));
            var report = new List<string>();
            var warnings = new List<string>();
            var frame = KakudollStaticHeadFrame.Create(rig.Root.transform, rig.Head, report, warnings);
            KakudollGpuCompiler.ApplyStatic(build, rig.Head, frame);
            Assert.That(rig.Face.rootBone, Is.SameAs(frame));
            Assert.That(frame.parent, Is.SameAs(rig.Head));
            var result = MeasureFixedAndPoses(rig, build, 4242 + 120);
            Debug.Log($"[KakudollGpuStaticRoute] HC4 head frame scale 1.2: max {result.MaxError * 1000:F4} mm, ratio {result.MaxRatio:F3}, NaN {result.NaN}");
            Assert.That(result.NaN, Is.Zero);
            Assert.That(result.MaxRatio, Is.LessThanOrEqualTo(1), $"max {result.MaxError * 1000:F4} mm");
        }

        // SR1・HC4の測定: 頭部を向くCamera 4つと、体と頭の姿勢 3つ × 頭部を向かないCamera 2つ。
        private static Check MeasureFixedAndPoses(Rig rig, KakudollGpuBuild build, int seed)
        {
            using var probe = new IndexProbe(rig, build);
            probe.RemoveDriver();
            var eligible = Eligible(build, rig.Mesh.vertexCount);
            Assert.That(eligible.Count(e => e), Is.GreaterThan(0));
            var random = new System.Random(seed);
            var result = new Check();
            foreach (var (yaw, pitch) in new[] { (0.0, 0.0), (40.0, 10.0), (-70.0, -25.0), (100.0, 35.0) })
                result.Add(Measure(rig, probe, eligible, rig.CameraAtHeadLocal(yaw, pitch, 0.8)));
            for (var pose = 0; pose < 3; pose++)
            {
                rig.Pose(random);
                for (var c = 0; c < 2; c++) result.Add(Measure(rig, probe, eligible, rig.RandomCamera(random)));
            }
            return result;
        }

        /// <summary>SR2: 60個の固定seed（§2 の性質試験と同じ生成。スケールはすべて一様）で、静的経路でも頭部剛体の誤差が閾値以内、NaNなし。</summary>
        [Test]
        public void SR2_Property_RandomRigs()
        {
            var failures = new List<string>();
            double worst = 0;
            for (var seed = 1; seed <= StaticPropertySeeds; seed++)
            {
                var spec = RigSpec.Random(seed);
                using var rig = new Rig(spec);
                using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers, Static());
                if (build.GeometryMesh == null) { failures.Add($"seed {seed}: 形状を生成できない ({string.Join("; ", build.Report.unsupported)})"); continue; }
                KakudollGpuCompiler.ApplyStatic(build, rig.Head);
                using var probe = new IndexProbe(rig, build);
                probe.RemoveDriver();
                var eligible = Eligible(build, rig.Mesh.vertexCount);
                var random = new System.Random(seed * 7919);
                rig.Pose(random);
                var result = new Check();
                for (var c = 0; c < 2; c++) result.Add(Measure(rig, probe, eligible, rig.RandomCamera(random)));
                worst = Math.Max(worst, result.MaxRatio);
                if (result.NaN > 0 || result.MaxRatio > 1)
                    failures.Add($"seed {seed}: max {result.MaxError * 1000:F4} mm (ratio {result.MaxRatio:F3}), NaN {result.NaN}; {spec}");
            }
            Debug.Log($"[KakudollGpuStaticRoute] SR2: {StaticPropertySeeds - failures.Count}/{StaticPropertySeeds} seeds pass, worst ratio {worst:F3}");
            Assert.That(failures, Is.Empty, string.Join("\n", failures.Take(20)));
        }

        /// <summary>NC-S1: 静的経路のMaterialのまま、rootBoneを頭部にしない（Hipsのまま）。頭部が体に対して回ると検出される（&gt; 1 mm）。</summary>
        [Test]
        public void NCS1_RootBoneNotHead_IsDetected()
        {
            var spec = RigSpec.Fixed();
            using var rig = new Rig(spec);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers, Static());
            KakudollGpuCompiler.ApplyStatic(build, rig.Head);
            rig.Face.rootBone = rig.Hips;
            using var probe = new IndexProbe(rig, build);
            probe.RemoveDriver();
            var eligible = Eligible(build, rig.Mesh.vertexCount);
            rig.Head.localRotation = Quaternion.Euler(10, 30, -15);
            var broken = Measure(rig, probe, eligible, rig.CameraAtHeadLocal(30, 10, 0.8));
            Debug.Log($"[KakudollGpuStaticRoute] NC-S1 rootBone Hips: {broken.MaxError * 1000:F4} mm");
            Assert.That(broken.NaN, Is.Zero);
            Assert.That(broken.MaxError, Is.GreaterThan(NegativeControlMinimum), "rootBoneが頭部でないことを検出する");
        }

        /// <summary>
        /// NC-S2: 静的経路で行列の方式（G = B、σなし）を使う。スケール1では見逃し（同じ値になる）、スケール2では検出（&gt; 1 mm）。
        /// 静的経路のObject行列がスケールを持たないので、S1が必要なことを示す。
        /// </summary>
        [Test]
        public void NCS2_MatrixMethodLosesScale_IsDetectedOnlyWithScale()
        {
            var results = new Dictionary<float, Check>();
            foreach (var scale in new[] { 1f, 2f })
            {
                var spec = RigSpec.Fixed();
                spec.RootScale = scale;
                using var rig = new Rig(spec);
                using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers,
                    new KakudollGpuCompileOptions { GeometryMethod = KakudollGeometryMethod.Matrix });
                Assert.That(build.Report.geometryMethod, Is.EqualTo("matrix"));
                foreach (var material in build.Materials.Values.SelectMany(m => m)) material.SetFloat("_KdHeadSource", 1);
                build.HeadSource = KakudollHeadSource.ObjectMatrix;
                KakudollGpuCompiler.ApplyStatic(build, rig.Head);
                using var probe = new IndexProbe(rig, build);
                probe.RemoveDriver();
                var eligible = Eligible(build, rig.Mesh.vertexCount);
                results[scale] = Measure(rig, probe, eligible, rig.CameraAtHeadLocal(20, 5, 0.8));
            }
            Debug.Log($"[KakudollGpuStaticRoute] NC-S2 matrix method: scale 1 {results[1f].MaxError * 1000:F4} mm, scale 2 {results[2f].MaxError * 1000:F4} mm");
            Assert.That(results[1f].NaN + results[2f].NaN, Is.Zero);
            Assert.That(results[1f].MaxRatio, Is.LessThanOrEqualTo(1), "スケール1では行列の方式でも同じ値");
            Assert.That(results[2f].MaxError, Is.GreaterThan(NegativeControlMinimum), "スケール2ではσなしを検出する");
        }

        /// <summary>
        /// SR3: ApplyStaticのboundsが、ビルドの後にアバターのスケールを変え（×1.5）、体と頭の姿勢を変えても、差分を足した全頂点のworld位置を含む
        /// （UnityがlocalBoundsをrootBoneのスケールを含めて変換することも、ここで確かめる）。
        /// </summary>
        [Test]
        public void SR3_StaticBoundsContainVerticesAfterScaleAndPose()
        {
            var spec = RigSpec.Fixed();
            spec.RootScale = 1.2f;
            using var rig = new Rig(spec);
            // 試験体は updateWhenOffscreen（Unityが毎フレームboundsを計算し、localBoundsを使わない）なので、localBoundsを使う普通の設定にする。
            rig.Face.updateWhenOffscreen = false;
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers, Static());
            KakudollGpuCompiler.ApplyStatic(build, rig.Head);
            Assert.That(build.Report.staticRenderers.Count, Is.EqualTo(1), string.Join("\n", build.Report.staticRenderers));
            var eligible = Eligible(build, rig.Mesh.vertexCount);
            rig.Root.transform.localScale *= 1.5f;
            var random = new System.Random(77);
            var outside = 0;
            for (var pose = 0; pose < 5; pose++)
            {
                rig.Pose(random);
                var bounds = rig.Face.bounds;
                foreach (var (yaw, pitch) in new[] { (0.0, 0.0), (60.0, 20.0), (-60.0, -20.0) })
                    foreach (var p in rig.Reference(yaw, pitch, eligible))
                        if (!bounds.Contains(new Vector3((float)p.X, (float)p.Y, (float)p.Z))) outside++;
            }
            Assert.That(outside, Is.Zero, "boundsの外の頂点");
        }

        /// <summary>Revertで、rootBone・bounds・Mesh・Materialが元に戻ることを検証します。</summary>
        [Test]
        public void Revert_RestoresRootBoneBoundsMeshAndMaterials()
        {
            using var rig = new Rig(RigSpec.Fixed());
            var root = rig.Face.rootBone;
            var bounds = rig.Face.localBounds;
            var mesh = rig.Face.sharedMesh;
            var materials = rig.Face.sharedMaterials;
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers, Static());
            KakudollGpuCompiler.ApplyStatic(build, rig.Head);
            Assert.That(rig.Face.rootBone, Is.SameAs(rig.Head));
            Assert.That(root, Is.Not.SameAs(rig.Head), "試験体のrootBoneは頭部でない（変化を確かめるため）");
            KakudollGpuCompiler.Revert(build);
            Assert.That(rig.Face.rootBone, Is.SameAs(root));
            // localBoundsはUnityの中で表現を変えて持つため、floatの丸め（1e-6）だけ違うことがある。
            Assert.That((rig.Face.localBounds.center - bounds.center).magnitude, Is.LessThan(1e-5f));
            Assert.That((rig.Face.localBounds.extents - bounds.extents).magnitude, Is.LessThan(1e-5f));
            Assert.That(rig.Face.sharedMesh, Is.SameAs(mesh));
            Assert.That(rig.Face.sharedMaterials, Is.EqualTo(materials));
        }

        /// <summary>経路を取り違えた割り当て（静的経路の生成物をApply、Componentの生成物をApplyStatic）は例外になることを検証します。</summary>
        [Test]
        public void ApplyMismatch_Throws()
        {
            using var rig = new Rig(RigSpec.Fixed());
            using (var staticBuild = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers, Static()))
                Assert.Throws<InvalidOperationException>(() => KakudollGpuCompiler.Apply(staticBuild, rig.Head));
            using (var componentBuild = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers))
                Assert.Throws<InvalidOperationException>(() => KakudollGpuCompiler.ApplyStatic(componentBuild, rig.Head));
        }
    }
}
