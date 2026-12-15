using System.Globalization;
using System.Numerics;
using Kakudoll.Transfer;

namespace Kakudoll.Mmd;

internal readonly record struct PmxBone(string Name, Vector3 Position, int Parent);

internal readonly record struct HeadPose(Vector3 Position, Quaternion Rotation)
{
    internal static Quaternion Unit(Quaternion value, int frame)
    {
        if (Math.Abs(value.LengthSquared() - 1) > .001f)
            throw new InvalidDataException($"フレーム {frame} の頭部回転を単位クォータニオンにしてください。");
        return Quaternion.Normalize(value);
    }

    internal static Dictionary<int, HeadPose> Load(string path)
    {
        using var csv = Csv.Open(path);
        if (csv.ReadLine() != "frame,headX,headY,headZ,qx,qy,qz,qw")
            throw new InvalidDataException("頭部 CSV の見出しが不正です。");
        var poses = new Dictionary<int, HeadPose>();
        var previous = -1;
        while (csv.ReadLine() is { } line)
        {
            var fields = line.Split(',');
            if (fields.Length != 8 || !int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var key) ||
                key < 0 || key > PoseSample.MaxFrame || poses.Count >= PoseSample.MaxCount || previous >= 0 && key != previous + 1)
                throw new InvalidDataException($"頭部 CSV の {poses.Count + 2} 行目が不正です。連番で指定してください。");
            float F(int i) => Coordinates.Number(fields[i]);
            poses.Add(key, new HeadPose(new Vector3(F(1), F(2), F(3)), Unit(new Quaternion(F(4), F(5), F(6), F(7)), key)));
            previous = key;
        }
        if (poses.Count == 0) throw new InvalidDataException("頭部 CSV に姿勢データがありません。");
        return poses;
    }
}

// モデルの全ポーズを作らず、頭からルートまでの親子関係だけを評価する。
internal sealed class HeadMotion
{
    private readonly record struct BoneKey(Vector3 Offset, Quaternion Rotation, Curves Curves);
    private readonly List<(Vector3 RestOffset, VmdTrack<BoneKey> Track)> chain = [];
    internal int Last { get; private set; }

    internal HeadMotion(PmxModel model, string name, VmdMotion motion)
    {
        var bones = model.Bones;
        var index = -1;
        for (var i = 0; i < bones.Count; i++)
        {
            if (bones[i].Name != name) continue;
            if (index >= 0) throw new InvalidDataException("同名の頭ボーンがあります。--head-poses を指定してください。");
            index = i;
        }
        if (index < 0) throw new InvalidDataException($"頭ボーン「{name}」が見つかりません。--head-bone または --head-poses を指定してください。");

        var ancestors = new HashSet<int>();
        var lookup = new Dictionary<string, VmdTrack<BoneKey>>(StringComparer.Ordinal);
        while (index != -1)
        {
            if ((uint)index >= bones.Count || !ancestors.Add(index) || ancestors.Count > 256)
                throw new InvalidDataException("頭部の親ボーンに無効な参照、循環または長すぎる階層があります。");
            var bone = bones[index];
            if (bone.Parent < -1 || bone.Parent >= bones.Count)
                throw new InvalidDataException("頭部の親ボーンの番号が不正です。");
            var track = new VmdTrack<BoneKey>();
            var field = VmdMotion.BoneName(bone.Name);
            if (field != bone.Name || !lookup.TryAdd(field, track))
                throw new InvalidDataException("頭部のボーン名を VMD の 15 バイトで区別できません。--head-poses を使ってください。");
            chain.Add((bone.Position - (bone.Parent == -1 ? Vector3.Zero : bones[bone.Parent].Position), track));
            index = bone.Parent;
        }
        model.CheckHeadChain(ancestors, motion);
        chain.Reverse();
        for (var i = 0; i < bones.Count; i++)
            if (!ancestors.Contains(i) && lookup.ContainsKey(bones[i].Name))
                throw new InvalidDataException("頭部の親ボーンに同名のボーンがあります。--head-poses を使ってください。");

        var r = motion.OpenBones();
        for (var n = r.Count(111); n > 0; n--)
        {
            var field = VmdMotion.ReadField(r.Take(15));
            if (!lookup.TryGetValue(field, out var track)) { r.Take(96); continue; }
            var frame = r.Int32();
            var offset = r.Vector();
            var rotation = HeadPose.Unit(new Quaternion(r.Floating(), r.Floating(), r.Floating(), r.Floating()), frame);
            track.Add(frame, new BoneKey(offset, rotation, Curves.Read(r.Take(64), false)));
            Last = Math.Max(frame, Last);
        }
        foreach (var (_, track) in chain) track.Prepare(new BoneKey(Vector3.Zero, Quaternion.Identity, default));
    }

    // 単精度の三角関数は OS によって丸めが異なる。球面補間が終わるまで倍精度を使う。
    private static Quaternion Interpolate(Quaternion a, Quaternion b, double t)
    {
        if (t == 0) return a;
        var dot = (double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z + (double)a.W * b.W;
        // q と -q は同じ回転。近い側にそろえ、ほぼ同じ向きでは 0 除算を避ける。
        if (dot < 0) { b = -b; dot = -dot; }
        double left = 1 - t, right = t;
        if (dot < .999999)
        {
            var angle = Math.Acos(dot);
            var sin = Math.Sin(angle);
            left = Math.Sin(left * angle) / sin;
            right = Math.Sin(right * angle) / sin;
        }
        float Component(float x, float y) => (float)(left * x + right * y);
        return Quaternion.Normalize(new Quaternion(Component(a.X, b.X), Component(a.Y, b.Y),
            Component(a.Z, b.Z), Component(a.W, b.W)));
    }

    internal HeadPose At(int frame)
    {
        var position = Vector3.Zero;
        var rotation = Quaternion.Identity;
        foreach (var (rest, track) in chain)
        {
            var offset = Vector3.Zero;
            var local = Quaternion.Identity;
            if (track.Count > 0)
            {
                var (a, b, t) = track.Interval(frame);
                offset = b.Curves.Between(a.Offset, b.Offset, t);
                local = Interpolate(a.Rotation, b.Rotation, b.Curves.Rotation.At(t));
            }
            position += Vector3.Transform(rest + offset, rotation);
            rotation = Quaternion.Normalize(rotation * local);
        }
        return new HeadPose(position, rotation);
    }
}
