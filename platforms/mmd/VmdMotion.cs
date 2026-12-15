using System.Text;
using Kakudoll.Transfer;

namespace Kakudoll.Mmd;

internal sealed class VmdMotion
{
    private const string Magic = "Vocaloid Motion Data 0002";
    private static readonly Encoding ShiftJis = CodePagesEncodingProvider.Instance.GetEncoding(932,
        EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    private readonly byte[] data;
    private readonly int morphStart, morphEnd, oldCount;
    private readonly HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);

    internal VmdMotion(string name, byte[] existing = null)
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
        if (ReadField(r.Take(30)) != Magic) throw new InvalidDataException("VMD 0002 のみ対応します。");
        if (ReadField(r.Take(20)) != ReadField(model))
            throw new InvalidDataException("既存 VMD のモデル名が PMX と一致しません。");
        r.Records(111); // ボーン
        morphStart = r.Position;
        oldCount = r.Count(23);
        for (var i = 0; i < oldCount; i++)
        {
            names.Add(ReadField(r.Take(15)));
            r.Int32(); r.Floating();
        }
        morphEnd = r.Position;
        if (r.Remaining > 0) r.Records(61); // カメラ
        if (r.Remaining > 0) r.Records(28); // 照明
        if (r.Remaining > 0) r.Records(9);  // セルフシャドウ
        if (r.Remaining > 0)
            for (var n = r.Count(9); n > 0; n--)
            {
                r.Take(5);
                r.Records(21); // IK
            }
        r.End();
    }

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

    internal void Write(Stream output, ShapeSource source, IReadOnlyList<PoseSample> samples)
    {
        var keys = source.MorphKeys.ToArray();
        var fields = keys.Select(key => Field(source.MorphName(key), 15)).ToArray();
        if (keys.Any(k => names.Contains(source.MorphName(k))))
            throw new InvalidDataException("既存 VMD に同名のモーフキーがあります。元のモーションを指定してください。");
        // VMD の補間は直線のため、smoothstep 区間でも 1 フレームごとにゼロを含めて記録する。
        var pad = samples[0].Frame > 0;
        var count = checked(oldCount + (samples.Count + (pad ? 1 : 0)) * keys.Length);
        if (count > 10_000_000) throw new InvalidDataException("VMD のモーフキーが 1,000 万件を超えます。");
        using var writer = new BinaryWriter(output, Encoding.UTF8, true);
        writer.Write(data, 0, morphStart);
        writer.Write(count);
        writer.Write(data, morphStart + 4, morphEnd - morphStart - 4);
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
