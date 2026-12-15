using System.Buffers.Binary;
using System.IO.Hashing;
using System.Numerics;
using System.Security.Cryptography;
using VLat.Core.Model;
using VLat.Core.Validation;

namespace Kakudoll.Transfer;

/// <summary>Unity が出力した補正前の頂点位置とトポロジーを文書に照合します。</summary>
public static class ReferenceMesh
{
    private const int MaxLength = 12 * 1024 * 1024;

    /// <summary>位置とトポロジーの両方が一致するときだけ、Unity のバインド座標を返します。</summary>
    public static Vector3[] Read(string path, MeshBinding binding, string topology)
    {
        using var file = File.OpenRead(path);
        if (file.Length is < 20 or > MaxLength) throw new InvalidDataException("基準メッシュの長さが不正です。");
        var data = new byte[(int)file.Length];
        file.ReadExactly(data);
        if (!data.AsSpan(0, 8).SequenceEqual("KDMESH01"u8))
            throw new InvalidDataException("Kakudoll の .kdmesh を指定してください。");
        int Offset(int at) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at, 4));
        var count = Offset(8);
        if (count != binding.VertexCount || count is < 1 or > VlatValidator.MaximumKeyformVertices ||
            data.Length < 12 + 12 * count + 8)
            throw new InvalidDataException("基準メッシュの頂点数が文書と一致しません。");
        var positions = data.AsSpan(12, 12 * count);
        var actual = $"xxh64:{XxHash64.HashToUInt64(positions):x16}";
        if (!string.Equals(actual, binding.PositionHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("頂点位置または頂点順が一致しません。元のパーツを確認してください。");

        var offset = 12 + positions.Length;
        var digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(data.AsSpan(offset)));
        if (!string.Equals(digest, topology, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("三角形またはサブメッシュの並びが一致しません。");
        var submeshes = Offset(offset + 4);
        if (Offset(offset) != count || submeshes < 1 || submeshes > (data.Length - offset - 8) / 8)
            throw new InvalidDataException("トポロジーのヘッダーが不正です。");
        offset += 8;
        var total = 0;
        for (var submesh = 0; submesh < submeshes; submesh++)
        {
            if (offset > data.Length - 8 || Offset(offset) != 0)
                throw new InvalidDataException("三角形のサブメッシュだけに対応します。");
            var length = Offset(offset + 4);
            offset += 8;
            if (length < 0 || length % 3 != 0 || length > (data.Length - offset) / 4 || length > 2_000_000 - total)
                throw new InvalidDataException("サブメッシュのインデックス数が不正です。");
            total += length;
            for (var i = 0; i < length; i++, offset += 4)
                if ((uint)Offset(offset) >= count) throw new InvalidDataException("三角形に範囲外の頂点があります。");
        }
        if (offset != data.Length || total == 0) throw new InvalidDataException("三角形が空か、余分なデータがあります。");
        var result = new Vector3[count];
        for (var i = 0; i < count; i++) result[i] = Position(positions.Slice(12 * i, 12));
        return result;
    }

    internal static Vector3 Position(ReadOnlySpan<byte> data)
    {
        var value = new Vector3(BinaryPrimitives.ReadSingleLittleEndian(data),
            BinaryPrimitives.ReadSingleLittleEndian(data[4..]), BinaryPrimitives.ReadSingleLittleEndian(data[8..]));
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z))
            throw new InvalidDataException("非有限の頂点位置を変換できません。");
        return value;
    }
}
