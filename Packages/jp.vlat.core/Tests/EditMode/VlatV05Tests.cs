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
    /// 形式 0.5（拡張の入れ物、視点の枠、直線の補間、切り替えの規則、vrmVersion の省略）の試験です。0.4 までの文書は今までどおりであることも確かめます。
    /// </summary>
    public sealed class VlatV05Tests
    {
        private static MeshBinding Binding() => new MeshBinding("Face", "Face", 3, "xxh64:0000000000000000",
            new[] { new VlatMaterialSlot(0, "Face", "lilToon") });

        private static VlatDocument Document(string version, IEnumerable<AppearanceTrack> tracks, string vrmVersion = "1.0", ViewFrame frame = null,
            IEnumerable<string> required = null, JObject extensions = null) => new VlatDocument(
            new VlatMetadata(version, "Test", new TargetAvatar("Avatar", vrmVersion, new[] { Binding() }, frame)),
            null, null, null, Array.Empty<AngleBand>(), Array.Empty<VlatLayer>(), null, tracks).WithExtensions(required, extensions);

        private static AppearanceTrack Opacity(string interpolation = ViewInterpolations.YawLinear) =>
            new AppearanceTrack("o", null, AppearanceTrackKinds.Opacity, true, new AppearanceTarget(0, 0), null, null,
                interpolation, -90, 90, new[] { new AppearanceKey(-30, new[] { 0.2 }), new AppearanceKey(30, new[] { 0.8 }) });

        private static ViewFrame Frame() => new ViewFrame(new[] { 0, Math.Sin(Math.PI / 4), 0, Math.Cos(Math.PI / 4) }, new[] { 0, 0.08, 0.02 });

        private static IEnumerable<VlatDiagnostic> Errors(IEnumerable<VlatDiagnostic> diagnostics) =>
            diagnostics.Where(d => d.Severity == VlatDiagnosticSeverity.Error);

        private static string Describe(IEnumerable<VlatDiagnostic> diagnostics) => string.Join("\n", diagnostics.Select(d => d.Path + " " + d.Message));

        /// <summary>0.5 の全部の追加を持つ文書が、検証を通り、保存して読み直すと同じ JSON になり、拡張の中身を変えずに残すことを検証します。</summary>
        [Test]
        public void Format05Document_RoundTripsExtensionsViewFrameAndLinear()
        {
            var extensions = JObject.Parse("{\"x.vendor.note\":{\"text\":\"keep me\",\"n\":[1,2,3]}}");
            var document = Document(VlatValidator.ExtensibleVersion, new[] { Opacity() }, null, Frame(), null, extensions);
            Assert.That(Errors(VlatValidator.Validate(document)), Is.Empty, Describe(VlatValidator.Validate(document)));
            Assert.That(VlatValidator.UsesFormat05Features(document), Is.True);
            var json = VlatSerializer.Serialize(document);
            var loaded = VlatSerializer.Deserialize(json);
            Assert.That(loaded.Success, Is.True, Describe(loaded.Diagnostics));
            Assert.That(VlatSerializer.Serialize(loaded.Document), Is.EqualTo(json));
            Assert.That(JToken.DeepEquals(loaded.Document.Extensions, extensions), Is.True, "拡張の中身をそのまま残す");
            Assert.That(loaded.Document.Metadata.TargetAvatar.VrmVersion, Is.Null);
            StringAssert.DoesNotContain("vrmVersion", json);
            Assert.That(loaded.Document.Metadata.TargetAvatar.ViewFrame.Origin[1], Is.EqualTo(0.08));
            Assert.That(loaded.Document.AppearanceTracks[0].UsesLinear, Is.True);
        }

        /// <summary>共有 fixture（schema の検査と同じファイル）を読み込み、C# の検証を通り、保存し直しても読めて、拡張と視点の枠が残ることを検証します。</summary>
        [Test]
        public void SharedV05Fixture_LoadsAndRoundTrips()
        {
            var directory = new System.IO.DirectoryInfo(System.IO.Directory.GetCurrentDirectory());
            const string relative = "Packages/jp.vlat.core/Tests/EditMode/Fixtures/Tracks/v05-all-features.vlat.json";
            while (directory != null && !System.IO.File.Exists(System.IO.Path.Combine(directory.FullName, relative))) directory = directory.Parent;
            Assert.That(directory, Is.Not.Null);
            var loaded = VlatSerializer.Load(System.IO.Path.Combine(directory.FullName, relative));
            Assert.That(loaded.Success, Is.True, Describe(loaded.Diagnostics));
            Assert.That(Errors(VlatValidator.Validate(loaded.Document, loaded.Buffers)), Is.Empty, Describe(VlatValidator.Validate(loaded.Document, loaded.Buffers)));
            Assert.That(loaded.Document.KeyformGroups[0].UsesLinear && loaded.Document.KeyformGroups[0].UsesPitch, Is.True);
            Assert.That(loaded.Document.Metadata.TargetAvatar.ViewFrame, Is.Not.Null);
            Assert.That(loaded.Document.Extensions?.Property("x.vendor.note"), Is.Not.Null);
            var again = VlatSerializer.Deserialize(VlatSerializer.Serialize(loaded.Document));
            Assert.That(again.Success, Is.True, Describe(again.Diagnostics));
            Assert.That(JToken.DeepEquals(again.Document.Extensions, loaded.Document.Extensions), Is.True);
        }

        /// <summary>必須の拡張: この実装が知らない名前、extensions にない名前、重複は読み込めません。</summary>
        [Test]
        public void RequiredExtensions_UnknownOrMissing_AreRejected()
        {
            var extensions = JObject.Parse("{\"x.vendor.must\":{}}");
            var unknown = Document(VlatValidator.ExtensibleVersion, new[] { Opacity() }, required: new[] { "x.vendor.must" }, extensions: extensions);
            Assert.That(Errors(VlatValidator.Validate(unknown)).Any(d => d.Message.Contains("対応していない")), Is.True, Describe(VlatValidator.Validate(unknown)));
            var missing = Document(VlatValidator.ExtensibleVersion, new[] { Opacity() }, required: new[] { "x.other" }, extensions: extensions);
            Assert.That(Errors(VlatValidator.Validate(missing)).Any(d => d.Message.Contains("extensions にも必要")), Is.True);
            var json = JObject.Parse(VlatSerializer.Serialize(Document(VlatValidator.ExtensibleVersion, new[] { Opacity() }, extensions: extensions)));
            json["extensionsRequired"] = new JArray("x.vendor.must");
            Assert.That(VlatSerializer.Deserialize(json.ToString()).Success, Is.False, "必須の拡張を知らない文書は読み込みに失敗する");
            json.Remove("extensionsRequired");
            Assert.That(VlatSerializer.Deserialize(json.ToString()).Success, Is.True, "必須でない拡張は無視して読める");
        }

        /// <summary>0.5 の追加は 0.4.0 の文書では使えません（検証と strict JSON の両方）。0.4 までの文書の読み方は変わりません。</summary>
        [Test]
        public void Format05Features_AreRejectedInVersion040()
        {
            Assert.That(Errors(VlatValidator.Validate(Document("0.4.0", new[] { Opacity(ViewInterpolations.Yaw) }))), Is.Empty);
            foreach (var (name, document) in new[]
                     {
                         ("linear", Document("0.4.0", new[] { Opacity() })),
                         ("viewFrame", Document("0.4.0", new[] { Opacity(ViewInterpolations.Yaw) }, frame: Frame())),
                         ("extensions", Document("0.4.0", new[] { Opacity(ViewInterpolations.Yaw) }, extensions: new JObject())),
                         ("vrmVersion", Document("0.4.0", new[] { Opacity(ViewInterpolations.Yaw) }, vrmVersion: null)),
                     })
                Assert.That(Errors(VlatValidator.Validate(document)), Is.Not.Empty, name);
            var json = JObject.Parse(VlatSerializer.Serialize(Document(VlatValidator.ExtensibleVersion, new[] { Opacity() }, frame: Frame(),
                extensions: new JObject())));
            json["vlat"]["version"] = "0.4.0";
            Assert.That(VlatSerializer.Deserialize(json.ToString()).Success, Is.False);
        }

        /// <summary>視点の枠の検証: 単位長でない回転、1 m より遠い原点、成分の数の誤りを拒否します。</summary>
        [Test]
        public void ViewFrame_InvalidValues_AreRejected()
        {
            foreach (var frame in new[]
                     {
                         new ViewFrame(new[] { 0.0, 0, 0, 2 }, new[] { 0.0, 0, 0 }),
                         new ViewFrame(new[] { 0.0, 0, 0, 1 }, new[] { 0.0, 1.5, 0 }),
                         new ViewFrame(new[] { 0.0, 0, 1 }, new[] { 0.0, 0, 0 }),
                         new ViewFrame(new[] { 0.0, 0, 0, 1 }, new[] { double.NaN, 0, 0 }),
                     })
                Assert.That(Errors(VlatValidator.Validate(Document(VlatValidator.ExtensibleVersion, new[] { Opacity() }, frame: frame))), Is.Not.Empty);
        }

        /// <summary>視点の枠を通した角度: 原点を引いてから回転 q で写す（GPU の Shader の _KdViewRotation と同じ向き）。枠がなければ従来と同じ。</summary>
        [Test]
        public void ViewFrame_ChangesAnglesLikeTheShader()
        {
            var frame = Frame();   // +Y まわりに +90°、原点 (0, 0.08, 0.02)
            Assert.That(AngleEvaluator.TryCalculateAngles(new Float3(0, 0.08, 1.02), frame, out var a), Is.True);
            Assert.That(a.Yaw, Is.EqualTo(90).Within(1e-9), "正面の視点は q で +X に写り、Yaw +90°");
            Assert.That(a.Pitch, Is.EqualTo(0).Within(1e-9), "原点の高さを引く");
            Assert.That(AngleEvaluator.TryCalculateAngles(new Float3(0.3, 0.2, 1), null, out var plain), Is.True);
            Assert.That(AngleEvaluator.TryCalculateAngles(new Float3(0.3, 0.2, 1), out var old), Is.True);
            Assert.That((plain.Yaw, plain.Pitch), Is.EqualTo((old.Yaw, old.Pitch)));
        }

        /// <summary>直線の補間: キーとキーの間は直線、支持区間の両端は smoothstep。重みと中立の残余の和は 1。</summary>
        [Test]
        public void LinearKernel_IsLinearBetweenKeysAndSmoothAtTheEnds()
        {
            var keys = new[] { -30.0, 30.0 };
            var w = new double[2];
            YawKeyInterpolation.Evaluate(15, -90, 90, keys, w, true);
            Assert.That(w[1], Is.EqualTo(0.75).Within(1e-12));
            YawKeyInterpolation.Evaluate(15, -90, 90, keys, w, false);
            Assert.That(w[1], Is.EqualTo(0.84375).Within(1e-12), "smoothstep(0.75)");
            foreach (var linear in new[] { true, false })
            {
                var residual = YawKeyInterpolation.Evaluate(-75, -90, 90, keys, w, linear);
                Assert.That(w[0], Is.EqualTo(0.15625).Within(1e-12), "両端は smoothstep(0.25)");
                Assert.That(w.Sum() + residual, Is.EqualTo(1).Within(1e-12));
            }
            var pitch = new double[2];
            PitchKeyInterpolation.Evaluate(10, -60, 60, new[] { 0.0, 20.0 }, pitch, true);
            Assert.That(pitch[1], Is.EqualTo(0.5).Within(1e-12));
            var grid = ViewKeyGrids.For(Opacity());
            Assert.That(grid.Linear, Is.True);
        }

        /// <summary>
        /// 切り替えの規則（所有者の決定）: 0.5.0 は値ごとに重みを合計して最大の値、0.4.0 は従来（中立とキーのうち重みの最大、同じなら先のキー）。
        /// 対象は離散の種類（texture の switch と renderQueue）。格子の中央で 4 つのキーが 0.25 ずつのとき、値 0（中立と同じ値）の合計 0.5 と
        /// 値 10 の合計 0.5 が同じで、0.5.0 は中立（値 0）、0.4.0 は最初のキー（値 10）。
        /// </summary>
        [Test]
        public void SwitchRule_DependsOnTheVersion()
        {
            var keys = new[]
            {
                new AppearanceKey(-30, new[] { 10.0 }, -20), new AppearanceKey(30, new[] { 0.0 }, -20),
                new AppearanceKey(-30, new[] { 0.0 }, 20), new AppearanceKey(30, new[] { 10.0 }, 20),
            };
            var track = new AppearanceTrack("q", null, AppearanceTrackKinds.RenderQueue, true, new AppearanceTarget(0, 0), null, null,
                ViewInterpolations.YawPitch, -90, 90, keys, null, -60, 60);
            double Pick(string version)
            {
                var evaluator = AppearanceEvaluator.For(Document(version, new[] { track }));
                evaluator.Evaluate(0, 0);
                var value = new double[1];
                evaluator.Resolve(0, null, value);
                return value[0];
            }
            Assert.That(Errors(VlatValidator.Validate(Document(VlatValidator.ExtensibleVersion, new[] { track }))), Is.Empty,
                Describe(VlatValidator.Validate(Document(VlatValidator.ExtensibleVersion, new[] { track }))));
            Assert.That(Pick("0.4.0"), Is.EqualTo(10), "0.4.0: 従来の規則（同じ重みなら先のキー）");
            Assert.That(Pick(VlatValidator.ExtensibleVersion), Is.EqualTo(0), "0.5.0: 値ごとの合計（同じ合計なら中立の値）");
            Assert.That(VlatValidator.SumsDiscreteByValue("0.4.0"), Is.False);
        }
    }
}
