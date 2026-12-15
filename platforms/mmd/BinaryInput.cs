using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Kakudoll.Mmd;

// 読み取り時にオフセットと件数を検査し、未変更のセクションは元のバイト列で引き継ぐ。
internal sealed class BinaryInput(byte[] bytes)
{
    internal int Position { get; private set; }
    internal int Remaining => bytes.Length - Position;

    internal static byte[] Load(string path, int maxMiB)
    {
        using var file = File.OpenRead(path);
        if (file.Length > maxMiB * 1024L * 1024) throw new InvalidDataException($"入力は {maxMiB} MiB までです。");
        var result = new byte[(int)file.Length];
        file.ReadExactly(result);
        return result;
    }

    internal ReadOnlySpan<byte> Take(int size)
    {
        if (size < 0 || size > Remaining) throw new InvalidDataException($"位置 {Position} でデータが途切れています。");
        var span = bytes.AsSpan(Position, size);
        Position += size;
        return span;
    }

    internal int Byte() => Take(1)[0];
    internal int UInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
    internal int Int32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
    internal float Floating()
    {
        var f = BinaryPrimitives.ReadSingleLittleEndian(Take(4));
        if (!float.IsFinite(f)) throw new InvalidDataException("非有限値があります。");
        return f;
    }

    internal Vector3 Vector() => new(Floating(), Floating(), Floating());

    internal int Count(int minimum, int max = 10_000_000)
    {
        var count = Int32();
        if (count < 0 || count > max || count > Remaining / minimum)
            throw new InvalidDataException($"位置 {Position - 4} の件数が不正です。");
        return count;
    }

    internal void Records(int size) => Take(Count(size) * size);
    internal int Index(int width, bool unsigned = false) => width switch
    {
        1 => unsigned ? Byte() : (sbyte)Byte(),
        2 => unsigned ? UInt16() : (short)UInt16(),
        4 => Int32(),
        _ => throw new InvalidDataException("インデックスの幅が不正です。")
    };

    internal string Text(Encoding encoding) => encoding.GetString(Take(Count(1, 8 * 1024 * 1024)));
    internal void End()
    {
        if (Remaining != 0) throw new InvalidDataException("未対応の末尾データがあります。");
    }
}
