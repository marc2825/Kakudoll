using System;
using UnityEngine;

namespace VLat.Editor.Authoring
{
    // 文章・プリセットで共用する、画面上の百分率だけの操作。座標・頂点番号・コードは受け取らない。
    internal readonly struct VlatAdjustmentIntent
    {
        internal readonly int Width, Height, LowerWidth, Right, Up;

        internal VlatAdjustmentIntent(int width, int height, int lowerWidth, int right, int up)
        {
            Width = Limit(width);
            Height = Limit(height);
            LowerWidth = Limit(lowerWidth);
            Right = Limit(right);
            Up = Limit(up);
        }

        private static int Limit(int value) => value < -15 || value > 15
            ? throw new ArgumentException("調整量は −15 から 15 の整数で指定してください。") : value;

        internal Vector2 Offset(Vector2 point, Rect bounds)
        {
            var lower = 1 - Mathf.InverseLerp(bounds.yMin, bounds.yMax, point.y);
            lower = lower * lower * (3 - 2 * lower);
            var local = point - bounds.center;
            return .01f * new Vector2(local.x * (Width + lower * LowerWidth) + bounds.width * Right,
                local.y * Height + bounds.height * Up);
        }

        internal string Description => $"幅 {Width:+0;-0;0}%　高さ {Height:+0;-0;0}%　下側の幅 {LowerWidth:+0;-0;0}%　右 {Right:+0;-0;0}%　上 {Up:+0;-0;0}%";
    }
}
