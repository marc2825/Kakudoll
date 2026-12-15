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
    private readonly int faceStart;
    private readonly List<(string Name, int Count)> surfaces = [];
    internal IReadOnlyList<(string Name, int Count)> Materials => surfaces;
    private readonly int morphStart, morphCount, displayStart, displayCount, displayEnd;
    private static readonly Encoding MmdEncoding = new UnicodeEncoding(false, false, true);
    // 読み込み時に書き換え候補をファイル順に控える。それ以外の領域はバイト列のまま保持する。
    private enum Field { Text, Qdef, MorphIndex, MorphGroup }
    private readonly record struct Rewrite(int Offset, Field Kind, int Count = 1);
    private readonly List<Rewrite> rewrites = [];
    private readonly HashSet<string> requires21 = new();
    private readonly HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> localMorphs = new(StringComparer.Ordinal);
    internal bool HasMorph(string name) => localMorphs.Contains(name);
    private readonly List<PmxBone> bones = [];
    private readonly HashSet<int> constrained = [];
    private readonly List<(int Index, string Name, int Start, int Count)> boneMorphs = [];
    private readonly Dictionary<int, (string Name, int Start, int Count)> groups = [];
    internal IReadOnlyList<PmxBone> Bones => bones;
    private readonly Dictionary<string, (int Start, int Count)> generated = new(StringComparer.Ordinal);

    internal string Name { get; }
    internal Vector3[] Positions { get; }
    internal int QdefCount { get; }
    internal bool MmdHeader => !version21 && encoding.CodePage == MmdEncoding.CodePage;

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
            0 => MmdEncoding,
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
            var skinning = r.Byte();
            if (skinning == 4)
            {
                QdefCount++;
                rewrites.Add(new Rewrite(r.Position - 1, Field.Qdef));
            }
            var weightBytes = skinning switch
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
        faceStart = r.Position;
        for (var i = 0; i < faces; i++) VertexIndex();
        for (var n = r.Count(4); n > 0; n--) Text();
        for (var n = r.Count(83); n > 0; n--)
        {
            var name = Text(); Text();
            r.Take(44);
            if ((r.Byte() & 0xe0) != 0) requires21.Add("材質の頂点カラー、点または線描画");
            r.Take(20 + 2 * texture);
            r.Byte(); // スフィア
            r.Take(r.Byte() switch { 0 => texture, 1 => 1, _ => throw new InvalidDataException("Toon 指定が不正です。") });
            Text();
            var count = r.Int32();
            if (count < 0 || count % 3 != 0 || count > faces) throw new InvalidDataException("材質の三角形数が不正です。");
            surfaces.Add((name, count));
            faces -= count;
        }
        if (faces != 0) throw new InvalidDataException("材質ごとの三角形数が一致しません。");

        for (var n = r.Count(26, 1_000_000); n > 0; n--) Bone();
        morphStart = r.Position;
        morphCount = r.Count(14);
        for (var n = 0; n < morphCount; n++) Morph(n);
        displayStart = r.Position;
        displayCount = r.Count(13);
        for (var n = 0; n < displayCount; n++)
        {
            Text(); Text(); r.Byte();
            for (var k = r.Count(2); k > 0; k--)
            {
                var kind = r.Byte();
                if (kind == 0) r.Take(bone);
                else
                {
                    rewrites.Add(new Rewrite(r.Position, Field.MorphIndex));
                    if (kind != 1 || (uint)r.Index(morph) >= morphCount)
                        throw new InvalidDataException("表示枠の参照が不正です。");
                }
            }
        }
        displayEnd = r.Position;
        Physics();
        r.End();
    }

    // 同じ位置の別頂点は分離できるが、複数の材質に属する同一の頂点は分離できない。
    internal MaterialVertices SelectMaterials(IReadOnlySet<string> requested)
    {
        var flags = new byte[Positions.Length];
        var found = new HashSet<string>(StringComparer.Ordinal);
        var r = new BinaryInput(data);
        r.Take(faceStart);
        foreach (var (name, count) in surfaces)
        {
            var selected = requested.Contains(name);
            if (selected && !found.Add(name))
                throw new InvalidDataException($"同名の材質が複数あります。「{name}」を特定できません。");
            if (selected && count == 0) throw new InvalidDataException($"材質「{name}」に面がありません。");
            var flag = (byte)(selected ? 1 : 2);
            for (var i = 0; i < count; i++) flags[r.Index(vertex, true)] |= flag;
        }
        foreach (var name in requested)
            if (!found.Contains(name)) throw new InvalidDataException($"材質「{name}」が見つかりません。--list-materials で確認してください。");
        if (found.Count == 0) throw new ArgumentException("対象の材質を指定してください。");
        return new MaterialVertices(flags);
    }

    private string Text()
    {
        var offset = input.Position;
        var value = input.Text(encoding);
        if (value.Length > 0 && encoding.CodePage != MmdEncoding.CodePage) rewrites.Add(new Rewrite(offset, Field.Text));
        return value;
    }

    internal void RequireMmdOutput(bool existingFile, bool qdefAsBdef4 = false)
    {
        var blocked = requires21.ToList();
        if (QdefCount > 0 && !qdefAsBdef4) blocked.Add("QDEF（近似を許可する場合は --qdef-as-bdef4）");
        if (blocked.Count > 0)
            throw new InvalidDataException("PMX 2.0 で保持できないデータがあります。" + string.Join("、", blocked) +
                "。PMX 2.1 対応ソフトで使う場合は --keep-pmx-format を指定してください。");
        if (existingFile && !MmdHeader)
            throw new InvalidDataException("MMD 本体では PMX 2.0 / UTF-16 が必要です。元の PMX から生成し直してください。");
    }
    private void VertexIndex()
    {
        if ((uint)input.Index(vertex, true) >= Positions.Length)
            throw new InvalidDataException("範囲外の PMX 頂点参照です。");
    }

    private void Bone()
    {
        var r = input;
        var name = Text(); Text();
        var position = r.Vector();
        var parent = r.Index(bone);
        r.Take(4); // 変形階層
        var flags = r.UInt16();
        bones.Add(new PmxBone(name, position, parent));
        // 付与、固定軸、物理後、外部親。IK は実際に影響を受けるリンクを記録する。
        if ((flags & 0x3700) != 0) constrained.Add(bones.Count - 1);
        r.Take((flags & 1) != 0 ? bone : 12);
        if ((flags & 0x300) != 0) r.Take(bone + 4);
        if ((flags & 0x400) != 0) r.Take(12);
        if ((flags & 0x800) != 0) r.Take(24);
        if ((flags & 0x2000) != 0) r.Take(4);
        if ((flags & 0x20) == 0) return;
        r.Take(bone + 8);
        for (var n = r.Count(bone + 1); n > 0; n--)
        {
            constrained.Add(r.Index(bone));
            r.Take(r.Byte() switch { 0 => 0, 1 => 24, _ => throw new InvalidDataException("IK の角度制限が不正です。") });
        }
    }

    private void Morph(int index)
    {
        var r = input;
        var name = Text();
        localMorphs.Add(name);
        names.Add(name); names.Add(Text());
        r.Byte();
        var kind = r.Byte();
        if (kind is 9 or 10) requires21.Add(kind == 9 ? "フリップモーフ" : "インパルスモーフ");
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
        else
        {
            var count = r.Count(size);
            if (kind is 0 or 9)
            {
                groups.Add(index, (name, r.Position, count));
                if (count > 0) rewrites.Add(new Rewrite(r.Position, Field.MorphGroup, count));
                for (var i = 0; i < count; i++)
                {
                    if ((uint)r.Index(morph) >= morphCount) throw new InvalidDataException("グループのモーフ参照が範囲外です。");
                    r.Floating();
                }
                return;
            }
            if (kind == 2) boneMorphs.Add((index, name, r.Position, count));
            r.Take(count * size);
        }
    }

    internal void CheckHeadChain(HashSet<int> chain, VmdMotion motion)
    {
        if (constrained.Overlaps(chain)) throw new InvalidDataException(
            "頭部の親子関係に IK、付与、固定軸、外部親または物理の影響があります。--head-poses または --poses を使ってください。");
        if (boneMorphs.Count == 0) return;
        // 表情用のグループが使われただけでは頭のボーンは変わらない。
        // 実際に有効なグループから到達できるモーフだけ検査する。循環しても一度しか訪問しない。
        var active = new HashSet<int>();
        var pending = new Queue<int>();
        foreach (var (index, group) in groups)
            if (motion.UsesMorph(group.Name) && active.Add(index)) pending.Enqueue(index);
        while (pending.TryDequeue(out var index))
        {
            var group = groups[index];
            var r = new BinaryInput(data);
            r.Take(group.Start);
            for (var i = 0; i < group.Count; i++)
            {
                var next = r.Index(morph);
                r.Take(4);
                if (active.Add(next) && groups.ContainsKey(next)) pending.Enqueue(next);
            }
        }
        foreach (var (index, name, start, count) in boneMorphs)
        {
            if (!active.Contains(index) && !motion.UsesMorph(name)) continue;
            var r = new BinaryInput(data);
            r.Take(start);
            for (var i = 0; i < count; i++)
            {
                if (chain.Contains(r.Index(bone))) throw new InvalidDataException(
                    "頭部にボーンモーフが影響する可能性があります。--head-poses または --poses を使ってください。");
                r.Take(28);
            }
        }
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
            Text(); Text();
            var target = r.Index(bone);
            r.Take(60);
            if (r.Byte() != 0) constrained.Add(target);
        }
        for (var n = r.Count(105 + 2 * rigid); n > 0; n--)
        {
            Text(); Text();
            var type = r.Byte();
            if (type > (version21 ? 5 : 0)) throw new InvalidDataException("ジョイントの種類が不正です。");
            if (type != 0) requires21.Add("拡張ジョイント");
            r.Take(2 * rigid + 96);
        }
        if (!version21) return;
        for (var n = r.Count(141 + material); n > 0; n--)
        {
            requires21.Add("ソフトボディ");
            Text(); Text();
            r.Take(material + 125);
            r.Records(rigid + vertex + 1);
            r.Records(vertex);
        }
    }

    internal void Write(Stream output, IReadOnlyList<VertexMorph> additions, bool forMmd = false, bool qdefAsBdef4 = false,
        byte part = 0)
    {
        if (qdefAsBdef4 && !forMmd) throw new ArgumentException("QDEF の近似変換は MMD 出力用です。");
        if (forMmd) RequireMmdOutput(false, qdefAsBdef4);
        if (part != 0 && generated.Keys.Any(n => n.StartsWith($"KD_View_{part:D2}_", StringComparison.Ordinal)))
            throw new InvalidDataException("同じパーツ番号の補正があります。別の --part を指定してください。");
        if (additions.Count == 0 || additions.Any(m => names.Contains(m.Name) || m.Offsets.Count == 0) ||
            additions.Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != additions.Count)
            throw new InvalidDataException("空のモーフ、または既存の名前と衝突するモーフがあります。元の PMX を指定してください。");
        var total = checked(morphCount + additions.Count);
        var width = Math.Max(morph, total <= 128 ? 1 : total <= 32768 ? 2 : 4);

        using var writer = new BinaryWriter(output, Encoding.UTF8, true);
        var target = forMmd ? MmdEncoding : encoding;
        void String(string s)
        {
            var encoded = target.GetBytes(s);
            if (encoded.Length > 8 * 1024 * 1024) throw new InvalidDataException("変換後の PMX 文字列が長すぎます。");
            writer.Write(encoded.Length); writer.Write(encoded);
        }
        var next = 0;
        void Copy(int start, int end)
        {
            while (next < rewrites.Count && rewrites[next].Offset < end)
            {
                var change = rewrites[next++];
                if (change.Kind == Field.Text && !forMmd ||
                    change.Kind == Field.Qdef && !qdefAsBdef4 ||
                    (change.Kind is Field.MorphGroup or Field.MorphIndex) && width == morph) continue;
                writer.Write(data, start, change.Offset - start);
                if (change.Kind == Field.Qdef)
                {
                    // QDEF と BDEF4 は同じ 4 ボーン番号・4 ウェイトを持つ。変えるのは計算方式だけ。
                    writer.Write((byte)2);
                    start = change.Offset + 1;
                    continue;
                }
                var original = new BinaryInput(data);
                original.Take(change.Offset);
                if (change.Kind == Field.Text) String(original.Text(encoding));
                else for (var i = 0; i < change.Count; i++)
                {
                    var index = original.Index(morph);
                    if ((uint)index >= morphCount) throw new InvalidDataException("モーフ参照が範囲外です。");
                    Index(index, width);
                    if (change.Kind == Field.MorphGroup) writer.Write(original.Take(4)); // 影響度
                }
                start = original.Position;
            }
            writer.Write(data, start, end - start);
        }
        void Index(int i, int size)
        {
            if (size == 1) writer.Write(checked((byte)i));
            else if (size == 2) writer.Write(checked((ushort)i));
            else writer.Write(i);
        }

        writer.Write("PMX "u8);
        writer.Write(!forMmd && version21 ? 2.1f : 2f);
        writer.Write((byte)8);
        writer.Write((byte)(target.CodePage == MmdEncoding.CodePage ? 0 : 1));
        writer.Write(data, 10, 5);
        writer.Write((byte)width);
        Copy(16, morphStart);
        writer.Write(total);
        Copy(morphStart + 4, displayStart);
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
        Copy(displayStart + 4, displayEnd);
        var label = part == 0 ? "Kakudoll" : $"Kakudoll {part:D2}";
        String(label); String(label); writer.Write((byte)0);
        writer.Write(additions.Count);
        for (var i = 0; i < additions.Count; i++)
        {
            writer.Write((byte)1);
            Index(morphCount + i, width);
        }
        // 2.1 限定の末尾。非空のソフトボディは RequireMmdOutput が拒否する。
        Copy(displayEnd, data.Length - (forMmd && version21 ? 4 : 0));
    }
}

internal sealed class MaterialVertices(byte[] flags)
{
    internal int Count { get; } = flags.Count(f => (f & 1) != 0);
    internal bool Contains(int index) => (flags[index] & 1) != 0;
    internal bool IsShared(int index) => flags[index] == 3;
}

internal sealed record VertexMorph(string Name, List<(int Index, Vector3 Offset)> Offsets);
