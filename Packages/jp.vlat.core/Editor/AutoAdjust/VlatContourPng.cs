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

        internal static Texture2D Texture(VlatContour contour, VlatContour target = null)
        {
            var image = new Texture2D(contour.Width, contour.Height, TextureFormat.RGBA32, false)
                { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                image.SetPixels32(contour.Pixels(target));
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

        internal static VlatContour Load(string path, int width, int height)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length > MaxBytes) throw new ArgumentException("8 MiB 以下の PNG を選んでください。");
            using var reader = new BinaryReader(file);
            return Decode(reader.ReadBytes((int)file.Length), width, height);
        }

        internal static VlatContour Decode(byte[] bytes, int width, int height)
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
                var alpha = Array.Exists(colors, color => color.a < 128);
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
    }
}
