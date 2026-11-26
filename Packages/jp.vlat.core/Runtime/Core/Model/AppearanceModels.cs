using System.Collections.Generic;
using Newtonsoft.Json;

namespace VLat.Core.Model
{
    /// <summary>外観トラックの種類と合成方法を表す文字列定数です。意味はdocs/product/TRACK_SEMANTICS.mdを参照してください。</summary>
    public static class AppearanceTrackKinds
    {
        /// <summary>表示・非表示。値は0（非表示）か1（表示）。中立は表示。</summary>
        public const string Visibility = "visibility";

        /// <summary>不透明度の係数。値は0〜1。元のAlphaに掛けます。中立は1。</summary>
        public const string Opacity = "opacity";

        /// <summary>Colorプロパティ（RGBA）。</summary>
        public const string Color = "color";

        /// <summary>Floatプロパティ。</summary>
        public const string Float = "float";

        /// <summary>Vectorプロパティ（4成分）。</summary>
        public const string Vector = "vector";

        /// <summary>値の成分数を返します。未知の種類は0です。</summary>
        public static int Components(string kind)
        {
            switch (kind)
            {
                case Visibility:
                case Opacity:
                case Float:
                    return 1;
                case Color:
                case Vector:
                    return 4;
                default:
                    return 0;
            }
        }

        /// <summary>Materialのプロパティ名と合成方法を持つ種類かどうかを返します。</summary>
        public static bool HasProperty(string kind) => kind == Color || kind == Float || kind == Vector;
    }

    /// <summary>Color・Float・Vectorトラックの合成方法です。</summary>
    public static class AppearanceBlendModes
    {
        /// <summary>元の値をキーの値へ置き換えます（支持区間外と残余重みは元の値）。</summary>
        public const string Override = "override";

        /// <summary>元の値にキーの値を掛けます（中立は1）。</summary>
        public const string Multiply = "multiply";

        /// <summary>元の値にキーの値を足します（中立は0）。</summary>
        public const string Add = "add";
    }

    /// <summary>
    /// 視点のYawに応じて外観の値を変える1本のトラックです。補間はKeyformと同じyaw-smoothstepで、
    /// 支持区間の外と両端は中立値（元の外観）に戻ります。
    /// </summary>
    public sealed class AppearanceTrack
    {
        /// <summary>トラックを生成します。保存・評価前にドキュメント検証が必要です。</summary>
        [JsonConstructor]
        public AppearanceTrack(string id, string name, string kind, bool enabled, AppearanceTarget target,
            string property, string blend, string interpolation, double supportStart, double supportEnd,
            IEnumerable<AppearanceKey> keys)
        {
            Id = id;
            Name = name;
            Kind = kind;
            Enabled = enabled;
            Target = target;
            Property = property;
            Blend = blend;
            Interpolation = interpolation;
            SupportStart = supportStart;
            SupportEnd = supportEnd;
            Keys = ImmutableModelCollection.Copy(keys);
        }

        /// <summary>ドキュメント内で一意な識別子を取得します。</summary>
        [JsonProperty("id", Order = 0, Required = Required.Always)]
        public string Id { get; }

        /// <summary>表示用の名前を取得します。省略可能です。</summary>
        [JsonProperty("name", Order = 1, NullValueHandling = NullValueHandling.Ignore, Required = Required.DisallowNull)]
        public string Name { get; }

        /// <summary>種類（<see cref="AppearanceTrackKinds"/>）を取得します。</summary>
        [JsonProperty("kind", Order = 2, Required = Required.Always)]
        public string Kind { get; }

        /// <summary>評価・適用するかどうかを取得します。falseでもデータは保持します。</summary>
        [JsonProperty("enabled", Order = 3, Required = Required.Always)]
        public bool Enabled { get; }

        /// <summary>対象のRendererとMaterial slotを取得します。</summary>
        [JsonProperty("target", Order = 4, Required = Required.Always)]
        public AppearanceTarget Target { get; }

        /// <summary>Color・Float・Vectorの対象プロパティ名を取得します。他の種類ではnullです。</summary>
        [JsonProperty("property", Order = 5, NullValueHandling = NullValueHandling.Ignore, Required = Required.DisallowNull)]
        public string Property { get; }

        /// <summary>Color・Float・Vectorの合成方法（<see cref="AppearanceBlendModes"/>）を取得します。他の種類ではnullです。</summary>
        [JsonProperty("blend", Order = 6, NullValueHandling = NullValueHandling.Ignore, Required = Required.DisallowNull)]
        public string Blend { get; }

        /// <summary>補間方式を取得します。現在はyaw-smoothstepのみです。</summary>
        [JsonProperty("interpolation", Order = 7, Required = Required.Always)]
        public string Interpolation { get; }

        /// <summary>中立へ戻る支持区間の開始角度を取得します。</summary>
        [JsonProperty("supportStart", Order = 8, Required = Required.Always)]
        public double SupportStart { get; }

        /// <summary>開始角度から正方向に展開した支持区間の終了角度を取得します。</summary>
        [JsonProperty("supportEnd", Order = 9, Required = Required.Always)]
        public double SupportEnd { get; }

        /// <summary>支持区間内でYaw昇順に並んだキーを取得します。</summary>
        [JsonProperty("keys", Order = 10, Required = Required.Always)]
        public IReadOnlyList<AppearanceKey> Keys { get; }
    }

    /// <summary>外観トラックの対象です。</summary>
    public sealed class AppearanceTarget
    {
        /// <summary>対象を生成します。</summary>
        [JsonConstructor]
        public AppearanceTarget(int meshBinding, int materialSlot)
        {
            MeshBinding = meshBinding;
            MaterialSlot = materialSlot;
        }

        /// <summary>meshBindingsのインデックスを取得します。</summary>
        [JsonProperty("meshBinding", Order = 0, Required = Required.Always)]
        public int MeshBinding { get; }

        /// <summary>Material slot。-1はRenderer全体（visibilityだけが使えます）。</summary>
        [JsonProperty("materialSlot", Order = 1, Required = Required.Always)]
        public int MaterialSlot { get; }
    }

    /// <summary>外観トラックのキーです。</summary>
    public sealed class AppearanceKey
    {
        /// <summary>キーを生成します。</summary>
        [JsonConstructor]
        public AppearanceKey(double yaw, IEnumerable<double> value)
        {
            Yaw = yaw;
            Value = ImmutableModelCollection.Copy(value);
        }

        /// <summary>支持区間と同じ展開済みYaw角度を取得します。</summary>
        [JsonProperty("yaw", Order = 0, Required = Required.Always)]
        public double Yaw { get; }

        /// <summary>キーの値。visibility・opacity・floatは1成分、color・vectorは4成分です。</summary>
        [JsonProperty("value", Order = 1, Required = Required.Always)]
        public IReadOnlyList<double> Value { get; }
    }
}
