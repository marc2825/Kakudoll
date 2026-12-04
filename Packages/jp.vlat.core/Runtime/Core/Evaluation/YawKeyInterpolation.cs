using System;
using System.Collections.Generic;

namespace VLat.Core.Evaluation
{
    /// <summary>
    /// Keyform（形状）と外観トラックが共有するYawの補間規則です。支持区間を開始角度から360度周期で展開し、
    /// 隣接キー間はsmoothstep、両端は中立（重み0の仮想キー）へ戻します。同時に非ゼロになる重みは最大2つです。
    /// </summary>
    public static class YawKeyInterpolation
    {
        /// <summary>全キーの重みを上書きし、中立（元の形・元の外観）の残余重みを返します。</summary>
        /// <param name="yaw">頭部ローカルYaw（度）。任意の有限値。</param>
        /// <param name="supportStart">支持区間の開始角度。</param>
        /// <param name="supportEnd">開始角度から正方向に展開した終了角度。</param>
        /// <param name="keyYaws">支持区間の内側で昇順のキー角度。</param>
        /// <param name="weights">キー数と同じ長さの出力バッファ。</param>
        public static double Evaluate(double yaw, double supportStart, double supportEnd, IReadOnlyList<double> keyYaws, double[] weights) =>
            Evaluate(yaw, supportStart, supportEnd, keyYaws, weights, false);

        /// <summary>全キーの重みを上書きし、中立の残余重みを返します。linearならキーとキーの間は直線（v0.5）。支持区間の両端は常にsmoothstep。</summary>
        /// <param name="yaw">頭部ローカルYaw（度）。任意の有限値。</param>
        /// <param name="supportStart">支持区間の開始角度。</param>
        /// <param name="supportEnd">開始角度から正方向に展開した終了角度。</param>
        /// <param name="keyYaws">支持区間の内側で昇順のキー角度。</param>
        /// <param name="weights">キー数と同じ長さの出力バッファ。</param>
        /// <param name="linear">キーとキーの間を直線にするか。</param>
        public static double Evaluate(double yaw, double supportStart, double supportEnd, IReadOnlyList<double> keyYaws, double[] weights, bool linear)
        {
            if (weights == null || keyYaws == null || weights.Length != keyYaws.Count)
                throw new ArgumentException("キー数と同じ長さの重みバッファが必要です。", nameof(weights));
            Array.Clear(weights, 0, weights.Length);
            if (double.IsNaN(yaw) || double.IsInfinity(yaw))
                throw new ArgumentOutOfRangeException(nameof(yaw), "Yawは有限値である必要があります。");
            // 先に剰余を取り、巨大な有限角度で引き算がoverflowするのを防ぎます。
            var offset = ((yaw % 360) - supportStart) % 360;
            if (offset < 0) offset += 360;
            var angle = supportStart + offset;
            if (angle <= supportStart || angle >= supportEnd) return 1;

            var first = keyYaws[0];
            if (angle <= first)
            {
                weights[0] = Smooth((angle - supportStart) / (first - supportStart));
                return 1 - weights[0];
            }
            for (var i = 1; i < weights.Length; i++)
            {
                if (angle > keyYaws[i]) continue;
                var u = (angle - keyYaws[i - 1]) / (keyYaws[i] - keyYaws[i - 1]);
                var t = linear ? u : Smooth(u);
                weights[i - 1] = 1 - t;
                weights[i] = t;
                return 0;
            }
            var last = weights.Length - 1;
            weights[last] = 1 - Smooth((angle - keyYaws[last]) / (supportEnd - keyYaws[last]));
            return 1 - weights[last];
        }

        /// <summary>smoothstep。t*t*(3-2t)。</summary>
        public static double Smooth(double t) => t * t * (3 - 2 * t);
    }
}
