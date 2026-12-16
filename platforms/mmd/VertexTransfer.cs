using System.Globalization;
using System.Numerics;
using Kakudoll.Transfer;

namespace Kakudoll.Mmd;

internal static class VertexTransfer
{
    private static IEnumerable<string> Directions()
    {
        foreach (var order in new[] { "xyz", "xzy", "yxz", "yzx", "zxy", "zyx" })
        for (var signs = 0; signs < 8; signs++)
        {
            string Axis(int i) => ((signs & (1 << i)) == 0 ? "" : "-") + order[i];
            yield return $"{Axis(0)},{Axis(1)},{Axis(2)}";
        }
    }

    private sealed record Candidate(string Axes, string Scale, string Offset)
    {
        public Coordinates Mapping { get; } = new(Axes, Scale, Offset);
    }

    private static IEnumerable<(Vector3 Source, Vector3 Target)> Pairs(string table,
        IReadOnlyList<Vector3> source, Vector3[] pmx)
    {
        foreach (var (i, j) in Explicit(table))
        {
            if ((uint)i >= source.Count || (uint)j >= pmx.Length)
                throw new InvalidDataException($"頂点表に範囲外の番号があります（{i}, {j}）。");
            yield return (source[i], pmx[j]);
        }
    }

    private static Candidate Unique(List<Candidate> candidates, IReadOnlyList<Vector3> source, Vector3[] pmx,
        float tolerance, string table)
    {
        if (!(tolerance > 0) || !float.IsFinite(tolerance)) throw new ArgumentException("--tolerance は正の有限値です。");
        // 別パーツ・分割頂点のあるモデルでは出力側の全体の境界から軸を推定できない。
        // 表があれば指定された組、なければ入力側の全頂点が含まれることを確認する。
        if (table != null)
        {
            foreach (var (a, b) in Pairs(table, source, pmx))
            {
                candidates.RemoveAll(c => VertexIndex.Distance(c.Mapping.Transform(a, true), b) > tolerance);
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
            1 => candidates[0],
            0 => throw new InvalidDataException("一致する軸がありません。--scale、--offset と基準メッシュを確認してください。"),
            _ => throw new InvalidDataException("複数の軸で頂点が一致します。--axes で軸を指定するか --map で頂点を特定してください。")
        };
    }

    internal static string DetectAxes(IReadOnlyList<Vector3> source, Vector3[] pmx, string scale, string offset,
        float tolerance, string table = null) =>
        Unique(Directions().Select(a => new Candidate(a, scale, offset)).ToList(), source, pmx, tolerance, table).Axes;

    // 軸交換・反転では最長辺の長さは変わらない。境界から得た候補は必ず頂点で検証する。
    private sealed class Extent
    {
        private Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        public Vector3 Center => min * .5f + max * .5f;
        public double Width => VertexIndex.Distance(min, max);
        public void Include(Vector3 v)
        {
            min = Vector3.Min(min, v);
            max = Vector3.Max(max, v);
        }

        // 原点が共通なら、原点から離れた小さなパーツの両端を引くよりも安定する。
        // 6 個の境界値の二乗誤差を最小にし、全てが丸め後に完全一致するときだけ採用する。
        public float? SharedOriginScale(string axes, Extent target)
        {
            var direction = new Coordinates(axes, "1", "0,0,0");
            var a = direction.Transform(min, true);
            var b = direction.Transform(max, true);
            var lo = Vector3.Min(a, b);
            var hi = Vector3.Max(a, b);
            double Dot(Vector3 p, Vector3 q) => (double)p.X * q.X + (double)p.Y * q.Y + (double)p.Z * q.Z;
            var scale = (float)((Dot(lo, target.min) + Dot(hi, target.max)) / (Dot(lo, lo) + Dot(hi, hi)));
            return scale > 0 && lo * scale == target.min && hi * scale == target.max ? scale : null;
        }
    }

    internal static (string Axes, string Scale, string Offset) Fit(IReadOnlyList<Vector3> source, Vector3[] pmx,
        string axes, float tolerance, string pairs = null)
    {
        var from = new Extent();
        var to = new Extent();
        if (pairs != null)
        {
            foreach (var (a, b) in Pairs(pairs, source, pmx))
            {
                from.Include(a);
                to.Include(b);
            }
        }
        else
        {
            foreach (var v in source) from.Include(v);
            foreach (var v in pmx) to.Include(v);
        }
        if (!(from.Width > 0 && to.Width > 8.0 * tolerance && double.IsFinite(from.Width) && double.IsFinite(to.Width)))
            throw new InvalidDataException("倍率と原点を決められません。離れた複数の頂点を使ってください。");
        var scale = ((float)(to.Width / from.Width)).ToString("R", CultureInfo.InvariantCulture);
        var candidates = new List<Candidate>();
        foreach (var direction in axes == "auto" ? Directions() : [axes])
        {
            if (from.SharedOriginScale(direction, to) is float same)
            {
                candidates.Add(new Candidate(direction, same.ToString("R", CultureInfo.InvariantCulture), "0,0,0"));
                continue;
            }
            var mapped = new Coordinates(direction, scale, "0,0,0").Transform(from.Center, true);
            var d = to.Center - mapped;
            var offset = FormattableString.Invariant($"{d.X:R},{d.Y:R},{d.Z:R}");
            candidates.Add(new Candidate(direction, scale, offset));
        }
        var best = Unique(candidates, source, pmx, tolerance, pairs);
        return (best.Axes, best.Scale, best.Offset);
    }

    internal static List<VertexMorph> Map(ShapeSource source, Vector3[] pmx, Coordinates coordinates, float tolerance,
        string table = null, bool allowExtraVertices = false, MaterialVertices selection = null)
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
            if (selection != null && !selection.Contains(j))
                throw new InvalidDataException($"PMX 頂点 {j} は指定した材質に属していません。");
            if (assigned[j]) throw new InvalidDataException($"PMX 頂点 {j} に複数の入力があります。");
            if (Distance(i, j) > tolerance) throw new InvalidDataException($"頂点 {i} と PMX 頂点 {j} の座標が一致しません。");
            assigned[j] = used[i] = true;
            for (var k = 0; k < keys.Length; k++)
            {
                var delta = source.Deltas(keys[k])[i];
                if (delta == Vector3.Zero) continue;
                if (selection != null && selection.IsShared(j))
                    throw new InvalidDataException($"PMX 頂点 {j} を対象外の材質と共有しています。材質を追加指定するか、共有頂点を分割してください。");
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
            if (!allowExtraVertices && expected.Length != (selection?.Count ?? pmx.Length))
                throw new InvalidDataException("頂点数が異なります。分割や別パーツを含む場合は --allow-extra-vertices または --map を指定してください。");
            // Fit と同じ基準で、パーツ自体の大きさに対して許容差が広すぎる場合は推定しない。
            var bounds = new Extent();
            foreach (var p in expected) bounds.Include(p);
            var canSeparate = allowExtraVertices || bounds.Width > 8.0 * tolerance;
            var lookup = new VertexIndex(expected, tolerance, limitDensity: true);
            var nearby = new List<int>();
            for (var target = 0; target < pmx.Length; target++)
            {
                if (selection != null && !selection.Contains(target)) continue;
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
                        // 別の補正の候補は、最近点の 4 倍より遠いときだけ除外する。
                        if (canSeparate && Distance(i, target) > min * 4) continue;
                        throw new InvalidDataException($"PMX 頂点 {target} に近い基準頂点 {nearest} と {i} の補正が異なります。" +
                            "対象材質を絞るか、--map で対応を指定してください。");
                    }
                    if (allowExtraVertices) used[i] = true;
                    else if (!used[i] && (available < 0 || Distance(i, target) < Distance(available, target)))
                        available = i;
                }
                if (allowExtraVertices)
                {
                    if (nearest >= 0) yield return (nearest, target);
                    continue;
                }
                if (available < 0)
                    throw new InvalidDataException(nearest < 0
                        ? $"PMX 頂点 {target} に対応する基準頂点がありません。軸・倍率・原点を確認してください。"
                        : $"PMX 頂点 {target} に最も近い基準頂点 {nearest} は割り当て済みです。頂点の分割や --map を確認してください。");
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
