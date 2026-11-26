using System;
using VLat.Core.Model;
using VLat.Core.Validation;

namespace VLat.Core.Evaluation
{
    /// <summary>Yawキーを局所凸補間するCPU参照評価器です。生成後の評価では割り当てを行いません。</summary>
    public sealed class YawKeyformEvaluator
    {
        private readonly KeyformGroup _group;
        private readonly double[] _keyYaws;

        /// <summary>定義を検証して参照評価器を生成します。</summary>
        public YawKeyformEvaluator(KeyformGroup group)
        {
            var diagnostics = VlatValidator.ValidateKeyformDefinition(group);
            if (diagnostics.Count != 0) throw new ArgumentException(diagnostics[0].Message, nameof(group));
            _group = group;
            _keyYaws = new double[group.Keys.Count];
            for (var k = 0; k < _keyYaws.Length; k++) _keyYaws[k] = group.Keys[k].Yaw;
        }

        /// <summary>全キーの重みを上書きし、基準形状の残余重みを返します。Yawは任意の有限角度です。</summary>
        /// <param name="yaw">頭部ローカルYaw角度。度単位。</param>
        /// <param name="weights">キー数と同じ長さの呼び出し側バッファ。</param>
        /// <returns>支持区間外では1、キー間では0となる基準形状の重み。</returns>
        public double Evaluate(double yaw, double[] weights)
        {
            if (weights == null || weights.Length != _group.Keys.Count)
                throw new ArgumentException("キー数と同じ長さの重みバッファが必要です。", nameof(weights));
            // 補間規則は外観トラックと共有します（YawKeyInterpolation）。演算順序は従来と同じです。
            return YawKeyInterpolation.Evaluate(yaw, _group.SupportStart, _group.SupportEnd, _keyYaws, weights);
        }
    }
}
