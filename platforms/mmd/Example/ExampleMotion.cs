using System.Numerics;
using System.Text;

namespace Kakudoll.Mmd.Example;

// 角度や親子関係が手計算できる VMD。既存の表情とボーンを組み合わせた試験にも使う。
internal static class ExampleMotion
{
    internal readonly record struct CameraKey(int Frame, Vector3 Target, Vector3 Rotation, float Distance = -35,
        bool Ease = false, bool Orthographic = false);
    internal readonly record struct BoneKey(string Name, int Frame, Vector3 Offset, Quaternion Rotation, bool Ease = false);

    internal static CameraKey[] Orbit =>
    [
        new(0, new(0, 10, 0), new(.20f, -.80f, 0)),
        new(60, new(2, 10, 0), new(-.20f, .50f, .075f), -30, true),
        new(120, new(0, 10, 0), new(.20f, -.80f, 0))
    ];

    internal static BoneKey[] Movement =>
    [
        new("センター", 0, Vector3.Zero, Quaternion.Identity),
        new("センター", 60, new(2, 0, 0), Quaternion.Identity, true),
        new("センター", 120, Vector3.Zero, Quaternion.Identity),
        new("頭", 0, Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -.10f)),
        new("頭", 60, Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitY, .45f)),
        new("頭", 120, Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -.10f))
    ];

    private static void Field(BinaryWriter w, string text, int width)
    {
        var bytes = CodePagesEncodingProvider.Instance.GetEncoding(932).GetBytes(text);
        w.Write(bytes);
        w.Write(new byte[width - bytes.Length]);
    }

    private static void Vector(BinaryWriter w, Vector3 p) { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); }

    internal static byte[] Camera(CameraKey[] keys)
    {
        using var memory = new MemoryStream();
        using var w = new BinaryWriter(memory);
        Field(w, "Vocaloid Motion Data 0002", 30); Field(w, "カメラ・照明", 20);
        w.Write(0); w.Write(0); w.Write(keys.Length);
        foreach (var key in keys)
        {
            w.Write(key.Frame); w.Write(key.Distance); Vector(w, key.Target); Vector(w, key.Rotation);
            for (var i = 0; i < 6; i++)
                w.Write(key.Ease && i is 0 or 3 ? new byte[] { 40, 87, 0, 35 } : new byte[] { 20, 107, 20, 107 });
            w.Write(30); w.Write((byte)(key.Orthographic ? 1 : 0));
        }
        w.Write(0); w.Write(0); w.Write(0);
        return memory.ToArray();
    }

    internal static byte[] Model(BoneKey[] keys, bool expression = false)
    {
        using var memory = new MemoryStream();
        using var w = new BinaryWriter(memory);
        Field(w, "Vocaloid Motion Data 0002", 30); Field(w, ExampleModel.Name, 20);
        w.Write(keys.Length);
        foreach (var key in keys)
        {
            Field(w, key.Name, 15);
            w.Write(key.Frame);
            Vector(w, key.Offset);
            var q = key.Rotation;
            w.Write(q.X); w.Write(q.Y); w.Write(q.Z); w.Write(q.W);
            byte[] points = [20, 20, 20, 20, 20, 20, 20, 20, 107, 107, 107, 107, 107, 107, 107, 107];
            if (key.Ease) { points[0] = 40; points[4] = 0; points[8] = 87; points[12] = 35; }
            for (var i = 0; i < 4; i++) { w.Write(points, i, 16 - i); w.Write(new byte[i]); }
        }
        w.Write(expression ? 3 : 0);
        if (expression)
        {
            foreach (var frame in new[] { 0, 60, 120 })
            {
                Field(w, "元の表情", 15); w.Write(frame); w.Write(frame == 60 ? .88f : .15f);
            }
        }
        w.Write(0); w.Write(0); w.Write(0); w.Write(0);
        return memory.ToArray();
    }
}
