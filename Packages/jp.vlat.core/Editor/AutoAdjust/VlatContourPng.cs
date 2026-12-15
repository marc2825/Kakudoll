using System;
using System.IO;
using UnityEngine;
using Object = UnityEngine.Object;

namespace VLat.Editor.Authoring
{
    internal static class VlatContourPng
    {
        private const int MaxBytes = 8 * 1024 * 1024;
        private static readonly byte[] Header = { 137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82 };

        internal static Texture2D Texture(VlatContour contour, VlatContour target = null) =>
            Texture(contour.Width, contour.Height, contour.Pixels(target));

        internal static Texture2D Markers(VlatAutoAdjustment edit)
        {
            var width = edit.Source.Width;
            var height = edit.Source.Height;
            var colors = new Color32[width * height];
            foreach (var p in edit.MovedPoints)
            {
                if (!(p.x >= 0 && p.y >= 0 && p.x < width && p.y < height)) continue;
                var x = (int)p.x;
                var y = (int)p.y;
                for (var row = Math.Max(0, y - 1); row <= Math.Min(height - 1, y + 1); row++)
                for (var col = Math.Max(0, x - 1); col <= Math.Min(width - 1, x + 1); col++)
                    colors[row * width + col] = new Color32(255, 145, 30, 230);
            }
            return Texture(width, height, colors);
        }

        private static Texture2D Texture(int width, int height, Color32[] colors)
        {
            var image = new Texture2D(width, height, TextureFormat.RGBA32, false)
                { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                image.SetPixels32(colors);
                image.Apply();
                return image;
            }
            catch { Object.DestroyImmediate(image); throw; }
        }

        internal static void Save(VlatContour contour, string path)
        {
            contour.RequireUsable();
            var image = Texture(contour);
            try
            {
                var bytes = image.EncodeToPNG();
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                stream.Write(bytes, 0, bytes.Length);
            }
            finally { Object.DestroyImmediate(image); }
        }

        internal static VlatContour Load(string path, int width, int height, bool flatBackground = false)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length > MaxBytes) throw new ArgumentException("8 MiB 以下の PNG を選んでください。");
            using var reader = new BinaryReader(file);
            return Decode(reader.ReadBytes((int)file.Length), width, height, flatBackground);
        }

        internal static VlatContour Decode(byte[] bytes, int width, int height, bool flatBackground = false)
        {
            if (bytes == null || bytes.Length < 33 || bytes.Length > MaxBytes)
                throw new ArgumentException("8 MiB 以下の PNG を選んでください。");
            for (var i = 0; i < Header.Length; i++)
                if (bytes[i] != Header[i]) throw new ArgumentException("PNG 形式の輪郭画像を選んでください。");
            // 展開前に IHDR を読み、巨大な入力や別の構図の画像を拒否する。
            int Int32(int i) => bytes[i] << 24 | bytes[i + 1] << 16 | bytes[i + 2] << 8 | bytes[i + 3];
            var w = Int32(16);
            var h = Int32(20);
            if (w <= 0 || h <= 0 || w > 4096 || h > 4096 || w * h > 8388608)
                throw new ArgumentException("各辺 4096 px、全体 8 Mpx 以内の PNG を使ってください。");
            if (Math.Abs(w * (double)height / (h * (double)width) - 1) > .01)
                throw new ArgumentException("縦横比が違います。今のビューのひな形と同じ構図にしてください。");

            var image = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                if (!image.LoadImage(bytes) || image.width != w || image.height != h)
                    throw new ArgumentException("PNG を読み込めません。");
                var colors = image.GetPixels32();
                if (flatBackground) MarkExterior(colors, w, h);
                var alpha = flatBackground || Array.Exists(colors, color => color.a < 128);
                var pixels = new bool[width * height];
                for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var color = colors[((y * 2 + 1) * h / (height * 2)) * w + (x * 2 + 1) * w / (width * 2)];
                    pixels[y * width + x] = alpha ? color.a >= 128 : color.r * 299 + color.g * 587 + color.b * 114 >= 128000;
                }
                var result = new VlatContour(width, height, pixels);
                result.RequireUsable();
                return result;
            }
            finally { Object.DestroyImmediate(image); }
        }

        // 縮小の前に、外周と同じ色で四近傍がつながる領域だけを背景にする。
        // 元ファイルには触れず、GetPixels32 で得たコピーの alpha を訪問済みの印に使う。
        private static void MarkExterior(Color32[] colors, int width, int height)
        {
            if (width < 3 || height < 3 || Array.Exists(colors, c => c.a != 255))
                throw new ArgumentException("単色背景には不透明な PNG を指定してください。透過 PNG はチェックを外して開けます。");
            int r = 0, g = 0, b = 0;
            void Border(Action<Color32> visit)
            {
                for (var x = 0; x < width; x++)
                {
                    visit(colors[x]);
                    visit(colors[(height - 1) * width + x]);
                }
                for (var y = 1; y < height - 1; y++)
                {
                    visit(colors[y * width]);
                    visit(colors[y * width + width - 1]);
                }
            }
            Border(c => { r += c.r; g += c.g; b += c.b; });
            var count = (width + height - 2) * 2;
            r /= count; g /= count; b /= count;
            bool Near(Color32 c, int tolerance) => Math.Abs(r - c.r) <= tolerance &&
                Math.Abs(g - c.g) <= tolerance && Math.Abs(b - c.b) <= tolerance;
            Border(c =>
            {
                if (!Near(c, 12))
                    throw new ArgumentException("画像の端を単色の余白にしてください。対象に端が接しているか、背景が均一ではありません。");
            });

            var queue = new int[colors.Length];
            var end = 0;
            void Offer(int i)
            {
                if (colors[i].a == 0 || !Near(colors[i], 24)) return;
                colors[i].a = 0;
                queue[end++] = i;
            }
            Offer(0);
            for (var head = 0; head < end; head++)
            {
                var i = queue[head];
                var x = i % width;
                if (x > 0) Offer(i - 1);
                if (x + 1 < width) Offer(i + 1);
                if (i >= width) Offer(i - width);
                if (i + width < colors.Length) Offer(i + width);
            }
        }
    }
}
