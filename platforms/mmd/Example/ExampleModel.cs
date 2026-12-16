using System.Numerics;
using System.Text;

namespace Kakudoll.Mmd.Example;

// 外部モデルの一部を含まない、2 枚の三角形と 1 個の既存表情の PMX。
internal static class ExampleModel
{
    internal const string Name = "角度テスト";
    internal static byte[] Make(Vector3[] positions, bool pmx21 = false, int width = 1, int morphs = 1,
        string existingName = "元の表情", bool extended = false, bool? utf8 = null, byte materialFlags = 1,
        bool withHead = false, bool withPhysics = false, bool fourWeights = false,
        int? morphWidth = null, bool group = false, int? groupTarget = null, bool twoParts = false,
        string secondMaterial = null, float partOffset = 12, bool fixedHeadAxis = false)
    {
        if (fixedHeadAxis) withHead = true;
        var secondStart = positions.Length;
        if (twoParts)
        {
            if (withPhysics) throw new ArgumentException("Use separate test fixtures.");
            // 追加の頂点を含む入力でも、複製するのは先頭のプレートだけ。
            positions = [.. positions, .. positions.Take(4).Select(p => p + new Vector3(partOffset, 0, 0))];
        }
        if (withPhysics)
        {
            withHead = true;
            positions = [..positions, new(6, 11, 0), new(8, 11, 0), new(7, 13, 0)];
        }
        using var memory = new MemoryStream();
        using var w = new BinaryWriter(memory);
        var useUtf8 = utf8 ?? pmx21;
        var morphBytes = morphWidth ?? width;
        Encoding encoding = useUtf8 ? Encoding.UTF8 : Encoding.Unicode;
        void B(int value) => w.Write((byte)value);
        void Zero(int bytes) => w.Write(new byte[bytes]);
        void Text(string text) { var b = encoding.GetBytes(text); w.Write(b.Length); w.Write(b); }
        void Point(Vector3 p) { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); }
        void Index(int value, int? size = null)
        {
            if ((size ?? width) == 1) B(value);
            else if ((size ?? width) == 2) w.Write((short)value);
            else w.Write(value);
        }
        w.Write("PMX "u8); w.Write(pmx21 ? 2.1f : 2f); B(8); B(useUtf8 ? 1 : 0); B(extended ? 1 : 0);
        for (var i = 0; i < 6; i++) B(i == 4 ? morphBytes : width);
        Text(Name); Text("View test"); Text(""); Text("");
        w.Write(positions.Length);
        for (var i = 0; i < positions.Length; i++)
        {
            Point(positions[i]); Point(-Vector3.UnitZ); Zero(8);
            if (extended) Zero(16);
            var mode = fourWeights ? (pmx21 ? 4 : 2) : extended ? (i + 1) % (pmx21 ? 5 : 4) : 0;
            B(mode); Index(withHead ? withPhysics && i >= 4 ? 2 : 1 : 0);
            if (mode is 1 or 3) { Index(0); w.Write(1f); if (mode == 3) Zero(36); }
            if (mode is 2 or 4)
            {
                Index(0); Index(0); Index(0);
                if (fourWeights && withHead) { w.Write(.75f); w.Write(.25f); Zero(8); }
                else { w.Write(1f); Zero(12); }
            }
            w.Write(1f);
        }
        var indexCount = twoParts ? 12 : withPhysics ? 9 : 6;
        w.Write(indexCount);
        int[] panel = [0, 2, 1, 1, 2, 3];
        foreach (var index in panel) Index(index);
        if (twoParts)
            foreach (var index in panel) Index(secondStart + index);
        if (withPhysics) { Index(4); Index(6); Index(5); }
        w.Write(0); // テクスチャ
        w.Write(secondMaterial == null ? 1 : 2);
        void Material(string name, string english, int count)
        {
            Text(name); Text(english);
            Point(new Vector3(.3f, .65f, .9f)); w.Write(1f); Zero(16); Point(new Vector3(.2f)); B(materialFlags);
            Zero(20); Index(-1); Index(-1); B(0); B(1); B(0); Text(""); w.Write(count);
        }
        if (secondMaterial == null) Material("面", "Surface", indexCount);
        else
        {
            Material("左", "Left", indexCount / 2);
            Material(secondMaterial, "Right", indexCount / 2);
        }
        w.Write(withPhysics ? 3 : withHead ? 2 : 1); Text("センター"); Text("Root");
        Point(Vector3.Zero); Index(-1); w.Write(0);
        w.Write((ushort)(extended ? 0x2f3f : 0x1e));
        if (extended)
        {
            Index(-1); Index(0); w.Write(0f); Zero(12 + 24 + 4);
            Index(0); w.Write(1); w.Write(.1f); w.Write(1); Index(0); B(1); Zero(24);
        }
        else Point(Vector3.UnitY);
        if (withHead)
        {
            Text("頭"); Text("Head"); Point(new Vector3(0, 10, 0)); Index(0); w.Write(0);
            w.Write((ushort)(fixedHeadAxis ? 0x041a : 0x1a)); Point(Vector3.UnitY);
            if (fixedHeadAxis) Point(Vector3.UnitY);
        }
        if (withPhysics)
        {
            Text("落下"); Text("Drop"); Point(new Vector3(7, 12, 0)); Index(0); w.Write(0);
            w.Write((ushort)0x101e); Point(Vector3.UnitY);
        }
        w.Write(morphs);
        for (var i = 0; i < morphs; i++)
        {
            Text(i == 0 ? existingName : "Shape" + i); Text("Shape" + i); B(4);
            if (groupTarget != null && i == 0)
            {
                B(pmx21 ? 9 : 0); w.Write(1);
                Index(groupTarget.Value, morphBytes); w.Write(.75f);
            }
            else if (groupTarget != null && i == 1)
            {
                B(2); w.Write(1); Index(1);
                Point(Vector3.UnitY); Zero(12); w.Write(1f);
            }
            else if (group && i == morphs - 1)
            {
                B(pmx21 ? 9 : 0); w.Write(2);
                Index(0, morphBytes); w.Write(.5f);
                Index(i - 1, morphBytes); w.Write(.125f);
            }
            else { B(1); w.Write(1); Index(1); Point(new Vector3(.25f, 0, 0)); }
        }
        w.Write(2);
        Text("Root"); Text("Root"); B(1); w.Write(1); B(0); Index(0);
        Text("表情"); Text("Exp"); B(1); w.Write(morphs > 0 ? 1 : 0);
        if (morphs > 0) { B(1); Index(group ? morphs - 1 : 0, morphBytes); }
        w.Write(extended || withPhysics ? 1 : 0);
        if (withPhysics)
        {
            Text("試験球"); Text("Drop"); Index(2); B(0); w.Write((ushort)0); B(0);
            Point(Vector3.UnitX); Point(new Vector3(7, 12, 0)); Zero(12);
            w.Write(1f); w.Write(.1f); w.Write(.1f); w.Write(.2f); w.Write(.5f); B(1);
        }
        else if (extended) { Text("体"); Text("Body"); Index(0); Zero(61); }
        w.Write(extended ? 1 : 0);
        if (extended) { Text("接続"); Text("Joint"); B(0); Index(0); Index(0); Zero(96); }
        if (pmx21)
        {
            w.Write(extended ? 1 : 0);
            if (extended)
            {
                Text("布"); Text("Cloth"); B(0); Index(0); Zero(124);
                w.Write(1); Index(0); Index(1); B(0);
                w.Write(1); Index(2);
            }
        }
        return memory.ToArray();
    }
}
