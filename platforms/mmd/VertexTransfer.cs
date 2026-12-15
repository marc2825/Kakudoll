using System.Globalization;
using System.Numerics;
using Kakudoll.Transfer;

namespace Kakudoll.Mmd;

// 各出力軸に Unity の符号付き 1 軸を指定。原点の移動は位置だけに適用する。
internal sealed class Coordinates
{
    private readonly int[] axes;
    private readonly float scale;
    private readonly Vector3 offset;

    internal Coordinates(string directions, string units, string translation)
    {
        axes = directions.Split(',').Select(x => x switch
        {
            "x" => 1, "y" => 2, "z" => 3, "-x" => -1, "-y" => -2, "-z" => -3,
            _ => throw new ArgumentException("--axes は x,y,-z のように指定してください。")
        }).ToArray();
        if (axes.Length != 3 || axes.Select(i => Math.Abs(i)).Distinct().Count() != 3)
            throw new ArgumentException("各軸を 1 回ずつ使用してください。");
        scale = Number(units);
        if (scale <= 0) throw new ArgumentException("--scale は正の有限値が必要です。");
        var xyz = translation.Split(',').Select(Number).ToArray();
        if (xyz.Length != 3) throw new ArgumentException("--offset は PMX 座標の x,y,z を指定してください。");
        offset = new Vector3(xyz[0], xyz[1], xyz[2]);
    }

    internal static float Number(string text)
    {
        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !float.IsFinite(value))
            throw new ArgumentException("小数点にピリオドを使った有限の数値を指定してください。");
        return value;
    }

    internal Vector3 Transform(Vector3 p, bool point)
    {
        float Axis(int i) => p[Math.Abs(axes[i]) - 1] * Math.Sign(axes[i]) * scale;
        var result = new Vector3(Axis(0), Axis(1), Axis(2)) + (point ? offset : Vector3.Zero);
        if (!float.IsFinite(result.X) || !float.IsFinite(result.Y) || !float.IsFinite(result.Z))
            throw new InvalidDataException("座標変換の範囲を超えました。");
        return result;
    }
}

internal static class VertexTransfer
{
    internal static List<VertexMorph> Map(ShapeSource source, Vector3[] pmx, Coordinates coordinates, float tolerance,
        string table = null)
    {
        if (!(tolerance > 0) || !float.IsFinite(tolerance)) throw new ArgumentException("--tolerance は正の有限値です。");
        var expected = source.Positions.Select(p => coordinates.Transform(p, true)).ToArray();
        var keys = source.MorphKeys.ToArray();
        var offsets = keys.Select(key => new VertexMorph(source.MorphName(key), new())).ToList();
        var used = new bool[expected.Length];
        var assigned = new bool[pmx.Length];
        bool Near(int i, int j) => Math.Abs((double)expected[i].X - pmx[j].X) <= tolerance &&
            Math.Abs((double)expected[i].Y - pmx[j].Y) <= tolerance && Math.Abs((double)expected[i].Z - pmx[j].Z) <= tolerance;

        foreach (var (i, j) in table == null ? Automatic() : Explicit(table))
        {
            if ((uint)i >= expected.Length || (uint)j >= pmx.Length)
                throw new InvalidDataException($"頂点表に範囲外の番号があります（{i}, {j}）。");
            if (assigned[j]) throw new InvalidDataException($"PMX 頂点 {j} に複数の入力があります。");
            if (!Near(i, j)) throw new InvalidDataException($"頂点 {i} と PMX 頂点 {j} の座標が一致しません。");
            assigned[j] = used[i] = true;
            for (var k = 0; k < keys.Length; k++)
            {
                var delta = source.Deltas(keys[k])[i];
                if (delta == Vector3.Zero) continue;
                var mapped = coordinates.Transform(delta, false);
                if (mapped == Vector3.Zero) throw new InvalidDataException("変換後の差分が小さすぎます。");
                offsets[k].Offsets.Add((j, mapped));
            }
        }
        for (var i = 0; i < expected.Length; i++)
            if (!used[i] && keys.Any(k => source.Deltas(k)[i] != Vector3.Zero))
                throw new InvalidDataException($"補正対象の頂点 {i} が頂点表にありません。");
        foreach (var shape in offsets) shape.Offsets.Sort((a, b) => a.Index.CompareTo(b.Index));
        return offsets;

        IEnumerable<(int, int)> Automatic()
        {
            if (expected.Length != pmx.Length)
                throw new InvalidDataException("頂点数が異なります。分割や別パーツを含む場合は --map を指定してください。");
            long Cell(float x)
            {
                var c = Math.Floor((double)x / tolerance);
                if (Math.Abs(c) > 1e14) throw new InvalidDataException("座標値と許容差を確認してください。");
                return (long)c;
            }
            var lookup = new Dictionary<(long, long, long), List<int>>();
            for (var i = 0; i < expected.Length; i++)
            {
                var p = expected[i];
                var cell = (Cell(p.X), Cell(p.Y), Cell(p.Z));
                if (!lookup.TryGetValue(cell, out var indices)) lookup[cell] = indices = new List<int>();
                if (indices.Count >= 128) throw new InvalidDataException("近接頂点が多いため --map が必要です。");
                indices.Add(i);
            }
            for (var target = 0; target < pmx.Length; target++)
            {
                var p = pmx[target];
                long x = Cell(p.X), y = Cell(p.Y), z = Cell(p.Z);
                int first = -1, available = -1;
                for (var a = x - 1; a <= x + 1; a++)
                for (var b = y - 1; b <= y + 1; b++)
                for (var c = z - 1; c <= z + 1; c++)
                {
                    if (!lookup.TryGetValue((a, b, c), out var indices)) continue;
                    foreach (var i in indices)
                    {
                        if (!Near(i, target)) continue;
                        if (first < 0) first = i;
                        else if (keys.Any(k => source.Deltas(k)[first] != source.Deltas(k)[i]))
                            throw new InvalidDataException($"PMX 頂点 {target} の候補によって差分が異なります。--map が必要です。");
                        if (!used[i] && available < 0) available = i;
                    }
                }
                if (available < 0)
                    throw new InvalidDataException($"PMX 頂点 {target} を特定できません。軸・倍率・原点または --map を確認してください。");
                yield return (available, target);
            }
        }
    }

    private static IEnumerable<(int, int)> Explicit(string path)
    {
        using var input = Csv.Open(path);
        if (input.ReadLine() != "source,target") throw new InvalidDataException("頂点表の見出しは source,target です。");
        while (input.ReadLine() is { } line)
        {
            var cells = line.Split(',');
            if (cells.Length != 2 || !int.TryParse(cells[0], NumberStyles.None, CultureInfo.InvariantCulture, out var i) ||
                !int.TryParse(cells[1], NumberStyles.None, CultureInfo.InvariantCulture, out var j))
                throw new InvalidDataException("頂点表は 0 起点の頂点番号を 2 列で指定します。");
            yield return (i, j);
        }
    }
}
