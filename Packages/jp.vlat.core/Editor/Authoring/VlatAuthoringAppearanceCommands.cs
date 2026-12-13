using System;
using System.Collections.Generic;
using VLat.Core.Model;
using VLat.Core.Validation;

namespace VLat.Editor.Authoring
{
    // 外観トラックの編集command。どれも1回のUndoで戻る。トラックの削除はenabled=falseとは別の操作。
    internal static partial class VlatAuthoringCommands
    {
        // 0.5 では版そのものが離散値の選び方を決める。最後のトラックを消して追加し直す間も版を保持する。
        // それ以前の版では従来どおり中身を表せる最も古い版を選ぶ。
        internal static void NormalizeFormatVersion(VlatAuthoringDocument document) =>
            document.Metadata.Version = ContentVersion(document);

        internal static string ContentVersion(VlatAuthoringDocument document)
        {
            var version = document.Metadata.Version;
            if (UsesFormat05Features(document)) return VlatValidator.ExtensibleVersion;
            if (UsesViewEditingFeatures(document)) return VlatValidator.ViewEditingVersion;
            if (document.AppearanceTracks.Count != 0) return VlatValidator.TracksVersion;
            if (document.KeyformGroups.Count != 0) return VlatValidator.KeyformVersion;
            return VlatValidator.IsKeyformCapableVersion(version) ? VlatValidator.SupportedVersion : version;
        }

        // 形式 0.5 の追加（視点の枠、拡張、vrmVersion の省略、直線の補間）を使っているか。v0.1文書は対象外。
        internal static bool UsesFormat05Features(VlatAuthoringDocument document)
        {
            if (document.Layers.Count != 0 || document.Bands.Count != 0) return false;
            var metadata = document.Metadata;
            if (metadata.Version == VlatValidator.ExtensibleVersion || metadata.HasViewFrame ||
                !string.IsNullOrEmpty(metadata.ExtensionsJson) || metadata.ExtensionsRequired.Count != 0 ||
                string.IsNullOrEmpty(metadata.VrmVersion)) return true;
            foreach (var group in document.KeyformGroups) if (group != null && ViewInterpolations.IsLinear(group.Interpolation)) return true;
            foreach (var track in document.AppearanceTracks) if (track != null && ViewInterpolations.IsLinear(track.Interpolation)) return true;
            return false;
        }

        // v0.4の機能（Pitch、texture・renderQueue・semantic、Keyformの法線差分、textures）を使っているか。v0.1文書は対象外。
        internal static bool UsesViewEditingFeatures(VlatAuthoringDocument document)
        {
            if (document.Layers.Count != 0 || document.Bands.Count != 0) return false;
            foreach (var group in document.KeyformGroups)
            {
                if (group == null) continue;
                if (group.UsesPitch || group.PitchSupportStart.HasValue) return true;
                foreach (var key in group.Keys)
                    if (key != null && (key.Pitch.HasValue || VlatAuthoringPersistence.KeyHasNormals(key))) return true;
            }
            foreach (var track in document.AppearanceTracks)
            {
                if (track == null) continue;
                if (AppearanceTrackKinds.IsV04Kind(track.Kind) || !string.IsNullOrEmpty(track.Semantic) || track.UsesPitch ||
                    track.PitchSupportStart.HasValue) return true;
                foreach (var key in track.Keys) if (key != null && key.Pitch.HasValue) return true;
            }
            return (document.KeyformGroups.Count != 0 || document.AppearanceTracks.Count != 0) && document.Textures.Count != 0;
        }

        // bindingを渡すと、同じ1回のUndoで対象Rendererのmesh bindingも用意する（nullならtrack.MeshBindingのまま）。
        internal static int AddAppearanceTrack(VlatAuthoringDocument document, VlatAuthoringAppearanceTrack track,
            VlatAuthoringMeshBinding binding = null)
        {
            RequireDocument(document);
            if (track == null) throw new ArgumentNullException(nameof(track));
            if (document.AppearanceTracks.Count >= VlatValidator.MaximumAppearanceTracks)
                throw new InvalidOperationException("外観トラックは64本までです。");
            Record(document, "Add Kakudoll Appearance Track");
            if (binding != null) track.MeshBinding = FindOrAddMeshBinding(document, binding);
            if (string.IsNullOrEmpty(track.Id)) track.Id = UniqueTrackId(document, track.Kind);
            document.AppearanceTracks.Add(track);
            NormalizeFormatVersion(document);
            Finish(document);
            return document.AppearanceTracks.Count - 1;
        }

        // 削除はデータを消す。無効化（SetAppearanceTrackEnabled）とは別で、Undoで戻せる。
        internal static void RemoveAppearanceTrack(VlatAuthoringDocument document, int index)
        {
            GetTrack(document, index);
            Record(document, "Delete Kakudoll Appearance Track");
            document.AppearanceTracks.RemoveAt(index);
            NormalizeFormatVersion(document);
            Finish(document);
        }

        internal static void SetAppearanceTrackEnabled(VlatAuthoringDocument document, int index, bool enabled)
        {
            var track = GetTrack(document, index);
            if (track.Enabled == enabled) return;
            Record(document, enabled ? "Enable Kakudoll Appearance Track" : "Disable Kakudoll Appearance Track");
            track.Enabled = enabled;
            Finish(document);
        }

        internal static void SetAppearanceTrack(VlatAuthoringDocument document, int index, string name,
            double supportStart, double supportEnd)
        {
            var track = GetTrack(document, index);
            Record(document, "Edit Kakudoll Appearance Track");
            track.Name = name ?? string.Empty;
            track.SupportStart = supportStart;
            track.SupportEnd = supportEnd;
            Finish(document);
        }

        // 対象（Renderer・slot・プロパティ・合成方法）を変える。値の成分数が変わる場合はキーの値を中立に戻す。
        internal static void SetAppearanceTarget(VlatAuthoringDocument document, int index, VlatAuthoringMeshBinding binding,
            int materialSlot, string property, string blend)
        {
            var track = GetTrack(document, index);
            Record(document, "Edit Kakudoll Appearance Target");
            var previousBlend = track.Blend;
            if (binding != null) track.MeshBinding = FindOrAddMeshBinding(document, binding);
            track.MaterialSlot = materialSlot;
            track.Property = AppearanceTrackKinds.HasProperty(track.Kind) ? property : string.Empty;
            track.Blend = AppearanceTrackKinds.HasProperty(track.Kind) ? blend : string.Empty;
            var neutral = VlatAuthoringAppearanceTrack.NeutralValue(track.Kind, track.Blend);
            foreach (var key in track.Keys)
            {
                if (key.Value.Count == neutral.Length && previousBlend == track.Blend) continue;
                key.Value.Clear();
                key.Value.AddRange(neutral);
            }
            Finish(document);
        }

        // 同じpathとMesh名のmesh bindingがあればそれを使い（Keyformと共有）、なければ追加する。呼び出し側のRecord内で使う。
        private static int FindOrAddMeshBinding(VlatAuthoringDocument document, VlatAuthoringMeshBinding binding)
        {
            var bindings = document.Metadata.MeshBindings;
            for (var i = 0; i < bindings.Count; i++)
                if (bindings[i] != null && bindings[i].HierarchyPath == binding.HierarchyPath && bindings[i].MeshName == binding.MeshName)
                    return i;
            bindings.Add(binding);
            return bindings.Count - 1;
        }

        internal static int AddAppearanceKey(VlatAuthoringDocument document, int index, double yaw, IReadOnlyList<double> value)
        {
            var track = GetTrack(document, index);
            Record(document, "Add Kakudoll Appearance Key");
            var key = new VlatAuthoringAppearanceKey { Yaw = yaw };
            key.Value.AddRange(value);
            track.Keys.Add(key);
            track.SortKeys();
            Finish(document);
            return track.Keys.IndexOf(key);
        }

        internal static void RemoveAppearanceKey(VlatAuthoringDocument document, int index, int keyIndex)
        {
            var track = GetTrack(document, index);
            if (keyIndex < 0 || keyIndex >= track.Keys.Count) throw new ArgumentOutOfRangeException(nameof(keyIndex));
            Record(document, "Remove Kakudoll Appearance Key");
            track.Keys.RemoveAt(keyIndex);
            Finish(document);
        }

        internal static int SetAppearanceKey(VlatAuthoringDocument document, int index, int keyIndex, double yaw,
            IReadOnlyList<double> value)
        {
            var track = GetTrack(document, index);
            if (keyIndex < 0 || keyIndex >= track.Keys.Count) throw new ArgumentOutOfRangeException(nameof(keyIndex));
            Record(document, "Edit Kakudoll Appearance Key");
            var key = track.Keys[keyIndex];
            key.Yaw = yaw;
            key.Value.Clear();
            key.Value.AddRange(value);
            track.SortKeys();
            Finish(document);
            return track.Keys.IndexOf(key);
        }

        private static VlatAuthoringAppearanceTrack GetTrack(VlatAuthoringDocument document, int index)
        {
            RequireDocument(document);
            if (index < 0 || index >= document.AppearanceTracks.Count || document.AppearanceTracks[index] == null)
                throw new ArgumentOutOfRangeException(nameof(index));
            return document.AppearanceTracks[index];
        }

        private static string UniqueTrackId(VlatAuthoringDocument document, string kind)
        {
            for (var n = 1; ; n++)
            {
                var id = kind + "-" + n;
                var used = false;
                foreach (var track in document.AppearanceTracks) if (track != null && track.Id == id) used = true;
                if (!used) return id;
            }
        }
    }
}
