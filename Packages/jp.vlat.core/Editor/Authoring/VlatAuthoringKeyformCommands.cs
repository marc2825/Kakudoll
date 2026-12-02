using System.Collections.Generic;
using UnityEngine;
using VLat.Core.Validation;

namespace VLat.Editor.Authoring
{
    internal static partial class VlatAuthoringCommands
    {
        internal static void AddKeyformGroup(VlatAuthoringDocument document, VlatAuthoringKeyformGroup group)
        {
            Record(document, "Add Kakudoll Keyform Group");
            document.KeyformGroups.Add(group);
            NormalizeFormatVersion(document);
            Finish(document);
        }

        internal static void RemoveKeyformGroup(VlatAuthoringDocument document, int index)
        {
            Record(document, "Remove Kakudoll Keyform Group");
            document.KeyformGroups.RemoveAt(index);
            NormalizeFormatVersion(document);
            Finish(document);
        }

        internal static void SetKeyformGroup(VlatAuthoringDocument document, int groupIndex,
            string id, double supportStart, double supportEnd)
        {
            Record(document, "Edit Kakudoll Keyform Group");
            var group = document.KeyformGroups[groupIndex];
            group.Id = id;
            group.SupportStart = supportStart;
            group.SupportEnd = supportEnd;
            FinishKeyform(document);
        }

        internal static void BindKeyformGroup(VlatAuthoringDocument document, int groupIndex,
            VlatAuthoringMeshBinding binding, string topologyHash)
        {
            Record(document, "Bind Kakudoll Keyform Target");
            var group = document.KeyformGroups[groupIndex];
            if (group.MeshBinding < 0 || group.MeshBinding >= document.Metadata.MeshBindings.Count)
            {
                group.MeshBinding = document.Metadata.MeshBindings.Count;
                document.Metadata.MeshBindings.Add(binding);
            }
            else document.Metadata.MeshBindings[group.MeshBinding] = binding;
            group.TopologyHash = topologyHash;
            FinishKeyform(document);
        }

        internal static void AddKeyform(VlatAuthoringDocument document, int groupIndex, VlatAuthoringKeyform key)
        {
            Record(document, "Add Kakudoll Keyform");
            var keys = document.KeyformGroups[groupIndex].Keys;
            keys.Add(key);
            document.KeyformGroups[groupIndex].SortKeys();
            FinishKeyform(document);
        }

        internal static void RemoveKeyform(VlatAuthoringDocument document, int groupIndex, int keyIndex)
        {
            Record(document, "Remove Kakudoll Keyform");
            document.KeyformGroups[groupIndex].Keys.RemoveAt(keyIndex);
            FinishKeyform(document);
        }

        internal static void SetKeyformYaw(VlatAuthoringDocument document, int groupIndex, int keyIndex, double yaw)
        {
            Record(document, "Edit Kakudoll Keyform Yaw");
            var keys = document.KeyformGroups[groupIndex].Keys;
            keys[keyIndex].Yaw = yaw;
            document.KeyformGroups[groupIndex].SortKeys();
            FinishKeyform(document);
        }

        // 1Dの直接編集も、この一括差分commitへ接続する。頂点ごとのUndoは作らない。
        // 置き換えるのは位置差分だけ。そのキーの法線差分（v0.4）は頂点ごとに保つ（ドラッグ・BlendShapeの取り込みで法線の編集を失わない）。
        // positionsの要素が法線差分を持つときは、その値を使う。
        internal static void SetKeyformPositions(VlatAuthoringDocument document, int groupIndex, int keyIndex,
            IReadOnlyList<VlatAuthoringVertexDelta> positions, string undoName = "Import Kakudoll Keyform Positions")
        {
            var copy = new List<VlatAuthoringVertexDelta>(positions.Count);
            for (var i = 0; i < positions.Count; i++) copy.Add(positions[i].Copy());
            // 大量のList要素を入れ替える操作はUnityの差分Undo再生が極端に遅くなる。
            // 同じDocument/Unity履歴の一単位として完全snapshotを記録する。
            Record(document, undoName, complete: true);
            var key = document.KeyformGroups[groupIndex].Keys[keyIndex];
            var normals = new Dictionary<int, Vector3>();
            foreach (var delta in key.Deltas)
                if (delta != null && !delta.NormalDelta.Equals(Vector3.zero)) normals[delta.VertexIndex] = delta.NormalDelta;
            key.Deltas.Clear();
            foreach (var delta in copy)
            {
                if (normals.TryGetValue(delta.VertexIndex, out var normal))
                {
                    if (delta.NormalDelta.Equals(Vector3.zero)) delta.NormalDelta = normal;
                    normals.Remove(delta.VertexIndex);
                }
                key.Deltas.Add(delta);
            }
            // 位置差分が0になった頂点の法線差分も残す。
            foreach (var pair in normals) key.Deltas.Add(new VlatAuthoringVertexDelta { VertexIndex = pair.Key, NormalDelta = pair.Value });
            key.Deltas.Sort((a, b) => a.VertexIndex.CompareTo(b.VertexIndex));
            FinishKeyform(document);
        }

        // Keyformのcommandの終わり: 版を中身から決め直してから確定する（法線差分・Pitchの有無で0.2.0と0.4.0が変わる）。
        private static void FinishKeyform(VlatAuthoringDocument document)
        {
            NormalizeFormatVersion(document);
            Finish(document);
        }
    }
}
