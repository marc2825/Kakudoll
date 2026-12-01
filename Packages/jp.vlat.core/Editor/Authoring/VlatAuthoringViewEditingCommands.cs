using System;
using System.Collections.Generic;
using VLat.Core.Validation;

namespace VLat.Editor.Authoring
{
    // v0.4の編集command（Pitchの段、textures、法線差分）。どれも1回のUndoで戻る。
    // 格子の変更はキーの並びが大きく変わるので、トラック・グループを丸ごと入れ替える（完全なsnapshotを記録する）。
    internal static partial class VlatAuthoringCommands
    {
        internal static void ReplaceAppearanceTrack(VlatAuthoringDocument document, int index, VlatAuthoringAppearanceTrack track, string undoName)
        {
            GetTrack(document, index);
            if (track == null) throw new ArgumentNullException(nameof(track));
            Record(document, undoName, complete: true);
            document.AppearanceTracks[index] = track;
            NormalizeFormatVersion(document);
            Finish(document);
        }

        internal static void ReplaceKeyformGroup(VlatAuthoringDocument document, int index, VlatAuthoringKeyformGroup group, string undoName)
        {
            RequireDocument(document);
            if (index < 0 || index >= document.KeyformGroups.Count) throw new ArgumentOutOfRangeException(nameof(index));
            if (group == null) throw new ArgumentNullException(nameof(group));
            Record(document, undoName, complete: true);
            document.KeyformGroups[index] = group;
            NormalizeFormatVersion(document);
            Finish(document);
        }

        internal static int AddTexture(VlatAuthoringDocument document, VlatAuthoringTexture texture)
        {
            RequireDocument(document);
            if (texture == null) throw new ArgumentNullException(nameof(texture));
            if (document.Layers.Count != 0 || document.Bands.Count != 0)
                throw new InvalidOperationException("v0.1文書のtexturesはこの操作では足せません。");
            Record(document, "Add Kakudoll Texture");
            document.Textures.Add(texture);
            NormalizeFormatVersion(document);
            Finish(document);
            return document.Textures.Count - 1;
        }

        // キーの法線差分を置き換える（位置差分はそのまま）。normalsは頂点番号→法線差分。0の頂点は持たない。
        internal static void SetKeyformNormals(VlatAuthoringDocument document, int groupIndex, int keyIndex,
            IReadOnlyDictionary<int, UnityEngine.Vector3> normals, string undoName)
        {
            RequireDocument(document);
            var key = document.KeyformGroups[groupIndex].Keys[keyIndex];
            Record(document, undoName, complete: true);
            var byVertex = new Dictionary<int, VlatAuthoringVertexDelta>();
            foreach (var delta in key.Deltas) byVertex[delta.VertexIndex] = delta;
            foreach (var delta in key.Deltas) delta.NormalDelta = UnityEngine.Vector3.zero;
            foreach (var pair in normals)
            {
                if (!byVertex.TryGetValue(pair.Key, out var delta))
                {
                    delta = new VlatAuthoringVertexDelta { VertexIndex = pair.Key };
                    byVertex[pair.Key] = delta;
                    key.Deltas.Add(delta);
                }
                delta.NormalDelta = pair.Value;
            }
            key.Deltas.RemoveAll(d => d.PositionDelta == UnityEngine.Vector3.zero && d.NormalDelta == UnityEngine.Vector3.zero);
            key.Deltas.Sort((a, b) => a.VertexIndex.CompareTo(b.VertexIndex));
            NormalizeFormatVersion(document);
            Finish(document);
        }

        internal static bool IsGridKeyCountAllowed(int columns, int levels) =>
            columns >= 1 && levels >= 1 && levels <= VlatValidator.MaximumPitchLevels && columns * levels <= VlatValidator.MaximumKeyformKeys;
    }
}
