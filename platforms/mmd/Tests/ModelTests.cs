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
