using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using VLat.Core.Model;
using VLat.Core.Serialization;
using VLat.Editor.Authoring;
using VLat.Runtime;
using Object = UnityEngine.Object;

namespace VLat.Tests.Edit
{
    /// <summary>
    /// Editorのv0.4の編集（Pitchの段、格子の列、法線差分、意味で指定するトラック、texture・renderQueue、Recovery v5）を、
    /// 実際のcontroller・command・保存・Previewの経路で検証します。
    /// </summary>
    public sealed class VlatViewEditingEditorTests
    {
        /// <summary>無編集の保存、別トラックの追加・削除と Undo を通して、版と離散値の選択を保ちます。</summary>
        [TestCase("0.4.0", false, 10)]
        [TestCase("0.5.0", false, 0)]
        [TestCase("0.4.0", true, 0)]
        [TestCase("0.5.0", true, -1)]
        public void SwitchGrid_KeepsVersionThroughSaveEditAndUndo(string version, bool texture, double expected)
        {
            using var f = new VlatKeyformPreviewFixture(neutral: true);
            var session = f.Session;
            var path = Path.Combine(f.DirectoryPath, "switch.vlat.json");
            var avatar = VlatAuthoringPersistence.Pack(session.Document).Document.Metadata.TargetAvatar;
            File.WriteAllText(path, VlatSerializer.Serialize(VlatV05Tests.SwitchGrid(version, texture, avatar)));
            Assert.That(session.Open(path, VlatCloseDecision.Discard), Is.True, session.LastMessage);
            void CheckSaved()
            {
                Assert.That(session.Document.Metadata.Version, Is.EqualTo(version));
                Assert.That(session.Save(), Is.True, session.LastMessage);
                var loaded = VlatSerializer.Load(path);
                Assert.That(loaded.Success, Is.True, string.Join("\n", loaded.Diagnostics.Select(d => d.Message)));
                Assert.That(loaded.Document.Metadata.Version, Is.EqualTo(version));
                Assert.That(VlatV05Tests.PickCentre(loaded.Document), Is.EqualTo(expected));
            }
            CheckSaved();
            Assert.That(session.AddAppearanceTrack(AppearanceTrackKinds.Color, f.Source.gameObject, f.SourceRenderer, 0,
                "_Color", AppearanceBlendModes.Multiply, 90), Is.EqualTo(1), session.LastMessage);
            CheckSaved();
            Undo.IncrementCurrentGroup();
            Assert.That(session.RemoveAppearanceTrack(1), Is.True, session.LastMessage);
            CheckSaved();
            Undo.PerformUndo();
            session.RefreshAfterUndoRedo();
            Assert.That(session.Document.AppearanceTracks.Count, Is.EqualTo(2));
            CheckSaved();
        }

        /// <summary>形状を上下でも変えると0.4.0の格子になり、段の間の形は変わらず、元に戻すで0.2.0に戻ることを検証します。</summary>
        [Test]
        public void KeyformPitch_DuplicatesKeysAndUndoRestores()
        {
            using var f = new VlatKeyformPreviewFixture();
            var session = f.Session;
            Assert.That(session.Document.Metadata.Version, Is.EqualTo("0.2.0"));
            var before = f.Bake();
            Assert.That(session.EnableKeyformPitch(0), Is.True, session.LastMessage);
            var group = session.Document.KeyformGroups[0];
            Assert.That(group.UsesPitch, Is.True);
            Assert.That(group.Keys.Count, Is.EqualTo(4));
            Assert.That(group.Keys.Select(k => k.Pitch).Distinct().ToArray(), Is.EqualTo(new double?[] { -45, 45 }));
            Assert.That(session.Document.Metadata.Version, Is.EqualTo("0.4.0"));
            var packed = VlatAuthoringPersistence.Pack(session.Document);
            Assert.That(packed.Success, Is.True, string.Join("\n", packed.Diagnostics.Select(d => d.Path + " " + d.Message)));
            Assert.That(VlatSerializer.Deserialize(packed.Json).Success, Is.True);
            // 水平（Pitch 0）は2段の間なので、形は格子にする前と同じ。
            f.Preview.SetDocument(session.Document);
            f.Preview.SetAngles(VlatPreviewView.Main, 0, 0);
            Assert.That(f.Preview.RenderIfNeeded(), Is.True, f.Preview.DiagnosticSummary);
            var after = f.Bake();
            for (var i = 0; i < before.Length; i++) Assert.That((after[i] - before[i]).magnitude, Is.LessThan(1e-5f), "段の間の形は変わらない");
            Undo.PerformUndo();
            session.RefreshAfterUndoRedo();
            Assert.That(session.Document.KeyformGroups[0].UsesPitch, Is.False);
            Assert.That(session.Document.KeyformGroups[0].Keys.Count, Is.EqualTo(2));
            Assert.That(session.Document.Metadata.Version, Is.EqualTo("0.2.0"));
        }

        /// <summary>格子の段を足す・消す、列を足す・動かす・消すと、全ての段がそろったまま検証を通ることを検証します。</summary>
        [Test]
        public void KeyformGrid_LevelAndColumnOperationsStayValid()
        {
            using var f = new VlatKeyformPreviewFixture();
            var session = f.Session;
            Assert.That(session.EnableKeyformPitch(0), Is.True, session.LastMessage);
            Assert.That(session.AddKeyformPitchLevel(0, 0), Is.True, session.LastMessage);
            var group = session.Document.KeyformGroups[0];
            Assert.That(group.Keys.Count, Is.EqualTo(6));
            // −45°と45°が同じ差分なので、間の0°の段も同じ差分から始まる。
            var level0 = group.Keys.Where(k => k.Pitch == 0).ToArray();
            var levelLow = group.Keys.Where(k => k.Pitch == -45).ToArray();
            for (var c = 0; c < 2; c++)
                Assert.That(level0[c].Deltas.Count, Is.EqualTo(levelLow[c].Deltas.Count), "補間した差分");
            Assert.That(session.AddKeyform(0, 45), Is.True, session.LastMessage);
            Assert.That(session.Document.KeyformGroups[0].Keys.Count, Is.EqualTo(9));
            Assert.That(session.UpdateKeyformYaw(0, 1, 30), Is.True, session.LastMessage);
            Assert.That(session.Document.KeyformGroups[0].Keys.Count(k => k.Yaw == 30), Is.EqualTo(3), "列は全ての段で動く");
            Assert.That(session.RemoveKeyform(0, 1), Is.True, session.LastMessage);
            Assert.That(session.RemoveKeyformPitchLevel(0, 1), Is.True, session.LastMessage);
            Assert.That(session.Document.KeyformGroups[0].Keys.Count, Is.EqualTo(4));
            Assert.That(VlatAuthoringPersistence.Pack(session.Document).Success, Is.True);
            Assert.That(session.DisableKeyformPitch(0, 0), Is.True, session.LastMessage);
            Assert.That(session.Document.Metadata.Version, Is.EqualTo("0.2.0"));
        }

        /// <summary>
        /// Pitchの段ごとに違う形を作ると、Previewで見上げと見下ろしの形が変わり、評価したPitchの符号が「視点が上で正」であることを検証します。
        /// </summary>
        [Test]
        public void KeyformPitch_PreviewShowsLevelShapes()
        {
            using var f = new VlatKeyformPreviewFixture(neutral: true);
            var session = f.Session;
            Assert.That(session.EnableKeyformPitch(0, new double[] { -45, 45 }, -89, 89), Is.True, session.LastMessage);
            var group = session.Document.KeyformGroups[0];
            var high = group.Keys.FindIndex(k => k.Yaw == 0 && k.Pitch == 45);
            Assert.That(session.ImportKeyformPositions(0, high, f.Source.gameObject, f.SourceRenderer, 2), Is.True, session.LastMessage);
            f.Preview.SetDocument(session.Document);
            f.Preview.SetAngles(VlatPreviewView.Main, 0, 45);
            Assert.That(f.Preview.RenderIfNeeded(), Is.True, f.Preview.DiagnosticSummary);
            var pitch = f.Preview.GetEvaluatedPitch(VlatPreviewView.Main);
            var above = f.Bake();
            f.Preview.SetAngles(VlatPreviewView.Main, 0, -45);
            Assert.That(f.Preview.RenderIfNeeded(), Is.True);
            var below = f.Bake();
            Assert.That(above.Zip(below, (a, b) => (a - b).magnitude).Max(), Is.GreaterThan(0.01f), "上と下で形が違う");
            Assert.That(pitch, Is.GreaterThan(20), "視点が上のときPitchは正: " + pitch);
        }

        /// <summary>形に合わせた法線・球の向きの法線・消去が、法線差分として保存（0.4.0）され、元に戻すで戻ることを検証します。</summary>
        [Test]
        public void KeyformNormals_RecomputeSpherizeClear()
        {
            using var f = new VlatKeyformPreviewFixture();
            var session = f.Session;
            Assert.That(session.RecomputeKeyformNormals(0, 0, f.Mesh), Is.True, session.LastMessage);
            var key = session.Document.KeyformGroups[0].Keys[0];
            Assert.That(VlatAuthoringPersistence.KeyHasNormals(key), Is.True, "形を変えたキーの法線は変わる");
            Assert.That(session.Document.Metadata.Version, Is.EqualTo("0.4.0"));
            var packed = VlatAuthoringPersistence.Pack(session.Document);
            Assert.That(packed.Success, Is.True, string.Join("\n", packed.Diagnostics.Select(d => d.Path + " " + d.Message)));
            StringAssert.Contains("\"normals\"", packed.Json);
            var selection = Enumerable.Range(0, 8).ToArray();
            Assert.That(session.SphericalKeyformNormals(0, 1, selection, Vector3.zero, 1f, f.Mesh), Is.True, session.LastMessage);
            var spherized = session.Document.KeyformGroups[0].Keys[1];
            var normals = f.Mesh.normals;
            var vertices = f.Mesh.vertices;
            foreach (var d in spherized.Deltas.Where(d => d.NormalDelta != Vector3.zero))
            {
                var result = (normals[d.VertexIndex] + d.NormalDelta).normalized;
                var outward = (vertices[d.VertexIndex] + d.PositionDelta).normalized;
                Assert.That(Vector3.Angle(result, outward), Is.LessThan(0.01f), "強さ1は球の向き");
            }
            Assert.That(session.ClearKeyformNormals(0, 1), Is.True);
            Assert.That(VlatAuthoringPersistence.KeyHasNormals(session.Document.KeyformGroups[0].Keys[1]), Is.False);
            Undo.PerformUndo();
            session.RefreshAfterUndoRedo();
            Assert.That(VlatAuthoringPersistence.KeyHasNormals(session.Document.KeyformGroups[0].Keys[1]), Is.True, "消去は元に戻すで戻る");
            // Previewでも法線差分つきのBlendShapeを組める。
            f.Preview.SetDocument(session.Document);
            Assert.That(f.Preview.RenderIfNeeded(), Is.True, f.Preview.DiagnosticSummary);
        }

        /// <summary>意味で指定するトラックは0.4.0になり、プロファイルのないShaderではPreviewで未対応と報告されることを検証します。</summary>
        [Test]
        public void SemanticTrack_IsSavedAndReportedPerShader()
        {
            using var f = new VlatKeyformPreviewFixture(neutral: true);
            var session = f.Session;
            var index = session.AddSemanticTrack(AppearanceSemantics.OutlineWidth, f.Source.gameObject, f.SourceRenderer, 0, AppearanceBlendModes.Multiply, 90);
            Assert.That(index, Is.Zero, session.LastMessage);
            Assert.That(session.Document.Metadata.Version, Is.EqualTo("0.4.0"));
            var track = session.Document.AppearanceTracks[0];
            Assert.That(track.Semantic, Is.EqualTo(AppearanceSemantics.OutlineWidth));
            Assert.That(track.Property, Is.Empty);
            var packed = VlatAuthoringPersistence.Pack(session.Document);
            Assert.That(packed.Success, Is.True, string.Join("\n", packed.Diagnostics.Select(d => d.Path + " " + d.Message)));
            StringAssert.Contains("\"semantic\": \"outline.width\"", packed.Json);
            f.Preview.SetDocument(session.Document);
            Assert.That(f.Preview.RenderIfNeeded(), Is.True, f.Preview.DiagnosticSummary);
            Assert.That(f.Preview.AppearanceSupport.Single().Level, Is.EqualTo(AppearanceSupportLevel.Unsupported), "Unlit/Colorには輪郭線のプロファイルがない");
            Assert.That(session.RemoveAppearanceTrack(0), Is.True);
            Assert.That(session.Document.Metadata.Version, Is.EqualTo("0.2.0"), "v0.4の機能を外すと古い版に戻る");
        }

        /// <summary>Render Queueのトラックは1つのslotに1本までで、0.4.0として保存できることを検証します。</summary>
        [Test]
        public void RenderQueueTrack_OnePerSlot()
        {
            using var f = new VlatKeyformPreviewFixture(neutral: true);
            var session = f.Session;
            Assert.That(session.AddRenderQueueTrack(f.Source.gameObject, f.SourceRenderer, 0, 90), Is.Zero, session.LastMessage);
            Assert.That(session.AddRenderQueueTrack(f.Source.gameObject, f.SourceRenderer, 0, 0), Is.EqualTo(-1), "2本目は拒否");
            Assert.That(session.UpdateAppearanceKey(0, 0, 90, new[] { 10d }), Is.Zero, session.LastMessage);
            Assert.That(VlatAuthoringPersistence.Pack(session.Document).Success, Is.True);
        }

        /// <summary>
        /// テクスチャを加えると、ファイルのフォルダの外の画像は textures/ へ写して相対パスで参照し、保存・読込・Previewの画像解決ができることを検証します。
        /// 元の画像は変えません。
        /// </summary>
        [Test]
        public void TextureTrack_RegistersCopiesAndResolves()
        {
            const string folder = "Assets/KakudollV04TestTextures";
            Directory.CreateDirectory(folder);
            var pngPath = folder + "/side.png";
            var source = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            source.SetPixels(Enumerable.Repeat(Color.green, 16).ToArray());
            File.WriteAllBytes(pngPath, source.EncodeToPNG());
            Object.DestroyImmediate(source);
            AssetDatabase.ImportAsset(pngPath);
            try
            {
                using var f = new VlatKeyformPreviewFixture(neutral: true);
                var session = f.Session;
                var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(pngPath);
                Assert.That(texture, Is.Not.Null);
                Assert.That(session.RegisterTexture(texture), Is.EqualTo(-1), "保存前は拒否");
                var path = Path.Combine(f.DirectoryPath, "doc", "face.vlat.json");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                Assert.That(session.SaveAs(path), Is.True, session.LastMessage);
                var originalBytes = File.ReadAllBytes(pngPath);
                var textureIndex = session.RegisterTexture(texture);
                Assert.That(textureIndex, Is.Zero, session.LastMessage);
                Assert.That(session.Document.Textures[0].Uri, Is.EqualTo("textures/side.png"));
                Assert.That(File.Exists(Path.Combine(f.DirectoryPath, "doc", "textures", "side.png")), Is.True);
                CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(pngPath), "元の画像は変えない");
                Assert.That(session.RegisterTexture(texture), Is.Zero, "同じ画像は同じ番号");
                var track = session.AddSemanticTrack(AppearanceSemantics.MainTexture, f.Source.gameObject, f.SourceRenderer, 0, AppearanceBlendModes.Switch, 90);
                Assert.That(track, Is.Zero, session.LastMessage);
                Assert.That(session.UpdateAppearanceKey(0, 0, 90, new[] { (double)textureIndex }), Is.Zero, session.LastMessage);
                Assert.That(session.Save(), Is.True, session.LastMessage);
                var loaded = VlatSerializer.Load(path);
                Assert.That(loaded.Success, Is.True, string.Join("\n", loaded.Diagnostics.Select(d => d.Path + " " + d.Message)));
                Assert.That(loaded.Document.Metadata.Version, Is.EqualTo("0.4.0"));
                var resolved = VlatAuthoringTextures.Resolve(loaded.Document, loaded.Buffers, path);
                Assert.That(resolved.Length, Is.EqualTo(1));
                Assert.That(resolved[0], Is.Not.Null, "フォルダの外（Assetsの外）の画像も読める");
                Object.DestroyImmediate(resolved[0]);
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }

        /// <summary>外観トラックを上下でも変えると格子になり、段を足しても見た目が変わらず、Recovery（manifest v5）で復元できることを検証します。</summary>
        [Test]
        public void AppearancePitch_AndRecoveryV5()
        {
            using var f = new VlatKeyformPreviewFixture(neutral: true);
            var session = f.Session;
            Assert.That(session.AddAppearanceTrack(AppearanceTrackKinds.Color, f.Source.gameObject, f.SourceRenderer, 0, "_Color", "multiply", 90), Is.Zero);
            Assert.That(session.UpdateAppearanceKey(0, 0, 90, new[] { 0.5d, 0.5, 0.5, 1 }), Is.Zero, session.LastMessage);
            Assert.That(session.EnableAppearancePitch(0), Is.True, session.LastMessage);
            Assert.That(session.Document.AppearanceTracks[0].Keys.Count, Is.EqualTo(2));
            Assert.That(session.AddAppearancePitchLevel(0, 0), Is.True, session.LastMessage);
            var mid = session.Document.AppearanceTracks[0].Keys.Single(k => k.Pitch == 0);
            Assert.That(mid.Value[0], Is.EqualTo(0.5).Within(1e-9), "段の間の値から始まる");
            Assert.That(session.AddAppearanceKey(0, 60, new[] { 1d, 1, 1, 1 }), Is.GreaterThanOrEqualTo(0), session.LastMessage);
            Assert.That(session.Document.AppearanceTracks[0].Keys.Count, Is.EqualTo(6), "列を足すと全ての段に足す");
            session.PrepareForDomainReload();
            Assert.That(session.TryRestore(), Is.True, session.LastMessage);
            var restored = session.Document.AppearanceTracks[0];
            Assert.That(restored.UsesPitch, Is.True);
            Assert.That(restored.PitchSupportStart, Is.EqualTo(-85));
            Assert.That(restored.Keys.Count(k => k.Pitch == 0), Is.EqualTo(2));
            Assert.That(session.DisableAppearancePitch(0, 1), Is.True, session.LastMessage);
            Assert.That(session.Document.AppearanceTracks[0].UsesPitch, Is.False);
        }
    }
}
