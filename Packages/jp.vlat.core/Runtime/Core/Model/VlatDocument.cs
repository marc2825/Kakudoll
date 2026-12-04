using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace VLat.Core.Model
{
    /// <summary>1体のアバターに対するVLat差分ドキュメントを表します。</summary>
    public sealed class VlatDocument
    {
        /// <summary>VLat差分ドキュメントを生成します。</summary>
        /// <param name="vlat">フォーマット情報と対象アバター情報。</param>
        /// <param name="buffers">外部バイナリバッファの定義。</param>
        /// <param name="bufferViews">バイナリバッファ内の範囲定義。</param>
        /// <param name="textures">テクスチャ定義。</param>
        /// <param name="angleBands">角度帯の定義。</param>
        /// <param name="layers">差分レイヤの定義。</param>
        /// <param name="keyformGroups">v0.2のキー集合。v0.1では省略します。</param>
        /// <param name="appearanceTracks">視点依存の外観トラック（v0.3、省略可）。</param>
        public VlatDocument(
            VlatMetadata vlat,
            IEnumerable<VlatBuffer> buffers,
            IEnumerable<VlatBufferView> bufferViews,
            IEnumerable<VlatTexture> textures,
            IEnumerable<AngleBand> angleBands,
            IEnumerable<VlatLayer> layers,
            IEnumerable<KeyformGroup> keyformGroups = null,
            IEnumerable<AppearanceTrack> appearanceTracks = null)
            : this(vlat, buffers, bufferViews, textures, angleBands, layers, keyformGroups, appearanceTracks, null, null)
        {
        }

        // JSON の読み込みと WithExtensions 用。JObject を引数に持つ公開のコンストラクターを作らない
        // （作ると、文書を作るだけの全アセンブリが Newtonsoft.Json の参照を要求される）。
        [JsonConstructor]
        private VlatDocument(
            VlatMetadata vlat,
            IEnumerable<VlatBuffer> buffers,
            IEnumerable<VlatBufferView> bufferViews,
            IEnumerable<VlatTexture> textures,
            IEnumerable<AngleBand> angleBands,
            IEnumerable<VlatLayer> layers,
            IEnumerable<KeyformGroup> keyformGroups,
            IEnumerable<AppearanceTrack> appearanceTracks,
            IEnumerable<string> extensionsRequired,
            JObject extensions)
        {
            Metadata = vlat;
            Buffers = ImmutableModelCollection.Copy(buffers);
            BufferViews = ImmutableModelCollection.Copy(bufferViews);
            Textures = ImmutableModelCollection.Copy(textures);
            AngleBands = ImmutableModelCollection.Copy(angleBands);
            Layers = ImmutableModelCollection.Copy(layers);
            KeyformGroups = ImmutableModelCollection.Copy(keyformGroups);
            AppearanceTracks = ImmutableModelCollection.Copy(appearanceTracks);
            ExtensionsRequired = ImmutableModelCollection.Copy(extensionsRequired);
            Extensions = extensions == null ? null : (JObject)extensions.DeepClone();
        }

        /// <summary>拡張（v0.5）を付けた写しを返します。他の内容は同じです。</summary>
        /// <param name="extensionsRequired">読み込みに必須の拡張の名前（null・空なら無し）。</param>
        /// <param name="extensions">拡張（null なら無し。中身は解釈せずに残す）。</param>
        /// <returns>拡張を付けた文書。</returns>
        public VlatDocument WithExtensions(IEnumerable<string> extensionsRequired, JObject extensions) =>
            new VlatDocument(Metadata, Buffers, BufferViews, Textures, AngleBands, Layers, KeyformGroups, AppearanceTracks, extensionsRequired, extensions);

        /// <summary>フォーマット情報と対象アバター情報を取得します。</summary>
        [JsonProperty("vlat", Order = 0, Required = Required.Always)]
        public VlatMetadata Metadata { get; }

        /// <summary>外部バイナリバッファの定義を取得します。</summary>
        [JsonProperty("buffers", Order = 1, Required = Required.DisallowNull)]
        public IReadOnlyList<VlatBuffer> Buffers { get; }

        /// <summary>バイナリバッファ内の範囲定義を取得します。</summary>
        [JsonProperty("bufferViews", Order = 2, Required = Required.DisallowNull)]
        public IReadOnlyList<VlatBufferView> BufferViews { get; }

        /// <summary>テクスチャ定義を取得します。</summary>
        [JsonProperty("textures", Order = 3, Required = Required.DisallowNull)]
        public IReadOnlyList<VlatTexture> Textures { get; }

        /// <summary>角度帯の定義を取得します。</summary>
        [JsonProperty("angleBands", Order = 4, Required = Required.Always)]
        public IReadOnlyList<AngleBand> AngleBands { get; }

        /// <summary>差分レイヤの定義を取得します。</summary>
        [JsonProperty("layers", Order = 5, Required = Required.Always)]
        public IReadOnlyList<VlatLayer> Layers { get; }

        /// <summary>v0.2のキー集合を取得します。</summary>
        [JsonProperty("keyformGroups", Order = 6, Required = Required.DisallowNull)]
        public IReadOnlyList<KeyformGroup> KeyformGroups { get; }

        /// <summary>旧v0.1出力に拡張フィールドを書き込まないための条件を返します。</summary>
        public bool ShouldSerializeKeyformGroups() => KeyformGroups.Count > 0;

        /// <summary>視点依存の外観トラック（v0.3拡張）を取得します。空なら出力しません。</summary>
        [JsonProperty("appearanceTracks", Order = 7, Required = Required.DisallowNull)]
        public IReadOnlyList<AppearanceTrack> AppearanceTracks { get; }

        /// <summary>外観トラックがあるときだけJSONへ出力します。</summary>
        public bool ShouldSerializeAppearanceTracks() => AppearanceTracks.Count > 0;

        /// <summary>
        /// 読み込みに必須の拡張の名前（v0.5）。この実装が知らない名前があれば、文書は読み込めません（<see cref="Extensions"/>の他の拡張は無視して残ります）。
        /// </summary>
        [JsonProperty("extensionsRequired", Order = 8, Required = Required.DisallowNull)]
        public IReadOnlyList<string> ExtensionsRequired { get; }

        /// <summary>ExtensionsRequiredが空のときは書き出しません。</summary>
        public bool ShouldSerializeExtensionsRequired() => ExtensionsRequired.Count > 0;

        /// <summary>拡張（v0.5）。名前 → 内容。この実装は中身を解釈せず、保存のときにそのまま残します。</summary>
        [JsonProperty("extensions", Order = 9, NullValueHandling = NullValueHandling.Ignore)]
        public JObject Extensions { get; }
    }

    /// <summary>VLatフォーマット情報と対象アバター情報を表します。</summary>
    public sealed class VlatMetadata
    {
        /// <summary>VLatフォーマット情報を生成します。</summary>
        /// <param name="version">SemVer形式のフォーマットバージョン。</param>
        /// <param name="generator">生成したツールの識別名。</param>
        /// <param name="targetAvatar">対象アバター情報。</param>
        [JsonConstructor]
        public VlatMetadata(string version, string generator, TargetAvatar targetAvatar)
        {
            Version = version;
            Generator = generator;
            TargetAvatar = targetAvatar;
        }

        /// <summary>SemVer形式のフォーマットバージョンを取得します。</summary>
        [JsonProperty("version", Order = 0, Required = Required.Always)]
        public string Version { get; }

        /// <summary>生成したツールの識別名を取得します。</summary>
        [JsonProperty("generator", Order = 1, Required = Required.Always)]
        public string Generator { get; }

        /// <summary>対象アバター情報を取得します。</summary>
        [JsonProperty("targetAvatar", Order = 2, Required = Required.Always)]
        public TargetAvatar TargetAvatar { get; }
    }

    /// <summary>外部バイナリバッファを表します。</summary>
    public sealed class VlatBuffer
    {
        /// <summary>外部バイナリバッファ定義を生成します。</summary>
        /// <param name="uri">JSONファイルを基準とした相対URI。</param>
        /// <param name="byteLength">バッファのバイト長。</param>
        [JsonConstructor]
        public VlatBuffer(string uri, long byteLength)
        {
            Uri = uri;
            ByteLength = byteLength;
        }

        /// <summary>JSONファイルを基準とした相対URIを取得します。</summary>
        [JsonProperty("uri", Order = 0, Required = Required.Always)]
        public string Uri { get; }

        /// <summary>バッファのバイト長を取得します。</summary>
        [JsonProperty("byteLength", Order = 1, Required = Required.Always)]
        public long ByteLength { get; }
    }

    /// <summary>バイナリバッファ内の連続した範囲を表します。</summary>
    public sealed class VlatBufferView
    {
        /// <summary>バッファ範囲を生成します。</summary>
        /// <param name="buffer">参照するbuffers配列のインデックス。</param>
        /// <param name="byteOffset">バッファ先頭からのバイトオフセット。</param>
        /// <param name="byteLength">範囲のバイト長。</param>
        [JsonConstructor]
        public VlatBufferView(int buffer, long byteOffset, long byteLength)
        {
            Buffer = buffer;
            ByteOffset = byteOffset;
            ByteLength = byteLength;
        }

        /// <summary>参照するbuffers配列のインデックスを取得します。</summary>
        [JsonProperty("buffer", Order = 0, Required = Required.Always)]
        public int Buffer { get; }

        /// <summary>バッファ先頭からのバイトオフセットを取得します。</summary>
        [JsonProperty("byteOffset", Order = 1, Required = Required.Always)]
        public long ByteOffset { get; }

        /// <summary>範囲のバイト長を取得します。</summary>
        [JsonProperty("byteLength", Order = 2, Required = Required.Always)]
        public long ByteLength { get; }
    }

    /// <summary>外部URIまたはbufferViewを参照するテクスチャを表します。</summary>
    public sealed class VlatTexture
    {
        /// <summary>テクスチャ定義を生成します。</summary>
        /// <param name="name">表示用の名前。</param>
        /// <param name="uri">外部テクスチャの相対URI。</param>
        /// <param name="bufferView">埋め込み画像を格納するbufferView。</param>
        /// <param name="mimeType">埋め込み画像のMIMEタイプ。</param>
        [JsonConstructor]
        public VlatTexture(string name, string uri, int? bufferView, string mimeType)
        {
            Name = name;
            Uri = uri;
            BufferView = bufferView;
            MimeType = mimeType;
        }

        /// <summary>表示用の名前を取得します。</summary>
        [JsonProperty("name", Order = 0, NullValueHandling = NullValueHandling.Ignore, Required = Required.DisallowNull)]
        public string Name { get; }

        /// <summary>外部テクスチャの相対URIを取得します。</summary>
        [JsonProperty("uri", Order = 1, NullValueHandling = NullValueHandling.Ignore, Required = Required.DisallowNull)]
        public string Uri { get; }

        /// <summary>埋め込み画像を格納するbufferViewを取得します。</summary>
        [JsonProperty("bufferView", Order = 2, NullValueHandling = NullValueHandling.Ignore, Required = Required.DisallowNull)]
        public int? BufferView { get; }

        /// <summary>埋め込み画像のMIMEタイプを取得します。</summary>
        [JsonProperty("mimeType", Order = 3, NullValueHandling = NullValueHandling.Ignore, Required = Required.DisallowNull)]
        public string MimeType { get; }
    }
}
