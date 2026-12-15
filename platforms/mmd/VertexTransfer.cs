using System.Globalization;
using System.Numerics;
using Kakudoll.Transfer;

namespace Kakudoll.Mmd;

internal static class VertexTransfer
{
    internal static List<VertexMorph> Map(ShapeSource source, Vector3[] pmx, Coordinates coordinates, float tolerance,
        string table = null, bool allowExtraVertices = false)
    {
        if (table != null && allowExtraVertices)
            throw new ArgumentException("--map と --allow-extra-vertices は同時に指定できません。");
        if (!(tolerance > 0) || !float.IsFinite(tolerance)) throw new ArgumentException("--tolerance は正の有限値です。");
        var expected = source.Positions.Select(p => coordinates.Transform(p, true)).ToArray();
        var keys = source.MorphKeys.ToArray();
        var offsets = keys.Select(key => new VertexMorph(source.MorphName(key), new())).ToList();
        var used = new bool[expected.Length];
        var assigned = new bool[pmx.Length];
        double Distance(int i, int j) => Math.Max(Math.Abs((double)expected[i].X - pmx[j].X),
            Math.Max(Math.Abs((double)expected[i].Y - pmx[j].Y), Math.Abs((double)expected[i].Z - pmx[j].Z)));

        foreach (var (i, j) in table == null ? Automatic() : Explicit(table))
        {
            if ((uint)i >= expected.Length || (uint)j >= pmx.Length)
                throw new InvalidDataException($"頂点表に範囲外の番号があります（{i}, {j}）。");
            if (assigned[j]) throw new InvalidDataException($"PMX 頂点 {j} に複数の入力があります。");
            if (Distance(i, j) > tolerance) throw new InvalidDataException($"頂点 {i} と PMX 頂点 {j} の座標が一致しません。");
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
            if (!used[i] && (allowExtraVertices || keys.Any(k => source.Deltas(k)[i] != Vector3.Zero)))
                throw new InvalidDataException($"基準頂点 {i} に対応する PMX 頂点がありません。");
        foreach (var shape in offsets) shape.Offsets.Sort((a, b) => a.Index.CompareTo(b.Index));
        return offsets;

        IEnumerable<(int, int)> Automatic()
        {
            if (!allowExtraVertices && expected.Length != pmx.Length)
                throw new InvalidDataException("頂点数が異なります。分割や別パーツを含む場合は --allow-extra-vertices または --map を指定してください。");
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
            var nearby = new List<int>();
            for (var target = 0; target < pmx.Length; target++)
            {
                var p = pmx[target];
                long x = Cell(p.X), y = Cell(p.Y), z = Cell(p.Z);
                nearby.Clear();
                var nearest = -1;
                var min = double.MaxValue;
                for (var a = x - 1; a <= x + 1; a++)
                for (var b = y - 1; b <= y + 1; b++)
                for (var c = z - 1; c <= z + 1; c++)
                {
                    if (!lookup.TryGetValue((a, b, c), out var indices)) continue;
                    foreach (var i in indices)
                    {
                        var distance = Distance(i, target);
                        if (distance > tolerance) continue;
                        nearby.Add(i);
                        if (distance < min) (min, nearest) = (distance, i);
                    }
                }
                var available = -1;
                foreach (var i in nearby)
                {
                    if (i != nearest && keys.Any(k => source.Deltas(k)[nearest] != source.Deltas(k)[i]))
                    {
                        // 結合モデルでは、別の補正の候補が最近点の 4 倍より遠いときだけ区別する。
                        if (allowExtraVertices && Distance(i, target) > min * 4) continue;
                        throw new InvalidDataException($"PMX 頂点 {target} の候補によって差分が異なります。--map が必要です。");
                    }
                    if (allowExtraVertices) used[i] = true;
                    else if (!used[i] && available < 0) available = i;
                }
                if (allowExtraVertices)
                {
                    if (nearest >= 0) yield return (nearest, target);
                    continue;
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
