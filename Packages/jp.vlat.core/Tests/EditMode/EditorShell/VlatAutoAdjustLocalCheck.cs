using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UniVRM10;
using UnityEditor;
using UnityEngine;
using VLat.Editor.Authoring;
using VLat.Runtime;
using Object = UnityEngine.Object;

namespace VLat.Tests.Edit
{
    /// <summary>明示されたローカル Prefab の複製で、顔の投影から Undo までを確認します。</summary>
    public static class VlatAutoAdjustLocalCheck
    {
        /// <summary>専用プロジェクトの -executeMethod 用。通常テストではアセットを検索しません。</summary>
        public static void Run()
        {
            var args = Environment.GetCommandLineArgs();
            var at = Array.IndexOf(args, "-kdPrefabs");
            if (!Application.isBatchMode || at < 0 || at + 1 >= args.Length)
                throw new ArgumentException("隔離したプロジェクトで -batchmode と -kdPrefabs を指定してください。");
            var paths = args[at + 1].Split(';');
            var failures = 0;
            for (var i = 0; i < paths.Length; i++)
            {
                foreach (var view in new[] { Vector2.zero, new Vector2(45, 15), new Vector2(-55, -12) })
                {
                    try { Check(paths[i], i + 1, view); }
                    catch (Exception ex)
                    {
                        failures++;
                        Debug.LogError($"[AutoAdjust] {i + 1} {view} FAIL {ex}");
                    }
                }
            }
            if (failures != 0) throw new InvalidOperationException("自動調整の失敗件数 " + failures);
        }

        private static void Check(string path, int id, Vector2 view)
        {
            if (!path.StartsWith("Assets/", StringComparison.Ordinal) || path.Contains("..") ||
                !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Assets 内の Prefab を指定してください。");
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null) throw new ArgumentException("Prefab が見つかりません。");
            var root = Object.Instantiate(prefab);
            var temp = Path.Combine(Path.GetTempPath(), "KakudollAuto-" + Guid.NewGuid().ToString("N"));
            try
            {
                var head = root.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
                var face = root.GetComponentsInChildren<SkinnedMeshRenderer>()
                    .Where(r => r.enabled && r.sharedMesh != null && r.sharedMesh.isReadable && r.bones.Contains(head))
                    .OrderByDescending(r => r.sharedMesh.blendShapeCount).First();
                var source = face.sharedMesh;
                var hash = PositionHashUtility.Calculate(source);
                foreach (var renderer in root.GetComponentsInChildren<Renderer>()) renderer.enabled = renderer == face;
                // VRM のファイル変換をせず、表示用の頭部参照だけを一時的に補う。
                var avatar = root.AddComponent<Vrm10Instance>();
                var humanoid = new SerializedObject(avatar.Humanoid);
                humanoid.FindProperty("m_Head").objectReferenceValue = head;
                humanoid.ApplyModifiedPropertiesWithoutUndo();
                using var session = new VlatEditorDocumentController(new VlatRecoveryStore(temp));
                session.NewDocument(VlatCloseDecision.Discard);
                Assert.That(session.AddKeyformGroup(), Is.True);
                Assert.That(session.BindKeyformTarget(0, root, face), Is.True, session.LastMessage);
                session.SelectKeyform(0, 0);
                using var preview = new VlatPreviewController();
                preview.AdoptAvatar(avatar, "isolated.vrm");
                preview.ResizeView(VlatPreviewView.Main, 512, 512, 1);
                preview.GetViewState(VlatPreviewView.Main).SetFramingDistance(.85f);
                preview.SetDocument(session.Document);
                preview.SetKeyformGroupSelection(0);
                preview.SetKeyformEditingSelection(session);
                preview.SetGeometrySelectionEnabled(true);
                var index = Enumerable.Range(0, preview.VertexTargets.Count).Single(i => preview.VertexTargets[i].Renderer == face);
                preview.SetVertexSelectionTarget(index);
                preview.SetVertexVisibilityMode(VlatVertexVisibilityMode.SelectThrough);
                preview.SetVertexSelectionTool(VlatVertexSelectionTool.Rectangle);
                preview.SetAngles(VlatPreviewView.Main, view.x, view.y);
                Assert.That(preview.RenderIfNeeded(), Is.True, preview.DiagnosticSummary);
                preview.BeginVertexSelection(Vector2.zero, VlatVertexSelectionOperation.Replace);
                preview.EndVertexSelection(Vector2.one * 512);
                Assert.That(preview.VertexSelection.SelectedCount, Is.GreaterThan(0));
                preview.SetKeyformDragEnabled(true);
                preview.RenderIfNeeded();
                var original = session.ContentFingerprint;
                Undo.ClearAll();
                using var edit = preview.BeginAutoAdjustment();
                var intent = view.x == 0 ? new VlatAdjustmentIntent(-5, 0, 0, 0, 0)
                    : view.x > 0 ? new VlatAdjustmentIntent(0, 0, -8, 0, 0)
                    : new VlatAdjustmentIntent(0, -4, 0, 2, 0);
                edit.Propose(intent, 1);
                var target = edit.Candidate;
                edit.Fit(target, 1);
                var count = edit.Changed;
                var before = edit.Before;
                var after = edit.After;
                var strength = edit.Strength;
                Assert.That(after, Is.GreaterThan(before));
                Assert.That(session.ContentFingerprint, Is.EqualTo(original));
                edit.Apply();
                Assert.That(session.ContentFingerprint, Is.Not.EqualTo(original));
                Undo.PerformUndo(); session.RefreshAfterUndoRedo();
                Assert.That(session.ContentFingerprint, Is.EqualTo(original));
                Assert.That(PositionHashUtility.Calculate(source), Is.EqualTo(hash));
                Debug.Log($"[AutoAdjust] {id} {view} PASS changed={count} IoU={before:F5}->{after:F5} strength={strength:F4}");
            }
            finally
            {
                if (root != null) Object.DestroyImmediate(root);
                if (Directory.Exists(temp)) Directory.Delete(temp, true);
                Undo.ClearAll();
            }
        }
    }
}
