using System;
using System.Collections.Generic;
using VLat.Core.Model;

namespace VLat.Core.Evaluation
{
    /// <summary>外観トラックを束ねた適用先（Renderer・Material slot・プロパティまたは意味）です。</summary>
    public sealed class AppearanceChannel
    {
        internal AppearanceChannel(string kind, int meshBinding, int materialSlot, string property, string semantic, string blend, int components)
        {
            Kind = kind;
            MeshBinding = meshBinding;
            MaterialSlot = materialSlot;
            Property = property;
            Semantic = semantic;
            Blend = blend;
            Components = components;
        }

        /// <summary>種類。</summary>
        public string Kind { get; }

        /// <summary>meshBindingsのインデックス。</summary>
        public int MeshBinding { get; }

        /// <summary>Material slot。-1はRenderer全体。</summary>
        public int MaterialSlot { get; }

        /// <summary>Shaderのプロパティ名。意味（<see cref="Semantic"/>）で指定したトラックと、プロパティを持たない種類ではnull。</summary>
        public string Property { get; }

        /// <summary>Shaderに依存しない意味（v0.4）。プロパティで指定したトラックではnull。</summary>
        public string Semantic { get; }

        /// <summary>テクスチャの合成方法（switch・crossfade）。他の種類ではnull（トラックごとのblendは評価器が扱います）。</summary>
        public string Blend { get; }

        /// <summary>値の成分数。</summary>
        public int Components { get; }

        internal readonly List<int> Overrides = new List<int>();
        internal readonly List<int> Multiplies = new List<int>();
        internal readonly List<int> Adds = new List<int>();
        internal readonly List<int> Switches = new List<int>();
    }

    /// <summary>
    /// 外観トラックのCPU参照評価器です。視点のYaw（とPitch）から、各適用先の最終値を元の値（base）に対して計算します。
    /// 生成後のEvaluate/Resolveは割り当てを行いません。同時評価には対応しません。
    /// </summary>
    /// <remarks>
    /// 合成規則（docs/product/TRACK_SEMANTICS.md）: 1トラックの値はキー配置（<see cref="ViewKeyGrid"/>）の重みで
    /// 「残余重み × 中立値 + Σ 重み × キー値」。中立値は override=元の値、multiply=1、add=0、opacity=1、visibility=1。
    /// 同じ適用先の複数トラックは override（1本まで）→ multiply の積 → add の和 の順。visibility は全トラックの AND、
    /// opacity は積。texture・renderQueue（v0.4）は補間せず、重みの最も大きいもの（中立の残余を含む）に切り替える。
    /// 無効（enabled=false）のトラックと、マスクで外したトラックは寄与しない。
    /// </remarks>
    public sealed class AppearanceEvaluator
    {
        private readonly AppearanceTrack[] _tracks;
        private readonly ViewKeyGrid[] _grids;
        private readonly double[][] _weights;
        private readonly double[][] _trackValue;   // Σ w v
        private readonly double[] _residual;
        private readonly bool[] _active;
        private readonly AppearanceChannel[] _channels;
        private readonly int[] _trackChannel;
        private readonly bool _sumDiscreteByValue;
        private readonly double[] _discreteValues = new double[VLat.Core.Validation.VlatValidator.MaximumKeyformKeys + 1];
        private readonly double[] _discreteSums = new double[VLat.Core.Validation.VlatValidator.MaximumKeyformKeys + 1];

        /// <summary>文書の版に合った規則の評価器を作ります（0.5.0 以降は切り替えを値ごとの重みの合計で選ぶ。0.4.0 までは従来の規則）。</summary>
        /// <param name="document">検証済みの文書。</param>
        /// <returns>評価器。</returns>
        public static AppearanceEvaluator For(VlatDocument document)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            return new AppearanceEvaluator(document.AppearanceTracks, VLat.Core.Validation.VlatValidator.SumsDiscreteByValue(document.Metadata?.Version));
        }

        /// <summary>検証済みドキュメントの外観トラックから評価器を作ります（切り替えは v0.4 までの規則）。</summary>
        public AppearanceEvaluator(IReadOnlyList<AppearanceTrack> tracks) : this(tracks, false)
        {
        }

        /// <summary>
        /// 検証済みドキュメントの外観トラックから評価器を作ります。sumDiscreteByValueなら、切り替え（texture の switch・renderQueue）は
        /// 値ごとに重みを合計して最大の値を選びます（v0.5 の規則）。falseなら中立とキーのうち重みの最大（v0.4 までの規則）。
        /// </summary>
        /// <param name="tracks">外観トラック。</param>
        /// <param name="sumDiscreteByValue">切り替えを値ごとの重みの合計で選ぶか。</param>
        public AppearanceEvaluator(IReadOnlyList<AppearanceTrack> tracks, bool sumDiscreteByValue)
        {
            _sumDiscreteByValue = sumDiscreteByValue;
            if (tracks == null) throw new ArgumentNullException(nameof(tracks));
            _tracks = new AppearanceTrack[tracks.Count];
            _grids = new ViewKeyGrid[tracks.Count];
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
                _grids[t] = ViewKeyGrids.For(track);
                _weights[t] = new double[track.Keys.Count];
                _trackValue[t] = new double[components];
                _active[t] = track.Enabled;
                var property = AppearanceTrackKinds.HasProperty(track.Kind) ? track.Property : null;
                var semantic = track.Semantic;
                var channelBlend = track.Kind == AppearanceTrackKinds.Texture ? track.Blend : null;
                var index = channels.FindIndex(c => c.Kind == track.Kind && c.MeshBinding == track.Target.MeshBinding &&
                    c.MaterialSlot == track.Target.MaterialSlot && c.Property == property && c.Semantic == semantic);
                if (index < 0)
                {
                    index = channels.Count;
                    channels.Add(new AppearanceChannel(track.Kind, track.Target.MeshBinding, track.Target.MaterialSlot,
                        property, semantic, channelBlend, components));
                }
                _trackChannel[t] = index;
                var channel = channels[index];
                if (AppearanceTrackKinds.IsDiscrete(track.Kind))
                {
                    channel.Switches.Add(t);
                    if (channel.Switches.Count > 1)
                        throw new ArgumentException("同じ適用先にtexture・renderQueueトラックは1本までです。", nameof(tracks));
                }
                else if (!AppearanceTrackKinds.HasProperty(track.Kind) || track.Blend == AppearanceBlendModes.Multiply) channel.Multiplies.Add(t);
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

        /// <summary>Pitchを使うトラックがあるかどうか。</summary>
        public bool UsesPitch
        {
            get
            {
                foreach (var grid in _grids) if (grid.UsesPitch) return true;
                return false;
            }
        }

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

        /// <summary>全トラックを指定Yawで評価します（Pitchは0。Yawだけのトラックでは使いません）。</summary>
        public void Evaluate(double yaw) => Evaluate(yaw, 0);

        /// <summary>全トラックを指定Yaw・Pitchで評価します。結果は<see cref="Resolve"/>と各取得メソッドで読みます。</summary>
        public void Evaluate(double yaw, double pitch)
        {
            for (var t = 0; t < _tracks.Length; t++)
            {
                var value = _trackValue[t];
                Array.Clear(value, 0, value.Length);
                _residual[t] = _grids[t].Evaluate(yaw, pitch, _weights[t]);
                if (AppearanceTrackKinds.IsDiscrete(_tracks[t].Kind)) continue;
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

        /// <summary>直前の評価でのトラックのキーkの重み。</summary>
        public double GetWeight(int track, int key) => _weights[track][key];

        /// <summary>直前の評価でのトラック自身の値（中立値で残余を埋めたもの）。overrideでは中立=baseなので<paramref name="baseValue"/>が必要です。</summary>
        public void GetTrackValue(int track, IReadOnlyList<double> baseValue, double[] destination)
        {
            if (AppearanceTrackKinds.IsDiscrete(_tracks[track].Kind))
            {
                destination[0] = SelectDiscrete(track);
                return;
            }
            var neutral = NeutralKind(_tracks[track]);
            for (var c = 0; c < destination.Length; c++)
            {
                var n = neutral == 0 ? baseValue[c] : neutral == 1 ? 1d : 0d;
                destination[c] = _residual[track] * n + _trackValue[track][c];
            }
        }

        /// <summary>
        /// 適用先の最終値を計算します。visibilityは0か1（0.5以上で表示）、opacityは係数、
        /// Color・Float・Vectorは元の値<paramref name="baseValue"/>に対する最終値、
        /// textureは選ばれたテクスチャ番号（-1は元のテクスチャ）、renderQueueは選ばれたオフセット（0は元のまま）です。
        /// </summary>
        /// <returns>有効なトラックが1本でも寄与したかどうか。falseならdestinationはbase（または中立）。</returns>
        public bool Resolve(int channelIndex, IReadOnlyList<double> baseValue, double[] destination)
        {
            var channel = _channels[channelIndex];
            var any = false;
            // destinationが長くても、成分数を超えて書かない（baseValueは成分数ぶんだけ読む）。
            var n = Math.Min(destination.Length, channel.Components);
            if (AppearanceTrackKinds.IsDiscrete(channel.Kind))
            {
                destination[0] = channel.Kind == AppearanceTrackKinds.Texture ? -1d : 0d;
                foreach (var t in channel.Switches)
                {
                    if (!_active[t]) continue;
                    any = true;
                    destination[0] = SelectDiscrete(t);
                }
                return any;
            }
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

        /// <summary>
        /// texture（crossfade）の混ぜ方を返します。値（テクスチャ番号、-1は元のテクスチャ）ごとの重みを合計し、重みの大きい順に書きます。
        /// 有効なトラックがなければ (-1, 1) の1件です。
        /// </summary>
        /// <returns>書いた件数（1〜<paramref name="values"/>の長さ）。</returns>
        public int ResolveContributions(int channelIndex, double[] values, double[] weights)
        {
            if (values == null || weights == null || values.Length == 0 || weights.Length < values.Length)
                throw new ArgumentException("1件以上の出力バッファが必要です。");
            var channel = _channels[channelIndex];
            var count = 0;
            var neutral = channel.Kind == AppearanceTrackKinds.Texture ? -1d : 0d;
            values[0] = neutral;
            weights[0] = 1;
            foreach (var t in channel.Switches)
            {
                if (!_active[t]) continue;
                count = 0;
                Accumulate(values, weights, ref count, neutral, _residual[t]);
                var keys = _tracks[t].Keys;
                for (var k = 0; k < keys.Count; k++)
                    if (_weights[t][k] > 0) Accumulate(values, weights, ref count, keys[k].Value[0], _weights[t][k]);
            }
            if (count == 0) return 1;
            // 重みの大きい順（同じなら先に現れた順）。件数は高々5なので挿入ソート。
            for (var i = 1; i < count; i++)
                for (var j = i; j > 0 && weights[j] > weights[j - 1]; j--)
                {
                    (weights[j], weights[j - 1]) = (weights[j - 1], weights[j]);
                    (values[j], values[j - 1]) = (values[j - 1], values[j]);
                }
            return count;
        }

        private static void Accumulate(double[] values, double[] weights, ref int count, double value, double weight)
        {
            if (weight <= 0) return;
            for (var i = 0; i < count; i++)
                if (values[i].Equals(value)) { weights[i] += weight; return; }
            if (count >= values.Length) return;
            values[count] = value;
            weights[count] = weight;
            count++;
        }

        // 切り替え（v0.4 まで）: 中立（残余）とキーのうち重みの最も大きいもの。同じ重みなら中立、次に先のキー。
        // 切り替え（v0.5）: 値ごとに重みを合計し（中立の値は残余と、同じ値のキーの重みの和）、最大の値。同じ合計なら中立、次に先に現れた値。
        private double SelectDiscrete(int track)
        {
            var neutral = _tracks[track].Kind == AppearanceTrackKinds.Texture ? -1d : 0d;
            if (_sumDiscreteByValue)
            {
                var count = 1;
                _discreteValues[0] = neutral;
                _discreteSums[0] = _residual[track];
                var all = _tracks[track].Keys;
                for (var k = 0; k < all.Count; k++)
                {
                    var value = all[k].Value[0];
                    var w = _weights[track][k];
                    var i = 0;
                    while (i < count && !_discreteValues[i].Equals(value)) i++;
                    if (i == count)
                    {
                        _discreteValues[count] = value;
                        _discreteSums[count] = 0;
                        count++;
                    }
                    _discreteSums[i] += w;
                }
                var chosen = 0;
                for (var i = 1; i < count; i++)
                    if (_discreteSums[i] > _discreteSums[chosen]) chosen = i;
                return _discreteValues[chosen];
            }
            var best = neutral;
            var bestWeight = _residual[track];
            var keys = _tracks[track].Keys;
            for (var k = 0; k < keys.Count; k++)
            {
                var w = _weights[track][k];
                if (w > bestWeight)
                {
                    bestWeight = w;
                    best = keys[k].Value[0];
                }
            }
            return best;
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
