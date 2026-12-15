using System.Globalization;
using System.Numerics;
using Kakudoll.Transfer;
using VLat.Core.Model;

namespace Kakudoll.Mmd;

internal sealed class CameraMotion
{
    private readonly record struct CameraKey(Vector3 Target, Vector3 Rotation, float Distance,
        bool Orthographic, Curves Curves, Bezier Zoom);

    private readonly VmdTrack<CameraKey> keys = new();

    internal CameraMotion(byte[] data)
    {
        var r = new BinaryInput(data);
        VmdMotion.ReadHeader(r);
        r.Records(111); // ボーン
        r.Records(23);  // モーフ
        if (r.Remaining == 0) throw new InvalidDataException("カメラキーがありません。");
        for (var n = r.Count(61, PoseSample.MaxCount); n > 0; n--)
        {
            var frame = r.Int32();
            var distance = r.Floating();
            var target = r.Vector();
            var rotation = r.Vector();
            var curves = r.Take(24);
            r.Int32(); // 画角は視点位置に影響しない
            var projection = r.Byte();
            if (projection > 1) throw new InvalidDataException("カメラ VMD の投影指定が不正です。");
            keys.Add(frame, new CameraKey(target, rotation, distance, projection == 1,
                Curves.Read(curves, true), Bezier.Read(curves, 4, true)));
        }
        VmdMotion.ReadTail(r);
        if (keys.Count == 0) throw new InvalidDataException("カメラキーがありません。");
        keys.Prepare(new CameraKey(new Vector3(0, 10, 0), Vector3.Zero, -45, false, default, default));
    }

    internal PoseSample At(int frame, HeadPose head, float scale, ViewFrame view)
    {
        var (a, b, t) = keys.Interval(frame);
        var target = b.Curves.Between(a.Target, b.Target, t);
        // カメラは Euler 角のまま補間する。複数回転を最短経路の回転に置き換えない。
        var angles = Vector3.Lerp(a.Rotation, b.Rotation, b.Curves.Rotation.At(t));
        // 視線軸の回りのロールはカメラの位置を変えない。視線を直接、倍精度で求める。
        var (sy, cy) = Math.SinCos(angles.Y);
        var (sx, cx) = Math.SinCos(angles.X);
        var ray = new Vector3((float)(-sy * cx), (float)sx, (float)(cy * cx));
        var distance = float.Lerp(a.Distance, b.Distance, b.Zoom.At(t));
        var direction = a.Orthographic ? -ray : target + ray * distance - head.Position;
        var local = Vector3.Transform(direction, Quaternion.Conjugate(head.Rotation));
        // MMD の頭部基準は正面 -Z、上 +Y。Unity の頭部ローカルは正面 +Z、メートル。
        var position = new Vector3(local.X, local.Y, -local.Z);
        return PoseSample.FromLocal(frame, a.Orthographic ? position : position / scale, view, a.Orthographic);
    }

    internal List<PoseSample> Sample(PmxModel model, VmdMotion motion, float scale, ViewFrame view,
        IReadOnlyDictionary<string, string> options)
    {
        Func<int, HeadPose> head;
        var end = keys.Last;
        if (options.TryGetValue("--head-poses", out var poses))
        {
            var measured = HeadPose.Load(poses);
            end = Math.Max(end, measured.Keys.Max());
            head = frame => measured.TryGetValue(frame, out var pose) ? pose :
                throw new InvalidDataException($"頭部 CSV にフレーム {frame} がありません。");
        }
        else if (options.TryGetValue("--head-position", out var fixedPosition))
        {
            var values = fixedPosition.Split(',').Select(Coordinates.Number).ToArray();
            if (values.Length != 3) throw new ArgumentException("--head-position は MMD 座標の x,y,z を指定してください。");
            var pose = new HeadPose(new Vector3(values), Quaternion.Identity);
            head = _ => pose;
        }
        else
        {
            var fk = new HeadMotion(model, options.GetValueOrDefault("--head-bone", "頭"), motion);
            end = Math.Max(end, fk.Last);
            head = fk.At;
        }

        int Frame(string name, int fallback) => !options.TryGetValue(name, out var text) ? fallback :
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) &&
            value is >= 0 and <= PoseSample.MaxFrame ? value :
            throw new ArgumentException(name + " は 0～10000000 のフレーム番号で指定してください。");
        var first = Frame("--first-frame", keys.First);
        var last = Frame("--last-frame", end);
        if (first > last || last - first >= PoseSample.MaxCount)
            throw new InvalidDataException("視点は 1～500000 フレームになるように範囲を指定してください。");
        var samples = new List<PoseSample>(last - first + 1);
        for (var i = first; i <= last; i++) samples.Add(At(i, head(i), scale, view));
        return samples;
    }
}
