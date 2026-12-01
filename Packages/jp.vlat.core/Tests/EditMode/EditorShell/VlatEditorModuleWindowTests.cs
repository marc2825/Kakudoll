using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using VLat.Editor.Authoring;
using Object = UnityEngine.Object;

namespace VLat.Tests.Edit
{
    /// <summary>
    /// 編集モジュールの画面を実Windowで検証します。形状だけの利用者の画面が変わらないこと、
    /// モジュールの表示・トラックの有効・比較で外す・削除が別の操作であることを確かめます。
    /// </summary>
    public sealed class VlatEditorModuleWindowTests
    {
        private VlatKeyformPreviewFixture _f;
        private VlatEditorWindow _window;

        /// <summary>テスト所有のWindowとfixtureを閉じます。</summary>
        [TearDown]
        public void TearDown()
        {
            if (_window != null)
            {
                _window.DiscardChanges();
                _window.Close();
                if (_window != null) Object.DestroyImmediate(_window);
            }
            _f?.Dispose();
            _window = null;
            _f = null;
            Undo.ClearAll();
        }

        /// <summary>形状だけの編集では、属性の欄は「形状」と追加ボタンだけで、頂点の道具はそのまま出ます。</summary>
        [UnityTest]
        public IEnumerator GeometryOnly_KeepsExistingTools()
        {
            yield return Open();
            var root = _window.rootVisualElement;
            Assert.That(root.Q<VisualElement>("module-bar").style.display.value, Is.EqualTo(DisplayStyle.None), "はじめる画面では出さない");
            Assert.That(_window.DocumentController.AddKeyformGroup(), Is.True);
            _window.CreateGUI();
            yield return null;
            Assert.That(root.Q<VisualElement>("module-bar").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(root.Q<Button>("module-Geometry"), Is.Not.Null);
            Assert.That(root.Q<Button>("module-Visibility"), Is.Null, "使っていない属性は出さない");
            Assert.That(root.Q<Button>("hide-module-button"), Is.Null);
            Assert.That(root.Q<Toggle>("geometry-selection-toggle").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(root.Q<Toggle>("keyform-drag-toggle").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(_window.DocumentController.Document.Metadata.Version, Is.EqualTo("0.2.0"));
        }

        /// <summary>
        /// 外観だけで始め、トラックを足し、有効・比較で外す・削除をそれぞれ確かめます。外観の編集中は頂点の道具を隠します。
        /// </summary>
        [UnityTest]
        public IEnumerator AppearanceModule_SeparatesVisibilityEnabledBypassAndDelete()
        {
            yield return Open();
            var root = _window.rootVisualElement;
            var session = _window.DocumentController;
            Click(root.Q<Button>("start-appearance-button"));
            yield return null;
            Assert.That(root.Q<VisualElement>("start-screen").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(_window.ActiveModule, Is.EqualTo(VlatEditorModule.Visibility));
            Assert.That(root.Q<Toggle>("geometry-selection-toggle").style.display.value, Is.EqualTo(DisplayStyle.None), "外観の編集中は頂点の道具を隠す");
            Assert.That(session.Document.AppearanceTracks, Is.Empty, "モジュールの表示だけではファイルを変えない");
            Assert.That(session.IsDirty, Is.False);

            _f.Adopt(_window.PreviewController);
            _window.CreateGUI();
            yield return null;
            Click(root.Q<Button>("appearance-add-track"));
            Assert.That(session.Document.AppearanceTracks.Count, Is.EqualTo(1), session.LastMessage);
            Assert.That(session.Document.Metadata.Version, Is.EqualTo("0.3.0"));
            Assert.That(root.Q<Button>("module-Visibility").text, Does.Contain("1"));

            root.Q<Toggle>("appearance-track-enabled-0").value = false;
            Assert.That(session.Document.AppearanceTracks[0].Enabled, Is.False);
            Assert.That(session.Document.AppearanceTracks.Count, Is.EqualTo(1), "無効はデータを残す");
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            session.RefreshAfterUndoRedo();
            _window.CreateGUI();
            yield return null;
            Assert.That(session.Document.AppearanceTracks[0].Enabled, Is.True);

            var revision = session.Document.Revision;
            var dirty = session.IsDirty;
            root.Q<Toggle>("appearance-track-bypass-0").value = true;
            Assert.That(session.Document.Revision, Is.EqualTo(revision), "比較で外すのは保存しない");
            Assert.That(session.IsDirty, Is.EqualTo(dirty));
            Assert.That(session.Document.AppearanceTracks[0].Enabled, Is.True);

            _window.HideModule(VlatEditorModule.Visibility);
            yield return null;
            Assert.That(root.Q<Button>("module-Visibility"), Is.Null);
            Assert.That(root.Q<Label>("module-hidden-note"), Is.Not.Null, "隠したモジュールのトラックがあることを示す");
            Assert.That(session.Document.AppearanceTracks.Count, Is.EqualTo(1), "表示から外してもトラックは残る");
            Assert.That(root.Q<Toggle>("geometry-selection-toggle").style.display.value, Is.EqualTo(DisplayStyle.Flex));

            _window.ShowModule(VlatEditorModule.Visibility);
            yield return null;
            var asked = false;
            _window.ConfirmTrackDeletion = _ => { asked = true; return true; };
            Click(root.Q<Button>("appearance-track-delete-0"));
            Assert.That(asked, Is.True, "削除は確認する");
            Assert.That(session.Document.AppearanceTracks, Is.Empty);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            session.RefreshAfterUndoRedo();
            Assert.That(session.Document.AppearanceTracks.Count, Is.EqualTo(1), "削除は元に戻すで戻る");
        }

        /// <summary>
        /// v0.4では全モジュールを使えます（テクスチャ・法線と陰影・描画順序を実装）。輪郭線はShaderのプロファイルで正式対応にしたため
        /// Experimentalではありません。生のプロパティ名の輪郭線（v0.3のExperimental）は「色・マテリアル」で編集します。
        /// </summary>
        [Test]
        public void AllModules_AreImplementedAndOutlineIsFormal()
        {
            foreach (var info in VlatEditorWindow.Modules)
            {
                Assert.That(info.Implemented, Is.True, info.Label);
                Assert.That(info.Experimental, Is.False, info.Label);
            }
            var legacyOutline = new VlatAuthoringAppearanceTrack { Kind = VLat.Core.Model.AppearanceTrackKinds.Float, Property = "_OutlineWidth" };
            Assert.That(VlatEditorWindow.ModuleOf(legacyOutline), Is.EqualTo(VlatEditorModule.Material));
            var formal = new VlatAuthoringAppearanceTrack { Kind = VLat.Core.Model.AppearanceTrackKinds.Float, Semantic = VLat.Core.Model.AppearanceSemantics.OutlineWidth };
            Assert.That(VlatEditorWindow.ModuleOf(formal), Is.EqualTo(VlatEditorModule.Outline));
            var queue = new VlatAuthoringAppearanceTrack { Kind = VLat.Core.Model.AppearanceTrackKinds.RenderQueue };
            Assert.That(VlatEditorWindow.ModuleOf(queue), Is.EqualTo(VlatEditorModule.RenderState));
        }

        private IEnumerator Open()
        {
            _f = new VlatKeyformPreviewFixture(true);
            _window = VlatEditorWindow.CreateForRecoveryDirectory(Path.Combine(_f.DirectoryPath, "window"));
            _window.position = new Rect(80, 80, 1200, 820);
            _window.Show();
            yield return null;
            _window.CreateGUI();
            yield return null;
        }

        private static void Click(Button button)
        {
            Assert.That(button, Is.Not.Null);
            Assert.That(button.enabledInHierarchy, Is.True, button.name);
            using var submit = NavigationSubmitEvent.GetPooled();
            submit.target = button;
            button.SendEvent(submit);
        }
    }
}
