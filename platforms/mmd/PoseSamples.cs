using System.Globalization;
using System.Numerics;
using System.Text;
using Kakudoll.Transfer;
using VLat.Core.Evaluation;
using VLat.Core.Model;

namespace Kakudoll.Mmd;

internal static class Csv
{
    internal static StreamReader Open(string path)
    {
        if (new FileInfo(path).Length > 128 * 1024 * 1024) throw new InvalidDataException("CSV は 128 MiB までです。");
        return new StreamReader(path, new UTF8Encoding(false, true));
    }
}

internal readonly record struct PoseSample(int Frame, double Yaw, double Pitch)
{
    internal const int MaxCount = 500_000;
    internal const int MaxFrame = 10_000_000;

    internal static PoseSample FromLocal(int key, Vector3 local, ViewFrame frame, bool direction = false)
    {
        var point = new Float3(local.X, local.Y, local.Z);
        // 平行投影では視線の方向だけを使い、視点の枠の原点移動は打ち消す。
        if (direction && frame?.Origin.Count == 3)
            point = new Float3(point.X + frame.Origin[0], point.Y + frame.Origin[1], point.Z + frame.Origin[2]);
        if (!AngleEvaluator.TryCalculateAngles(point, frame, out var angles))
            throw new InvalidDataException($"フレーム {key} の視点方向を決められません。");
        return new PoseSample(key, angles.Yaw, angles.Pitch);
    }

    internal static List<PoseSample> Load(string path, ViewFrame frame)
    {
        using var csv = Csv.Open(path);
        var columns = csv.ReadLine() switch
        {
            "frame,yaw,pitch" => 3,
            "frame,x,y,z" => 4,
            "frame,cameraX,cameraY,cameraZ,headX,headY,headZ,qx,qy,qz,qw" => 11,
            _ => throw new InvalidDataException("視点 CSV の見出しが不正です。")
        };
        var samples = new List<PoseSample>();
        while (csv.ReadLine() is { } line)
        {
            var fields = line.Split(',');
            if (fields.Length != columns || !int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var key) ||
                key < 0 || key > MaxFrame || samples.Count >= MaxCount || samples.Count > 0 && key != samples[^1].Frame + 1)
                throw new InvalidDataException($"視点 CSV の {samples.Count + 2} 行目が不正です。1 フレームごとに連番で指定してください。");
            if (columns == 3)
            {
                double Degrees(int i) => double.TryParse(fields[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
                    double.IsFinite(value) ? value : throw new InvalidDataException("角度は有限値を指定してください。");
                var pitch = Degrees(2);
                if (Math.Abs(pitch) > 90) throw new InvalidDataException("Pitch は −90° 以上 90° 以下です。");
                samples.Add(new PoseSample(key, Degrees(1), pitch));
                continue;
            }

            float F(int i) => Coordinates.Number(fields[i]);
            var local = new Vector3(F(1), F(2), F(3));
            if (columns == 11)
            {
                var origin = new Vector3(F(4), F(5), F(6));
                var rotation = HeadPose.Unit(new Quaternion(F(7), F(8), F(9), F(10)), key);
                local = Vector3.Transform(local - origin, Quaternion.Conjugate(rotation));
            }
            samples.Add(FromLocal(key, local, frame));
        }
        if (samples.Count == 0) throw new InvalidDataException("視点が 1 件以上必要です。");
        return samples;
    }
}
