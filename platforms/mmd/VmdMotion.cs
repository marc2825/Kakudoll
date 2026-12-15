using System.Buffers.Binary;
using System.Text;
using Kakudoll.Transfer;

namespace Kakudoll.Mmd;

internal sealed class VmdMotion
{
    private const string Magic = "Vocaloid Motion Data 0002";
    private static readonly Encoding ShiftJis = CodePagesEncodingProvider.Instance.GetEncoding(932,
        EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    private readonly byte[] data;
    private readonly byte[] newModelField;
    private readonly int morphStart, morphEnd, oldCount;
    private readonly HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> activeMorphs = new(StringComparer.Ordinal);

    internal bool UsesMorph(string name) => activeMorphs.Contains(name);

    internal VmdMotion(string name, byte[] existing = null) : this(name, existing, null) { }

    internal VmdMotion(PmxModel model, byte[] existing, bool allowDifferentName)
        : this(model.Name, existing, allowDifferentName ? model : null) { }

    private VmdMotion(string name, byte[] existing, PmxModel compatible)
    {
        var model = Field(name, 20);
        if (existing == null)
        {
            // ヘッダーとボーン・モーフ・カメラ・照明・影・表示/IK 件数。
            data = new byte[50 + 6 * 4];
            Field(Magic, 30).CopyTo(data, 0);
            model.CopyTo(data, 30);
        }
        else data = existing;
        var r = new BinaryInput(data);
        var inputName = ReadHeader(r);
        HashSet<string> bones = null;
        if (inputName != ReadField(model))
        {
            if (compatible == null)
                throw new InvalidDataException("既存 VMD のモデル名が PMX と一致しません。名前だけが異なる場合は --allow-model-name-mismatch を使用できます。");
            if (inputName == "カメラ・照明") throw new InvalidDataException("カメラ用 VMD は --camera に指定してください。");
            bones = compatible.Bones.Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
            newModelField = model;
        }
        var boneCount = r.Count(111);
        if (bones == null) r.Take(boneCount * 111);
        else for (var i = 0; i < boneCount; i++)
        {
            if (!bones.Contains(ReadField(r.Take(15))))
                throw new InvalidDataException("別名の VMD に PMX と一致しないボーンがあります。");
            r.Take(96);
        }
        morphStart = r.Position;
        oldCount = r.Count(23);
        for (var i = 0; i < oldCount; i++)
        {
            var morph = ReadField(r.Take(15));
            if (bones != null && !compatible.HasMorph(morph))
                throw new InvalidDataException("別名の VMD に PMX と一致しない表情があります。");
            names.Add(morph);
            r.Int32();
            if (r.Floating() != 0) activeMorphs.Add(morph);
        }
        morphEnd = r.Position;
        if (bones != null && boneCount == 0 && oldCount == 0)
            throw new InvalidDataException("別名の VMD に対応を確認できるボーン・表情がありません。");
        if (r.Remaining > 0) r.Records(61); // カメラ
        ReadTail(r, bones);
    }

    internal static string ReadHeader(BinaryInput r)
    {
        if (ReadField(r.Take(30)) != Magic) throw new InvalidDataException("VMD 0002 のみ対応します。");
        return ReadField(r.Take(20));
    }

    internal static void ReadTail(BinaryInput r, HashSet<string> bones = null)
    {
        if (r.Remaining > 0) r.Records(28); // 照明
        if (r.Remaining > 0) r.Records(9);  // セルフシャドウ
        if (r.Remaining > 0)
            for (var n = r.Count(9); n > 0; n--)
            {
                r.Take(5);
                if (bones == null) r.Records(21); // IK
                else for (var i = r.Count(21); i > 0; i--)
                {
                    if (!bones.Contains(ReadField(r.Take(20))))
                        throw new InvalidDataException("別名の VMD に PMX と一致しない IK があります。");
                    r.Byte();
                }
            }
        r.End();
    }

    // 関係するボーンのキーだけを展開するため、元データへの読み取り専用カーソルを返す。
    internal BinaryInput OpenBones()
    {
        var r = new BinaryInput(data);
        r.Take(50);
        return r;
    }

    internal static string BoneName(string name) => ReadField(Field(name, 15));

    internal static string ReadField(ReadOnlySpan<byte> bytes)
    {
        var end = bytes.IndexOf((byte)0);
        return ShiftJis.GetString(end < 0 ? bytes : bytes[..end]);
    }

    private static byte[] Field(string name, int length)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\0'))
            throw new InvalidDataException("VMD の名前が空または不正です。");
        var bytes = new byte[length];
        ShiftJis.GetEncoder().Convert(name.AsSpan(), bytes.AsSpan(), true, out _, out _, out _);
        return bytes;
    }

    private void WritePrefix(BinaryWriter writer)
    {
        if (newModelField == null) writer.Write(data, 0, morphStart);
        else
        {
            writer.Write(data, 0, 30);
            writer.Write(newModelField);
            writer.Write(data, 50, morphStart - 50);
        }
    }

    // 編集済みの VMD からフレーム順や他のキーを変えず、指定区間の重み 4 バイトだけを書き直す。
    internal void WriteRange(Stream output, ShapeSource source, IReadOnlyList<PoseSample> samples)
    {
        var first = samples[0].Frame;
        var last = samples[^1].Frame;
        var from = Math.Max(0, first - 1);
        var to = last + 1;
        var keys = source.MorphKeys.ToArray();
        var namesByKey = keys.Select(source.MorphName).ToArray();
        var indices = namesByKey.Select((name, i) => (name, i)).ToDictionary(x => x.name, x => x.i,
            StringComparer.OrdinalIgnoreCase);
        // 隣接フレームのキーも要求し、VMD の線形補間で区間外まで変化するのを防ぐ。
        var seen = new bool[checked((to - from + 1) * keys.Length)];
        var weights = new double[source.Grid.KeyCount];
        var evaluated = -1;
        using var writer = new BinaryWriter(output, Encoding.UTF8, true);
        WritePrefix(writer);
        var cursor = morphStart;
        for (var i = 0; i < oldCount; i++)
        {
            var start = morphStart + 4 + i * 23;
            var frame = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(start + 15));
            if (frame < from || frame > to) continue;
            var name = ReadField(data.AsSpan(start, 15));
            if (!indices.TryGetValue(name, out var index)) continue;
            var slot = (frame - from) * keys.Length + index;
            if (seen[slot] || name != namesByKey[index])
                throw new InvalidDataException($"補正キーを一意に特定できません。{name}、フレーム {frame}。");
            seen[slot] = true;
            if (frame < first || frame > last) continue;
            if (frame != evaluated)
            {
                var sample = samples[frame - first];
                source.Grid.Evaluate(sample.Yaw, sample.Pitch, weights);
                evaluated = frame;
            }
            writer.Write(data, cursor, start + 19 - cursor);
            writer.Write((float)weights[keys[index]]);
            cursor = start + 23;
        }
        var missing = Array.IndexOf(seen, false);
        if (missing >= 0)
            throw new InvalidDataException($"区間の前後 1 フレームを含めて毎フレームの補正が必要です。" +
                $"{namesByKey[missing % keys.Length]} のフレーム {from + missing / keys.Length} がありません。");
        writer.Write(data, cursor, data.Length - cursor);
    }

    internal void Write(Stream output, ShapeSource source, IReadOnlyList<PoseSample> samples, bool replaceCorrections = false)
    {
        var keys = source.MorphKeys.ToArray();
        var fields = keys.Select(key => Field(source.MorphName(key), 15)).ToArray();
        var conflicts = keys.Select(source.MorphName).Where(names.Contains).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!replaceCorrections && conflicts.Count > 0)
            throw new InvalidDataException("既存 VMD に同名のモーフキーがあります。元のモーションか --vmd-only --replace-corrections を指定してください。");
        // 撮り直しのときも、既存の他の表情は順序・名前フィールドの余白まで元のままコピーする。
        var replaced = 0;
        var skip = replaceCorrections ? new bool[oldCount] : null;
        if (replaceCorrections)
        {
            var expected = keys.Select(source.MorphName).ToHashSet(StringComparer.Ordinal);
            for (var i = 0; i < oldCount; i++)
            {
                var name = ReadField(data.AsSpan(morphStart + 4 + i * 23, 15));
                if (!conflicts.Contains(name)) continue;
                if (!expected.Contains(name))
                    throw new InvalidDataException("補正モーフと大文字・小文字だけが異なるキーがあります。元のモーションを指定してください。");
                skip[i] = true;
                replaced++;
            }
            if (replaced == 0)
                throw new InvalidDataException("既存 VMD に置き換え可能な補正がありません。--replace-corrections を外してください。");
        }
        // VMD の補間は直線のため、smoothstep 区間でも 1 フレームごとにゼロを含めて記録する。
        var pad = samples[0].Frame > 0;
        var count = checked(oldCount - replaced + (samples.Count + (pad ? 1 : 0)) * keys.Length);
        if (count > 10_000_000) throw new InvalidDataException("VMD のモーフキーが 1,000 万件を超えます。");
        using var writer = new BinaryWriter(output, Encoding.UTF8, true);
        WritePrefix(writer);
        writer.Write(count);
        var cursor = morphStart + 4;
        if (skip != null)
        {
            for (var i = 0; i < oldCount; i++)
            {
                if (!skip[i]) continue;
                var offset = morphStart + 4 + i * 23;
                if (cursor < offset) writer.Write(data, cursor, offset - cursor);
                cursor = offset + 23;
            }
        }
        writer.Write(data, cursor, morphEnd - cursor);
        var weights = new double[source.Grid.KeyCount];
        void Frame(int frame)
        {
            for (var i = 0; i < keys.Length; i++)
            {
                writer.Write(fields[i]);
                writer.Write(frame);
                writer.Write((float)weights[keys[i]]);
            }
        }
        if (pad) Frame(samples[0].Frame - 1);
        foreach (var sample in samples)
        {
            source.Grid.Evaluate(sample.Yaw, sample.Pitch, weights);
            Frame(sample.Frame);
        }
        writer.Write(data, morphEnd, data.Length - morphEnd);
    }
}
