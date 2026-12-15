using System.Globalization;
using System.Numerics;
using Kakudoll.Transfer;

namespace Kakudoll.Mmd;

internal static class VertexTransfer
{
    internal static string DetectAxes(IReadOnlyList<Vector3> source, Vector3[] pmx, string scale, string offset,
        float tolerance, string table = null)
    {
        if (!(tolerance > 0) || !float.IsFinite(tolerance)) throw new ArgumentException("--tolerance は正の有限値です。");
        var candidates = new List<(string Axes, Coordinates Mapping)>();
        foreach (var order in new[] { "xyz", "xzy", "yxz", "yzx", "zxy", "zyx" })
        for (var signs = 0; signs < 8; signs++)
        {
            string Axis(int i) => ((signs & (1 << i)) == 0 ? "" : "-") + order[i];
            var axes = $"{Axis(0)},{Axis(1)},{Axis(2)}";
            candidates.Add((axes, new Coordinates(axes, scale, offset)));
        }

        // 別パーツ・分割頂点のあるモデルでは出力側の全体の境界から軸を推定できない。
        // 表があれば指定された組、なければ入力側の全頂点が含まれることを確認する。
        if (table != null)
        {
            foreach (var (i, j) in Explicit(table))
            {
                if ((uint)i >= source.Count || (uint)j >= pmx.Length)
                    throw new InvalidDataException($"頂点表に範囲外の番号があります（{i}, {j}）。");
                candidates.RemoveAll(c => VertexIndex.Distance(c.Mapping.Transform(source[i], true), pmx[j]) > tolerance);
                if (candidates.Count == 0) break;
            }
        }
        else
        {
            var lookup = new VertexIndex(pmx, tolerance);
            candidates.RemoveAll(c => source.Any(p => !lookup.Find(c.Mapping.Transform(p, true))));
        }
        return candidates.Count switch
        {
            1 => candidates[0].Axes,
            0 => throw new InvalidDataException("一致する軸がありません。--scale、--offset と基準メッシュを確認してください。"),
            _ => throw new InvalidDataException("複数の軸で頂点が一致します。--axes で軸を指定するか --map で頂点を特定してください。")
        };
    }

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
        double Distance(int i, int j) => VertexIndex.Distance(expected[i], pmx[j]);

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
            var lookup = new VertexIndex(expected, tolerance, limitDensity: true);
            var nearby = new List<int>();
            for (var target = 0; target < pmx.Length; target++)
            {
                lookup.Find(pmx[target], nearby);
                var nearest = -1;
                var min = double.MaxValue;
                foreach (var i in nearby)
                {
                    var distance = Distance(i, target);
                    if (distance < min) (min, nearest) = (distance, i);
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
