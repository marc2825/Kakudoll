using System.Numerics;

namespace Kakudoll.Mmd;

// 軸判定と頂点対応で、セル境界・許容差と距離の定義をそろえる。
internal sealed class VertexIndex
{
    private readonly Vector3[] points;
    private readonly float tolerance;
    private readonly Dictionary<(long, long, long), int> first;
    private readonly int[] next;

    public VertexIndex(Vector3[] points, float tolerance, bool limitDensity = false)
    {
        this.points = points;
        this.tolerance = tolerance;
        first = new(points.Length);
        next = new int[points.Length];
        // 後ろから登録し、同じセルは入力順に走査する。分割された頂点も省略しない。
        for (var i = points.Length - 1; i >= 0; i--)
        {
            var p = points[i];
            var key = (Cell(p.X), Cell(p.Y), Cell(p.Z));
            next[i] = first.GetValueOrDefault(key, -1);
            first[key] = i;
            if (!limitDensity || next[i] < 0) continue;
            var count = 1;
            for (var j = next[i]; j >= 0; j = next[j])
                if (++count > 128) throw new InvalidDataException("近接頂点が多いため --map が必要です。");
        }
    }

    private long Cell(float x)
    {
        var c = Math.Floor((double)x / tolerance);
        if (!double.IsFinite(c) || Math.Abs(c) > 1e14) throw new InvalidDataException("座標値と許容差を確認してください。");
        return (long)c;
    }

    public static double Distance(Vector3 a, Vector3 b) => Math.Max(Math.Abs((double)a.X - b.X),
        Math.Max(Math.Abs((double)a.Y - b.Y), Math.Abs((double)a.Z - b.Z)));

    // hits が空参照なら存在確認だけでよい。指定があれば範囲内の全候補を返す。
    public bool Find(Vector3 p, List<int> hits = null)
    {
        hits?.Clear();
        long x = Cell(p.X), y = Cell(p.Y), z = Cell(p.Z);
        for (var a = x - 1; a <= x + 1; a++)
        for (var b = y - 1; b <= y + 1; b++)
        for (var c = z - 1; c <= z + 1; c++)
        {
            if (!first.TryGetValue((a, b, c), out var i)) continue;
            for (; i >= 0; i = next[i])
            {
                if (Distance(points[i], p) > tolerance) continue;
                if (hits == null) return true;
                hits.Add(i);
            }
        }
        return hits?.Count > 0;
    }
}
