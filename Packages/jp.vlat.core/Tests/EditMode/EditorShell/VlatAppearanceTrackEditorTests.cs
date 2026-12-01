using System;
using System.Collections.Generic;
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
    /// <summary>外観トラック（v0.3）の編集・保存・Undo・Recovery・版の正規化・3視点Previewを検証します。</summary>
    public sealed class VlatAppearanceTrackEditorTests
    {
        private string _directory;
        private GameObject _avatar;
        private MeshRenderer _renderer;
        private Mesh _mesh;
        private Material _material;
        private VlatEditorDocumentController _controller;

        /// <summary>2 slotのMeshRendererと隔離セッションを作ります。</summary>
        [SetUp]
        public void SetUp()
        {
            _directory = Path.Combine(Path.GetTempPath(), "VlatAppearance-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            _avatar = new GameObject("Avatar");
            var hair = new GameObject("Hair");
            hair.transform.SetParent(_avatar.transform, false);
            _mesh = new Mesh { name = "HairMesh", vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward }, subMeshCount = 2 };
            _mesh.SetTriangles(new[] { 0, 1, 2 }, 0);
            _mesh.SetTriangles(new[] { 0, 2, 3 }, 1);
            hair.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _renderer = hair.AddComponent<MeshRenderer>();
            _material = new Material(Shader.Find("Unlit/Color")) { name = "HairMaterial", color = Color.white };
            _renderer.sharedMaterials = new[] { _material, _material };
            _controller = new VlatEditorDocumentController(new VlatRecoveryStore(Path.Combine(_directory, "recovery")));
            Assert.That(_controller.NewDocument(VlatCloseDecision.Discard), Is.True);
        }

        /// <summary>生成物を破棄します。</summary>
        [TearDown]
        public void TearDown()
        {
            _controller?.Dispose();
            Object.DestroyImmediate(_avatar);
            Object.DestroyImmediate(_mesh);
            Object.DestroyImmediate(_material);
            if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
            Undo.ClearAll();
        }

        /// <summary>追加・有効切替・削除がそれぞれ1回のUndoで戻り、版が中身から決まることを検証します。</summary>
        [Test]
        public void AddDisableDelete_AreSeparateUndoableOperations()
        {
            var index = _controller.AddAppearanceTrack(AppearanceTrackKinds.Color, _avatar, _renderer, 0, "_Color", "multiply", 60);
            Assert.That(index, Is.Zero, _controller.LastMessage);
            Assert.That(_controller.Document.Metadata.Version, Is.EqualTo("0.3.0"));
            var track = _controller.Document.AppearanceTracks[0];
            Assert.That(track.Keys.Single().Value, Is.EqualTo(new[] { 1d, 1, 1, 1 }), "multiplyの初期キーは中立（見た目を変えない）");
            Assert.That(track.SupportStart, Is.EqualTo(15));
            Assert.That(track.Keys[0].Yaw, Is.EqualTo(60));
            Assert.That(_controller.Document.Metadata.MeshBindings.Single().HierarchyPath, Is.EqualTo("Hair"));

            Assert.That(_controller.SetAppearanceTrackEnabled(0, false), Is.True);
            Assert.That(_controller.Document.AppearanceTracks[0].Enabled, Is.False);
            Assert.That(_controller.Document.AppearanceTracks.Count, Is.EqualTo(1), "無効化はデータを残す");
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            _controller.RefreshAfterUndoRedo();
            Assert.That(_controller.Document.AppearanceTracks[0].Enabled, Is.True);

            Assert.That(_controller.RemoveAppearanceTrack(0), Is.True);
            Assert.That(_controller.Document.AppearanceTracks, Is.Empty);
            Assert.That(_controller.Document.Metadata.Version, Is.EqualTo("0.1.0"), "トラックもKeyformもない文書はv0.1に戻る");
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            _controller.RefreshAfterUndoRedo();
            Assert.That(_controller.Document.AppearanceTracks.Count, Is.EqualTo(1));
            Assert.That(_controller.Document.Metadata.Version, Is.EqualTo("0.3.0"));
            Assert.That(_controller.Document.AppearanceTracks[0].EditorIdentity, Is.EqualTo(track.EditorIdentity));
        }

        /// <summary>キー編集・保存・再読込で同じJSONに戻り、元のMaterialとMeshを変更しないことを検証します。</summary>
        [Test]
        public void KeysSaveReload_RoundTripWithoutTouchingAssets()
        {
            Assert.That(_controller.AddAppearanceTrack(AppearanceTrackKinds.Visibility, _avatar, _renderer, 1, null, null, 90), Is.Zero);
            Assert.That(_controller.UpdateAppearanceKey(0, 0, 90, new[] { 0d }), Is.Zero, _controller.LastMessage);
            var path = Path.Combine(_directory, "tracks.vlat.json");
            Assert.That(_controller.SaveAs(path), Is.True, _controller.LastMessage);
            var json = File.ReadAllText(path);
            StringAssert.Contains("\"appearanceTracks\"", json);
            StringAssert.Contains("\"version\": \"0.3.0\"", json);
            Assert.That(_controller.Open(path, VlatCloseDecision.Discard), Is.True, _controller.LastMessage);
            Assert.That(_controller.Document.AppearanceTracks.Count, Is.EqualTo(1));
            Assert.That(_controller.SaveAs(path), Is.True);
            Assert.That(File.ReadAllText(path), Is.EqualTo(json));
            Assert.That(_renderer.sharedMaterials, Is.EqualTo(new[] { _material, _material }));
            Assert.That(_material.color, Is.EqualTo(Color.white));
        }

        /// <summary>同じプロパティへの2本目のoverride・範囲外の値・旧形式文書への追加を、変更前に拒否します。</summary>
        [Test]
        public void InvalidEdits_AreRejectedWithoutMutation()
        {
            Assert.That(_controller.AddAppearanceTrack(AppearanceTrackKinds.Color, _avatar, _renderer, 0, "_Color", "override", 0), Is.Zero);
            var revision = _controller.Document.Revision;
            Assert.That(_controller.AddAppearanceTrack(AppearanceTrackKinds.Color, _avatar, _renderer, 0, "_Color", "override", 90), Is.EqualTo(-1));
            Assert.That(_controller.AddAppearanceTrack(AppearanceTrackKinds.Float, _avatar, _renderer, 0, "_Color", "add", 90), Is.EqualTo(-1));
            Assert.That(_controller.AddAppearanceTrack(AppearanceTrackKinds.Opacity, _avatar, _renderer, 5, null, null, 90), Is.EqualTo(-1));
            Assert.That(_controller.AddAppearanceKey(0, 500, new[] { 1d, 0, 0, 1 }), Is.EqualTo(-1));
            Assert.That(_controller.AddAppearanceTrack(AppearanceTrackKinds.Opacity, _avatar, _renderer, 0, null, null, 90), Is.EqualTo(1));
            revision = _controller.Document.Revision;
            Assert.That(_controller.UpdateAppearanceKey(1, 0, 90, new[] { 1.5d }), Is.EqualTo(-1));
            Assert.That(_controller.RemoveAppearanceKey(1, 0), Is.False, "最後のキーは消せない");
            Assert.That(_controller.Document.Revision, Is.EqualTo(revision));

            Assert.That(_controller.NewDocument(VlatCloseDecision.Discard), Is.True);
            Assert.That(_controller.AddBand(), Is.Zero);
            Assert.That(_controller.AddAppearanceTrack(AppearanceTrackKinds.Opacity, _avatar, _renderer, 0, null, null, 0), Is.EqualTo(-1));
            Assert.That(_controller.Document.AppearanceTracks, Is.Empty);
        }

        /// <summary>Recoveryが外観トラックと有効状態を復元し、保存済みファイルを変えないことを検証します。</summary>
        [Test]
        public void Recovery_RoundTripsTracks()
        {
            Assert.That(_controller.AddAppearanceTrack(AppearanceTrackKinds.Opacity, _avatar, _renderer, 0, null, null, 45), Is.Zero);
            var path = Path.Combine(_directory, "saved.vlat.json");
            Assert.That(_controller.SaveAs(path), Is.True);
            var saved = File.ReadAllBytes(path);
            _controller.UpdateAppearanceKey(0, 0, 45, new[] { 0.25d });
            _controller.SetAppearanceTrackEnabled(0, false);
            _controller.PrepareForDomainReload();
            Assert.That(_controller.TryRestore(), Is.True);
            var track = _controller.Document.AppearanceTracks.Single();
            Assert.That(track.Enabled, Is.False);
            Assert.That(track.Keys[0].Value, Is.EqualTo(new[] { 0.25d }));
            Assert.That(_controller.IsDirty, Is.True);
            CollectionAssert.AreEqual(saved, File.ReadAllBytes(path));
        }

        /// <summary>
        /// 外観トラック導入前のmanifest v3（Keyformだけのsnapshot）と、v0.4導入前のv4も、これまでどおり復元できることを検証します。
        /// 今のmanifestはv5（v0.4のPitch・semantic・textures・法線差分を含む）。
        /// </summary>
        [TestCase(3)]
        [TestCase(4)]
        public void Recovery_ReadsOlderManifests(int older)
        {
            Assert.That(_controller.AddKeyformGroup(), Is.True);
            _controller.PrepareForDomainReload();
            var manifestPath = Path.Combine(_directory, "recovery", "editor-session.json");
            var manifest = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(manifestPath));
            Assert.That((int)manifest["version"], Is.EqualTo(5));
            manifest["version"] = older;
            File.WriteAllText(manifestPath, manifest.ToString());
            Assert.That(_controller.TryRestore(), Is.True, _controller.LastMessage);
            Assert.That(_controller.Document.KeyformGroups.Count, Is.EqualTo(1));
            Assert.That(_controller.Document.AppearanceTracks, Is.Empty);
        }

        /// <summary>KeyformとトラックのあるDocumentは0.3.0、トラックを消すと0.2.0へ戻ることを検証します。</summary>
        [Test]
        public void KeyformDocument_SwitchesBetween02And03()
        {
            using var f = new VlatKeyformPreviewFixture();
            var session = f.Session;
            Assert.That(session.Document.Metadata.Version, Is.EqualTo("0.2.0"));
            Assert.That(session.AddAppearanceTrack(AppearanceTrackKinds.Color, f.Source.gameObject, f.SourceRenderer, 0, "_Color", "override", 90), Is.Zero,
                session.LastMessage);
            Assert.That(session.Document.Metadata.Version, Is.EqualTo("0.3.0"));
            Assert.That(session.Document.AppearanceTracks[0].MeshBinding, Is.Zero, "Keyformと同じRendererはmesh bindingを共有");
            var packed = VlatAuthoringPersistence.Pack(session.Document);
            Assert.That(packed.Success, Is.True, string.Join("\n", packed.Diagnostics.Select(d => d.Path + " " + d.Message)));
            Assert.That(VlatSerializer.Deserialize(packed.Json).Success, Is.True);
            Assert.That(session.RemoveAppearanceTrack(0), Is.True);
            Assert.That(session.Document.Metadata.Version, Is.EqualTo("0.2.0"));
            Assert.That(VlatAuthoringPersistence.Pack(session.Document).Json, Does.Not.Contain("appearanceTracks"));
        }

        /// <summary>
        /// 3視点（0°/45°/90°）が同じフレームでそれぞれの角度の外観を描き、比較用の一時無効化は保存データを変えないことを検証します。
        /// </summary>
        [Test]
        public void ThreeViews_ShowAppearanceAtTheirOwnAngle()
        {
            using var f = new VlatKeyformPreviewFixture(neutral: true);
            var session = f.Session;
            Assert.That(session.AddAppearanceTrack(AppearanceTrackKinds.Color, f.Source.gameObject, f.SourceRenderer, 0, "_Color", "override", 90), Is.Zero,
                session.LastMessage);
            // 支持区間[45,135]、キー90°で赤。0°は区間外（元の白）、45°は区間端（白）、90°は赤。
            Assert.That(session.UpdateAppearanceKey(0, 0, 90, new[] { 1d, 0, 0, 1 }), Is.Zero, session.LastMessage);
            f.Preview.SetDocument(session.Document);
            f.Preview.SetAngles(VlatPreviewView.Main, 0, 0);
            Assert.That(f.Preview.RenderIfNeeded(), Is.True, f.Preview.DiagnosticSummary);
            var main = Center(VlatKeyformPreviewFixture.Pixels(f.Preview, VlatPreviewView.Main));
            var subA = Center(VlatKeyformPreviewFixture.Pixels(f.Preview, VlatPreviewView.SubA));
            var subB = Center(VlatKeyformPreviewFixture.Pixels(f.Preview, VlatPreviewView.SubB));
            Assert.That(main.g, Is.GreaterThan(200), "0°は元の白: " + main);
            Assert.That(subA.g, Is.GreaterThan(200), "45°は支持区間の端で元の白: " + subA);
            Assert.That(subB.r, Is.GreaterThan(200));
            Assert.That(subB.g, Is.LessThan(30), "90°はキーの赤: " + subB);
            Assert.That(f.Renderer.sharedMaterial.color, Is.EqualTo(Color.white), "Materialアセットは変えない");

            var revision = session.Document.Revision;
            f.Preview.SetAppearanceBypass(new[] { false });
            Assert.That(f.Preview.RenderIfNeeded(), Is.True);
            subB = Center(VlatKeyformPreviewFixture.Pixels(f.Preview, VlatPreviewView.SubB));
            Assert.That(subB.g, Is.GreaterThan(200), "比較用に外すと元の見た目: " + subB);
            Assert.That(session.Document.Revision, Is.EqualTo(revision));
            Assert.That(session.Document.AppearanceTracks[0].Enabled, Is.True);
            Assert.That(session.IsDirty, Is.True);
            f.Preview.SetAppearanceBypass(null);
        }

        private static Color32 Center(Color32[] pixels)
        {
            var side = (int)Math.Sqrt(pixels.Length);
            return pixels[side / 2 * side + side / 2];
        }
    }
}
