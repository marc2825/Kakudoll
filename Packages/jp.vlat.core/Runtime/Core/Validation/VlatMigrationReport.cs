using System;
using System.Collections.Generic;
using System.Globalization;
using VLat.Core.Evaluation;
using VLat.Core.Model;

namespace VLat.Core.Validation
{
    /// <summary>v0.1の項目をv0.4（Keyform＋外観トラック）で表したときの再現度です。</summary>
    public enum VlatMigrationLevel
    {
        /// <summary>同じ結果になります。</summary>
        Exact,

        /// <summary>近い結果になります（差の大きさを示します）。</summary>
        Approximate,

        /// <summary>表せますが、結果が違います（ヒステリシス、全周の帯、優先度の競合など）。</summary>
        Different,

        /// <summary>v0.4では表せません（v0.1のまま使います）。</summary>
        Impossible,
    }

    /// <summary>移行の見通し1件です。</summary>
    public sealed class VlatMigrationItem
    {
        /// <summary>見通しを生成します。</summary>
        /// <param name="path">対象のJSON Path。</param>
        /// <param name="level">再現度。</param>
        /// <param name="message">利用者向けの説明。</param>
        public VlatMigrationItem(string path, VlatMigrationLevel level, string message)
        {
            Path = path;
            Level = level;
            Message = message;
        }

        /// <summary>対象のJSON Path。</summary>
        public string Path { get; }

        /// <summary>再現度。</summary>
        public VlatMigrationLevel Level { get; }

        /// <summary>利用者向けの説明。</summary>
        public string Message { get; }
    }

    /// <summary>
    /// v0.1文書をv0.4（Keyform＋外観トラック）へ移したときの見通しを、変換せずに報告します。
    /// 既存形式の自動的・不可逆的な変換はしません。v0.1文書はVlatApplierでそのまま使えます。
    /// </summary>
    public static class VlatMigrationReport
    {
        /// <summary>v0.1の帯のfeather（smootherstep）とv0.3のyaw-smoothstepの重みの最大差です。</summary>
        public static readonly double FeatherShapeDifference = MaximumShapeDifference();

        /// <summary>v0.1文書の各Layer・Modifierについて、v0.4での再現度を返します。</summary>
        /// <param name="document">検証済みのv0.1文書。</param>
        /// <returns>項目ごとの見通し。</returns>
        public static IReadOnlyList<VlatMigrationItem> Analyze(VlatDocument document)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            var items = new List<VlatMigrationItem>();
            var bands = new Dictionary<string, AngleBand>(StringComparer.Ordinal);
            foreach (var band in document.AngleBands) if (band?.Id != null) bands[band.Id] = band;
            var targets = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var l = 0; l < document.Layers.Count; l++)
            {
                var layer = document.Layers[l];
                if (layer == null) continue;
                var layerPath = "$.layers[" + Invariant(l) + "]";
                bands.TryGetValue(layer.BandId ?? string.Empty, out var band);
                var bandLevel = BandLevel(band, out var bandMessage);
                for (var m = 0; m < layer.Modifiers.Count; m++)
                {
                    var modifier = layer.Modifiers[m];
                    var path = layerPath + ".modifiers[" + Invariant(m) + "]";
                    var level = ModifierLevel(modifier, out var message);
                    if (level != VlatMigrationLevel.Impossible && bandLevel > level)
                    {
                        level = bandLevel;
                        message += " " + bandMessage;
                    }
                    else if (level != VlatMigrationLevel.Impossible && bandLevel == VlatMigrationLevel.Approximate)
                        message += " " + bandMessage;
                    var key = TargetKey(modifier);
                    if (key != null)
                    {
                        targets.TryGetValue(key, out var count);
                        targets[key] = count + 1;
                        if (count == 1)
                            items.Add(new VlatMigrationItem(path, VlatMigrationLevel.Different,
                                "同じ対象に複数のLayerがあります。v0.1の優先度（priority）と切り替えの規則は、v0.4の「override 1本 → multiplyの積 → addの和」（texture・renderQueueは1本）と違います。"));
                    }
                    if (!layer.Enabled) message += " Layerは無効（v0.4でもenabled=falseとして残せます）。";
                    items.Add(new VlatMigrationItem(path, level, message.Trim()));
                }
            }
            return items.AsReadOnly();
        }

        /// <summary>再現度ごとの件数を返します（Exact, Approximate, Different, Impossibleの順）。</summary>
        /// <param name="items">見通し。</param>
        /// <returns>4要素の配列。</returns>
        public static int[] Count(IReadOnlyList<VlatMigrationItem> items)
        {
            var counts = new int[4];
            foreach (var item in items) counts[(int)item.Level]++;
            return counts;
        }

        private static VlatMigrationLevel BandLevel(AngleBand band, out string message)
        {
            if (band == null)
            {
                message = "帯（AngleBand）が見つかりません。";
                return VlatMigrationLevel.Impossible;
            }
            if (band.Yaw.Max - band.Yaw.Min >= 360)
            {
                message = "全周の帯は、支持区間が360°未満のトラックでは表せません。";
                return VlatMigrationLevel.Different;
            }
            var pitchLimited = band.Pitch.Min > -90 || band.Pitch.Max < 90;
            if (band.Hysteresis > 0)
            {
                message = "ヒステリシスはv0.4にありません（行き帰りで切り替わる角度が同じになります）。";
                return VlatMigrationLevel.Different;
            }
            if (pitchLimited && band.Pitch.Max - band.Pitch.Min <= 0)
            {
                message = "幅のないピッチ範囲は、Pitchの段を持つ格子では表せません。";
                return VlatMigrationLevel.Different;
            }
            message = band.Feather.Yaw > 0
                ? "帯の端のfeather（smootherstep）はsmoothstepになり、重みが最大 " +
                  FeatherShapeDifference.ToString("F3", CultureInfo.InvariantCulture) + " 違います。"
                : "featherのない帯の端は、v0.4では幅のあるフェードになります。";
            if (pitchLimited)
                message += " ピッチ（上下）の範囲は、v0.4のYaw・Pitchの格子（範囲の両端に同じ値の段を2つ）で近似します。";
            return VlatMigrationLevel.Approximate;
        }

        private static VlatMigrationLevel ModifierLevel(VlatModifier modifier, out string message)
        {
            switch (modifier)
            {
                case VertexDeltaModifier vertex when vertex.Normals != null:
                    message = "頂点差分と法線差分はv0.4のKeyform（法線差分つき、キーは帯の両端）で表せます。";
                    return VlatMigrationLevel.Approximate;
                case VertexDeltaModifier _:
                    message = "頂点差分はKeyform（1グループ、キーは帯の両端）で表せます。";
                    return VlatMigrationLevel.Approximate;
                case VisibilityModifier visibility:
                    message = "可視性トラック（slot " + Invariant(visibility.SubMesh) + "）で表せます。切り替えは補間値0.5の角度です。";
                    return VlatMigrationLevel.Approximate;
                case OpacityModifier _:
                    message = "不透明度トラック（掛ける係数）で表せます。";
                    return VlatMigrationLevel.Approximate;
                case MaterialPropertyModifier property when property.ValueType == "textureIndex":
                    message = "テクスチャの切り替えはv0.4のtextureトラック（switch）で表せます。切り替わる角度は重み0.5のところです。" +
                        "Unityでは画像のアセットをPlayerに割り当てます。";
                    return VlatMigrationLevel.Approximate;
                case MaterialPropertyModifier property:
                    message = property.ValueType + " トラック（override）で表せます" +
                        (property.Interpolate ? "。" : "。補間しない切り替え（interpolate=false）はキーの間の補間になります。");
                    return property.Interpolate ? VlatMigrationLevel.Approximate : VlatMigrationLevel.Different;
                case RenderQueueModifier _:
                    message = "描画順序（Render Queue）はv0.4のrenderQueueトラックで表せます（CPU Runtimeだけ。GPU Runtimeでは視点ごとに変えられません）。";
                    return VlatMigrationLevel.Approximate;
                default:
                    message = "未知のModifierです。";
                    return VlatMigrationLevel.Impossible;
            }
        }

        private static string TargetKey(VlatModifier modifier)
        {
            switch (modifier)
            {
                case VisibilityModifier v: return "vis|" + v.MeshBinding + "|" + v.SubMesh;
                case OpacityModifier o: return "opa|" + o.MeshBinding + "|" + o.MaterialSlot;
                case MaterialPropertyModifier p: return "prop|" + p.MeshBinding + "|" + p.MaterialSlot + "|" + p.Property;
                case RenderQueueModifier q: return "queue|" + q.MeshBinding + "|" + q.MaterialSlot;
                default: return null;
            }
        }

        private static double MaximumShapeDifference()
        {
            var max = 0d;
            for (var i = 0; i <= 10000; i++)
            {
                var t = i / 10000d;
                max = Math.Max(max, Math.Abs(AngleEvaluator.SmootherStep(t) - YawKeyInterpolation.Smooth(t)));
            }
            return max;
        }

        private static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
