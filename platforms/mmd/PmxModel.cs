using System.Numerics;
using System.Text;

namespace Kakudoll.Mmd;

internal sealed class PmxModel
{
    private readonly byte[] data;
    private readonly BinaryInput input;
    private readonly bool version21;
    private readonly Encoding encoding;
    private readonly int extraUv, vertex, texture, material, bone, morph, rigid;
    private readonly int morphStart, morphCount, displayStart, displayCount, displayEnd;
    private readonly HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (int Start, int Count)> generated = new(StringComparer.Ordinal);

    internal string Name { get; }
    internal Vector3[] Positions { get; }

    internal PmxModel(byte[] source)
    {
        data = source;
        var r = input = new BinaryInput(data);
        if (!r.Take(4).SequenceEqual("PMX "u8)) throw new InvalidDataException("PMX のヘッダーが不正です。");
        version21 = r.Floating() switch
        {
            2f => false,
            2.1f => true,
            _ => throw new InvalidDataException("PMX 2.0 / 2.1 に対応します。")
        };
        if (r.Byte() != 8) throw new InvalidDataException("PMX の設定サイズが不正です。");
        encoding = r.Byte() switch
        {
            0 => new UnicodeEncoding(false, false, true),
            1 => new UTF8Encoding(false, true),
            _ => throw new InvalidDataException("PMX の文字コードが不正です。")
        };
        extraUv = r.Byte();
        if (extraUv > 4) throw new InvalidDataException("追加 UV が 4 を超えています。");
        int Width() => r.Byte() switch { 1 => 1, 2 => 2, 4 => 4, _ => throw new InvalidDataException("PMX の番号幅が不正です。") };
        vertex = Width(); texture = Width(); material = Width();
        bone = Width(); morph = Width(); rigid = Width();
        Name = Text(); Text(); Text(); Text();
        Positions = new Vector3[r.Count(38 + bone + 16 * extraUv, 2_000_000)];
        if (Positions.Length == 0 || (vertex < 4 && Positions.Length > 1 << (8 * vertex)))
            throw new InvalidDataException("PMX の頂点数が不正です。");
        for (var i = 0; i < Positions.Length; i++)
        {
            Positions[i] = r.Vector();
            r.Take(20 + 16 * extraUv);
            var weightBytes = r.Byte() switch
            {
                0 => bone,                     // BDEF1
                1 => 2 * bone + 4,             // BDEF2
                2 => 4 * bone + 16,            // BDEF4
                3 => 2 * bone + 40,            // SDEF
                4 when version21 => 4 * bone + 16, // QDEF
                _ => throw new InvalidDataException("未対応の PMX スキニングです。")
            };
            r.Take(weightBytes + 4);
        }

        var faces = r.Count(vertex);
        if (faces == 0 || faces % 3 != 0) throw new InvalidDataException("三角形の頂点数が不正です。");
        for (var i = 0; i < faces; i++) VertexIndex();
        for (var n = r.Count(4); n > 0; n--) Text();
        for (var n = r.Count(83); n > 0; n--)
        {
            Text(); Text();
            r.Take(65 + 2 * texture);
            r.Byte(); // スフィア
            r.Take(r.Byte() switch { 0 => texture, 1 => 1, _ => throw new InvalidDataException("Toon 指定が不正です。") });
            Text();
            var count = r.Int32();
            if (count < 0 || count % 3 != 0 || count > faces) throw new InvalidDataException("材質の三角形数が不正です。");
            faces -= count;
        }
        if (faces != 0) throw new InvalidDataException("材質ごとの三角形数が一致しません。");

        for (var n = r.Count(26); n > 0; n--) Bone();
        morphStart = r.Position;
        morphCount = r.Count(14);
        for (var n = 0; n < morphCount; n++) Morph();
        displayStart = r.Position;
        displayCount = r.Count(13);
        for (var n = 0; n < displayCount; n++)
        {
            Text(); Text(); r.Byte();
            for (var k = r.Count(2); k > 0; k--)
            {
                var kind = r.Byte();
                if (kind == 0) r.Take(bone);
                else if (kind != 1 || (uint)r.Index(morph) >= morphCount)
                    throw new InvalidDataException("表示枠の参照が不正です。");
            }
        }
        displayEnd = r.Position;
        Physics();
        r.End();
    }

    private string Text() => input.Text(encoding);
    private void VertexIndex()
    {
        if ((uint)input.Index(vertex, true) >= Positions.Length)
            throw new InvalidDataException("範囲外の PMX 頂点参照です。");
    }

    private void Bone()
    {
        var r = input;
        Text(); Text();
        r.Take(16 + bone);
        var flags = r.UInt16();
        r.Take((flags & 1) != 0 ? bone : 12);
        if ((flags & 0x300) != 0) r.Take(bone + 4);
        if ((flags & 0x400) != 0) r.Take(12);
        if ((flags & 0x800) != 0) r.Take(24);
        if ((flags & 0x2000) != 0) r.Take(4);
        if ((flags & 0x20) == 0) return;
        r.Take(bone + 8);
        for (var n = r.Count(bone + 1); n > 0; n--)
        {
            r.Take(bone);
            r.Take(r.Byte() switch { 0 => 0, 1 => 24, _ => throw new InvalidDataException("IK の角度制限が不正です。") });
        }
    }

    private void Morph()
    {
        var r = input;
        var name = Text();
        names.Add(name); names.Add(Text());
        r.Byte();
        var kind = r.Byte();
        var size = kind switch
        {
            0 => morph + 4,
            1 => vertex + 12,
            2 => bone + 28,
            >= 3 and <= 7 => vertex + 16,
            8 => material + 113,
            9 when version21 => morph + 4,
            10 when version21 => rigid + 25,
            _ => throw new InvalidDataException("未対応のモーフ種別です。")
        };
        if (kind == 1 || kind is >= 3 and <= 7)
        {
            var count = r.Count(size);
            if (kind == 1 && name.StartsWith("KD_View_", StringComparison.Ordinal) &&
                !generated.TryAdd(name, (r.Position, count)))
                throw new InvalidDataException("Kakudoll のモーフが重複しています。");
            for (var k = count; k > 0; k--) { VertexIndex(); r.Take(size - vertex); }
        }
        else r.Records(size);
    }

    // 再ベイクではモーフの名前だけで判断せず、全頂点の対応と位置差分も確かめる。
    internal void RequireBaked(IReadOnlyList<VertexMorph> expected)
    {
        foreach (var shape in expected)
        {
            if (!generated.TryGetValue(shape.Name, out var entry) || entry.Count != shape.Offsets.Count)
                throw new InvalidDataException("変換済み PMX のモーフがありません。先に PMX と VMD を一緒に生成してください。");
            var r = new BinaryInput(data);
            r.Take(entry.Start);
            foreach (var (index, delta) in shape.Offsets)
                if (r.Index(vertex, true) != index || r.Vector() != delta)
                    throw new InvalidDataException("変換済み PMX の頂点差分が一致しません。元の PMX から再生成してください。");
        }
    }

    private void Physics()
    {
        var r = input;
        for (var n = r.Count(69 + bone); n > 0; n--)
        {
            Text(); Text(); r.Take(bone + 61);
        }
        for (var n = r.Count(105 + 2 * rigid); n > 0; n--)
        {
            Text(); Text();
            if (r.Byte() > (version21 ? 5 : 0)) throw new InvalidDataException("ジョイントの種類が不正です。");
            r.Take(2 * rigid + 96);
        }
        if (!version21) return;
        for (var n = r.Count(141 + material); n > 0; n--)
        {
            Text(); Text();
            r.Take(material + 125);
            r.Records(rigid + vertex + 1);
            r.Records(vertex);
        }
    }

    internal void Write(Stream output, IReadOnlyList<VertexMorph> additions)
    {
        if (additions.Count == 0 || additions.Any(m => names.Contains(m.Name) || m.Offsets.Count == 0) ||
            additions.Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != additions.Count)
            throw new InvalidDataException("空のモーフ、または既存の名前と衝突するモーフがあります。元の PMX を指定してください。");
        if (morph < 4 && morphCount + additions.Count > 1 << (8 * morph - 1))
            throw new InvalidDataException("追加後のモーフ数が番号幅の上限を超えます。先に PMX 側で幅を広げてください。");

        using var writer = new BinaryWriter(output, Encoding.UTF8, true);
        void String(string s)
        {
            var encoded = encoding.GetBytes(s);
            writer.Write(encoded.Length); writer.Write(encoded);
        }
        void Index(int i, int size)
        {
            if (size == 1) writer.Write(checked((byte)i));
            else if (size == 2) writer.Write(checked((ushort)i));
            else writer.Write(i);
        }

        writer.Write(data, 0, morphStart);
        writer.Write(morphCount + additions.Count);
        writer.Write(data, morphStart + 4, displayStart - morphStart - 4);
        foreach (var shape in additions)
        {
            String(shape.Name); String(shape.Name);
            writer.Write((byte)4); writer.Write((byte)1);
            writer.Write(shape.Offsets.Count);
            foreach (var (id, delta) in shape.Offsets)
            {
                Index(id, vertex);
                writer.Write(delta.X); writer.Write(delta.Y); writer.Write(delta.Z);
            }
        }
        writer.Write(displayCount + 1);
        writer.Write(data, displayStart + 4, displayEnd - displayStart - 4);
        String("Kakudoll"); String("Kakudoll"); writer.Write((byte)0);
        writer.Write(additions.Count);
        for (var i = 0; i < additions.Count; i++)
        {
            writer.Write((byte)1);
            Index(morphCount + i, morph);
        }
        writer.Write(data, displayEnd, data.Length - displayEnd);
    }
}

internal sealed record VertexMorph(string Name, List<(int Index, Vector3 Offset)> Offsets);
