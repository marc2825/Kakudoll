using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using VLat.Core.Evaluation;
using VLat.Core.Model;
using VLat.Core.Validation;
using VLat.Editor.Authoring;
using Object = UnityEngine.Object;
using Rig = VLat.Tests.Edit.KakudollGpuRobustnessTests.Rig;
using RigSpec = VLat.Tests.Edit.KakudollGpuRobustnessTests.RigSpec;
using LutProbe = VLat.Tests.Edit.KakudollGpuRobustnessTests.LutProbe;

namespace VLat.Tests.Edit
{
    /// <summary>
    /// 外観のLUT（2026-12-02: 元の値へのアフィン作用、論理行ごとのPitchの持ち方）の試験。docs/experiments/GPU_LUT.md の事前登録どおり。
    /// </summary>
    [Category("Experiment")]
    public sealed class KakudollGpuLutTests
    {
        private static readonly string Out = Environment.GetEnvironmentVariable("KAKUDOLL_EXPERIMENT_OUT");

        // 事前登録の閾値（測定の前に固定し、測定の後で変えない。docs/experiments/GPU_LUT.md §2）。
        internal const double PitchLutThreshold = 5e-3;     // A1-P と同じ
        internal const double LiveBaseThreshold = 2e-3;     // A1 と同じ（色は sRGB → linear の丸めを含む）
        internal const double SizeRatioMaximum = 0.1;       // v0.4 の配置（論理行 × Pitch 91 標本 × Yaw 256 × 8 byte）に対する大きさの比

        /// <summary>v0.5 の上下の直線補間と中立への遷移を解析行で、別の格子との合成を密な行で確認します。</summary>
        [TestCase(false)]
        [TestCase(true)]
        public void LinearPitch_UsesBothLevelsAndSmoothEdges(bool mixed)
        {
            using var rig = new Rig(RigSpec.Fixed());
            var tracks = new List<AppearanceTrack>
            {
                Grid("linear", AppearanceTrackKinds.Float, "_ShadeShift", AppearanceBlendModes.Add,
                    new[] { 0d }, new[] { -20d, 20 }, -60, 60, (i, j) => new[] { j == 0 ? -0.4 : 0.4 }, ViewInterpolations.YawPitchLinear),
            };
            if (mixed)
                tracks.Add(Grid("smooth", AppearanceTrackKinds.Float, "_ShadeShift", AppearanceBlendModes.Add,
                    new[] { 0d }, new[] { -30d, 30 }, -70, 70, (i, j) => new[] { 0.1 * j }));
            var document = WithTracks(rig, tracks);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, document, rig.Buffers);
            Assert.That(build.RowLayouts.Single(), Is.EqualTo(mixed ? 2 : 1));
            using var probe = new LutProbe(rig, build);
            var expected = new double[4];
            double worst = 0;
            foreach (var pitch in new[] { -60, -50, -30, -20, -10, 0, 10, 20, 30, 50, 60 })
            {
                var camera = rig.CameraAtHeadLocal(0, pitch, 0.8);
                build.RowReferences2D[0](0, pitch, expected);
                var actual = probe.Read(camera, 1)[0].x;
                worst = Math.Max(worst, Math.Abs(expected[0] - actual));
                Assert.That(actual, Is.EqualTo(expected[0]).Within(PitchLutThreshold), $"pitch={pitch}");
            }
            Debug.Log($"[KakudollGpuLut] linear mixed={mixed} max {worst:E3}");
        }

        /// <summary>離散行は最近傍の標本を読みます。中央の同点も CPU と直接比べられるよう Yaw の標本を奇数にします。</summary>
        [TestCase("0.4.0", 1)]
        [TestCase("0.5.0", 0)]
        public void TextureSwitch_RespectsDocumentVersion(string version, int centreSlot)
        {
            using var rig = new Rig(RigSpec.Fixed());
            var document = VlatV05Tests.SwitchGrid(version, true, rig.Document.Metadata.TargetAvatar);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, document, Array.Empty<byte[]>(),
                new KakudollGpuCompileOptions { LutSamples = 257 }, new Texture[] { Texture2D.whiteTexture });
            Assert.That(build.RowLayouts.Single(), Is.EqualTo(2));
            using var probe = new LutProbe(rig, build);
            foreach (var (pitch, slot) in new[] { (-20, 1), (0, centreSlot), (20, 0) })
            {
                var camera = rig.CameraAtHeadLocal(pitch == 0 ? 0 : -30, pitch, 0.8);
                var weights = probe.Read(camera, 1, 5)[0];
                Assert.That(weights, Is.EqualTo(slot == 1 ? new Vector4(0, 1, 0, 0) : new Vector4(1, 0, 0, 0)));
            }
        }

        /// <summary>Pitchを使うトラックが適用先ごとに1本なら解析の持ち方になり、CPU参照との誤差が密の持ち方以下、A1-Pの基準内。
        /// LUTの大きさが v0.4 の配置の 1/10 以下。</summary>
        [Test]
        public void AnalyticRows_AreNoWorseThanDenseAndSmall()
        {
            using var rig = new Rig(RigSpec.Fixed());
            var document = WithTracks(rig, Tracks(differentGrids: false));
            using var analytic = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, document, rig.Buffers);
            using var dense = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, document, rig.Buffers, new KakudollGpuCompileOptions { ForceDenseLut = true });
            Assert.That(analytic.Report.lutAnalyticRows, Is.EqualTo(2), string.Join("\n", analytic.Report.channels));
            Assert.That(dense.Report.lutAnalyticRows, Is.Zero);
            var a = MaxError(rig, analytic, out var aRows);
            var d = MaxError(rig, dense, out _);
            var legacy = (double)analytic.Report.lutRows * 91 * analytic.Report.lutSamples * 8;
            var ratio = analytic.Report.lutBytes / legacy;
            Write("lut-analytic.csv", "build,max_error,lut_bytes,lut_height,analytic_rows,dense_rows\n" +
                  $"analytic,{F(a)},{analytic.Report.lutBytes},{analytic.Report.lutHeight},{analytic.Report.lutAnalyticRows},{analytic.Report.lutDenseRows}\n" +
                  $"dense,{F(d)},{dense.Report.lutBytes},{dense.Report.lutHeight},{dense.Report.lutAnalyticRows},{dense.Report.lutDenseRows}\n" +
                  $"v0.4-layout,,{legacy},,,\n");
            Debug.Log($"[KakudollGpuLut] analytic max {a:E3} ({aRows}), dense max {d:E3}; size {analytic.Report.lutBytes} B vs v0.4 layout {legacy} B (ratio {ratio:F4}), dense {dense.Report.lutBytes} B");
            Assert.That(double.IsNaN(a) || double.IsNaN(d), Is.False, "NaN");
            Assert.That(a, Is.LessThanOrEqualTo(PitchLutThreshold), "解析: A1-P");
            Assert.That(d, Is.LessThanOrEqualTo(PitchLutThreshold), "密: A1-P");
            Assert.That(a, Is.LessThanOrEqualTo(d), "解析の誤差 ≤ 密の誤差（X5の予測）");
            Assert.That(ratio, Is.LessThanOrEqualTo(SizeRatioMaximum), "大きさ: v0.4 の配置の 1/10 以下");
        }

        /// <summary>同じ適用先にPitchの段の違うmultiplyのトラックが2本あると、その行は密の持ち方になり、A1-Pの基準内。</summary>
        [Test]
        public void ProductOfDifferentPitchGrids_UsesDense()
        {
            using var rig = new Rig(RigSpec.Fixed());
            var document = WithTracks(rig, Tracks(differentGrids: true));
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, document, rig.Buffers);
            var mainRow = (int)build.Materials[rig.Face][0].GetVector("_KdRowsA").z;
            Assert.That(build.RowLayouts[mainRow], Is.EqualTo(2), "2本の積は密");
            var error = MaxError(rig, build, out _);
            Debug.Log($"[KakudollGpuLut] product of different grids: layout {build.RowLayouts[mainRow]}, max {error:E3}");
            Assert.That(error, Is.LessThanOrEqualTo(PitchLutThreshold));
        }

        /// <summary>実行中にMaterialの主色（元の値）が変わっても、GPUの最終値がそれに追従する（K-066: sRGBの数値で作用させ、linearに戻す）。
        /// 負対照: 焼いた時点の元の値に作用させた値（2026-12-01までのLUT）は、新しい元の値の最終値と違う。</summary>
        [Test]
        public void LiveBaseColor_IsFollowed()
        {
            using var rig = new Rig(RigSpec.Fixed());
            var tracks = Tracks(differentGrids: false);
            var document = WithTracks(rig, tracks);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, document, rig.Buffers);
            var row = (int)build.Materials[rig.Face][0].GetVector("_KdRowsA").z;
            var evaluator = new AppearanceEvaluator(document.AppearanceTracks);
            var channel = evaluator.GetTrackChannel(0);   // "color"（主色の multiply）
            var authored = new Color(0.25f, 0.6f, 0.85f, 0.9f);
            var linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            var live = linear ? authored.linear : authored;
            using var probe = new LutProbe(rig, build);
            double worst = 0, bakedWorst = 0;
            var dest = new double[4];
            foreach (var (yawTarget, pitchTarget) in new[] { (-45.0, -20.0), (10.0, 5.0), (45.0, 30.0), (80.0, -40.0) })
            {
                var camera = rig.CameraAtHeadLocal(yawTarget, pitchTarget, 0.8);
                rig.HeadAngles(camera, out var yaw, out var pitch);
                evaluator.Evaluate(yaw, pitch);
                evaluator.Resolve(channel, new double[] { authored.r, authored.g, authored.b, authored.a }, dest);
                var expected = new Vector4((float)Lin(dest[0], linear), (float)Lin(dest[1], linear), (float)Lin(dest[2], linear), (float)dest[3]);
                var gpu = probe.ReadLive(camera, build.Report.lutRows, row, new Vector4(live.r, live.g, live.b, live.a));
                var baked = probe.Read(camera, build.Report.lutRows)[row];
                worst = Math.Max(worst, Max4(gpu, expected));
                bakedWorst = Math.Max(bakedWorst, Max4(baked, expected));
            }
            Debug.Log($"[KakudollGpuLut] live base: worst {worst:E3}, baked-base (old LUT) worst {bakedWorst:E3}");
            Assert.That(double.IsNaN(worst), Is.False);
            Assert.That(worst, Is.LessThanOrEqualTo(LiveBaseThreshold), "実行中の元の値に追従する");
            Assert.That(bakedWorst, Is.GreaterThan(LiveBaseThreshold), "負対照: 焼いた時点の値では追従しない");
        }

        /// <summary>生成したtextureは既定でCPU側の写しを捨て、保存するビルド用の設定では残す。</summary>
        [Test]
        public void GeneratedTextures_ReleaseCpuCopyByDefault()
        {
            using var rig = new Rig(RigSpec.Fixed());
            var document = WithTracks(rig, Tracks(differentGrids: false));
            using (var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, document, rig.Buffers))
            {
                Assert.That(build.Lut.isReadable, Is.False);
                Assert.That(build.DeltaTexture.isReadable, Is.False);
            }
            using (var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, document, rig.Buffers, new KakudollGpuCompileOptions { ReleaseTextureCpuCopy = false }))
            {
                Assert.That(build.Lut.isReadable, Is.True);
                Assert.That(build.DeltaTexture.isReadable, Is.True);
            }
        }

        // Yaw・Pitchの格子の上で、LUTの値（焼いた時点の元の値に作用させた最終値）とCPU参照の差の最大。
        private static double MaxError(Rig rig, KakudollGpuBuild build, out int rows)
        {
            rows = build.Report.lutRows;
            using var probe = new LutProbe(rig, build);
            var expected = new double[4];
            double worst = 0;
            for (var pitch = -85.0; pitch <= 85; pitch += 7.3)
                for (var yaw = -170.0; yaw <= 170; yaw += 17)
                {
                    var camera = rig.CameraAtHeadLocal(yaw, pitch, 0.8);
                    rig.HeadAngles(camera, out var headYaw, out var headPitch);
                    var values = probe.Read(camera, rows);
                    for (var r = 0; r < rows; r++)
                    {
                        if (build.RowIsVisibility[r]) continue;
                        build.RowReferences2D[r](headYaw, headPitch, expected);
                        var e = Max4(values[r], new Vector4((float)expected[0], (float)expected[1], (float)expected[2], (float)expected[3]));
                        if (double.IsNaN(e)) return double.NaN;
                        worst = Math.Max(worst, e);
                    }
                }
            return worst;
        }

        // 主色の multiply（Pitch 2 段）、陰影の境界の add（Pitch 3 段）、影色の override（Yawだけ）。differentGrids なら主色にPitchの段の違う multiply をもう1本。
        private static List<AppearanceTrack> Tracks(bool differentGrids)
        {
            var list = new List<AppearanceTrack>
            {
                Grid("color", AppearanceTrackKinds.Color, "_Color", AppearanceBlendModes.Multiply, new[] { -45.0, 45 }, new[] { -20.0, 30 }, -60, 70,
                    (i, j) => new[] { 0.5 + 0.2 * i, 1 - 0.15 * j, 0.8, 1 }),
                Grid("shift", AppearanceTrackKinds.Float, "_ShadeShift", AppearanceBlendModes.Add, new[] { -30.0, 60 }, new[] { -35.0, 10, 40 }, -70, 80,
                    (i, j) => new[] { 0.3 * (i - 0.5) + 0.1 * j }),
                new AppearanceTrack("shade", null, AppearanceTrackKinds.Color, true, new AppearanceTarget(0, 0), "_ShadeColor", AppearanceBlendModes.Override,
                    ViewInterpolations.Yaw, -40, 170, new[] { new AppearanceKey(70, new[] { 0.2, 0.1, 0.3, 1 }) }),
            };
            if (differentGrids)
                list.Add(Grid("color2", AppearanceTrackKinds.Color, "_Color", AppearanceBlendModes.Multiply, new[] { 0.0, 90 }, new[] { -50.0, 0, 45 }, -80, 80,
                    (i, j) => new[] { 1 - 0.3 * j, 0.6 + 0.2 * i, 1, 1 }));
            return list;
        }

        private static AppearanceTrack Grid(string id, string kind, string property, string blend, double[] yaws, double[] pitches, double pitchStart, double pitchEnd,
            Func<int, int, double[]> value, string interpolation = ViewInterpolations.YawPitch)
        {
            var keys = new List<AppearanceKey>();
            for (var j = 0; j < pitches.Length; j++)
                for (var i = 0; i < yaws.Length; i++)
                    keys.Add(new AppearanceKey(yaws[i], value(i, j), pitches[j]));
            return new AppearanceTrack(id, null, kind, true, new AppearanceTarget(0, 0), property, blend, interpolation, -120, 160, keys, null, pitchStart, pitchEnd);
        }

        private static VlatDocument WithTracks(Rig rig, List<AppearanceTrack> tracks)
        {
            var d = rig.Document;
            var version = tracks.Any(t => t.UsesLinear) ? "0.5.0" : "0.4.0";
            var document = new VlatDocument(new VlatMetadata(version, "KakudollGpuLut", d.Metadata.TargetAvatar), d.Buffers, d.BufferViews, d.Textures,
                d.AngleBands, d.Layers, d.KeyformGroups, tracks);
            var errors = VlatValidator.Validate(document, rig.Buffers).Where(x => x.Severity == VlatDiagnosticSeverity.Error).ToArray();
            Assert.That(errors, Is.Empty, string.Join("\n", errors.Select(x => x.Path + " " + x.Message)));
            return document;
        }

        private static double Lin(double value, bool linear) => linear ? KakudollGpuCompiler.GammaToLinear(value) : value;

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

        private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);

        private static void Write(string name, string content)
        {
            if (string.IsNullOrEmpty(Out)) return;
            Directory.CreateDirectory(Out);
            File.WriteAllText(Path.Combine(Out, name), content);
        }
    }
}
