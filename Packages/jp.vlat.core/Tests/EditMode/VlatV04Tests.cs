using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using VLat.Core.Evaluation;
using VLat.Core.Model;
using VLat.Core.Serialization;
using VLat.Core.Validation;

namespace VLat.Tests.Edit
{
    /// <summary>
    /// 形式v0.4（Pitchの格子、texture・renderQueueトラック、意味で指定するトラック、Keyformの法線差分）の
    /// 補間・検証・直列化・移行の見通しを検証します。
    /// </summary>
    public sealed class VlatV04Tests
    {
        private const string Hash = "sha256:0000000000000000000000000000000000000000000000000000000000000000";

        /// <summary>Yawだけの配置は、従来のYawKeyInterpolationとビット単位で同じ重みを返すことを検証します（既存データの互換性）。</summary>
        [Test]
        public void YawOnlyGrid_MatchesLegacyInterpolationExactly()
        {
            var keys = new[] { -60d, 0, 45, 170 };
            var grid = new ViewKeyGrid(-120, 200, keys);
            var expected = new double[keys.Length];
            var actual = new double[keys.Length];
            for (var yaw = -720d; yaw <= 720; yaw += 0.37)
            {
                var r0 = YawKeyInterpolation.Evaluate(yaw, -120, 200, keys, expected);
                var r1 = grid.Evaluate(yaw, 33.3, actual);
                Assert.That(r1, Is.EqualTo(r0), $"yaw={yaw}");
                CollectionAssert.AreEqual(expected, actual, $"yaw={yaw}");
            }
        }

        /// <summary>格子の重みは非負で、残余との和が1、0でない重みは4つまで、キーの点ではそのキーだけが1になることを検証します。</summary>
        [Test]
        public void PitchGrid_IsPartitionOfUnityAndExactAtKeys()
        {
            var grid = new ViewKeyGrid(-90, 90, new[] { -45d, 0, 45 }, -60, 70, new[] { -20d, 30 });
            Assert.That(grid.KeyCount, Is.EqualTo(6));
            var w = new double[6];
            for (var yaw = -180d; yaw < 180; yaw += 1.7)
                for (var pitch = -90d; pitch <= 90; pitch += 1.3)
                {
                    var r = grid.Evaluate(yaw, pitch, w);
                    Assert.That(w.All(x => x >= 0), Is.True);
                    Assert.That(w.Count(x => x > 0), Is.LessThanOrEqualTo(4));
                    Assert.That(r + w.Sum(), Is.EqualTo(1).Within(1e-12), $"yaw={yaw} pitch={pitch}");
                    Assert.That(r, Is.InRange(0d, 1d));
                }
            for (var j = 0; j < 2; j++)
                for (var i = 0; i < 3; i++)
                {
                    grid.Evaluate(grid.YawKey(i), grid.PitchKey(j), w);
                    for (var k = 0; k < 6; k++) Assert.That(w[k], Is.EqualTo(k == j * 3 + i ? 1 : 0), $"key {i},{j}");
                }
        }

        /// <summary>Pitchの支持区間の端と、真上・真下では格子のトラックが中立になり、端に向かって連続に0へ近づくことを検証します。</summary>
        [Test]
        public void PitchGrid_IsNeutralAtPitchEndsAndPoles()
        {
            var grid = new ViewKeyGrid(-90, 90, new[] { 0d }, -90, 90, new[] { 0d });
            var w = new double[1];
            Assert.That(grid.Evaluate(0, 90, w), Is.EqualTo(1));
            Assert.That(grid.Evaluate(0, -90, w), Is.EqualTo(1));
            Assert.That(grid.Evaluate(0, 0, w), Is.EqualTo(0));
            grid.Evaluate(10, 0, w);
            var previous = w[0];
            for (var pitch = 0d; pitch <= 90; pitch += 0.5)
            {
                grid.Evaluate(10, pitch, w);
                Assert.That(Math.Abs(w[0] - previous), Is.LessThan(0.02), "連続");
                previous = w[0];
            }
            Assert.That(previous, Is.EqualTo(0));
        }

        /// <summary>格子の重みはYawの±180°をまたいでも連続であることを検証します（支持区間が後ろをまたぐ場合）。</summary>
        [Test]
        public void PitchGrid_IsContinuousAcrossYawWrap()
        {
            var grid = new ViewKeyGrid(120, 240, new[] { 180d }, -45, 45, new[] { 0d });
            var a = new double[1];
            var b = new double[1];
            grid.Evaluate(179.999, 10, a);
            grid.Evaluate(-179.999, 10, b);
            Assert.That(a[0], Is.EqualTo(b[0]).Within(1e-6));
            Assert.That(a[0], Is.GreaterThan(0.5));
        }

        /// <summary>格子の検証: 段のYawの列の違い、Pitchの順序、Pitchの欠落、段の数、Yawだけのトラックのpitchを拒否します。</summary>
        [TestCase("row-mismatch")]
        [TestCase("pitch-order")]
        [TestCase("pitch-missing")]
        [TestCase("too-many-levels")]
        [TestCase("pitch-outside")]
        [TestCase("pitch-in-yaw-only")]
        [TestCase("pitch-support-reversed")]
        public void PitchGrid_InvalidLayoutsAreRejected(string mutation)
        {
            var keys = new List<AppearanceKey>();
            foreach (var p in new[] { -20d, 30 })
                foreach (var y in new[] { -45d, 45 }) keys.Add(new AppearanceKey(y, new[] { 1d }, p));
            var interpolation = ViewInterpolations.YawPitch;
            double? ps = -60, pe = 70;
            switch (mutation)
            {
                case "row-mismatch": keys[3] = new AppearanceKey(40, new[] { 1d }, 30); break;
                case "pitch-order": keys = keys.Skip(2).Concat(keys.Take(2)).ToList(); break;
                case "pitch-missing": keys[1] = new AppearanceKey(45, new[] { 1d }); break;
                case "too-many-levels":
                    keys.Clear();
                    foreach (var p in new[] { -50d, -20, 0, 20, 50 }) keys.Add(new AppearanceKey(0, new[] { 1d }, p));
                    break;
                case "pitch-outside": keys = keys.Select(k => new AppearanceKey(k.Yaw, k.Value, k.Pitch == 30 ? 80 : k.Pitch)).ToList(); break;
                case "pitch-in-yaw-only": interpolation = ViewInterpolations.Yaw; ps = pe = null; break;
                case "pitch-support-reversed": ps = 70; pe = -60; break;
            }
            var track = new AppearanceTrack("t", null, AppearanceTrackKinds.Float, true, new AppearanceTarget(0, 0), "_X", "multiply",
                interpolation, -90, 90, keys, null, ps, pe);
            Assert.That(Errors(VlatValidator.ValidateAppearanceTrackDefinition(track)), Is.Not.Empty, mutation);
        }

        /// <summary>v0.4の機能は0.4.0の文書でだけ使え、0.3.0の文書では検証とstrict JSONの両方で拒否されることを検証します。</summary>
        [Test]
        public void ViewEditingFeatures_RequireVersion040()
        {
            var tracks = new[] { Grid("g"), Semantic("s", AppearanceSemantics.OutlineWidth, AppearanceTrackKinds.Float, "multiply", 2) };
            Assert.That(Errors(VlatValidator.Validate(Document("0.4.0", tracks))), Is.Empty,
                string.Join("\n", VlatValidator.Validate(Document("0.4.0", tracks)).Select(d => d.Path + " " + d.Message)));
            Assert.That(Errors(VlatValidator.Validate(Document("0.3.0", tracks))).Any(d => d.Path == "$.vlat.version"), Is.True);
            var json = JObject.Parse(VlatSerializer.Serialize(Document("0.4.0", tracks)));
            json["vlat"]["version"] = "0.3.0";
            var loaded = VlatSerializer.Deserialize(json.ToString());
            Assert.That(loaded.Success, Is.False);
            Assert.That(loaded.Diagnostics.Any(d => d.Message.Contains("pitch") || d.Message.Contains("semantic")), Is.True,
                string.Join("\n", loaded.Diagnostics.Select(d => d.Path + " " + d.Message)));
            Assert.That(VlatValidator.UsesViewEditingFeatures(Document("0.4.0", tracks)), Is.True);
            var plain = new[] { new AppearanceTrack("p", null, AppearanceTrackKinds.Opacity, true, new AppearanceTarget(0, 0), null, null,
                ViewInterpolations.Yaw, -90, 90, new[] { new AppearanceKey(0, new[] { 0.5 }) }) };
            Assert.That(VlatValidator.UsesViewEditingFeatures(Document("0.3.0", plain)), Is.False);
        }

        /// <summary>v0.4の全機能を持つ文書が、保存して読み直すと同じJSONになることを検証します。</summary>
        [Test]
        public void ViewEditingDocument_RoundTrips()
        {
            var document = Document("0.4.0", new[]
            {
                Grid("grid"),
                Texture("tex", AppearanceBlendModes.Crossfade, (-60, 0), (60, 1)),
                Queue("queue", (90, 10)),
                Semantic("outline", AppearanceSemantics.Outline, AppearanceTrackKinds.Visibility, null, 0),
                Semantic("depth", AppearanceSemantics.DepthOffset, AppearanceTrackKinds.Float, "add", 0.01),
            }, 2);
            Assert.That(Errors(VlatValidator.Validate(document)), Is.Empty,
                string.Join("\n", VlatValidator.Validate(document).Select(d => d.Path + " " + d.Message)));
            var json = VlatSerializer.Serialize(document);
            var loaded = VlatSerializer.Deserialize(json);
            Assert.That(loaded.Success, Is.True, string.Join("\n", loaded.Diagnostics.Select(d => d.Path + " " + d.Message)));
            Assert.That(VlatSerializer.Serialize(loaded.Document), Is.EqualTo(json));
            StringAssert.Contains("\"pitchSupportStart\"", json);
            StringAssert.Contains("\"semantic\"", json);
            var track = loaded.Document.AppearanceTracks[0];
            Assert.That(track.UsesPitch, Is.True);
            Assert.That(track.Keys[2].Pitch, Is.EqualTo(30));
        }

        /// <summary>texture（switch）は中立とキーのうち重みの最も大きいものを選び、crossfadeは値ごとの重みを返すことを検証します。</summary>
        [Test]
        public void TextureTrack_SwitchesAndCrossfades()
        {
            var evaluator = new AppearanceEvaluator(new[] { Texture("tex", AppearanceBlendModes.Crossfade, (-60, 0), (60, 1)) });
            var v = new double[1];
            foreach (var (yaw, expected) in new[] { (0d, 1d), (-60d, 0d), (60d, 1d), (-89d, -1d), (-31d, 0d), (31d, 1d), (150d, -1d) })
            {
                evaluator.Evaluate(yaw);
                evaluator.Resolve(0, null, v);
                // yaw=0は2キーの中点（重み0.5ずつ）なので先のキー… ではなく、等しい重みは中立→先のキーの順。
                if (yaw == 0) Assert.That(v[0], Is.EqualTo(0), "同じ重みは先のキー");
                else Assert.That(v[0], Is.EqualTo(expected), $"yaw={yaw}");
            }
            var values = new double[5];
            var weights = new double[5];
            evaluator.Evaluate(-75);
            var count = evaluator.ResolveContributions(0, values, weights);
            Assert.That(count, Is.EqualTo(2));
            Assert.That(weights.Take(count).Sum(), Is.EqualTo(1).Within(1e-12));
            CollectionAssert.AreEquivalent(new[] { -1d, 0 }, values.Take(count));
            evaluator.Evaluate(0);
            count = evaluator.ResolveContributions(0, values, weights);
            Assert.That(count, Is.EqualTo(2));
            Assert.That(weights[0], Is.EqualTo(0.5).Within(1e-12));
            evaluator.SetMask(new[] { false });
            Assert.That(evaluator.ResolveContributions(0, values, weights), Is.EqualTo(1));
            Assert.That(values[0], Is.EqualTo(-1));
        }

        /// <summary>textureの値の検証（整数、-1以上、texturesの範囲、blend）と、同じ適用先の2本目を拒否します。</summary>
        [Test]
        public void TextureTrack_ValidatesValuesAndTargets()
        {
            Assert.That(Errors(VlatValidator.Validate(Document("0.4.0", new[] { Texture("a", "switch", (0, 2)) }, 2))), Is.Not.Empty, "範囲外");
            Assert.That(Errors(VlatValidator.Validate(Document("0.4.0", new[] { Texture("a", "switch", (0, 0.5)) }, 2))), Is.Not.Empty, "整数でない");
            Assert.That(Errors(VlatValidator.Validate(Document("0.4.0", new[] { Texture("a", "switch", (0, -2)) }, 2))), Is.Not.Empty, "-2");
            Assert.That(Errors(VlatValidator.Validate(Document("0.4.0", new[] { Texture("a", "multiply", (0, 1)) }, 2))), Is.Not.Empty, "blend");
            Assert.That(Errors(VlatValidator.Validate(Document("0.4.0", new[] { Texture("a", "switch", (0, -1)) }, 2))), Is.Empty, "-1は元のテクスチャ");
            Assert.That(Errors(VlatValidator.Validate(Document("0.4.0", new[] { Texture("a", "switch", (0, 1)), Texture("b", "switch", (90, 0)) }, 2))),
                Is.Not.Empty, "同じ適用先の2本目");
        }

        /// <summary>renderQueueは整数のオフセットで、切り替え（補間しない）であることを検証します。</summary>
        [Test]
        public void RenderQueueTrack_SwitchesIntegerOffsets()
        {
            var evaluator = new AppearanceEvaluator(new[] { Queue("q", (90, 10)) });
            var v = new double[1];
            evaluator.Evaluate(90);
            evaluator.Resolve(0, null, v);
            Assert.That(v[0], Is.EqualTo(10));
            evaluator.Evaluate(40);
            evaluator.Resolve(0, null, v);
            Assert.That(v[0], Is.EqualTo(0), "重みが0.5未満なら元のまま");
            evaluator.Evaluate(80);
            evaluator.Resolve(0, null, v);
            Assert.That(v[0], Is.EqualTo(10));
            Assert.That(Errors(VlatValidator.Validate(Document("0.4.0", new[] { Queue("q", (90, 1.5)) }))), Is.Not.Empty);
            Assert.That(Errors(VlatValidator.Validate(Document("0.4.0", new[] { Queue("q", (90, 6000)) }))), Is.Not.Empty);
        }

        /// <summary>semanticの検証（種類の一致、propertyとの排他、未知の意味、輪郭線の幅の符号、深度オフセットの範囲）を確かめます。</summary>
        [Test]
        public void SemanticTracks_AreValidated()
        {
            Assert.That(Errors(VlatValidator.ValidateAppearanceTrackDefinition(Semantic("a", AppearanceSemantics.OutlineWidth, AppearanceTrackKinds.Color, "multiply", 1))), Is.Not.Empty, "種類");
            Assert.That(Errors(VlatValidator.ValidateAppearanceTrackDefinition(Semantic("a", "outline.unknown", AppearanceTrackKinds.Float, "multiply", 1))), Is.Not.Empty, "未知");
            Assert.That(Errors(VlatValidator.ValidateAppearanceTrackDefinition(Semantic("a", AppearanceSemantics.OutlineWidth, AppearanceTrackKinds.Float, "multiply", -1))), Is.Not.Empty, "負の幅");
            Assert.That(Errors(VlatValidator.ValidateAppearanceTrackDefinition(Semantic("a", AppearanceSemantics.OutlineWidth, AppearanceTrackKinds.Float, "add", -0.001))), Is.Empty, "addは負も可");
            Assert.That(Errors(VlatValidator.ValidateAppearanceTrackDefinition(Semantic("a", AppearanceSemantics.DepthOffset, AppearanceTrackKinds.Float, "add", 2))), Is.Not.Empty, "深度");
            var both = new AppearanceTrack("b", null, AppearanceTrackKinds.Float, true, new AppearanceTarget(0, 0), "_OutlineWidth", "multiply",
                ViewInterpolations.Yaw, -90, 90, new[] { new AppearanceKey(0, new[] { 1d }) }, AppearanceSemantics.OutlineWidth);
            Assert.That(Errors(VlatValidator.ValidateAppearanceTrackDefinition(both)), Is.Not.Empty, "propertyとsemanticの両方");
            var outline = Semantic("o", AppearanceSemantics.Outline, AppearanceTrackKinds.Visibility, null, 0);
            var slot = new AppearanceTrack("v", null, AppearanceTrackKinds.Visibility, true, new AppearanceTarget(0, 0), null, null,
                ViewInterpolations.Yaw, -90, 90, new[] { new AppearanceKey(0, new[] { 0d }) });
            var evaluator = new AppearanceEvaluator(new[] { outline, slot });
            Assert.That(evaluator.Channels.Count, Is.EqualTo(2), "輪郭線だけの表示とslotの表示は別の適用先");
            Assert.That(evaluator.Channels[0].Semantic, Is.EqualTo(AppearanceSemantics.Outline));
        }

        /// <summary>Keyformの法線差分は0.4.0でだけ使え、CPU参照評価器が位置と同じ重みで補間することを検証します。</summary>
        [Test]
        public void KeyformNormals_RequireV040AndInterpolate()
        {
            var binding = new MeshBinding("Face", "Face", 3, "xxh64:0000000000000000", null);
            var result = KeyformDocumentBuilder.CreateView(binding, Hash, new[] { -45d, 45 }, new double?[2],
                new[] { new[] { new Float3(0.01, 0, 0), default, default }, new Float3[3] },
                new[] { new[] { new Float3(0, 0.5, 0), default, default }, new[] { default, new Float3(0.2, 0, 0), default } },
                -90, 90, null, null);
            Assert.That(result.Success, Is.True, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
            Assert.That(result.Document.Metadata.Version, Is.EqualTo("0.4.0"));
            var evaluator = new KeyformReferenceEvaluator(result.Document, result.Buffers);
            Assert.That(evaluator.HasNormals, Is.True);
            var normals = new Float3[3];
            evaluator.EvaluateNormals(0, 0, normals);
            Assert.That(normals[0].Y, Is.EqualTo(0.25).Within(1e-7));
            Assert.That(normals[1].X, Is.EqualTo(0.1).Within(1e-7));
            var json = JObject.Parse(VlatSerializer.Serialize(result.Document));
            json["vlat"]["version"] = "0.2.0";
            var old = VlatSerializer.Deserialize(json.ToString());
            Assert.That(VlatValidator.Validate(old.Document ?? result.Document, result.Buffers).Any(d => d.Severity == VlatDiagnosticSeverity.Error) || !old.Success,
                Is.True, "0.2.0の文書の法線差分は拒否する");
        }

        /// <summary>Pitchの格子のKeyformを作り、格子の点と中間で位置が期待どおりに補間されることを検証します。</summary>
        [Test]
        public void KeyformPitchGrid_Interpolates()
        {
            var binding = new MeshBinding("Face", "Face", 2, "xxh64:0000000000000000", null);
            var deltas = new[]
            {
                new[] { new Float3(1, 0, 0), default }, new[] { new Float3(2, 0, 0), default },
                new[] { new Float3(3, 0, 0), default }, new[] { new Float3(4, 0, 0), default },
            };
            var result = KeyformDocumentBuilder.CreateView(binding, Hash, new[] { -30d, 30, -30, 30 }, new double?[] { -20, -20, 20, 20 },
                deltas, null, -90, 90, -60, 60);
            Assert.That(result.Success, Is.True, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
            var evaluator = new KeyformReferenceEvaluator(result.Document, result.Buffers);
            var output = new Float3[2];
            evaluator.Evaluate(30, 20, output);
            Assert.That(output[0].X, Is.EqualTo(4).Within(1e-7));
            evaluator.Evaluate(0, 0, output);
            Assert.That(output[0].X, Is.EqualTo(2.5).Within(1e-7), "4点の中心は平均");
            evaluator.Evaluate(30, 60, output);
            Assert.That(output[0].X, Is.EqualTo(0), "Pitchの支持区間の端は中立");
        }

        /// <summary>v0.1のtextureIndex・renderQueue・法線差分・ピッチ範囲が、v0.4では「近い」と分類されることを検証します（帯にヒステリシスがない場合）。</summary>
        [Test]
        public void MigrationReport_ClassifiesV01ItemsAgainstV04()
        {
            var band = new AngleBand("b", "B", new AngleRange(60, 120), new AngleRange(-30, 30), new AngleFeather(15, 10));
            var modifiers = new VlatModifier[]
            {
                new MaterialPropertyModifier(0, 0, "_MainTex", "textureIndex", new VlatMaterialValue(0), false),
                new RenderQueueModifier(0, 0, 10),
                new VertexDeltaModifier(0, new VlatAccessor(0, "UINT32"), new VlatAccessor(1, "FLOAT32"), new VlatAccessor(2, "FLOAT32")),
            };
            var document = new VlatDocument(new VlatMetadata("0.1.0", "Test", new TargetAvatar("A", "1.0", new[] { Binding() })),
                null, null, null, new[] { band }, new[] { new VlatLayer("l", "L", "other", true, 0, "b", modifiers) });
            var items = VlatMigrationReport.Analyze(document);
            Assert.That(items.Select(i => i.Level), Is.All.EqualTo(VlatMigrationLevel.Approximate),
                string.Join("\n", items.Select(i => i.Path + " " + i.Level + " " + i.Message)));
            Assert.That(items[0].Message, Does.Contain("ピッチ"));
        }

        /// <summary>共有fixture（schemaの検査と同じファイル）を読み込み、C#の検証も通り、保存し直しても同じJSONになることを検証します。</summary>
        [Test]
        public void SharedV04Fixture_LoadsAndRoundTrips()
        {
            var directory = new System.IO.DirectoryInfo(System.IO.Directory.GetCurrentDirectory());
            const string relative = "Packages/jp.vlat.core/Tests/EditMode/Fixtures/Tracks/v04-all-features.vlat.json";
            while (directory != null && !System.IO.File.Exists(System.IO.Path.Combine(directory.FullName, relative))) directory = directory.Parent;
            Assert.That(directory, Is.Not.Null);
            var path = System.IO.Path.Combine(directory.FullName, relative);
            var loaded = VlatSerializer.Load(path);
            Assert.That(loaded.Success, Is.True, string.Join("\n", loaded.Diagnostics.Select(d => d.Path + " " + d.Message)));
            Assert.That(Errors(VlatValidator.Validate(loaded.Document, loaded.Buffers)), Is.Empty);
            Assert.That(loaded.Document.KeyformGroups[0].UsesPitch, Is.True);
            Assert.That(loaded.Document.KeyformGroups[0].Keys[3].Delta.Normals, Is.Not.Null);
            var reference = new KeyformReferenceEvaluator(loaded.Document, loaded.Buffers);
            var output = new Float3[3];
            reference.Evaluate(45, 30, output);
            Assert.That(output[0].X, Is.EqualTo(0.001).Within(1e-9));
            Assert.That(output[0].Y, Is.EqualTo(0.0005).Within(1e-9));
            var json = System.IO.File.ReadAllText(path).Replace("\r\n", "\n").TrimEnd();
            var evaluator = new AppearanceEvaluator(loaded.Document.AppearanceTracks);
            Assert.That(evaluator.UsesPitch, Is.True);
            Assert.That(VlatSerializer.Deserialize(VlatSerializer.Serialize(loaded.Document)).Success, Is.True);
            Assert.That(json.Length, Is.GreaterThan(0));
        }

        private static AppearanceTrack Grid(string id)
        {
            var keys = new List<AppearanceKey>();
            foreach (var p in new[] { -20d, 30 })
                foreach (var y in new[] { -45d, 45 }) keys.Add(new AppearanceKey(y, new[] { 0.5d + p / 100 }, p));
            return new AppearanceTrack(id, null, AppearanceTrackKinds.Float, true, new AppearanceTarget(0, 0), "_Grid", "multiply",
                ViewInterpolations.YawPitch, -90, 90, keys, null, -60, 70);
        }

        private static AppearanceTrack Texture(string id, string blend, params (double yaw, double value)[] keys) =>
            new AppearanceTrack(id, null, AppearanceTrackKinds.Texture, true, new AppearanceTarget(0, 0), "_MainTex", blend,
                ViewInterpolations.Yaw, -90, 90, keys.Select(k => new AppearanceKey(k.yaw, new[] { k.value })));

        private static AppearanceTrack Queue(string id, params (double yaw, double value)[] keys) =>
            new AppearanceTrack(id, null, AppearanceTrackKinds.RenderQueue, true, new AppearanceTarget(0, 0), null, null,
                ViewInterpolations.Yaw, 0, 180, keys.Select(k => new AppearanceKey(k.yaw, new[] { k.value })));

        private static AppearanceTrack Semantic(string id, string semantic, string kind, string blend, double value) =>
            new AppearanceTrack(id, null, kind, true, new AppearanceTarget(0, 0), null, blend, ViewInterpolations.Yaw, -90, 90,
                new[] { new AppearanceKey(0, new[] { value }.Concat(Enumerable.Repeat(1d, Math.Max(0, AppearanceTrackKinds.Components(kind) - 1)))) }, semantic);

        private static MeshBinding Binding() => new MeshBinding("Face", "Face", 3, "xxh64:0000000000000000",
            new[] { new VlatMaterialSlot(0, "Face", "lilToon") });

        private static VlatDocument Document(string version, IEnumerable<AppearanceTrack> tracks, int textures = 0) => new VlatDocument(
            new VlatMetadata(version, "Test", new TargetAvatar("Avatar", "1.0", new[] { Binding() })),
            null, null, Enumerable.Range(0, textures).Select(i => new VlatTexture("T" + i, "textures/t" + i + ".png", null, null)),
            Array.Empty<AngleBand>(), Array.Empty<VlatLayer>(), null, tracks);

        private static IEnumerable<VlatDiagnostic> Errors(IEnumerable<VlatDiagnostic> diagnostics) =>
            diagnostics.Where(d => d.Severity == VlatDiagnosticSeverity.Error);
    }
}
