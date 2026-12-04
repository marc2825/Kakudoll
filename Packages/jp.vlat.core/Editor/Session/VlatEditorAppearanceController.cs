using System;
using System.Collections.Generic;
using UnityEngine;
using VLat.Core.Model;
using VLat.Core.Validation;

namespace VLat.Editor.Authoring
{
    // 外観トラック（v0.3）の編集。どの操作も変更前に検証し、拒否した場合はDocumentを変えない。
    // 「トラックの有効・無効」は保存する設定、「モジュールの表示」と「比較用の一時無効化」はWindow側の状態で、ここでは扱わない。
    internal sealed partial class VlatEditorDocumentController
    {
        internal int AppearanceTrackCount => Document == null ? 0 : Document.AppearanceTracks.Count;

        internal VlatAuthoringAppearanceTrack GetAppearanceTrack(int index)
        {
            RequireDocument();
            if (index < 0 || index >= Document.AppearanceTracks.Count) throw new ArgumentOutOfRangeException(nameof(index));
            return Document.AppearanceTracks[index];
        }

        internal int FindAppearanceTrack(string editorIdentity)
        {
            if (Document == null || string.IsNullOrEmpty(editorIdentity)) return -1;
            for (var i = 0; i < Document.AppearanceTracks.Count; i++)
                if (Document.AppearanceTracks[i] != null && Document.AppearanceTracks[i].EditorIdentity == editorIdentity) return i;
            return -1;
        }

        // 現在の角度にキーを1つ持つトラックを作る。キーの値は中立（見た目は変わらない）から始める。
        internal int AddAppearanceTrack(string kind, GameObject avatarRoot, Renderer renderer, int materialSlot,
            string property, string blend, double keyYaw, Mesh sourceMesh = null, string semantic = null)
        {
            RequireDocument();
            if (Document.Bands.Count != 0 || Document.Layers.Count != 0)
                return RejectAppearanceIndex("$.appearanceTracks", "旧形式（v0.1）のファイルには外観トラックを足せません。新しいファイルで作ってください。");
            if (Document.AppearanceTracks.Count >= VlatValidator.MaximumAppearanceTracks)
                return RejectAppearanceIndex("$.appearanceTracks", "外観トラックは64本までです。");
            VlatAuthoringMeshBinding binding;
            try { binding = VlatKeyformBindingUtility.Capture(avatarRoot, renderer, sourceMesh, out _); }
            catch (ArgumentException exception) { return RejectAppearanceIndex("$.appearanceTracks", exception.Message); }
            var track = new VlatAuthoringAppearanceTrack
            {
                Kind = kind, MaterialSlot = materialSlot,
                Property = AppearanceTrackKinds.HasProperty(kind) && string.IsNullOrEmpty(semantic) ? property : string.Empty,
                Blend = AppearanceTrackKinds.HasProperty(kind) ? blend : string.Empty,
                Semantic = semantic,
                Name = DefaultTrackName(kind, string.IsNullOrEmpty(semantic) ? property : semantic),
            };
            var start = WrapStart(keyYaw - 45);
            track.SupportStart = start;
            track.SupportEnd = start + 90;
            var key = new VlatAuthoringAppearanceKey { Yaw = start + 45 };
            key.Value.AddRange(VlatAuthoringAppearanceTrack.NeutralValue(kind, track.Blend));
            track.Keys.Add(key);
            track.MeshBinding = FindBinding(binding);
            track.Id = "candidate";
            if (!ValidateCandidate(track, -1, binding)) return -1;
            track.Id = string.Empty;
            var index = VlatAuthoringCommands.AddAppearanceTrack(Document, track, binding);
            CommitChange("「" + track.Name + "」のトラックを足しました。");
            return index;
        }

        internal bool RemoveAppearanceTrack(int index)
        {
            var track = GetAppearanceTrack(index);
            var name = DisplayName(track);
            VlatAuthoringCommands.RemoveAppearanceTrack(Document, index);
            CommitChange("「" + name + "」のトラックを削除しました（元に戻すで戻せます）。");
            return true;
        }

        internal bool SetAppearanceTrackEnabled(int index, bool enabled)
        {
            var track = GetAppearanceTrack(index);
            if (track.Enabled == enabled) return CompleteUnchanged();
            VlatAuthoringCommands.SetAppearanceTrackEnabled(Document, index, enabled);
            CommitChange("「" + DisplayName(track) + "」を" + (enabled ? "有効" : "無効（データは残ります）") + "にしました。");
            return true;
        }

        internal bool UpdateAppearanceTrack(int index, string name, double supportStart, double supportEnd)
        {
            var track = GetAppearanceTrack(index);
            if (track.Name == (name ?? string.Empty) && track.SupportStart == supportStart && track.SupportEnd == supportEnd)
                return CompleteUnchanged();
            var candidate = Clone(track);
            candidate.Name = name ?? string.Empty;
            candidate.SupportStart = supportStart;
            candidate.SupportEnd = supportEnd;
            if (!ValidateCandidate(candidate, index, null)) return false;
            VlatAuthoringCommands.SetAppearanceTrack(Document, index, name, supportStart, supportEnd);
            CommitChange("効く範囲を変えました。");
            return true;
        }

        internal bool SetAppearanceTarget(int index, GameObject avatarRoot, Renderer renderer, int materialSlot,
            string property, string blend, Mesh sourceMesh = null)
        {
            var track = GetAppearanceTrack(index);
            VlatAuthoringMeshBinding binding = null;
            if (renderer != null)
            {
                try { binding = VlatKeyformBindingUtility.Capture(avatarRoot, renderer, sourceMesh, out _); }
                catch (ArgumentException exception) { return RejectAppearance("$.appearanceTracks[" + index + "].target", exception.Message); }
            }
            var candidate = Clone(track);
            if (binding != null) candidate.MeshBinding = FindBinding(binding);
            candidate.MaterialSlot = materialSlot;
            candidate.Property = AppearanceTrackKinds.HasProperty(track.Kind) ? property : string.Empty;
            candidate.Blend = AppearanceTrackKinds.HasProperty(track.Kind) ? blend : string.Empty;
            var neutral = VlatAuthoringAppearanceTrack.NeutralValue(track.Kind, candidate.Blend);
            foreach (var key in candidate.Keys)
                if (key.Value.Count != neutral.Length || track.Blend != candidate.Blend) { key.Value.Clear(); key.Value.AddRange(neutral); }
            if (candidate.MeshBinding == track.MeshBinding && candidate.MaterialSlot == track.MaterialSlot &&
                candidate.Property == track.Property && candidate.Blend == track.Blend) return CompleteUnchanged();
            if (!ValidateCandidate(candidate, index, binding)) return false;
            VlatAuthoringCommands.SetAppearanceTarget(Document, index, binding, materialSlot, candidate.Property, candidate.Blend);
            CommitChange("対象を変えました。");
            return true;
        }

        internal int AddAppearanceKey(int index, double yaw, IReadOnlyList<double> value, IReadOnlyList<double> overrideBase = null)
        {
            var track = GetAppearanceTrack(index);
            if (track.UsesPitch) return AddAppearanceGridColumn(index, yaw, overrideBase);
            var candidate = Clone(track);
            var key = new VlatAuthoringAppearanceKey { Yaw = yaw };
            key.Value.AddRange(value);
            candidate.Keys.Add(key);
            candidate.Keys.Sort((a, b) => a.Yaw.CompareTo(b.Yaw));
            if (!ValidateCandidate(candidate, index, null)) return -1;
            var keyIndex = VlatAuthoringCommands.AddAppearanceKey(Document, index, yaw, value);
            CommitChange(FormatYaw(yaw) + " にキーを足しました。");
            return keyIndex;
        }

        internal int UpdateAppearanceKey(int index, int keyIndex, double yaw, IReadOnlyList<double> value)
        {
            var track = GetAppearanceTrack(index);
            if (keyIndex < 0 || keyIndex >= track.Keys.Count)
            {
                RejectAppearance("$.appearanceTracks[" + index + "].keys", "選択キーが存在しません。");
                return -1;
            }
            var current = track.Keys[keyIndex];
            if (current.Yaw == yaw && SameValues(current.Value, value)) { CompleteUnchanged(); return keyIndex; }
            if (track.UsesPitch) return UpdateAppearanceGridKey(index, keyIndex, yaw, value);
            var candidate = Clone(track);
            candidate.Keys[keyIndex].Yaw = yaw;
            candidate.Keys[keyIndex].Value.Clear();
            candidate.Keys[keyIndex].Value.AddRange(value);
            candidate.Keys.Sort((a, b) => a.Yaw.CompareTo(b.Yaw));
            if (!ValidateCandidate(candidate, index, null)) return -1;
            var result = VlatAuthoringCommands.SetAppearanceKey(Document, index, keyIndex, yaw, value);
            CommitChange("キーを変えました。");
            return result;
        }

        internal bool RemoveAppearanceKey(int index, int keyIndex)
        {
            var track = GetAppearanceTrack(index);
            if (keyIndex < 0 || keyIndex >= track.Keys.Count)
                return RejectAppearance("$.appearanceTracks[" + index + "].keys", "選択キーが存在しません。");
            if (track.UsesPitch) return RemoveAppearanceGridColumn(index, keyIndex);
            if (track.Keys.Count <= 1)
                return RejectAppearance("$.appearanceTracks[" + index + "].keys", "最後のキーは消せません。要らなければトラックを削除してください。");
            VlatAuthoringCommands.RemoveAppearanceKey(Document, index, keyIndex);
            CommitChange("キーを消しました。");
            return true;
        }

        // 変更後のトラック1本と、同じ適用先の他トラックとの関係（overrideは1本、同じプロパティは同じ種類）を確かめる。
        private bool ValidateCandidate(VlatAuthoringAppearanceTrack candidate, int replacing, VlatAuthoringMeshBinding newBinding)
        {
            var path = "$.appearanceTracks[" + (replacing < 0 ? Document.AppearanceTracks.Count : replacing) + "]";
            var immutable = candidate.ToImmutable();
            var definition = VlatValidator.ValidateAppearanceTrackDefinition(immutable);
            foreach (var diagnostic in definition)
                if (diagnostic.Severity == VlatDiagnosticSeverity.Error)
                    return RejectAppearance(path + diagnostic.Path.Substring("$.appearanceTracks[0]".Length), diagnostic.Message);
            var binding = newBinding ?? (candidate.MeshBinding >= 0 && candidate.MeshBinding < Document.Metadata.MeshBindings.Count
                ? Document.Metadata.MeshBindings[candidate.MeshBinding] : null);
            if (binding == null) return RejectAppearance(path + ".target.meshBinding", "対象のRendererを設定してください。");
            if (candidate.MaterialSlot >= 0 && binding.Materials.Count != 0)
            {
                var found = false;
                foreach (var slot in binding.Materials) if (slot != null && slot.Slot == candidate.MaterialSlot) found = true;
                if (!found) return RejectAppearance(path + ".target.materialSlot", "このRendererにないMaterial slotです。");
            }
            for (var i = 0; i < Document.AppearanceTracks.Count; i++)
            {
                var other = Document.AppearanceTracks[i];
                if (i == replacing || other == null || other.MeshBinding != candidate.MeshBinding || other.MaterialSlot != candidate.MaterialSlot) continue;
                if (AppearanceTrackKinds.IsDiscrete(candidate.Kind) && other.Kind == candidate.Kind &&
                    other.Property == candidate.Property && other.Semantic == candidate.Semantic)
                    return RejectAppearance(path, candidate.Kind == AppearanceTrackKinds.Texture
                        ? "同じテクスチャを切り替えるトラックは1本までです。既存のトラックにキーを足してください。"
                        : "同じMaterialのRender Queueのトラックは1本までです。");
            }
            if (!AppearanceTrackKinds.HasProperty(candidate.Kind)) return true;
            for (var i = 0; i < Document.AppearanceTracks.Count; i++)
            {
                var other = Document.AppearanceTracks[i];
                if (i == replacing || other == null || !AppearanceTrackKinds.HasProperty(other.Kind)) continue;
                if (other.MeshBinding != candidate.MeshBinding || other.MaterialSlot != candidate.MaterialSlot ||
                    other.Property != candidate.Property || other.Semantic != candidate.Semantic) continue;
                if (other.Kind != candidate.Kind)
                    return RejectAppearance(path + ".kind", "同じプロパティを別の種類（色・数値・ベクトル）で操作するトラックがあります。");
                if (other.Blend == AppearanceBlendModes.Override && candidate.Blend == AppearanceBlendModes.Override)
                    return RejectAppearance(path + ".blend", "同じプロパティを置き換える（override）トラックは1本までです。掛ける・足すを使うか、既存のトラックを編集してください。");
            }
            return true;
        }

        private int FindBinding(VlatAuthoringMeshBinding binding)
        {
            var bindings = Document.Metadata.MeshBindings;
            for (var i = 0; i < bindings.Count; i++)
                if (bindings[i] != null && bindings[i].HierarchyPath == binding.HierarchyPath && bindings[i].MeshName == binding.MeshName)
                    return i;
            return bindings.Count;
        }

        private static VlatAuthoringAppearanceTrack Clone(VlatAuthoringAppearanceTrack track)
        {
            var copy = VlatAuthoringAppearanceTrack.FromImmutable(new AppearanceTrack(
                string.IsNullOrEmpty(track.Id) ? "candidate" : track.Id, null, track.Kind, track.Enabled,
                new AppearanceTarget(track.MeshBinding, track.MaterialSlot), track.Property, track.Blend,
                track.Interpolation, track.SupportStart, track.SupportEnd, Array.Empty<AppearanceKey>(),
                string.IsNullOrEmpty(track.Semantic) ? null : track.Semantic, track.PitchSupportStart, track.PitchSupportEnd));
            copy.Name = track.Name;
            // 1対1の置き換えなので、トラックとキーのidentityを引き継ぐ（格子の操作で選択が外れないように）。
            copy.AdoptIdentity(track.EditorIdentity);
            foreach (var key in track.Keys) copy.Keys.Add(key?.Copy(keepIdentity: true));
            return copy;
        }

        private static bool SameValues(IReadOnlyList<double> left, IReadOnlyList<double> right)
        {
            if (left.Count != right.Count) return false;
            for (var i = 0; i < left.Count; i++) if (!left[i].Equals(right[i])) return false;
            return true;
        }

        private static double WrapStart(double start)
        {
            start %= 360;
            if (start < -180) start += 360;
            if (start >= 180) start -= 360;
            return start;
        }

        internal static string DisplayName(VlatAuthoringAppearanceTrack track) =>
            string.IsNullOrEmpty(track.Name) ? track.Id : track.Name;

        private static string DefaultTrackName(string kind, string property)
        {
            switch (property)
            {
                case AppearanceSemantics.Outline: return "輪郭線の表示";
                case AppearanceSemantics.OutlineWidth: return "輪郭線の幅";
                case AppearanceSemantics.OutlineColor: return "輪郭線の色";
                case AppearanceSemantics.ShadowColor: return "影の色";
                case AppearanceSemantics.ShadingThreshold: return "陰影の境界";
                case AppearanceSemantics.ShadingSoftness: return "陰影のぼかし";
                case AppearanceSemantics.LightDirection: return "光の向き";
                case AppearanceSemantics.DepthOffset: return "深度オフセット";
                case AppearanceSemantics.MainTexture: return "主テクスチャ";
                case AppearanceSemantics.ShadowTexture: return "影テクスチャ";
                case AppearanceSemantics.EmissionTexture: return "発光テクスチャ";
                case AppearanceSemantics.NormalTexture: return "法線マップ";
            }
            switch (kind)
            {
                case AppearanceTrackKinds.Visibility: return "表示";
                case AppearanceTrackKinds.Opacity: return "不透明度";
                case AppearanceTrackKinds.RenderQueue: return "Render Queue";
                default: return property;
            }
        }

        private bool RejectAppearance(string path, string message) => RejectKeyform(path, message);

        private int RejectAppearanceIndex(string path, string message)
        {
            RejectKeyform(path, message);
            return -1;
        }
    }
}
