using System;
using System.Collections.Generic;
using VLat.Core.Model;

namespace VLat.Core.Evaluation
{
    /// <summary>外観トラックを束ねた適用先（Renderer・Material slot・プロパティ）です。</summary>
    public sealed class AppearanceChannel
    {
        internal AppearanceChannel(string kind, int meshBinding, int materialSlot, string property, int components)
        {
            Kind = kind;
            MeshBinding = meshBinding;
            MaterialSlot = materialSlot;
            Property = property;
            Components = components;
        }

        /// <summary>種類。</summary>
        public string Kind { get; }

        /// <summary>meshBindingsのインデックス。</summary>
        public int MeshBinding { get; }

        /// <summary>Material slot。-1はRenderer全体。</summary>
        public int MaterialSlot { get; }

        /// <summary>Color・Float・Vectorのプロパティ名。他はnull。</summary>
        public string Property { get; }

        /// <summary>値の成分数。</summary>
        public int Components { get; }

        internal readonly List<int> Overrides = new List<int>();
        internal readonly List<int> Multiplies = new List<int>();
        internal readonly List<int> Adds = new List<int>();
    }

    /// <summary>
    /// 外観トラックのCPU参照評価器です。視点のYawから、各適用先の最終値を元の値（base）に対して計算します。
    /// 生成後のEvaluate/Resolveは割り当てを行いません。同時評価には対応しません。
    /// </summary>
    /// <remarks>
    /// 合成規則（docs/product/TRACK_SEMANTICS.md）: 1トラックの値は yaw-smoothstep の重みで
    /// 「残余重み × 中立値 + Σ 重み × キー値」。中立値は override=元の値、multiply=1、add=0、opacity=1、visibility=1。
    /// 同じ適用先の複数トラックは override（1本まで）→ multiply の積 → add の和 の順。visibility は全トラックの AND、
    /// opacity は積。無効（enabled=false）のトラックと、マスクで外したトラックは寄与しない。
    /// </remarks>
    public sealed class AppearanceEvaluator
    {
        private readonly AppearanceTrack[] _tracks;
        private readonly double[][] _keyYaws;
        private readonly double[][] _weights;
        private readonly double[][] _trackValue;   // Σ w v
        private readonly double[] _residual;
        private readonly bool[] _active;
        private readonly AppearanceChannel[] _channels;
        private readonly int[] _trackChannel;

        /// <summary>検証済みドキュメントの外観トラックから評価器を作ります。</summary>
        public AppearanceEvaluator(IReadOnlyList<AppearanceTrack> tracks)
        {
            if (tracks == null) throw new ArgumentNullException(nameof(tracks));
            _tracks = new AppearanceTrack[tracks.Count];
            _keyYaws = new double[tracks.Count][];
            _weights = new double[tracks.Count][];
            _trackValue = new double[tracks.Count][];
            _residual = new double[tracks.Count];
            _active = new bool[tracks.Count];
            _trackChannel = new int[tracks.Count];
            var channels = new List<AppearanceChannel>();
            for (var t = 0; t < tracks.Count; t++)
            {
                var track = tracks[t] ?? throw new ArgumentException("トラックがnullです。", nameof(tracks));
                var components = AppearanceTrackKinds.Components(track.Kind);
                if (components == 0) throw new ArgumentException("未知の外観トラック種類です: " + track.Kind, nameof(tracks));
                _tracks[t] = track;
                _keyYaws[t] = new double[track.Keys.Count];
                for (var k = 0; k < track.Keys.Count; k++) _keyYaws[t][k] = track.Keys[k].Yaw;
                _weights[t] = new double[track.Keys.Count];
                _trackValue[t] = new double[components];
                _active[t] = track.Enabled;
                var property = AppearanceTrackKinds.HasProperty(track.Kind) ? track.Property : null;
                var index = channels.FindIndex(c => c.Kind == track.Kind && c.MeshBinding == track.Target.MeshBinding &&
                    c.MaterialSlot == track.Target.MaterialSlot && c.Property == property);
                if (index < 0)
                {
                    index = channels.Count;
                    channels.Add(new AppearanceChannel(track.Kind, track.Target.MeshBinding, track.Target.MaterialSlot, property, components));
                }
                _trackChannel[t] = index;
                var channel = channels[index];
                if (!AppearanceTrackKinds.HasProperty(track.Kind) || track.Blend == AppearanceBlendModes.Multiply) channel.Multiplies.Add(t);
                else if (track.Blend == AppearanceBlendModes.Add) channel.Adds.Add(t);
                else if (track.Blend == AppearanceBlendModes.Override) channel.Overrides.Add(t);
                else throw new ArgumentException("未知の合成方法です: " + track.Blend, nameof(tracks));
                if (channel.Overrides.Count > 1)
                    throw new ArgumentException("同じ適用先にoverrideトラックは1本までです。", nameof(tracks));
            }
            _channels = channels.ToArray();
        }

        /// <summary>適用先の一覧（トラックの出現順）。</summary>
        public IReadOnlyList<AppearanceChannel> Channels => _channels;

        /// <summary>トラック数。</summary>
        public int TrackCount => _tracks.Length;

        /// <summary>トラックの適用先インデックス。</summary>
        public int GetTrackChannel(int track) => _trackChannel[track];

        /// <summary>
        /// 評価に含めるトラックを設定します（Editorの比較用の一時的な無効化など）。保存データのenabledとANDを取ります。
        /// nullを渡すと保存データのenabledだけに戻します。
        /// </summary>
        public void SetMask(IReadOnlyList<bool> include)
        {
            for (var t = 0; t < _tracks.Length; t++)
                _active[t] = _tracks[t].Enabled && (include == null || (t < include.Count && include[t]));
        }

        /// <summary>トラックが評価に含まれるかどうか。</summary>
        public bool IsActive(int track) => _active[track];

        /// <summary>全トラックを指定Yawで評価します。結果は<see cref="Resolve"/>と各取得メソッドで読みます。</summary>
        public void Evaluate(double yaw)
        {
            for (var t = 0; t < _tracks.Length; t++)
            {
                var value = _trackValue[t];
                Array.Clear(value, 0, value.Length);
                _residual[t] = YawKeyInterpolation.Evaluate(yaw, _tracks[t].SupportStart, _tracks[t].SupportEnd, _keyYaws[t], _weights[t]);
                var keys = _tracks[t].Keys;
                for (var k = 0; k < keys.Count; k++)
                {
                    var w = _weights[t][k];
                    if (w == 0) continue;
                    var v = keys[k].Value;
                    for (var c = 0; c < value.Length; c++) value[c] += w * v[c];
                }
            }
        }

        /// <summary>直前の評価でのトラックの中立残余重み（支持区間外で1）。</summary>
        public double GetResidual(int track) => _residual[track];

        /// <summary>直前の評価でのトラック自身の値（中立値で残余を埋めたもの）。overrideでは中立=baseなので<paramref name="baseValue"/>が必要です。</summary>
        public void GetTrackValue(int track, IReadOnlyList<double> baseValue, double[] destination)
        {
            var neutral = NeutralKind(_tracks[track]);
            for (var c = 0; c < destination.Length; c++)
            {
                var n = neutral == 0 ? baseValue[c] : neutral == 1 ? 1d : 0d;
                destination[c] = _residual[track] * n + _trackValue[track][c];
            }
        }

        /// <summary>
        /// 適用先の最終値を計算します。visibilityは0か1（0.5以上で表示）、opacityは係数、
        /// Color・Float・Vectorは元の値<paramref name="baseValue"/>に対する最終値です。
        /// </summary>
        /// <returns>有効なトラックが1本でも寄与したかどうか。falseならdestinationはbase（または中立）。</returns>
        public bool Resolve(int channelIndex, IReadOnlyList<double> baseValue, double[] destination)
        {
            var channel = _channels[channelIndex];
            var any = false;
            // destinationが長くても、成分数を超えて書かない（baseValueは成分数ぶんだけ読む）。
            var n = Math.Min(destination.Length, channel.Components);
            if (channel.Kind == AppearanceTrackKinds.Visibility)
            {
                var visible = true;
                foreach (var t in channel.Multiplies)
                {
                    if (!_active[t]) continue;
                    any = true;
                    if (_residual[t] + _trackValue[t][0] < 0.5) visible = false;
                }
                destination[0] = visible ? 1d : 0d;
                return any;
            }
            if (channel.Kind == AppearanceTrackKinds.Opacity)
            {
                var factor = 1d;
                foreach (var t in channel.Multiplies)
                {
                    if (!_active[t]) continue;
                    any = true;
                    factor *= _residual[t] + _trackValue[t][0];
                }
                destination[0] = factor;
                return any;
            }
            for (var c = 0; c < n; c++) destination[c] = baseValue[c];
            foreach (var t in channel.Overrides)
            {
                if (!_active[t]) continue;
                any = true;
                for (var c = 0; c < n; c++) destination[c] = _residual[t] * baseValue[c] + _trackValue[t][c];
            }
            foreach (var t in channel.Multiplies)
            {
                if (!_active[t]) continue;
                any = true;
                for (var c = 0; c < n; c++) destination[c] *= _residual[t] + _trackValue[t][c];
            }
            foreach (var t in channel.Adds)
            {
                if (!_active[t]) continue;
                any = true;
                for (var c = 0; c < n; c++) destination[c] += _trackValue[t][c];
            }
            return any;
        }

        // 0: base（override）, 1: 1（multiply・opacity・visibility）, 2: 0（add）
        private static int NeutralKind(AppearanceTrack track)
        {
            if (!AppearanceTrackKinds.HasProperty(track.Kind)) return 1;
            if (track.Blend == AppearanceBlendModes.Override) return 0;
            return track.Blend == AppearanceBlendModes.Multiply ? 1 : 2;
        }
    }
}
