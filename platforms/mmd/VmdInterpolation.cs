using System.Numerics;

namespace Kakudoll.Mmd;

// VMD の中間値は到着側のキーで指定される。カメラとボーンでは制御点の並びが異なる。
internal readonly record struct Bezier(byte X1, byte X2, byte Y1, byte Y2)
{
    internal static Bezier Read(ReadOnlySpan<byte> data, int channel, bool camera)
    {
        var curve = camera
            ? new Bezier(data[4 * channel], data[4 * channel + 1], data[4 * channel + 2], data[4 * channel + 3])
            : new Bezier(data[channel], data[8 + channel], data[4 + channel], data[12 + channel]);
        if ((curve.X1 | curve.X2 | curve.Y1 | curve.Y2) > 127)
            throw new InvalidDataException("VMD の補間制御点が 0～127 の範囲外です。");
        return curve;
    }

    internal float At(float t)
    {
        if (t <= 0 || t >= 1 || X1 == Y1 && X2 == Y2) return t;
        static double Value(double u, byte a, byte b) =>
            u * (3 * (1 - u) * ((1 - u) * a + u * b) / 127 + u * u);

        // x が経過時間になるパラメーターを求めてから、同じ位置の y を読む。
        double lo = 0, hi = 1;
        for (var i = 0; i < 24; i++)
        {
            var u = (lo + hi) * .5;
            if (Value(u, X1, X2) < t) lo = u;
            else hi = u;
        }
        return (float)Value((lo + hi) * .5, Y1, Y2);
    }
}

internal readonly record struct Curves(Bezier X, Bezier Y, Bezier Z, Bezier Rotation)
{
    internal static Curves Read(ReadOnlySpan<byte> data, bool camera) =>
        new(Bezier.Read(data, 0, camera), Bezier.Read(data, 1, camera),
            Bezier.Read(data, 2, camera), Bezier.Read(data, 3, camera));

    internal Vector3 Between(Vector3 a, Vector3 b, float t) => new(
        float.Lerp(a.X, b.X, X.At(t)), float.Lerp(a.Y, b.Y, Y.At(t)), float.Lerp(a.Z, b.Z, Z.At(t)));
}

// キーはファイル上で連番とは限らない。ベイク時は昇順で読むので直前の区間を再利用する。
internal sealed class VmdTrack<T> where T : struct
{
    private readonly List<(int Frame, T Key)> keys = [];
    private int index;
    internal int First => keys[0].Frame;
    internal int Last => keys[^1].Frame;
    internal int Count => keys.Count;

    internal void Add(int frame, T key)
    {
        if (frame is < 0 or > PoseSample.MaxFrame)
            throw new InvalidDataException("VMD のフレーム番号が範囲外です。");
        keys.Add((frame, key));
    }

    internal void Prepare(T initial)
    {
        keys.Sort((a, b) => a.Frame.CompareTo(b.Frame));
        // MMD の初期姿勢は 0 フレームにある。後から始まるキーへはそこから補間する。
        if (keys.Count > 0 && First > 0) keys.Insert(0, (0, initial));
        for (var i = 1; i < keys.Count; i++)
            if (keys[i].Frame == keys[i - 1].Frame)
                throw new InvalidDataException($"VMD の同じトラックでフレーム {keys[i].Frame} が重複しています。");
    }

    internal (T From, T To, float T) Interval(int frame)
    {
        while (index > 0 && frame < keys[index].Frame) index--;
        while (index + 1 < keys.Count && frame >= keys[index + 1].Frame) index++;
        var a = keys[index];
        if (frame <= a.Frame || index + 1 == keys.Count) return (a.Key, a.Key, 0);
        var b = keys[index + 1];
        return (a.Key, b.Key, (float)(frame - a.Frame) / (b.Frame - a.Frame));
    }
}
