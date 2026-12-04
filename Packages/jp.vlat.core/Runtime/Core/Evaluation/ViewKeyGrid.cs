using System;
using System.Collections.Generic;

namespace VLat.Core.Evaluation
{
    /// <summary>
    /// Keyformと外観トラックが共有する視点空間のキー配置です。Yawだけ（従来）か、YawとPitchの格子（v0.4）。
    /// 格子のキーはPitchの段ごとに同じYawの列を持ち、配列上はPitch昇順の段ごとにYaw昇順で並びます（keys[段 × Yaw数 + 列]）。
    /// 重みは軸ごとの重みの積で、各軸は支持区間の両端に中立の仮想キーを持つsmoothstepです。
    /// 同時に0でない重みはYawだけなら2つ、格子なら4つまでで、中立の残余との和は常に1です。
    /// </summary>
    public sealed class ViewKeyGrid
    {
        private readonly double[] _yawKeys;
        private readonly double[] _pitchKeys;
        private readonly double[] _yawWeights;
        private readonly double[] _pitchWeights;

        /// <summary>Yawだけの配置を作ります。</summary>
        public ViewKeyGrid(double supportStart, double supportEnd, IReadOnlyList<double> yawKeys)
            : this(supportStart, supportEnd, yawKeys, double.NaN, double.NaN, null)
        {
        }

        /// <summary>
        /// 配置を作ります。<paramref name="pitchKeys"/>がnullか空ならYawだけです。値の妥当性（昇順・区間の内側）は検証済みとします。
        /// </summary>
        public ViewKeyGrid(double supportStart, double supportEnd, IReadOnlyList<double> yawKeys,
            double pitchStart, double pitchEnd, IReadOnlyList<double> pitchKeys)
            : this(supportStart, supportEnd, yawKeys, pitchStart, pitchEnd, pitchKeys, false)
        {
        }

        /// <summary>格子（またはYawだけ）の重みを、キーの間の補間の種類を指定して作ります。</summary>
        /// <param name="supportStart">Yawの支持区間の開始。</param>
        /// <param name="supportEnd">Yawの支持区間の終了。</param>
        /// <param name="yawKeys">Yawの列。</param>
        /// <param name="pitchStart">Pitchの支持区間の開始（Yawだけならnull相当のNaN）。</param>
        /// <param name="pitchEnd">Pitchの支持区間の終了。</param>
        /// <param name="pitchKeys">Pitchの段（Yawだけならnullか空）。</param>
        /// <param name="linear">キーとキーの間を直線にするか（v0.5）。</param>
        public ViewKeyGrid(double supportStart, double supportEnd, IReadOnlyList<double> yawKeys,
            double pitchStart, double pitchEnd, IReadOnlyList<double> pitchKeys, bool linear)
        {
            Linear = linear;
            if (yawKeys == null || yawKeys.Count == 0) throw new ArgumentException("Yawのキーが1つ以上必要です。", nameof(yawKeys));
            SupportStart = supportStart;
            SupportEnd = supportEnd;
            _yawKeys = Copy(yawKeys);
            _pitchKeys = pitchKeys == null || pitchKeys.Count == 0 ? Array.Empty<double>() : Copy(pitchKeys);
            PitchStart = pitchStart;
            PitchEnd = pitchEnd;
            _yawWeights = new double[_yawKeys.Length];
            _pitchWeights = new double[Math.Max(1, _pitchKeys.Length)];
        }

        /// <summary>Yawの支持区間の開始。</summary>
        /// <summary>キーとキーの間が直線か（v0.5）。</summary>
        public bool Linear { get; }

        public double SupportStart { get; }

        /// <summary>Yawの支持区間の終了。</summary>
        public double SupportEnd { get; }

        /// <summary>Pitchの支持区間の開始（Yawだけの配置ではNaN）。</summary>
        public double PitchStart { get; }

        /// <summary>Pitchの支持区間の終了（Yawだけの配置ではNaN）。</summary>
        public double PitchEnd { get; }

        /// <summary>Pitchを使うかどうか。</summary>
        public bool UsesPitch => _pitchKeys.Length != 0;

        /// <summary>Yawの列の数。</summary>
        public int YawCount => _yawKeys.Length;

        /// <summary>Pitchの段の数（Yawだけなら1）。</summary>
        public int PitchCount => Math.Max(1, _pitchKeys.Length);

        /// <summary>キーの総数（Yawの列 × Pitchの段）。</summary>
        public int KeyCount => _yawKeys.Length * PitchCount;

        /// <summary>列iのYaw。</summary>
        public double YawKey(int i) => _yawKeys[i];

        /// <summary>段jのPitch（Yawだけなら0）。</summary>
        public double PitchKey(int j) => _pitchKeys.Length == 0 ? 0 : _pitchKeys[j];

        /// <summary>
        /// 全キーの重みを上書きし、中立の残余重みを返します。Yawだけの配置ではPitchを使いません（従来と同じ結果）。
        /// </summary>
        /// <param name="yaw">頭部ローカルYaw（度）。有限値。</param>
        /// <param name="pitch">頭部ローカルPitch（度）。Pitchを使う配置では有限値。</param>
        /// <param name="weights">キー数と同じ長さの出力。</param>
        public double Evaluate(double yaw, double pitch, double[] weights)
        {
            if (weights == null || weights.Length != KeyCount)
                throw new ArgumentException("キー数と同じ長さの重みバッファが必要です。", nameof(weights));
            var yawResidual = YawKeyInterpolation.Evaluate(yaw, SupportStart, SupportEnd, _yawKeys, _yawWeights, Linear);
            if (_pitchKeys.Length == 0)
            {
                Array.Copy(_yawWeights, weights, _yawWeights.Length);
                return yawResidual;
            }
            if (double.IsNaN(pitch) || double.IsInfinity(pitch))
                throw new ArgumentOutOfRangeException(nameof(pitch), "Pitchは有限値である必要があります。");
            var pitchResidual = PitchKeyInterpolation.Evaluate(pitch, PitchStart, PitchEnd, _pitchKeys, _pitchWeights, Linear);
            Array.Clear(weights, 0, weights.Length);
            if (yawResidual >= 1 || pitchResidual >= 1) return 1;
            for (var j = 0; j < _pitchKeys.Length; j++)
            {
                var wp = _pitchWeights[j];
                if (wp == 0) continue;
                for (var i = 0; i < _yawKeys.Length; i++)
                {
                    var wy = _yawWeights[i];
                    if (wy != 0) weights[j * _yawKeys.Length + i] = wy * wp;
                }
            }
            // 残余 = 1 − (1 − 残余Yaw)(1 − 残余Pitch)。各軸の重みの和は(1 − 残余)なので、積の和と一致する。
            return 1 - (1 - yawResidual) * (1 - pitchResidual);
        }

        private static double[] Copy(IReadOnlyList<double> values)
        {
            var copy = new double[values.Count];
            for (var i = 0; i < copy.Length; i++) copy[i] = values[i];
            return copy;
        }
    }

    /// <summary>
    /// Pitch軸の補間です。周期を持たない点だけがYawと違い、区間の両端には中立の仮想キーがあり、隣り合う2キーの間をsmoothstepで補間します。
    /// 支持区間は[-90, 90]の内側なので、真上・真下（Yawが定まらない向き）では格子のトラックは必ず中立になります。
    /// </summary>
    public static class PitchKeyInterpolation
    {
        /// <summary>全キーの重みを上書きし、中立の残余重みを返します。</summary>
        public static double Evaluate(double pitch, double supportStart, double supportEnd, IReadOnlyList<double> keys, double[] weights) =>
            Evaluate(pitch, supportStart, supportEnd, keys, weights, false);

        /// <summary>Pitchの段の重み。linearなら段と段の間は直線（v0.5）。支持区間の両端は常にsmoothstep。</summary>
        /// <param name="pitch">頭部ローカルPitch（度）。</param>
        /// <param name="supportStart">支持区間の開始。</param>
        /// <param name="supportEnd">支持区間の終了。</param>
        /// <param name="keys">昇順の段。</param>
        /// <param name="weights">段数以上の長さの出力バッファ。</param>
        /// <param name="linear">段と段の間を直線にするか。</param>
        public static double Evaluate(double pitch, double supportStart, double supportEnd, IReadOnlyList<double> keys, double[] weights, bool linear)
        {
            if (weights == null || keys == null || weights.Length < keys.Count)
                throw new ArgumentException("キー数以上の長さの重みバッファが必要です。", nameof(weights));
            Array.Clear(weights, 0, weights.Length);
            if (pitch <= supportStart || pitch >= supportEnd) return 1;
            var first = keys[0];
            if (pitch <= first)
            {
                weights[0] = YawKeyInterpolation.Smooth((pitch - supportStart) / (first - supportStart));
                return 1 - weights[0];
            }
            for (var i = 1; i < keys.Count; i++)
            {
                if (pitch > keys[i]) continue;
                var u = (pitch - keys[i - 1]) / (keys[i] - keys[i - 1]);
                var t = linear ? u : YawKeyInterpolation.Smooth(u);
                weights[i - 1] = 1 - t;
                weights[i] = t;
                return 0;
            }
            var last = keys.Count - 1;
            weights[last] = 1 - YawKeyInterpolation.Smooth((pitch - keys[last]) / (supportEnd - keys[last]));
            return 1 - weights[last];
        }
    }
}

namespace VLat.Core.Evaluation
{
    using VLat.Core.Model;

    /// <summary>トラック・Keyformのキーから<see cref="ViewKeyGrid"/>を作ります（検証済みの文書が前提）。</summary>
    public static class ViewKeyGrids
    {
        /// <summary>外観トラックのキー配置。</summary>
        public static ViewKeyGrid For(AppearanceTrack track)
        {
            if (track == null) throw new ArgumentNullException(nameof(track));
            var yaws = new List<double>();
            var pitches = new List<double?>();
            foreach (var key in track.Keys) { yaws.Add(key.Yaw); pitches.Add(key.Pitch); }
            return Create(track.UsesPitch, track.UsesLinear, track.SupportStart, track.SupportEnd, track.PitchSupportStart, track.PitchSupportEnd, yaws, pitches);
        }

        /// <summary>Keyformのキー配置。</summary>
        public static ViewKeyGrid For(KeyformGroup group)
        {
            if (group == null) throw new ArgumentNullException(nameof(group));
            var yaws = new List<double>();
            var pitches = new List<double?>();
            foreach (var key in group.Keys) { yaws.Add(key.Yaw); pitches.Add(key.Pitch); }
            return Create(group.UsesPitch, group.UsesLinear, group.SupportStart, group.SupportEnd, group.PitchSupportStart, group.PitchSupportEnd, yaws, pitches);
        }

        /// <summary>格子の段の数を返します（最初の段と同じPitchを持つキーの数がYawの列の数）。</summary>
        public static int YawColumns(IReadOnlyList<double?> pitches)
        {
            if (pitches == null || pitches.Count == 0) return 0;
            var columns = 0;
            while (columns < pitches.Count && pitches[columns] == pitches[0]) columns++;
            return columns;
        }

        private static ViewKeyGrid Create(bool usesPitch, bool linear, double start, double end, double? pitchStart, double? pitchEnd,
            List<double> yaws, List<double?> pitches)
        {
            if (!usesPitch) return new ViewKeyGrid(start, end, yaws, double.NaN, double.NaN, null, linear);
            var columns = YawColumns(pitches);
            var yawKeys = yaws.GetRange(0, columns);
            var pitchKeys = new List<double>();
            for (var j = 0; j * columns < pitches.Count; j++) pitchKeys.Add(pitches[j * columns] ?? 0);
            return new ViewKeyGrid(start, end, yawKeys, pitchStart ?? -90, pitchEnd ?? 90, pitchKeys, linear);
        }
    }
}
