using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using VLat.Core.Evaluation;
using VLat.Core.Model;
using VLat.Core.Serialization;

namespace Kakudoll.Transfer;

/// <summary>出力先の軸に変換する前の、検証済みの形状キーと基準頂点です。</summary>
public sealed class ShapeSource
{
    private readonly Vector3[][] deltas;
    private readonly bool[] active;

    /// <summary>メッシュのローカル座標、元インデックス順です。</summary>
    public IReadOnlyList<Vector3> Positions { get; }

    /// <summary>キーの配置、支持区間、補間方法です。</summary>
    public ViewKeyGrid Grid { get; }

    /// <summary>頭部座標内の視点の枠。未指定のときは null です。</summary>
    public ViewFrame ViewFrame { get; }

    /// <summary>元の文書で形状以外に使われていた機能を報告します。</summary>
    public bool SkippedTracks { get; }

    /// <summary>同じモデルに複数の文書を追加する場合の識別番号です。0 は従来の無番号です。</summary>
    public byte Part { get; }

    /// <summary>位置差分のあるキーだけを元の順に列挙します。</summary>
    public IEnumerable<int> MorphKeys => Enumerable.Range(0, active.Length).Where(i => active[i]);

    /// <summary>空のキーを飛ばしても元のキー番号を維持する ASCII 名です。</summary>
    public string MorphName(int key)
    {
        if (!active[key]) return "";
        return Part == 0 ? $"KD_View_{key:D2}" : $"KD_View_{Part:D2}_{key:D2}";
    }

    /// <summary>指定キーの補正前からの位置差分を元の頂点順で返します。</summary>
    public ReadOnlySpan<Vector3> Deltas(int key) => deltas[key];

    /// <summary>参照実装で文書と外部バッファを検証し、補正前のメッシュを照合します。</summary>
    public static ShapeSource Load(string document, string mesh, bool geometryOnly = false, string part = null)
    {
        byte number = 0;
        if (part != null && (!byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out number) ||
                             number is < 1 or > 99))
            throw new ArgumentException("--part は 1～99 のパーツ番号を指定してください。");
        var result = VlatSerializer.Load(Path.GetFullPath(document));
        if (!result.Success) throw new InvalidDataException("文書を開けません。" +
            string.Join(" / ", result.Diagnostics.Select(d => d.Message)));
        if (result.Document.KeyformGroups.Count != 1)
            throw new InvalidDataException("位置差分を含む Keyform グループが 1 つ必要です。");
        return new ShapeSource(result, mesh, geometryOnly, number);
    }

    private ShapeSource(VlatLoadResult loaded, string mesh, bool geometryOnly, byte part)
    {
        Part = part;
        var doc = loaded.Document;
        var group = doc.KeyformGroups[0];
        SkippedTracks = doc.AppearanceTracks.Count > 0 || group.Keys.Any(k => k.Delta?.Normals != null);
        if (SkippedTracks && !geometryOnly)
            throw new InvalidDataException("外観トラックまたは法線差分があります。位置だけを変換する場合は --geometry-only を指定してください。");
        var avatar = doc.Metadata.TargetAvatar;
        ViewFrame = avatar.ViewFrame;
        Positions = ReferenceMesh.Read(mesh, avatar.MeshBindings[group.MeshBinding], group.TopologyHash);
        Grid = new YawKeyformEvaluator(group).Grid;
        deltas = new Vector3[Grid.KeyCount][];
        active = new bool[Grid.KeyCount];

        ReadOnlySpan<byte> View(int index)
        {
            var view = doc.BufferViews[index];
            return loaded.Buffers[view.Buffer].AsSpan(checked((int)view.ByteOffset), checked((int)view.ByteLength));
        }

        // キー間の評価を挟まず、検証済みのスパース差分を正確に展開する。空の格子点も重みに必要。
        for (var key = 0; key < Grid.KeyCount; key++)
        {
            var delta = group.Keys[key].Delta;
            var output = deltas[key] = new Vector3[Positions.Count];
            if (delta == null) continue;
            var indices = View(delta.Indices.BufferView);
            var positions = View(delta.Positions.BufferView);
            for (var i = 0; i < indices.Length / 4; i++)
            {
                var vertex = BinaryPrimitives.ReadInt32LittleEndian(indices[(4 * i)..]);
                output[vertex] = ReferenceMesh.Position(positions[(12 * i)..]);
                active[key] |= output[vertex] != Vector3.Zero;
            }
        }
        if (!active.Any(b => b)) throw new InvalidDataException("補正が空です。少なくとも 1 キーに位置差分を指定してください。");
    }
}
