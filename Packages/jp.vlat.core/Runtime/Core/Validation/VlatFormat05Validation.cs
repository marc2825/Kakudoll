using System;
using System.Collections.Generic;
using VLat.Core.Model;

namespace VLat.Core.Validation
{
    /// <summary>形式 0.5 の追加（拡張の入れ物、視点の枠、直線の補間、切り替えの規則、vrmVersion の省略）の検証です。</summary>
    public static partial class VlatValidator
    {
        /// <summary>
        /// 形式 0.5 の版です。0.4 の機能に加えて、拡張（<c>extensions</c>・<c>extensionsRequired</c>）、視点の枠（<c>targetAvatar.viewFrame</c>）、
        /// 直線の補間（<c>yaw-linear</c>・<c>yaw-pitch-linear</c>）を使え、<c>vrmVersion</c> を省略できます。切り替えは値ごとの重みの合計で選びます。
        /// </summary>
        public const string ExtensibleVersion = "0.5.0";

        /// <summary>視点の枠の原点の、頭部Boneからの距離の上限（m）です。</summary>
        public const double MaximumViewFrameOrigin = 1.0;

        /// <summary>この実装が意味を知っている拡張の名前です（いまは無し。extensionsRequired にあると読み込めません）。</summary>
        public static readonly IReadOnlyCollection<string> SupportedExtensions = Array.Empty<string>();

        /// <summary>v0.4 の機能（Pitch、texture・renderQueue トラックなど）を使える版か（0.4.0・0.5.0）。</summary>
        public static bool IsViewEditingCapableVersion(string version) => version == ViewEditingVersion || version == ExtensibleVersion;

        /// <summary>切り替え（texture の switch・renderQueue）を値ごとの重みの合計で選ぶ版か（0.5.0。0.4.0 までは従来の規則）。</summary>
        public static bool SumsDiscreteByValue(string version) => version == ExtensibleVersion;

        /// <summary>文書が形式 0.5 の追加を使っているか（版を決めるのに使います）。</summary>
        public static bool UsesFormat05Features(VlatDocument document)
        {
            if (document == null) return false;
            if (document.Extensions != null || document.ExtensionsRequired.Count != 0) return true;
            var avatar = document.Metadata?.TargetAvatar;
            if (avatar != null && (avatar.ViewFrame != null || avatar.VrmVersion == null)) return true;
            foreach (var group in document.KeyformGroups) if (group != null && group.UsesLinear) return true;
            var sumsByValue = SumsDiscreteByValue(document.Metadata?.Version);
            foreach (var track in document.AppearanceTracks)
                if (track != null && (track.UsesLinear || (sumsByValue && AppearanceTrackKinds.IsDiscrete(track.Kind)))) return true;
            return false;
        }

        private static void ValidateFormat05(VlatDocument document, List<VlatDiagnostic> diagnostics)
        {
            var version = document.Metadata?.Version;
            var v05 = version == ExtensibleVersion;
            var avatar = document.Metadata?.TargetAvatar;
            if (!v05)
            {
                if (document.Extensions != null || document.ExtensionsRequired.Count != 0)
                    AddError(diagnostics, "$.extensions", "extensions・extensionsRequired は version 0.5.0 でだけ使えます。");
                if (avatar?.ViewFrame != null)
                    AddError(diagnostics, "$.vlat.targetAvatar.viewFrame", "viewFrame は version 0.5.0 でだけ使えます。");
                for (var g = 0; g < document.KeyformGroups.Count; g++)
                    if (document.KeyformGroups[g] != null && document.KeyformGroups[g].UsesLinear)
                        AddError(diagnostics, "$.keyformGroups[" + Invariant(g) + "].interpolation", "yaw-linear・yaw-pitch-linear は version 0.5.0 でだけ使えます。");
                for (var t = 0; t < document.AppearanceTracks.Count; t++)
                    if (document.AppearanceTracks[t] != null && document.AppearanceTracks[t].UsesLinear)
                        AddError(diagnostics, "$.appearanceTracks[" + Invariant(t) + "].interpolation", "yaw-linear・yaw-pitch-linear は version 0.5.0 でだけ使えます。");
                return;
            }
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < document.ExtensionsRequired.Count; i++)
            {
                var name = document.ExtensionsRequired[i];
                var path = "$.extensionsRequired[" + Invariant(i) + "]";
                if (string.IsNullOrWhiteSpace(name))
                {
                    AddError(diagnostics, path, "拡張の名前は空にできません。");
                    continue;
                }
                if (!names.Add(name)) AddError(diagnostics, path, "同じ拡張の名前が重複しています: " + name);
                if (document.Extensions == null || document.Extensions.Property(name) == null)
                    AddError(diagnostics, path, "extensionsRequired の拡張は extensions にも必要です: " + name);
                if (!Contains(SupportedExtensions, name))
                    AddError(diagnostics, path, "この実装は必須の拡張 " + name + " に対応していないため、この文書を読み込めません。");
            }
            var frame = avatar?.ViewFrame;
            if (frame != null)
            {
                const string path = "$.vlat.targetAvatar.viewFrame";
                if (frame.Rotation.Count != 4 || frame.Origin.Count != 3)
                {
                    AddError(diagnostics, path, "viewFrame は rotation（4 成分）と origin（3 成分）です。");
                    return;
                }
                double norm = 0, distance = 0;
                foreach (var v in frame.Rotation)
                {
                    if (!IsFinite(v)) { AddError(diagnostics, path + ".rotation", "rotation は有限の値です。"); return; }
                    norm += v * v;
                }
                foreach (var v in frame.Origin)
                {
                    if (!IsFinite(v)) { AddError(diagnostics, path + ".origin", "origin は有限の値です。"); return; }
                    distance += v * v;
                }
                if (Math.Abs(Math.Sqrt(norm) - 1) > 1e-3)
                    AddError(diagnostics, path + ".rotation", "rotation は単位長の四元数（x, y, z, w）です。");
                if (Math.Sqrt(distance) > MaximumViewFrameOrigin)
                    AddError(diagnostics, path + ".origin", "origin は頭部Boneから 1 m 以内です。");
            }
        }

        private static bool Contains(IReadOnlyCollection<string> values, string name)
        {
            foreach (var v in values) if (string.Equals(v, name, StringComparison.Ordinal)) return true;
            return false;
        }
    }
}
