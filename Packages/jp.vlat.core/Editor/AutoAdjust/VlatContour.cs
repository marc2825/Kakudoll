using System;
using UnityEngine;

namespace VLat.Editor.Authoring
{
    // 左下原点の二値画像。外周の対応は行・列ごとに求める。内部の穴を埋めずに IoU を測る。
    internal sealed class VlatContour
    {
        private struct Span
        {
            internal int Min, End;
            internal void Add(int start, int end)
            {
                if (End == 0 || start < Min) Min = start;
                if (end > End) End = end;
            }
        }

        private readonly bool[] _pixels;
        private readonly Span[] _rows, _columns;
        private readonly Span _x, _y;
        private readonly Vector2 _center, _spread;
        internal int Width { get; }
        internal int Height { get; }
        internal int Area { get; }

        internal VlatContour(int width, int height, bool[] pixels)
        {
            if (width < 1 || height < 1 || pixels.Length != checked(width * height))
                throw new ArgumentException("輪郭の画像サイズが不正です。");
            Width = width;
            Height = height;
            _pixels = pixels;
            _rows = new Span[height];
            _columns = new Span[width];
            double sumX = 0, sumY = 0, sumXX = 0, sumYY = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                if (!pixels[y * width + x]) continue;
                Area++;
                sumX += x;
                sumY += y;
                sumXX += (double)x * x;
                sumYY += (double)y * y;
                _rows[y].Add(x, x + 1);
                _columns[x].Add(y, y + 1);
                _x.Add(x, x + 1);
                _y.Add(y, y + 1);
            }
            if (Area == 0) return;
            double mx = sumX / Area, my = sumY / Area;
            _center = new Vector2((float)mx + .5f, (float)my + .5f);
            // 各画素は単位正方形。画素内の分散 1/12 を含める。
            _spread = new Vector2((float)Math.Sqrt(sumXX / Area - mx * mx + 1d / 12),
                (float)Math.Sqrt(sumYY / Area - my * my + 1d / 12));
        }

        internal void RequireUsable()
        {
            if (Area < 32 || _x.End - _x.Min < 4 || _y.End - _y.Min < 4 || Area > _pixels.Length * .98f)
                throw new ArgumentException("輪郭を識別できません。背景とパーツの両方が見える大きさにしてください。");
        }

        // GPU やマテリアルの設定によらない、対象メッシュ単独・両面のシルエット。
        internal static VlatContour Render(int width, int height, Vector2[] points, int[] triangles)
        {
            var pixels = new bool[width * height];
            for (var i = 0; i < triangles.Length; i += 3)
            {
                var a = points[triangles[i]];
                var b = points[triangles[i + 1]];
                var c = points[triangles[i + 2]];
                if (float.IsNaN(a.x) || float.IsNaN(b.x) || float.IsNaN(c.x)) continue;
                if (a.y > b.y) (a, b) = (b, a);
                if (b.y > c.y) (b, c) = (c, b);
                if (a.y > b.y) (a, b) = (b, a);
                var end = Pixel(c.y, height);
                for (var y = Pixel(a.y, height); y < end; y++)
                {
                    var line = y + .5f;
                    var x0 = AtY(a, c, line);
                    var x1 = line < b.y ? AtY(a, b, line) : AtY(b, c, line);
                    var right = Pixel(Mathf.Max(x0, x1), width);
                    for (var x = Pixel(Mathf.Min(x0, x1), width); x < right; x++)
                        pixels[y * width + x] = true;
                }
            }
            return new VlatContour(width, height, pixels);
        }

        private static float AtY(Vector2 a, Vector2 b, float y) =>
            a.x + (b.x - a.x) * ((y - a.y) / (b.y - a.y));

        private static int Pixel(float edge, int limit) =>
            Mathf.CeilToInt(Mathf.Clamp(edge - .5f, 0, limit));

        internal double Overlap(VlatContour other)
        {
            if (other.Width != Width || other.Height != Height)
                throw new ArgumentException("目標と編集ビューのサイズが違います。");
            var intersection = 0;
            for (var i = 0; i < _pixels.Length; i++)
                if (_pixels[i] && other._pixels[i]) intersection++;
            var union = Area + other.Area - intersection;
            return union == 0 ? 1 : (double)intersection / union;
        }

        // 外周の中心を行ごとに集め、片側だけの突起に引かれにくい中央値で左右を合わせる。
        internal VlatContour Mirror(bool copyLeft)
        {
            RequireUsable();
            if (_x.Min == 0 || _x.End == Width)
                throw new ArgumentException("左右の輪郭が切れています。少し離れて両端を画面に入れてください。");
            var centers = new int[Height];
            var count = 0;
            foreach (var row in _rows)
                if (row.End - row.Min >= (_x.End - _x.Min) * .25f)
                    centers[count++] = row.Min + row.End;
            if (count < 4) throw new ArgumentException("左右の中心を特定できません。正面から見たパーツを選んでください。");
            Array.Sort(centers, 0, count);
            var twiceCenter = centers[count / 2];
            var pixels = new bool[_pixels.Length];
            for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
            {
                var reflected = twiceCenter - 1 - x;
                var from = copyLeft ? Math.Min(x, reflected) : Math.Max(x, reflected);
                pixels[y * Width + x] = from >= 0 && from < Width && _pixels[y * Width + from];
            }
            return new VlatContour(Width, Height, pixels);
        }

        // 縦横それぞれの相対位置から対応する帯を拾い、両端の変位を内部へ線形に配る。
        // 近傍を平均してピクセルの階段や1行の欠けがそのまま頂点へ伝わるのを抑える。
        internal Vector2 Match(VlatContour target, Vector2 point)
        {
            var v = Mathf.InverseLerp(_y.Min, _y.End, point.y);
            var u = Mathf.InverseLerp(_x.Min, _x.End, point.x);
            return new Vector2(
                Shift(point.x, Strip(_rows, _y, v, _x), Strip(target._rows, target._y, v, target._x)),
                Shift(point.y, Strip(_columns, _x, u, _y), Strip(target._columns, target._x, u, target._y)));
        }

        // 重心と分散に合わせる平行移動・拡縮。外周の小さな段差に内部の頂点が引かれない候補。
        internal Vector2 MatchMoments(VlatContour target, Vector2 point)
        {
            var p = point - _center;
            return target._center - _center + new Vector2(
                p.x * (target._spread.x / _spread.x - 1), p.y * (target._spread.y / _spread.y - 1));
        }

        // 幅の変化を「一様な拡縮 + 上下に滑らかに変化する拡縮」に最小二乗で当てはめる。
        // 行の幅を説明変数に使うため、輪郭の先端の細い数行では結果が大きく振れない。
        internal Func<Vector2, Vector2> FitWidthProfile(VlatContour target)
        {
            var height = _y.End - _y.Min;
            var midX = (_x.Min + _x.End) * .5f;
            double aa = 0, ab = 0, bb = 0, ac = 0, bc = 0;
            double dx = 0, sx = 0, tx = 0;
            for (var i = 0; i < height; i++)
            {
                var v = (float)i / (height - 1);
                var start = Strip(_rows, _y, v, _x);
                var end = Strip(target._rows, target._y, v, target._x);
                double a = start.y - start.x;
                double b = a * v * v * (3 - 2 * v);
                double c = end.y - end.x - a;
                aa += a * a; ab += a * b; bb += b * b;
                ac += a * c; bc += b * c;
                var center = (start.x + start.y) * .5 - midX;
                dx += a * a * ((end.x + end.y - start.x - start.y) * .5);
                sx += a * a * center;
                tx += a * b * center;
            }
            var det = aa * bb - ab * ab;
            if (det <= aa * bb * 1e-8) return null;
            var scale = (ac * bb - bc * ab) / det;
            var slope = (bc * aa - ac * ab) / det;
            var shift = (dx - sx * scale - tx * slope) / aa;
            return point =>
            {
                var v = Mathf.InverseLerp(_y.Min, _y.End, point.y);
                return new Vector2((float)(shift + (point.x - midX) * (scale + slope * v * v * (3 - 2 * v))),
                    Mathf.Lerp(target._y.Min - _y.Min, target._y.End - _y.End, v));
            };
        }

        private static float Shift(float value, Vector2 from, Vector2 to) =>
            Mathf.Lerp(to.x - from.x, to.y - from.y, Mathf.InverseLerp(from.x, from.y, value));

        private static Vector2 Strip(Span[] lines, Span range, float t, Span fallback)
        {
            var mid = Mathf.Lerp(range.Min, range.End - 1, t);
            var radius = Mathf.Clamp((range.End - range.Min) * .018f, 2, 8);
            var sum = Vector2.zero;
            var total = 0f;
            for (var i = Mathf.Max(range.Min, Mathf.CeilToInt(mid - radius)); i < range.End && i < mid + radius; i++)
            {
                if (lines[i].End == 0) continue;
                var weight = radius - Mathf.Abs(i - mid);
                sum += new Vector2(lines[i].Min, lines[i].End) * weight;
                total += weight;
            }
            return total > 0 ? sum / total : new Vector2(fallback.Min, fallback.End);
        }

        internal Color32[] Pixels(VlatContour target = null)
        {
            var colors = new Color32[_pixels.Length];
            for (var i = 0; i < colors.Length; i++)
                colors[i] = target != null && _pixels[i] != target._pixels[i]
                    ? (_pixels[i] ? new Color32(255, 151, 62, 255) : new Color32(39, 196, 236, 255))
                    : _pixels[i] ? new Color32(255, 255, 255, 255) : new Color32(0, 0, 0, 255);
            return colors;
        }
    }
}
