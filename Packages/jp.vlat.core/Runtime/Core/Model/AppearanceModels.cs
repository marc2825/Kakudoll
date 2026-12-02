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

        /// <summary>テクスチャの切り替え（v0.4）。値はtextures配列の番号（-1は元のテクスチャ）。中立は元のテクスチャ。</summary>
        public const string Texture = "texture";

        /// <summary>Render Queueのオフセット（v0.4）。値は整数。中立は0（元のRender Queue）。補間せず切り替えます。</summary>
        public const string RenderQueue = "renderQueue";

        /// <summary>値の成分数を返します。未知の種類は0です。</summary>
        public static int Components(string kind)
        {
            switch (kind)
            {
                case Visibility:
                case Opacity:
                case Float:
                case Texture:
                case RenderQueue:
                    return 1;
                case Color:
                case Vector:
                    return 4;
                default:
                    return 0;
            }
        }

        /// <summary>Materialのプロパティ名と合成方法を持つ種類かどうかを返します。</summary>
        public static bool HasProperty(string kind) => kind == Color || kind == Float || kind == Vector || kind == Texture;

        /// <summary>値を補間せず、重みの最も大きいもの（中立を含む）に切り替える種類かどうか。</summary>
        public static bool IsDiscrete(string kind) => kind == Texture || kind == RenderQueue;

        /// <summary>v0.4で追加した種類かどうか（文書の版を決めるのに使います）。</summary>
        public static bool IsV04Kind(string kind) => kind == Texture || kind == RenderQueue;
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

        /// <summary>テクスチャ: 重みの最も大きいテクスチャに切り替えます（v0.4）。</summary>
        public const string Switch = "switch";

        /// <summary>テクスチャ: 重みで色を混ぜます（v0.4）。対応しない経路では切り替えで近似します。</summary>
        public const string Crossfade = "crossfade";
    }

    /// <summary>補間方式の文字列定数です。</summary>
    public static class ViewInterpolations
    {
        /// <summary>Yawだけ（v0.2・v0.3）。</summary>
        public const string Yaw = "yaw-smoothstep";

        /// <summary>YawとPitchの格子（v0.4）。キーはPitchの段ごとに同じYawの列を持ちます。</summary>
        public const string YawPitch = "yaw-pitch-smoothstep";

        /// <summary>Yawだけ、キーとキーの間は直線（v0.5）。支持区間の両端（中立との間）はsmoothstep。</summary>
        public const string YawLinear = "yaw-linear";

        /// <summary>YawとPitchの格子、キーとキーの間は直線（v0.5）。支持区間の両端はsmoothstep。</summary>
        public const string YawPitchLinear = "yaw-pitch-linear";

        /// <summary>YawとPitchの格子か（yaw-pitch-smoothstep・yaw-pitch-linear）。</summary>
        public static bool IsGrid(string interpolation) => interpolation == YawPitch || interpolation == YawPitchLinear;

        /// <summary>キーとキーの間が直線か（yaw-linear・yaw-pitch-linear）。</summary>
        public static bool IsLinear(string interpolation) => interpolation == YawLinear || interpolation == YawPitchLinear;

        /// <summary>この実装が知っている補間か。</summary>
        public static bool IsKnown(string interpolation) =>
            interpolation == Yaw || interpolation == YawPitch || interpolation == YawLinear || interpolation == YawPitchLinear;
    }

    /// <summary>
    /// Shaderに依存しない外観の意味（v0.4）。トラックは<c>property</c>の代わりに<c>semantic</c>を持てます。
    /// 実際のプロパティはRuntimeのShaderプロファイルが決め、プロファイルのないShaderでは未対応として報告します。
    /// </summary>
    public static class AppearanceSemantics
    {
        /// <summary>輪郭線だけの表示（visibility）。</summary>
        public const string Outline = "outline";

        /// <summary>輪郭線の幅（float）。</summary>
        public const string OutlineWidth = "outline.width";

        /// <summary>輪郭線の色（color）。</summary>
        public const string OutlineColor = "outline.color";

        /// <summary>影の色（color）。</summary>
        public const string ShadowColor = "shading.shadowColor";

        /// <summary>陰影の境界（float。明暗が切り替わる位置）。</summary>
        public const string ShadingThreshold = "shading.threshold";

        /// <summary>陰影の境界のぼかし（float）。</summary>
        public const string ShadingSoftness = "shading.softness";

        /// <summary>陰影に使う光の向きの上書き（vector）。</summary>
        public const string LightDirection = "shading.lightDirection";

        /// <summary>深度オフセット（float、m、視点へ近づける向きが正）。描画順序ではなく深度テストの結果を変えます。</summary>
        public const string DepthOffset = "render.depthOffset";

        /// <summary>主テクスチャ（texture）。</summary>
        public const string MainTexture = "texture.main";

        /// <summary>影のテクスチャ（texture）。</summary>
        public const string ShadowTexture = "texture.shadow";

        /// <summary>発光のテクスチャ（texture）。</summary>
        public const string EmissionTexture = "texture.emission";

        /// <summary>法線マップ（texture）。混ぜると向きが正規化されないため、切り替えだけを推奨します。</summary>
        public const string NormalTexture = "texture.normal";

        /// <summary>意味に対応するトラックの種類。未知の意味はnull。</summary>
        public static string KindOf(string semantic)
        {
            switch (semantic)
            {
                case Outline: return AppearanceTrackKinds.Visibility;
                case OutlineWidth:
                case ShadingThreshold:
                case ShadingSoftness:
                case DepthOffset:
                    return AppearanceTrackKinds.Float;
                case OutlineColor:
                case ShadowColor:
                    return AppearanceTrackKinds.Color;
                case LightDirection:
                    return AppearanceTrackKinds.Vector;
                case MainTexture:
                case ShadowTexture:
                case EmissionTexture:
                case NormalTexture:
                    return AppearanceTrackKinds.Texture;
                default:
                    return null;
            }
        }

        /// <summary>既知の意味の一覧。</summary>
        public static readonly string[] All =
        {
            Outline, OutlineWidth, OutlineColor, ShadowColor, ShadingThreshold, ShadingSoftness, LightDirection,
            DepthOffset, MainTexture, ShadowTexture, EmissionTexture, NormalTexture,
        };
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
            IEnumerable<AppearanceKey> keys, string semantic = null, double? pitchSupportStart = null, double? pitchSupportEnd = null)
        {
            Semantic = semantic;
            PitchSupportStart = pitchSupportStart;
            PitchSupportEnd = pitchSupportEnd;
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

        /// <summary>
        /// キーを取得します。Yawだけの補間ではYaw昇順。yaw-pitch-smoothstepではPitchの段ごと（Pitch昇順）に、同じYawの列を昇順に並べます。
        /// </summary>
        [JsonProperty("keys", Order = 10, Required = Required.Always)]
        public IReadOnlyList<AppearanceKey> Keys { get; }

        /// <summary>Shaderに依存しない意味（<see cref="AppearanceSemantics"/>、v0.4）。<see cref="Property"/>とは同時に使えません。</summary>
        [JsonProperty("semantic", Order = 11, NullValueHandling = NullValueHandling.Ignore, Required = Required.DisallowNull)]
        public string Semantic { get; }

        /// <summary>Pitchの支持区間の開始（度、v0.4のyaw-pitch-smoothstepだけ）。</summary>
        [JsonProperty("pitchSupportStart", Order = 12, NullValueHandling = NullValueHandling.Ignore, Required = Required.DisallowNull)]
        public double? PitchSupportStart { get; }

        /// <summary>Pitchの支持区間の終了（度、v0.4のyaw-pitch-smoothstepだけ）。</summary>
        [JsonProperty("pitchSupportEnd", Order = 13, NullValueHandling = NullValueHandling.Ignore, Required = Required.DisallowNull)]
        public double? PitchSupportEnd { get; }

        /// <summary>Pitchを使う補間かどうか。</summary>
        [JsonIgnore]
        public bool UsesPitch => ViewInterpolations.IsGrid(Interpolation);

        /// <summary>キーとキーの間が直線か（v0.5のyaw-linear・yaw-pitch-linear）。</summary>
        [JsonIgnore]
        public bool UsesLinear => ViewInterpolations.IsLinear(Interpolation);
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
        public AppearanceKey(double yaw, IEnumerable<double> value, double? pitch = null)
        {
            Yaw = yaw;
            Value = ImmutableModelCollection.Copy(value);
            Pitch = pitch;
        }

        /// <summary>支持区間と同じ展開済みYaw角度を取得します。</summary>
        [JsonProperty("yaw", Order = 0, Required = Required.Always)]
        public double Yaw { get; }

        /// <summary>キーの値。visibility・opacity・float・texture・renderQueueは1成分、color・vectorは4成分です。</summary>
        [JsonProperty("value", Order = 1, Required = Required.Always)]
        public IReadOnlyList<double> Value { get; }

        /// <summary>Pitch（度、v0.4のyaw-pitch-smoothstepだけ）。見下ろす向き（視点が上）が正。</summary>
        [JsonProperty("pitch", Order = 2, NullValueHandling = NullValueHandling.Ignore, Required = Required.DisallowNull)]
        public double? Pitch { get; }
    }
}
