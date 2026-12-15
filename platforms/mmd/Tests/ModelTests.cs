using System.Numerics;
using Kakudoll.Mmd.Example;
using Kakudoll.Transfer;
using Kakudoll.Transfer.Testing;
using NUnit.Framework;

namespace Kakudoll.Mmd.Tests;

/// <summary>PMX の構造と、変換元と出力先の頂点の照合を検証します。</summary>
public sealed class ModelTests
{
    private static readonly Coordinates Identity = new("x,y,z", "1", "0,0,0");

    /// <summary>UTF-8 の全テキストを変換し、2.1 専用機能のないモデルを元から 2.0 の場合とバイト単位で比較します。</summary>
    [Test]
    public void MmdCompatibleCopy([Values] bool version21, [Values] bool utf8, [Values(1, 2, 4)] int width)
    {
        using var f = new ShapeFixture();
        var input = ExampleModel.Make(ShapeFixture.Points, version21, width, utf8: utf8, extended: !version21);
        var original = input.ToArray();
        var baseline = ExampleModel.Make(ShapeFixture.Points, width: width, extended: !version21);
        var shapes = VertexTransfer.Map(ShapeSource.Load(f.Json, f.Mesh), ShapeFixture.Points, Identity, .0001f);
        using var converted = new MemoryStream();
        using var native = new MemoryStream();
        new PmxModel(input).Write(converted, shapes, forMmd: true);
        new PmxModel(baseline).Write(native, shapes);
        Assert.That(converted.ToArray(), Is.EqualTo(native.ToArray()));
        var reopened = new PmxModel(converted.ToArray());
        Assert.That(reopened.MmdHeader, Is.True);
        reopened.RequireBaked(shapes);
        Assert.That(input, Is.EqualTo(original));
    }

    /// <summary>2.1 だけで表せるデータを消して出力しません。元の形式を保つ明示指定は利用できます。</summary>
    [TestCase(1, true, "QDEF", "ソフトボディ")]
    [TestCase(32, false, "頂点カラー", "頂点カラー")]
    [TestCase(64, false, "点", "描画")]
    [TestCase(128, false, "線", "描画")]
    public void PreventLossyPmxConversion(int flags, bool physics, string first, string second)
    {
        var bytes = ExampleModel.Make(ShapeFixture.Points, true, extended: physics, materialFlags: (byte)flags);
        var model = new PmxModel(bytes);
        var shape = new VertexMorph("Test", [(0, Vector3.UnitX)]);
        using var output = new MemoryStream();
        var error = Assert.Throws<InvalidDataException>(() => model.Write(output, [shape], forMmd: true));
        Assert.That(error.Message, Does.Contain(first).And.Contain(second));
        Assert.That(output.Length, Is.Zero);
        model.Write(output, [shape]);
        Assert.That(new PmxModel(output.ToArray()).MmdHeader, Is.False);
    }

    /// <summary>文字列、番号幅、追加 UV、スキニング、IK、物理末尾を保存します。</summary>
    [Test]
    public void RoundTrip([Values] bool version21, [Values(1, 2, 4)] int width, [Values] bool extended)
    {
        using var f = new ShapeFixture();
        var data = ExampleModel.Make(ShapeFixture.Points, version21, width, extended: extended);
        var pmx = new PmxModel(data);
        Assert.That(pmx.Name, Is.EqualTo(ExampleModel.Name));
        Assert.That(pmx.Positions, Is.EqualTo(ShapeFixture.Points));
        var source = ShapeSource.Load(f.Json, f.Mesh);
        var additions = VertexTransfer.Map(source, pmx.Positions, Identity, .0001f);
        using var stream = new MemoryStream();
        pmx.Write(stream, additions);
        var bytes = stream.ToArray();
        var reopened = new PmxModel(bytes);
        Assert.That(reopened.Positions, Is.EqualTo(pmx.Positions));
        Assert.That(bytes[..80], Is.EqualTo(data[..80]));
        Assert.That(bytes[^(extended ? 144 : 8)..], Is.EqualTo(data[^(extended ? 144 : 8)..]));
        Assert.Throws<InvalidDataException>(() => reopened.Write(Stream.Null, additions));
    }

    /// <summary>誤った長さ・欠落したフィールドを途中のどの位置でも検出します。</summary>
    [Test]
    public void TruncationAndWrongVersion()
    {
        var bytes = ExampleModel.Make(ShapeFixture.Points, true, 2, extended: true);
        for (var n = 0; n < bytes.Length; n++)
            Assert.Throws<InvalidDataException>(() => new PmxModel(bytes[..n]), "size = " + n);
        bytes[4] = 1;
        Assert.Throws<InvalidDataException>(() => new PmxModel(bytes));
    }

    /// <summary>既存の名前や表現できないモーフ数と衝突したまま保存しません。</summary>
    [Test]
    public void IndexCapacityAndNames()
    {
        var first = new VertexMorph("New", [(0, Vector3.UnitX)]);
        var full = new PmxModel(ExampleModel.Make(ShapeFixture.Points, morphs: 128));
        Assert.Throws<InvalidDataException>(() => full.Write(Stream.Null, [first]));
        var existing = new PmxModel(ExampleModel.Make(ShapeFixture.Points, existingName: "new"));
        Assert.Throws<InvalidDataException>(() => existing.Write(Stream.Null, [first]));
    }

    /// <summary>軸と倍率、頂点の並べ替えを補正し、平行移動を差分に掛けません。</summary>
    [Test]
    public void ReorderedAndTransformed()
    {
        using var f = new ShapeFixture();
        var source = ShapeSource.Load(f.Json, f.Mesh);
        var pmx = ShapeFixture.Points.Reverse().Select(p => new Vector3(3 - 10 * p.Z, 7 + 10 * p.X, 8 + 10 * p.Y)).ToArray();
        var result = VertexTransfer.Map(source, pmx, new Coordinates("-z,x,y", "10", "3,7,8"), .0001f);
        Assert.That(result.Count, Is.EqualTo(5));
        var moved = result[0].Offsets;
        Assert.That(moved.Select(x => x.Index), Is.EqualTo(new[] { 0, 3 }));
        Assert.That(Vector3.Distance(moved[1].Offset, new Vector3(.3f, .1f, .2f)), Is.LessThan(1e-6));
        Assert.Throws<InvalidDataException>(() => VertexTransfer.Map(source, pmx, Identity, .0001f));
        Assert.Throws<InvalidDataException>(() => VertexTransfer.Map(source, ShapeFixture.Points, Identity, 10));
        Assert.Throws<ArgumentException>(() => new Coordinates("y,x,y", "10", "0,0,0"));
    }

    /// <summary>別パーツはそのまま残し、同じ座標の分割先に同じ差分を配ります。</summary>
    [Test]
    public void CombinedTargetRequiresOptIn()
    {
        using var f = new ShapeFixture();
        var source = ShapeSource.Load(f.Json, f.Mesh);
        Vector3[] pmx = [Vector3.One, ..ShapeFixture.Points, ShapeFixture.Points[0]];
        Assert.Throws<InvalidDataException>(() => VertexTransfer.Map(source, pmx, Identity, .0001f));
        var result = VertexTransfer.Map(source, pmx, Identity, .0001f, allowExtraVertices: true);
        Assert.That(result[0].Offsets.Select(x => x.Index), Is.EqualTo(new[] { 1, 4, 5 }));
        Assert.That(result[0].Offsets[0].Offset, Is.EqualTo(result[0].Offsets[2].Offset));
        Assert.Throws<InvalidDataException>(() => VertexTransfer.Map(source, pmx, Identity, 10, allowExtraVertices: true));
        Assert.Throws<ArgumentException>(() => VertexTransfer.Map(source, pmx, Identity, .0001f, "map", true));
        pmx[2] = new Vector3(5);
        Assert.Throws<InvalidDataException>(() => VertexTransfer.Map(source, pmx, Identity, .0001f, allowExtraVertices: true));
    }

    /// <summary>UV 分割は明示し、重複した出力、誤った位置、未対応の補正頂点を拒否します。</summary>
    [Test]
    public void SplitAndInvalidMapping()
    {
        using var f = new ShapeFixture(grid: false);
        var source = ShapeSource.Load(f.Json, f.Mesh);
        var pmx = ShapeFixture.Points.Append(ShapeFixture.Points[0]).ToArray();
        Assert.Throws<InvalidDataException>(() => VertexTransfer.Map(source, pmx, Identity, .0001f));
        var map = Path.Combine(f.DirectoryName, "vertices.csv");
        List<VertexMorph> Apply(string rows)
        {
            File.WriteAllText(map, "source,target\n" + rows);
            return VertexTransfer.Map(source, pmx, Identity, .0001f, map);
        }
        var result = Apply("0,0\n0,4\n3,3");
        Assert.That(result[0].Offsets[0].Offset, Is.EqualTo(result[0].Offsets[2].Offset));
        Assert.Throws<InvalidDataException>(() => Apply("0,0\n0,0\n3,3"));
        Assert.Throws<InvalidDataException>(() => Apply("0,0\n3,1"));
        Assert.Throws<InvalidDataException>(() => Apply("0,0\n3,999"));
        Assert.Throws<InvalidDataException>(() => Apply("0,0"));
    }
}
