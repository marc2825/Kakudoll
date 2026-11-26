using System;
using System.Collections.Generic;
using VLat.Core.Model;

namespace VLat.Core.Validation
{
    /// <summary>外観トラック（v0.3）の構造を検証します。</summary>
    public static partial class VlatValidator
    {
        /// <summary>外観トラックを含むドキュメントのバージョンです。形状だけの文書は従来どおり0.2.0です。</summary>
        public const string TracksVersion = "0.3.0";

        /// <summary>1ドキュメントの外観トラック数の上限です。</summary>
        public const int MaximumAppearanceTracks = 64;

        /// <summary>Keyform拡張を使える版かどうか（0.2.0または0.3.0）。</summary>
        public static bool IsKeyformCapableVersion(string version) =>
            version == KeyformVersion || version == TracksVersion;

        private static void ValidateAppearanceTracks(VlatDocument document, List<VlatDiagnostic> diagnostics)
        {
            if (document.AppearanceTracks.Count == 0) return;
            const string path = "$.appearanceTracks";
            if (document.Metadata?.Version != TracksVersion)
                AddError(diagnostics, path, "外観トラックにはversion 0.3.0が必要です。");
            if (document.Layers.Count != 0 || document.AngleBands.Count != 0 || document.Textures.Count != 0)
                AddError(diagnostics, path, "外観トラックは旧形式のLayer/AngleBand/Textureと同じ文書に入れられません。");
            if (document.AppearanceTracks.Count > MaximumAppearanceTracks)
                AddError(diagnostics, path, "外観トラックは64本までです。");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var overrides = new HashSet<string>(StringComparer.Ordinal);
            var propertyKinds = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < document.AppearanceTracks.Count; i++)
            {
                var track = document.AppearanceTracks[i];
                var p = path + "[" + Invariant(i) + "]";
                ValidateAppearanceTrackDefinition(track, p, diagnostics);
                if (track == null) continue;
                if (!string.IsNullOrWhiteSpace(track.Id) && !ids.Add(track.Id))
                    AddError(diagnostics, p + ".id", "トラックのidが重複しています。");
                if (track.Target == null) continue;
                if (TryGetMeshBinding(document, track.Target.MeshBinding, p + ".target", diagnostics, out var binding) &&
                    track.Target.MaterialSlot >= 0 && binding.Materials.Count != 0)
                {
                    var found = false;
                    foreach (var slot in binding.Materials) if (slot != null && slot.Slot == track.Target.MaterialSlot) found = true;
                    if (!found) AddError(diagnostics, p + ".target.materialSlot", "meshBindingにないMaterial slotです。");
                }
                if (AppearanceTrackKinds.HasProperty(track.Kind) && track.Blend == AppearanceBlendModes.Override &&
                    !overrides.Add(track.Kind + "|" + track.Target.MeshBinding + "|" + track.Target.MaterialSlot + "|" + track.Property))
                    AddError(diagnostics, p + ".blend", "同じ適用先（Renderer・slot・プロパティ）にoverrideトラックは1本までです。");
                if (AppearanceTrackKinds.HasProperty(track.Kind) && track.Property != null)
                {
                    var key = track.Target.MeshBinding + "|" + track.Target.MaterialSlot + "|" + track.Property;
                    if (propertyKinds.TryGetValue(key, out var kind) && kind != track.Kind)
                        AddError(diagnostics, p + ".kind", "同じプロパティを別の種類（color・float・vector）で操作できません。");
                    else propertyKinds[key] = track.Kind;
                }
            }
        }

        /// <summary>外観トラック1本の定義を検証します（参照先の存在はドキュメント検証で確認します）。</summary>
        public static IReadOnlyList<VlatDiagnostic> ValidateAppearanceTrackDefinition(AppearanceTrack track)
        {
            var diagnostics = new List<VlatDiagnostic>();
            ValidateAppearanceTrackDefinition(track, "$.appearanceTracks[0]", diagnostics);
            return diagnostics.AsReadOnly();
        }

        private static void ValidateAppearanceTrackDefinition(AppearanceTrack track, string path, List<VlatDiagnostic> diagnostics)
        {
            if (track == null)
            {
                AddError(diagnostics, path, "外観トラックはnullにできません。");
                return;
            }
            if (string.IsNullOrWhiteSpace(track.Id)) AddError(diagnostics, path + ".id", "idは必須です。");
            if (track.Name != null && track.Name.Length > 256) AddError(diagnostics, path + ".name", "nameは256文字以内です。");
            var components = AppearanceTrackKinds.Components(track.Kind);
            if (components == 0)
                AddError(diagnostics, path + ".kind", "kindはvisibility・opacity・color・float・vectorのいずれかです。");
            if (track.Target == null) AddError(diagnostics, path + ".target", "targetは必須です。");
            else
            {
                if (track.Target.MeshBinding < 0) AddError(diagnostics, path + ".target.meshBinding", "meshBindingは非負です。");
                if (track.Target.MaterialSlot < -1 || (track.Target.MaterialSlot == -1 && track.Kind != AppearanceTrackKinds.Visibility))
                    AddError(diagnostics, path + ".target.materialSlot", "materialSlotは0以上です（-1はvisibilityのRenderer全体だけ）。");
            }
            if (AppearanceTrackKinds.HasProperty(track.Kind))
            {
                if (!IsPropertyName(track.Property))
                    AddError(diagnostics, path + ".property", "propertyは空白・制御文字を含まない1〜128文字の名前です。");
                if (track.Blend != AppearanceBlendModes.Override && track.Blend != AppearanceBlendModes.Multiply &&
                    track.Blend != AppearanceBlendModes.Add)
                    AddError(diagnostics, path + ".blend", "blendはoverride・multiply・addのいずれかです。");
            }
            else if (components != 0)
            {
                if (track.Property != null) AddError(diagnostics, path + ".property", track.Kind + "にpropertyは指定できません。");
                if (track.Blend != null) AddError(diagnostics, path + ".blend", track.Kind + "にblendは指定できません。");
            }
            if (track.Interpolation != "yaw-smoothstep")
                AddError(diagnostics, path + ".interpolation", "yaw-smoothstep以外は未対応です。");
            if (!IsFinite(track.SupportStart) || track.SupportStart < -180 || track.SupportStart >= 180 ||
                !IsFinite(track.SupportEnd) || track.SupportEnd <= track.SupportStart || track.SupportEnd - track.SupportStart >= 360)
                AddError(diagnostics, path, "支持開始は[-180,180)、支持幅は(0,360)度です。");
            if (track.Keys.Count < 1 || track.Keys.Count > MaximumKeyformKeys)
                AddError(diagnostics, path + ".keys", "キー数は1〜16です。");
            var previous = track.SupportStart;
            for (var k = 0; k < track.Keys.Count; k++)
            {
                var key = track.Keys[k];
                var kp = path + ".keys[" + Invariant(k) + "]";
                if (key == null || !IsFinite(key.Yaw) || key.Yaw <= previous || key.Yaw >= track.SupportEnd)
                    AddError(diagnostics, kp, "キーは支持区間の内側に、重複なしのYaw昇順で配置してください。");
                if (key == null) continue;
                previous = key.Yaw;
                if (components != 0 && key.Value.Count != components)
                {
                    AddError(diagnostics, kp + ".value", track.Kind + "の値は" + Invariant(components) + "成分です。");
                    continue;
                }
                for (var c = 0; c < key.Value.Count; c++)
                {
                    var v = key.Value[c];
                    if (!IsFinite(v) || Math.Abs(v) > 1e6) AddError(diagnostics, kp + ".value", "値は絶対値1e6以下の有限値です。");
                    else if (track.Kind == AppearanceTrackKinds.Visibility && v != 0 && v != 1)
                        AddError(diagnostics, kp + ".value", "visibilityの値は0（非表示）か1（表示）です。");
                    else if (track.Kind == AppearanceTrackKinds.Opacity && (v < 0 || v > 1))
                        AddError(diagnostics, kp + ".value", "opacityの値は0〜1です。");
                }
            }
        }

        private static bool IsPropertyName(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 128) return false;
            foreach (var c in value) if (char.IsWhiteSpace(c) || char.IsControl(c)) return false;
            return true;
        }
    }
}
