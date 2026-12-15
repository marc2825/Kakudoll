using System.Globalization;
using System.Numerics;

namespace Kakudoll.Transfer;

/// <summary>Unity の各軸を出力座標の軸に変換します。平行移動は位置だけに適用します。</summary>
public sealed class Coordinates
{
    private readonly int[] axes;
    private readonly float scale;
    private readonly Vector3 offset;

    /// <summary>軸の並び、倍率、出力座標での原点を指定します。</summary>
    public Coordinates(string directions, string units, string translation)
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
        if (xyz.Length != 3) throw new ArgumentException("--offset は 出力座標の x,y,z を指定してください。");
        offset = new Vector3(xyz[0], xyz[1], xyz[2]);
    }

    /// <summary>コマンドラインと CSV で使う有限の数値を読み取ります。</summary>
    public static float Number(string text)
    {
        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !float.IsFinite(value))
            throw new ArgumentException("小数点にピリオドを使った有限の数値を指定してください。");
        return value;
    }

    /// <summary>位置なら point を true、差分なら false として変換します。</summary>
    public Vector3 Transform(Vector3 p, bool point)
    {
        float Axis(int i) => p[Math.Abs(axes[i]) - 1] * Math.Sign(axes[i]) * scale;
        var result = new Vector3(Axis(0), Axis(1), Axis(2)) + (point ? offset : Vector3.Zero);
        if (!float.IsFinite(result.X) || !float.IsFinite(result.Y) || !float.IsFinite(result.Z))
            throw new InvalidDataException("座標変換の範囲を超えました。");
        return result;
    }
}
