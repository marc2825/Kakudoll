using System;
using System.Collections.Generic;
using VLat.Core.Evaluation;
using VLat.Core.Model;

namespace VLat.Core.Validation
{
    /// <summary>外観トラック（v0.3・v0.4）と視点空間のキー配置を検証します。</summary>
    public static partial class VlatValidator
    {
        /// <summary>外観トラックを含むドキュメントのバージョンです。形状だけの文書は従来どおり0.2.0です。</summary>
        public const string TracksVersion = "0.3.0";

        /// <summary>
        /// v0.4の機能（Pitch、texture・renderQueueトラック、意味で指定するトラック、Keyformの法線差分、textures配列）を使う文書のバージョンです。
        /// </summary>
        public const string ViewEditingVersion = "0.4.0";

        /// <summary>1ドキュメントの外観トラック数の上限です。</summary>
        public const int MaximumAppearanceTracks = 64;

        /// <summary>格子（yaw-pitch-smoothstep）のPitchの段の上限です。</summary>
        public const int MaximumPitchLevels = 4;

        /// <summary>renderQueueトラックのオフセットの絶対値の上限です。</summary>
        public const int MaximumRenderQueueOffset = 5000;

        /// <summary>深度オフセット（render.depthOffset）の絶対値の上限（m）です。</summary>
        public const double MaximumDepthOffset = 1.0;

        /// <summary>Keyform拡張を使える版かどうか（0.2.0・0.3.0・0.4.0）。</summary>
        public static bool IsKeyformCapableVersion(string version) =>
            version == KeyformVersion || version == TracksVersion || version == ViewEditingVersion;

        /// <summary>外観トラックを使える版かどうか（0.3.0・0.4.0）。</summary>
        public static bool IsTracksCapableVersion(string version) => version == TracksVersion || version == ViewEditingVersion;

        /// <summary>文書がv0.4の機能を使っているかどうか（版を決めるのに使います）。</summary>
        public static bool UsesViewEditingFeatures(VlatDocument document)
        {
            if (document == null) return false;
            foreach (var group in document.KeyformGroups)
            {
                if (group == null) continue;
                if (group.Interpolation == ViewInterpolations.YawPitch || group.PitchSupportStart.HasValue || group.PitchSupportEnd.HasValue) return true;
                foreach (var key in group.Keys) if (key?.Delta?.Normals != null || key?.Pitch != null) return true;
            }
            foreach (var track in document.AppearanceTracks)
                if (track != null && (AppearanceTrackKinds.IsV04Kind(track.Kind) || track.Semantic != null ||
                    track.Interpolation == ViewInterpolations.YawPitch || track.PitchSupportStart.HasValue || track.PitchSupportEnd.HasValue))
                    return true;
                else if (track != null)
                    foreach (var key in track.Keys) if (key?.Pitch != null) return true;
            return (document.KeyformGroups.Count != 0 || document.AppearanceTracks.Count != 0) && document.Textures.Count != 0;
        }

        private static void ValidateAppearanceTracks(VlatDocument document, List<VlatDiagnostic> diagnostics)
        {
            var version = document.Metadata?.Version;
            if (version == ViewEditingVersion)
            {
                if (document.Layers.Count != 0 || document.AngleBands.Count != 0)
                    AddError(diagnostics, "$.layers", "version 0.4.0の文書に旧形式のLayer/AngleBandは入れられません。");
                var usesTextures = false;
                foreach (var track in document.AppearanceTracks) if (track?.Kind == AppearanceTrackKinds.Texture) usesTextures = true;
                if (document.Textures.Count != 0 && !usesTextures)
                    AddWarning(diagnostics, "$.textures", "どのtextureトラックも使っていないtexturesがあります。");
            }
            else if (UsesViewEditingFeatures(document) && (IsKeyformCapableVersion(version)))
                AddError(diagnostics, "$.vlat.version", "Pitch・texture/renderQueueトラック・意味（semantic）・法線差分・texturesにはversion 0.4.0が必要です。");
            if (document.AppearanceTracks.Count == 0) return;
            const string path = "$.appearanceTracks";
            if (!IsTracksCapableVersion(version))
                AddError(diagnostics, path, "外観トラックにはversion 0.3.0（v0.4の機能を使うときは0.4.0）が必要です。");
            if (version != ViewEditingVersion && (document.Layers.Count != 0 || document.AngleBands.Count != 0 || document.Textures.Count != 0))
                AddError(diagnostics, path, "外観トラックは旧形式のLayer/AngleBand/Textureと同じ文書に入れられません。");
            if (document.AppearanceTracks.Count > MaximumAppearanceTracks)
                AddError(diagnostics, path, "外観トラックは64本までです。");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var overrides = new HashSet<string>(StringComparer.Ordinal);
            var discrete = new HashSet<string>(StringComparer.Ordinal);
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
                var targetKey = track.Kind + "|" + track.Target.MeshBinding + "|" + track.Target.MaterialSlot + "|" +
                    (track.Property ?? string.Empty) + "|" + (track.Semantic ?? string.Empty);
                if (AppearanceTrackKinds.HasProperty(track.Kind) && track.Blend == AppearanceBlendModes.Override && !overrides.Add(targetKey))
                    AddError(diagnostics, p + ".blend", "同じ適用先（Renderer・slot・プロパティ）にoverrideトラックは1本までです。");
                if (AppearanceTrackKinds.IsDiscrete(track.Kind) && !discrete.Add(targetKey))
                    AddError(diagnostics, p, "同じ適用先にtexture・renderQueueトラックは1本までです。");
                if (AppearanceTrackKinds.HasProperty(track.Kind) && track.Property != null)
                {
                    var key = track.Target.MeshBinding + "|" + track.Target.MaterialSlot + "|" + track.Property;
                    if (propertyKinds.TryGetValue(key, out var kind) && kind != track.Kind)
                        AddError(diagnostics, p + ".kind", "同じプロパティを別の種類（color・float・vector・texture）で操作できません。");
                    else propertyKinds[key] = track.Kind;
                }
                if (track.Kind == AppearanceTrackKinds.Texture)
                    for (var k = 0; k < track.Keys.Count; k++)
                    {
                        var key = track.Keys[k];
                        if (key == null || key.Value.Count != 1) continue;
                        var v = key.Value[0];
                        if (v >= document.Textures.Count && IsFinite(v))
                            AddError(diagnostics, p + ".keys[" + Invariant(k) + "].value", "texturesにない番号です。");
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
                AddError(diagnostics, path + ".kind", "kindはvisibility・opacity・color・float・vector・texture・renderQueueのいずれかです。");
            if (track.Target == null) AddError(diagnostics, path + ".target", "targetは必須です。");
            else
            {
                if (track.Target.MeshBinding < 0) AddError(diagnostics, path + ".target.meshBinding", "meshBindingは非負です。");
                if (track.Target.MaterialSlot < -1 || (track.Target.MaterialSlot == -1 &&
                    (track.Kind != AppearanceTrackKinds.Visibility || track.Semantic != null)))
                    AddError(diagnostics, path + ".target.materialSlot", "materialSlotは0以上です（-1はvisibilityのRenderer全体だけ）。");
            }
            ValidateTrackTarget(track, path, diagnostics);
            var yaws = new List<double>();
            var pitches = new List<double?>();
            foreach (var key in track.Keys)
            {
                yaws.Add(key == null ? double.NaN : key.Yaw);
                pitches.Add(key?.Pitch);
            }
            ValidateViewKeys(track.Interpolation, track.SupportStart, track.SupportEnd, track.PitchSupportStart, track.PitchSupportEnd,
                yaws, pitches, path, diagnostics);
            for (var k = 0; k < track.Keys.Count; k++)
            {
                var key = track.Keys[k];
                var kp = path + ".keys[" + Invariant(k) + "]";
                if (key == null) continue;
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
                    else if (track.Kind == AppearanceTrackKinds.Texture && (v != Math.Floor(v) || v < -1))
                        AddError(diagnostics, kp + ".value", "textureの値はtexturesの番号（0以上の整数、-1は元のテクスチャ）です。");
                    else if (track.Kind == AppearanceTrackKinds.RenderQueue &&
                        (v != Math.Floor(v) || Math.Abs(v) > MaximumRenderQueueOffset))
                        AddError(diagnostics, kp + ".value", "renderQueueの値は絶対値5000以下の整数です。");
                    else if (track.Semantic == AppearanceSemantics.OutlineWidth && track.Blend != AppearanceBlendModes.Add && v < 0)
                        AddError(diagnostics, kp + ".value", "輪郭線の幅（override・multiply）は0以上です。");
                    else if (track.Semantic == AppearanceSemantics.DepthOffset && Math.Abs(v) > MaximumDepthOffset)
                        AddError(diagnostics, kp + ".value", "深度オフセットは絶対値1 m以下です。");
                }
            }
        }

        // property・semantic・blendの組み合わせ。
        private static void ValidateTrackTarget(AppearanceTrack track, string path, List<VlatDiagnostic> diagnostics)
        {
            if (AppearanceTrackKinds.Components(track.Kind) == 0) return;
            if (track.Semantic != null)
            {
                var kind = AppearanceSemantics.KindOf(track.Semantic);
                if (kind == null) AddError(diagnostics, path + ".semantic", "未知のsemanticです: " + track.Semantic);
                else if (kind != track.Kind) AddError(diagnostics, path + ".semantic", track.Semantic + "は" + kind + "トラックで使います。");
                if (track.Property != null) AddError(diagnostics, path + ".property", "propertyとsemanticは同時に指定できません。");
            }
            var needsTarget = AppearanceTrackKinds.HasProperty(track.Kind);
            if (needsTarget && track.Semantic == null && !IsPropertyName(track.Property))
                AddError(diagnostics, path + ".property", "propertyは空白・制御文字を含まない1〜128文字の名前です（またはsemanticを指定します）。");
            if (!needsTarget && track.Property != null)
                AddError(diagnostics, path + ".property", track.Kind + "にpropertyは指定できません。");
            if (track.Kind == AppearanceTrackKinds.Texture)
            {
                if (track.Blend != AppearanceBlendModes.Switch && track.Blend != AppearanceBlendModes.Crossfade)
                    AddError(diagnostics, path + ".blend", "textureのblendはswitch・crossfadeのいずれかです。");
            }
            else if (needsTarget)
            {
                if (track.Blend != AppearanceBlendModes.Override && track.Blend != AppearanceBlendModes.Multiply &&
                    track.Blend != AppearanceBlendModes.Add)
                    AddError(diagnostics, path + ".blend", "blendはoverride・multiply・addのいずれかです。");
            }
            else if (track.Blend != null) AddError(diagnostics, path + ".blend", track.Kind + "にblendは指定できません。");
            if (!needsTarget && track.Semantic != null && track.Kind != AppearanceTrackKinds.Visibility)
                AddError(diagnostics, path + ".semantic", track.Kind + "にsemanticは指定できません。");
        }

        /// <summary>
        /// 視点空間のキー配置（Keyformと外観トラックで共通）を検証します。Yawだけ（yaw-smoothstep）か、v0.4の格子（yaw-pitch-smoothstep）。
        /// </summary>
        internal static void ValidateViewKeys(string interpolation, double supportStart, double supportEnd,
            double? pitchStart, double? pitchEnd, IReadOnlyList<double> yaws, IReadOnlyList<double?> pitches,
            string path, List<VlatDiagnostic> diagnostics)
        {
            var grid = interpolation == ViewInterpolations.YawPitch;
            if (!grid && interpolation != ViewInterpolations.Yaw)
                AddError(diagnostics, path + ".interpolation", "interpolationはyaw-smoothstepかyaw-pitch-smoothstepです。");
            if (!IsFinite(supportStart) || supportStart < -180 || supportStart >= 180 ||
                !IsFinite(supportEnd) || supportEnd <= supportStart || supportEnd - supportStart >= 360)
                AddError(diagnostics, path, "支持開始は[-180,180)、支持幅は(0,360)度です。");
            if (yaws.Count < 1 || yaws.Count > MaximumKeyformKeys)
            {
                AddError(diagnostics, path + ".keys", "キー数は1〜16です。");
                return;
            }
            if (!grid)
            {
                if (pitchStart.HasValue || pitchEnd.HasValue)
                    AddError(diagnostics, path, "Pitchの支持区間はyaw-pitch-smoothstepでだけ指定できます。");
                var previous = supportStart;
                for (var k = 0; k < yaws.Count; k++)
                {
                    var kp = path + ".keys[" + Invariant(k) + "]";
                    if (pitches[k].HasValue) AddError(diagnostics, kp + ".pitch", "pitchはyaw-pitch-smoothstepでだけ指定できます。");
                    if (!IsFinite(yaws[k]) || yaws[k] <= previous || yaws[k] >= supportEnd)
                        AddError(diagnostics, kp, "キーは支持区間の内側に、重複なしのYaw昇順で配置してください。");
                    if (IsFinite(yaws[k])) previous = yaws[k];
                }
                return;
            }
            if (!pitchStart.HasValue || !pitchEnd.HasValue || !IsFinite(pitchStart.Value) || !IsFinite(pitchEnd.Value) ||
                pitchStart.Value < -90 || pitchEnd.Value > 90 || pitchEnd.Value <= pitchStart.Value)
            {
                AddError(diagnostics, path, "yaw-pitch-smoothstepにはpitchSupportStart < pitchSupportEnd（-90〜90度）が必要です。");
                return;
            }
            foreach (var pitch in pitches)
                if (!pitch.HasValue || !IsFinite(pitch.Value))
                {
                    AddError(diagnostics, path + ".keys", "yaw-pitch-smoothstepの全キーにpitchが必要です。");
                    return;
                }
            var columns = ViewKeyGrids.YawColumns(pitches);
            if (yaws.Count % columns != 0)
            {
                AddError(diagnostics, path + ".keys", "キーはPitchの段ごとに同じ数のYawを持つ格子にしてください。");
                return;
            }
            var rows = yaws.Count / columns;
            if (rows > MaximumPitchLevels) AddError(diagnostics, path + ".keys", "Pitchの段は4つまでです。");
            var previousPitch = pitchStart.Value;
            for (var j = 0; j < rows; j++)
            {
                var rowPitch = pitches[j * columns].Value;
                if (rowPitch <= previousPitch || rowPitch >= pitchEnd.Value)
                    AddError(diagnostics, path + ".keys[" + Invariant(j * columns) + "].pitch",
                        "Pitchの段はPitchの支持区間の内側に、重複なしの昇順で並べてください。");
                previousPitch = rowPitch;
                var previous = supportStart;
                for (var i = 0; i < columns; i++)
                {
                    var k = j * columns + i;
                    var kp = path + ".keys[" + Invariant(k) + "]";
                    if (pitches[k].Value != rowPitch)
                        AddError(diagnostics, kp + ".pitch", "同じ段のキーは同じPitchです（キーは段ごとにYaw昇順で並べます）。");
                    if (!IsFinite(yaws[k]) || yaws[k] <= previous || yaws[k] >= supportEnd)
                        AddError(diagnostics, kp, "各段のキーは支持区間の内側に、重複なしのYaw昇順で配置してください。");
                    if (j > 0 && yaws[k] != yaws[i])
                        AddError(diagnostics, kp + ".yaw", "すべての段は同じYawの列を持ちます。");
                    if (IsFinite(yaws[k])) previous = yaws[k];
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
