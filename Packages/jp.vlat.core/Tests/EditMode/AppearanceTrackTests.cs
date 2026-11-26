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
    /// <summary>v0.3の外観トラック（形式・検証・CPU参照評価・合成規則）を検証します。</summary>
    public sealed class AppearanceTrackTests
    {
        private const string Hash = "sha256:0000000000000000000000000000000000000000000000000000000000000000";

        /// <summary>overrideは支持区間外と残余重みで元の値、キーで指定値になることを検証します。</summary>
        [TestCase(0, 1)]
        [TestCase(-45, 0.5)]
        [TestCase(45, 0.5)]
        [TestCase(-90, 0)]
        [TestCase(120, 0)]
        [TestCase(360, 1)]
        public void Override_BlendsFromBaseToKey(double yaw, double keyWeight)
        {
            var evaluator = new AppearanceEvaluator(new[] { Track("c", AppearanceTrackKinds.Color, "_Color", "override", -90, 90, (0, new[] { 1d, 0, 0, 1 })) });
            var baseValue = new[] { 0d, 0, 1, 0.5 };
            var result = new double[4];
            evaluator.Evaluate(yaw);
            Assert.That(evaluator.Resolve(0, baseValue, result), Is.True);
            var expected = new[] { keyWeight, 0, 1 - keyWeight, 0.5 * (1 - keyWeight) + keyWeight };
            for (var c = 0; c < 4; c++) Assert.That(result[c], Is.EqualTo(expected[c]).Within(1e-12), $"c={c}");
        }

        /// <summary>同じ適用先ではoverride→multiplyの積→addの和の順に合成されることを検証します。</summary>
        [Test]
        public void Composition_OverrideThenMultiplyThenAdd()
        {
            var tracks = new[]
            {
                Track("add", AppearanceTrackKinds.Float, "_Shadow", "add", -90, 90, (0, new[] { 1d })),
                Track("mul", AppearanceTrackKinds.Float, "_Shadow", "multiply", -90, 90, (0, new[] { 3d })),
                Track("ovr", AppearanceTrackKinds.Float, "_Shadow", "override", -90, 90, (0, new[] { 2d })),
                Track("mul2", AppearanceTrackKinds.Float, "_Shadow", "multiply", -90, 90, (0, new[] { 0.5d })),
            };
            var evaluator = new AppearanceEvaluator(tracks);
            Assert.That(evaluator.Channels.Count, Is.EqualTo(1));
            var result = new double[1];
            evaluator.Evaluate(0);
            evaluator.Resolve(0, new[] { 10d }, result);
            Assert.That(result[0], Is.EqualTo(2 * 3 * 0.5 + 1));
            evaluator.Evaluate(-45);
            evaluator.Resolve(0, new[] { 10d }, result);
            Assert.That(result[0], Is.EqualTo((0.5 * 10 + 0.5 * 2) * (0.5 + 1.5) * (0.5 + 0.25) + 0.5).Within(1e-12));
            evaluator.Evaluate(180);
            Assert.That(evaluator.Resolve(0, new[] { 10d }, result), Is.True);
            Assert.That(result[0], Is.EqualTo(10), "支持区間外は全トラックが中立");
        }

        /// <summary>同じ適用先のvisibilityは全トラックのANDで、slotとRenderer全体は別の適用先になることを検証します。</summary>
        [Test]
        public void Visibility_IsAndPerTarget()
        {
            var evaluator = new AppearanceEvaluator(new[]
            {
                Visibility("profile", 0, 60, 120, (90, 0d)),
                Visibility("front", 0, -60, 60, (0, 0d)),
                Visibility("whole", -1, -180, 0, (-90, 0d)),
            });
            Assert.That(evaluator.Channels.Count, Is.EqualTo(2));
            var v = new double[1];
            foreach (var (yaw, slot, whole) in new[] { (90d, 0d, 1d), (0d, 0d, 1d), (-170d, 1d, 1d), (-120d, 1d, 0d), (-90d, 1d, 0d), (150d, 1d, 1d) })
            {
                evaluator.Evaluate(yaw);
                evaluator.Resolve(0, null, v);
                Assert.That(v[0], Is.EqualTo(slot), $"slot yaw={yaw}");
                evaluator.Resolve(1, null, v);
                Assert.That(v[0], Is.EqualTo(whole), $"whole yaw={yaw}");
            }
        }

        /// <summary>visibilityの閾値境界（残余+値=0.5で表示）とopacityの積を個別に検証します。</summary>
        [TestCase(75, 1)]
        [TestCase(76, 0)]
        [TestCase(60, 1)]
        [TestCase(105, 1)]
        [TestCase(104, 0)]
        public void VisibilityThreshold(double yaw, double expected)
        {
            var evaluator = new AppearanceEvaluator(new[] { Visibility("bangs", 0, 60, 120, (90, 0d)) });
            var v = new double[1];
            evaluator.Evaluate(yaw);
            evaluator.Resolve(0, null, v);
            Assert.That(v[0], Is.EqualTo(expected));
        }

        /// <summary>opacityトラック同士は積になり、支持区間外では1に戻ることを検証します。</summary>
        [Test]
        public void Opacity_IsProductAndNeutralOutside()
        {
            var evaluator = new AppearanceEvaluator(new[]
            {
                Track("o1", AppearanceTrackKinds.Opacity, null, null, 0, 120, (60, new[] { 0.5d })),
                Track("o2", AppearanceTrackKinds.Opacity, null, null, 0, 120, (60, new[] { 0.4d })),
            });
            var v = new double[1];
            evaluator.Evaluate(60);
            evaluator.Resolve(0, null, v);
            Assert.That(v[0], Is.EqualTo(0.2).Within(1e-15));
            evaluator.Evaluate(-30);
            evaluator.Resolve(0, null, v);
            Assert.That(v[0], Is.EqualTo(1));
        }

        /// <summary>enabled=falseのトラックとプレビュー用マスクで外したトラックは寄与しないことを検証します。</summary>
        [Test]
        public void DisabledAndMaskedTracks_ContributeNothing()
        {
            var tracks = new[]
            {
                Track("off", AppearanceTrackKinds.Float, "_Width", "multiply", -90, 90, false, (0, new[] { 3d })),
                Track("on", AppearanceTrackKinds.Float, "_Width", "add", -90, 90, (0, new[] { 1d })),
            };
            var evaluator = new AppearanceEvaluator(tracks);
            var v = new double[1];
            evaluator.Evaluate(0);
            Assert.That(evaluator.Resolve(0, new[] { 2d }, v), Is.True);
            Assert.That(v[0], Is.EqualTo(3), "無効なmultiplyは無視");
            evaluator.SetMask(new[] { true, false });
            Assert.That(evaluator.IsActive(0) || evaluator.IsActive(1), Is.False, "マスクはenabledとAND");
            Assert.That(evaluator.Resolve(0, new[] { 2d }, v), Is.False);
            Assert.That(v[0], Is.EqualTo(2));
            evaluator.SetMask(null);
            Assert.That(evaluator.IsActive(1), Is.True);
            Assert.That(tracks[1].Enabled, Is.True, "マスクは保存データを変えない");
        }

        /// <summary>トラックの値と残余重みがKeyformと同じyaw-smoothstepで計算されることを検証します（±180跨ぎを含む）。</summary>
        [Test]
        public void Interpolation_MatchesKeyformEvaluator()
        {
            var group = new KeyformGroup("g", 0, Hash, "bind-mesh-local", "yaw-smoothstep", 120, 240,
                new[] { 150d, 180, 210 }.Select(y => new YawKeyform(y, null)));
            var keyform = new YawKeyformEvaluator(group);
            var evaluator = new AppearanceEvaluator(new[]
            {
                Track("f", AppearanceTrackKinds.Float, "_X", "add", 120, 240, (150, new[] { 1d }), (180, new[] { 10d }), (210, new[] { 100d })),
            });
            var w = new double[3];
            var v = new double[1];
            for (var yaw = -400d; yaw <= 400; yaw += 0.25)
            {
                var residual = keyform.Evaluate(yaw, w);
                evaluator.Evaluate(yaw);
                Assert.That(evaluator.GetResidual(0), Is.EqualTo(residual));
                evaluator.GetTrackValue(0, new[] { 0d }, v);
                Assert.That(v[0], Is.EqualTo(w[0] + 10 * w[1] + 100 * w[2]).Within(1e-12));
            }
        }

        /// <summary>同じ適用先に2本のoverrideは評価器でも検証でも拒否されることを検証します。</summary>
        [Test]
        public void TwoOverrides_AreRejected()
        {
            var tracks = new[]
            {
                Track("a", AppearanceTrackKinds.Color, "_Color", "override", -90, 90, (0, new[] { 1d, 1, 1, 1 })),
                Track("b", AppearanceTrackKinds.Color, "_Color", "override", -90, 90, (10, new[] { 1d, 1, 1, 1 })),
            };
            Assert.Throws<ArgumentException>(() => new AppearanceEvaluator(tracks));
            var result = VlatValidator.Validate(Document(tracks));
            Assert.That(result.Any(d => d.Severity == VlatDiagnosticSeverity.Error && d.Path.EndsWith(".blend")), Is.True);
        }

        /// <summary>外観トラックの保存往復で同じJSONに戻り、geometryだけの文書はv0.2のままであることを検証します。</summary>
        [Test]
        public void SaveLoad_RoundTripsAndKeepsGeometryOnlyAt02()
        {
            var document = Document(AllKinds());
            Assert.That(Errors(VlatValidator.Validate(document)), Is.Empty);
            var json = VlatSerializer.Serialize(document);
            var loaded = VlatSerializer.Deserialize(json);
            Assert.That(loaded.Success, Is.True, string.Join("\n", loaded.Diagnostics.Select(d => d.Path + " " + d.Message)));
            Assert.That(VlatSerializer.Serialize(loaded.Document), Is.EqualTo(json));
            Assert.That(loaded.Document.AppearanceTracks.Count, Is.EqualTo(5));
            Assert.That(loaded.Document.AppearanceTracks[4].Enabled, Is.False, "無効なトラックもデータを保持");
            var root = JObject.Parse(json);
            Assert.That(root["appearanceTracks"][0]["property"], Is.Null, "visibilityはpropertyを出力しない");
            var geometry = KeyformDocumentBuilder.Create(Binding(), Hash, new[] { 0d }, new[] { new[] { new Float3(1, 0, 0), default, default } }, -90, 90);
            Assert.That(geometry.Document.Metadata.Version, Is.EqualTo("0.2.0"));
            Assert.That(VlatSerializer.Serialize(geometry.Document), Does.Not.Contain("appearanceTracks"));
        }

        /// <summary>0.3.0でKeyformと外観トラックを併用でき、Keyformの評価結果が変わらないことを検証します。</summary>
        [Test]
        public void KeyformAndTracks_CoexistIn03()
        {
            var geometry = KeyformDocumentBuilder.Create(Binding(), Hash, new[] { 0d }, new[] { new[] { new Float3(1, 0, 0), default, default } }, -90, 90);
            var root = JObject.Parse(VlatSerializer.Serialize(geometry.Document));
            root["vlat"]["version"] = "0.3.0";
            root["appearanceTracks"] = JArray.FromObject(AllKinds().Select(t => JObject.Parse(Newtonsoft.Json.JsonConvert.SerializeObject(t))));
            var loaded = VlatSerializer.Deserialize(root.ToString());
            Assert.That(loaded.Success, Is.True, string.Join("\n", loaded.Diagnostics.Select(d => d.Path + " " + d.Message)));
            var output = new Float3[3];
            new KeyformReferenceEvaluator(loaded.Document, geometry.Buffers).Evaluate(-45, output);
            var reference = new Float3[3];
            new KeyformReferenceEvaluator(geometry.Document, geometry.Buffers).Evaluate(-45, reference);
            CollectionAssert.AreEqual(reference, output);
        }

        /// <summary>版・形・値域・参照先の誤りを黙って補正せず拒否することを検証します。</summary>
        [Test]
        public void InvalidTrackJson_IsRejected()
        {
            var source = VlatSerializer.Serialize(Document(AllKinds()));
            Assert.That(VlatSerializer.Deserialize(source).Success, Is.True);
            foreach (var mutation in new Action<JObject>[]
            {
                r => r["vlat"]["version"] = "0.2.0",
                r => r["vlat"]["version"] = "0.1.0",
                r => r["appearanceTracks"] = new JArray(),
                r => r["appearanceTracks"] = JValue.CreateNull(),
                r => r["appearanceTracks"][0]["unknown"] = 1,
                r => r["appearanceTracks"][0]["Kind"] = "visibility",
                r => r["appearanceTracks"][0]["kind"] = "texture",
                r => r["appearanceTracks"][0]["enabled"] = "true",
                r => ((JObject)r["appearanceTracks"][0]).Remove("enabled"),
                r => r["appearanceTracks"][0]["property"] = "_Color",
                r => r["appearanceTracks"][0]["blend"] = "multiply",
                r => r["appearanceTracks"][0]["keys"][0]["value"] = new JArray(0.5),
                r => r["appearanceTracks"][0]["keys"][0]["value"] = new JArray(0, 0),
                r => r["appearanceTracks"][0]["keys"][0]["yaw"] = 500,
                r => r["appearanceTracks"][0]["keys"] = new JArray(),
                r => r["appearanceTracks"][0]["target"]["meshBinding"] = 3,
                r => ((JObject)r["appearanceTracks"][0]["target"]).Remove("materialSlot"),
                r => r["appearanceTracks"][0]["target"]["extra"] = 0,
                r => r["appearanceTracks"][0]["interpolation"] = "linear",
                r => r["appearanceTracks"][0]["supportEnd"] = 400,
                r => r["appearanceTracks"][1]["keys"][0]["value"] = new JArray(1.5),
                r => r["appearanceTracks"][2]["target"]["materialSlot"] = -1,
                r => r["appearanceTracks"][2]["target"]["materialSlot"] = 7,
                r => ((JObject)r["appearanceTracks"][2]).Remove("blend"),
                r => r["appearanceTracks"][2]["blend"] = "screen",
                r => r["appearanceTracks"][2]["property"] = "_Main Color",
                r => r["appearanceTracks"][2]["keys"][0]["value"] = new JArray(1, 1, 1),
                r => r["appearanceTracks"][3]["keys"][0]["value"][0] = 1e7,
                r => r["appearanceTracks"][3]["property"] = "_ShadowColor",
                r => r["appearanceTracks"][4]["id"] = "vis",
                r => r["appearanceTracks"][4]["keys"][0]["extra"] = 1,
            })
            {
                var root = JObject.Parse(source);
                mutation(root);
                Assert.That(VlatSerializer.Deserialize(root.ToString()).Success, Is.False, root.ToString());
            }
        }

        /// <summary>評価と解決のホットパスで管理ヒープ割り当てがないことを検証します。</summary>
        [Test]
        public void Evaluation_AllocatesZeroBytesAfterWarmup()
        {
            var evaluator = new AppearanceEvaluator(AllKinds());
            var baseValue = new[] { 0.2d, 0.3, 0.4, 1 };
            var buffers = evaluator.Channels.Select(c => new double[c.Components]).ToArray();
            for (var i = 0; i < 1000; i++)
            {
                evaluator.Evaluate(i % 360);
                for (var c = 0; c < buffers.Length; c++) evaluator.Resolve(c, baseValue, buffers[c]);
            }
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 20000; i++)
            {
                evaluator.Evaluate(i % 360 - 180);
                for (var c = 0; c < buffers.Length; c++) evaluator.Resolve(c, baseValue, buffers[c]);
            }
            Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
        }

        /// <summary>JSON Schemaと共有するv0.3 fixture（Keyform＋外観トラック）をCoreで読めることを検証します。</summary>
        [Test]
        public void SharedSchemaFixture_IsAcceptedByCore()
        {
            var directory = new System.IO.DirectoryInfo(System.IO.Directory.GetCurrentDirectory());
            const string relative = "Packages/jp.vlat.core/Tests/EditMode/Fixtures/Tracks/three-keys-with-tracks.vlat.json";
            while (directory != null && !System.IO.File.Exists(System.IO.Path.Combine(directory.FullName, relative))) directory = directory.Parent;
            Assert.That(directory, Is.Not.Null, "リポジトリ内またはUnity開発プロジェクトから実行してください。");
            var loaded = VlatSerializer.Load(System.IO.Path.Combine(directory.FullName, relative));
            Assert.That(loaded.Success, Is.True, string.Join("\n", loaded.Diagnostics.Select(d => d.Path + " " + d.Message)));
            Assert.That(loaded.Document.Metadata.Version, Is.EqualTo("0.3.0"));
            Assert.That(loaded.Document.KeyformGroups.Count, Is.EqualTo(1));
            Assert.That(loaded.Document.AppearanceTracks.Select(t => t.Kind),
                Is.EqualTo(new[] { "visibility", "color", "opacity", "float", "visibility" }));
            var evaluator = new AppearanceEvaluator(loaded.Document.AppearanceTracks);
            var v = new double[1];
            evaluator.Evaluate(90);
            evaluator.Resolve(0, null, v);
            Assert.That(v[0], Is.Zero, "横顔で前髪が消える");
            evaluator.Evaluate(0);
            evaluator.Resolve(0, null, v);
            Assert.That(v[0], Is.EqualTo(1));
        }

        private static AppearanceTrack[] AllKinds() => new[]
        {
            Visibility("vis", 0, 30, 150, (90, 0d)),
            Track("opa", AppearanceTrackKinds.Opacity, null, null, -150, -30, (-90, new[] { 0.25d })),
            Track("col", AppearanceTrackKinds.Color, "_ShadowColor", "multiply", -90, 90, (-45, new[] { 0.8d, 0.7, 0.9, 1 }), (45, new[] { 0.6d, 0.6, 0.6, 1 })),
            Track("vec", AppearanceTrackKinds.Vector, "_OutlineVector", "add", -180, 0, (-90, new[] { 0d, 0.01, 0, 0 })),
            Track("off", AppearanceTrackKinds.Float, "_OutlineWidth", "override", 0, 180, false, (90, new[] { 0.002d })),
        };

        private static AppearanceTrack Visibility(string id, int slot, double start, double end, params (double yaw, double value)[] keys) =>
            new AppearanceTrack(id, null, AppearanceTrackKinds.Visibility, true, new AppearanceTarget(0, slot), null, null,
                "yaw-smoothstep", start, end, keys.Select(k => new AppearanceKey(k.yaw, new[] { k.value })));

        private static AppearanceTrack Track(string id, string kind, string property, string blend, double start, double end,
            params (double yaw, double[] value)[] keys) => Track(id, kind, property, blend, start, end, true, keys);

        private static AppearanceTrack Track(string id, string kind, string property, string blend, double start, double end,
            bool enabled, params (double yaw, double[] value)[] keys) =>
            new AppearanceTrack(id, "Track " + id, kind, enabled, new AppearanceTarget(0, 0), property, blend,
                "yaw-smoothstep", start, end, keys.Select(k => new AppearanceKey(k.yaw, k.value)));

        private static MeshBinding Binding() => new MeshBinding("Face", "Face", 3, "xxh64:0000000000000000",
            new[] { new VlatMaterialSlot(0, "Face", "lilToon") });

        private static VlatDocument Document(IEnumerable<AppearanceTrack> tracks) => new VlatDocument(
            new VlatMetadata("0.3.0", "Test", new TargetAvatar("Avatar", "1.0", new[] { Binding() })),
            null, null, null, Array.Empty<AngleBand>(), Array.Empty<VlatLayer>(), null, tracks);

        private static IEnumerable<VlatDiagnostic> Errors(IEnumerable<VlatDiagnostic> diagnostics) =>
            diagnostics.Where(d => d.Severity == VlatDiagnosticSeverity.Error);
    }
}
