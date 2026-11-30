using System;
using VLat.Core.Model;
using VLat.Core.Validation;

namespace VLat.Core.Evaluation
{
    /// <summary>Yawキーを局所凸補間するCPU参照評価器です。生成後の評価では割り当てを行いません。</summary>
    /// <summary>
    /// Keyformの視点空間の補間（Yawだけ、またはv0.4のYawとPitchの格子）を評価します。
    /// 規則は外観トラックと共有します（<see cref="ViewKeyGrid"/>）。
    /// </summary>
    public sealed class YawKeyformEvaluator
    {
        private readonly KeyformGroup _group;
        private readonly ViewKeyGrid _grid;

        /// <summary>検証済みのキー集合から評価器を生成します。</summary>
        public YawKeyformEvaluator(KeyformGroup group)
        {
            var diagnostics = VlatValidator.ValidateKeyformDefinition(group);
            if (diagnostics.Count != 0) throw new ArgumentException(diagnostics[0].Message, nameof(group));
            _group = group;
            _grid = ViewKeyGrids.For(group);
        }

        /// <summary>キーの配置。</summary>
        public ViewKeyGrid Grid => _grid;

        /// <summary>Yawで評価します（Pitchは0として扱います。Yawだけのグループでは使いません）。</summary>
        public double Evaluate(double yaw, double[] weights) => Evaluate(yaw, 0, weights);

        /// <summary>YawとPitchで評価し、中立の残余重みを返します。</summary>
        public double Evaluate(double yaw, double pitch, double[] weights)
        {
            if (weights == null || weights.Length != _group.Keys.Count)
                throw new ArgumentException("キー数と同じ長さの重みバッファが必要です。", nameof(weights));
            return _grid.Evaluate(yaw, pitch, weights);
        }
    }
}
