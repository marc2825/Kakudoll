using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using VLat.Core.Model;
using VLat.Editor.Authoring;

namespace VLat.Tests.Edit
{
    /// <summary>
    /// Editorのデータ保全の回帰試験: Pitchの格子のRecovery、位置の確定と法線差分、版の正規化、外観トラックの選択、
    /// Pitchの格子のグループ設定の変更。実際のcontroller・command・Recoveryの経路で確かめます。
    /// </summary>
    public sealed class VlatEditorDataSafetyTests
    {
        /// <summary>Pitchの格子と法線差分のある未保存の編集が、domain reload相当のRecoveryで同じ内容に戻り、隔離されないことを検証します。</summary>
        [Test]
        public void Recovery_RestoresPitchGridKeyformWithNormals()
        {
            using var f = new VlatKeyformPreviewFixture();
            var session = f.Session;
            Assert.That(session.EnableKeyformPitch(0), Is.True, session.LastMessage);
            Assert.That(session.SphericalKeyformNormals(0, 1, Enumerable.Range(0, 8).ToArray(), Vector3.zero, 1f, f.Mesh), Is.True, session.LastMessage);
            Assert.That(session.Document.KeyformGroups[0].UsesPitch, Is.True);
            var fingerprint = session.ContentFingerprint;
            session.PrepareForDomainReload();
            Assert.That(session.TryRestore(), Is.True, session.LastMessage);
            Assert.That(session.ContentFingerprint, Is.EqualTo(fingerprint), "復元した内容が同じ");
            Assert.That(session.Document.KeyformGroups[0].UsesPitch, Is.True);
            Assert.That(VlatAuthoringPersistence.KeyHasNormals(session.Document.KeyformGroups[0].Keys[1]), Is.True);
            Assert.That(Directory.Exists(Path.Combine(f.DirectoryPath, "session", "Rejected")), Is.False, "Recoveryが隔離されない");
        }

        /// <summary>法線差分のあるキーで位置をドラッグして確定しても、そのキーの法線差分（数と値）が残ることを検証します。</summary>
        [Test]
        public void DragCommit_KeepsNormalDeltasOfTheKey()
        {
            using var f = new VlatKeyformPreviewFixture();
            var session = f.Session;
            Assert.That(session.SphericalKeyformNormals(0, 0, Enumerable.Range(0, 8).ToArray(), Vector3.zero, 1f, f.Mesh), Is.True, session.LastMessage);
            var before = Normals(session.Document.KeyformGroups[0].Keys[0]);
            Assert.That(before.Count, Is.GreaterThan(0));
            VlatKeyformDragTests.Prepare(f);
            VlatKeyformDragTests.Drag(f.Preview, new Vector2(14, -6));
            var key = session.Document.KeyformGroups[0].Keys[0];
            Assert.That(key.Deltas.Any(d => d.PositionDelta != Vector3.zero), Is.True, "ドラッグで位置が変わった");
            Assert.That(Normals(key), Is.EquivalentTo(before), "法線差分が残る");
            Assert.That(key.Deltas.Select(d => d.VertexIndex), Is.Ordered.And.Unique, "頂点番号の昇順");
            Assert.That(session.Document.Metadata.Version, Is.EqualTo("0.4.0"));
            Assert.That(VlatAuthoringPersistence.Pack(session.Document).Success, Is.True, "保存できる");
        }

        /// <summary>距離0のドラッグは何も変えず、法線差分だけの頂点があっても置き換えが走らないことを検証します。</summary>
        [Test]
        public void ZeroDistanceDrag_KeepsNormalOnlyKeyUnchanged()
        {
            using var f = new VlatKeyformPreviewFixture();
            var session = f.Session;
            Assert.That(session.SphericalKeyformNormals(0, 0, Enumerable.Range(0, 8).ToArray(), Vector3.zero, 1f, f.Mesh), Is.True, session.LastMessage);
            VlatKeyformDragTests.Prepare(f);
            var revision = session.Document.Revision;
            var before = Normals(session.Document.KeyformGroups[0].Keys[0]);
            Assert.That(f.Preview.BeginKeyformDrag(VlatKeyformDragTests.Start), Is.True, f.Preview.DragStatus);
            Assert.That(f.Preview.CommitKeyformDrag(VlatKeyformDragTests.Start), Is.True, f.Preview.DragStatus);
            Assert.That(session.Document.Revision, Is.EqualTo(revision), "距離0では文書を変えない");
            Assert.That(Normals(session.Document.KeyformGroups[0].Keys[0]), Is.EquivalentTo(before));
        }

        /// <summary>BlendShapeから位置を取り込んでも、そのキーの法線差分が残ることを検証します。</summary>
        [Test]
        public void ImportPositions_KeepsNormalDeltasOfTheKey()
        {
            using var f = new VlatKeyformPreviewFixture();
            var session = f.Session;
            Assert.That(session.SphericalKeyformNormals(0, 0, Enumerable.Range(0, 8).ToArray(), Vector3.zero, 1f, f.Mesh), Is.True, session.LastMessage);
            var before = Normals(session.Document.KeyformGroups[0].Keys[0]);
            Assert.That(session.ImportKeyformPositions(0, 0, f.Source.gameObject, f.SourceRenderer, 2), Is.True, session.LastMessage);
            var key = session.Document.KeyformGroups[0].Keys[0];
            Assert.That(Normals(key), Is.EquivalentTo(before), "法線差分が残る");
            Assert.That(VlatAuthoringPersistence.Pack(session.Document).Success, Is.True);
        }

        /// <summary>法線差分だけがv0.4の機能である文書で、法線差分のあるキーを消すと版が0.2.0に戻り、保存できることを検証します。</summary>
        [Test]
        public void RemovingTheNormalKey_ReturnsTo020AndSaves()
        {
            using var f = new VlatKeyformPreviewFixture();
            var session = f.Session;
            var group = session.Document.KeyformGroups[0];
            Assert.That(group.Keys.Count, Is.GreaterThanOrEqualTo(2));
            Assert.That(session.SphericalKeyformNormals(0, 1, Enumerable.Range(0, 8).ToArray(), Vector3.zero, 1f, f.Mesh), Is.True, session.LastMessage);
            Assert.That(session.Document.Metadata.Version, Is.EqualTo("0.4.0"));
            Assert.That(session.RemoveKeyform(0, 1), Is.True, session.LastMessage);
            Assert.That(session.Document.Metadata.Version, Is.EqualTo("0.2.0"), "中身から版が決まる");
            var packed = VlatAuthoringPersistence.Pack(session.Document);
            Assert.That(packed.Success, Is.True, string.Join("\n", packed.Diagnostics.Select(d => d.Path + " " + d.Message)));
        }

        /// <summary>Pitchの格子の外観トラックでキーの値を変えても、トラックのEditor内のidentity（Windowの選択の基準）が変わらないことを検証します。</summary>
        [Test]
        public void AppearancePitchKeyEdit_KeepsTrackIdentity()
        {
            using var f = new VlatKeyformPreviewFixture(neutral: true);
            var session = f.Session;
            Assert.That(session.AddAppearanceTrack(AppearanceTrackKinds.Color, f.Source.gameObject, f.SourceRenderer, 0, "_Color", "multiply", 90), Is.Zero);
            Assert.That(session.EnableAppearancePitch(0), Is.True, session.LastMessage);
            var identity = session.Document.AppearanceTracks[0].EditorIdentity;
            var keyIdentities = session.Document.AppearanceTracks[0].Keys.Select(k => k.EditorIdentity).ToArray();
            Assert.That(session.UpdateAppearanceKey(0, 0, 90, new[] { 0.5d, 0.5, 0.5, 1 }), Is.GreaterThanOrEqualTo(0), session.LastMessage);
            Assert.That(session.Document.AppearanceTracks[0].EditorIdentity, Is.EqualTo(identity), "トラックのidentityが同じ");
            Assert.That(session.Document.AppearanceTracks[0].Keys.Select(k => k.EditorIdentity), Is.EquivalentTo(keyIdentities), "キーのidentityが同じ");
            Assert.That(session.AddAppearancePitchLevel(0, 0), Is.True, session.LastMessage);
            Assert.That(session.Document.AppearanceTracks[0].EditorIdentity, Is.EqualTo(identity), "段を足してもトラックのidentityが同じ");
            var identities = session.Document.AppearanceTracks[0].Keys.Select(k => k.EditorIdentity).ToArray();
            Assert.That(identities, Is.Unique, "新しいキーは別のidentity");
        }

        /// <summary>Pitchの格子のグループでも、効く範囲（Yawの支持区間）とグループのidを変えられることを検証します。</summary>
        [Test]
        public void PitchGridGroup_SupportRangeCanBeEdited()
        {
            using var f = new VlatKeyformPreviewFixture();
            var session = f.Session;
            Assert.That(session.EnableKeyformPitch(0), Is.True, session.LastMessage);
            var group = session.Document.KeyformGroups[0];
            var start = group.SupportStart - 5;
            var end = group.SupportEnd + 5;
            Assert.That(session.UpdateKeyformGroup(0, "renamed", start, end), Is.True, session.LastMessage);
            Assert.That(session.Document.KeyformGroups[0].SupportStart, Is.EqualTo(start));
            Assert.That(session.Document.KeyformGroups[0].Id, Is.EqualTo("renamed"));
            Assert.That(VlatAuthoringPersistence.Pack(session.Document).Success, Is.True);
        }

        private static Dictionary<int, Vector3> Normals(VlatAuthoringKeyform key) =>
            key.Deltas.Where(d => d.NormalDelta != Vector3.zero).ToDictionary(d => d.VertexIndex, d => d.NormalDelta);
    }
}
