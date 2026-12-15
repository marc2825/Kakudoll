using System.Numerics;
using Kakudoll.Transfer.Testing;
using NUnit.Framework;
using VLat.Core.Evaluation;
using VLat.Core.Serialization;

namespace Kakudoll.Transfer.Tests;

/// <summary>実際の .vlat.json / .bin から読み込み、参照評価と変換入力を比較します。</summary>
public sealed class ReferenceTests
{
    /// <summary>別文書の同じ番号のキーが衝突せず、VMD の 15 バイトにも収まります。</summary>
    [Test]
    public void IndependentParts()
    {
        using var f = new ShapeFixture();
        var original = ShapeSource.Load(f.Json, f.Mesh);
        var first = ShapeSource.Load(f.Json, f.Mesh, part: "1");
        var other = ShapeSource.Load(f.Json, f.Mesh, part: "99");
        Assert.That(original.Part, Is.Zero);
        Assert.That(first.MorphName(0), Is.EqualTo("KD_View_01_00"));
        Assert.That(other.MorphName(5), Is.EqualTo("KD_View_99_05"));
        Assert.That(first.MorphName(1), Is.Empty);
        var names = new[] { original, first, other }.SelectMany(s => s.MorphKeys.Select(s.MorphName)).ToArray();
        Assert.That(names.Distinct().Count(), Is.EqualTo(names.Length));
        Assert.That(names.All(n => n.Length <= 15 && n.All(char.IsAscii)), Is.True);
        foreach (var key in first.MorphKeys)
            Assert.That(first.Deltas(key).SequenceEqual(original.Deltas(key)), Is.True);
        foreach (var invalid in new[] { "", "-1", "0", "100", "1.5", "x" })
            Assert.Throws<ArgumentException>(() => ShapeSource.Load(f.Json, f.Mesh, part: invalid));
    }

    /// <summary>補間、空のキー、Pitch、v0.5 の枠、全頂点を検証します。</summary>
    [TestCase(false, false, false)]
    [TestCase(true, false, false)]
    [TestCase(true, true, true)]
    [TestCase(false, true, true)]
    public void SampleMatchesCore(bool grid, bool linear, bool frame)
    {
        using var fixture = new ShapeFixture(grid, linear, frame: frame);
        var source = ShapeSource.Load(fixture.Json, fixture.Mesh);
        Assert.That(source.Positions, Is.EqualTo(ShapeFixture.Points));
        Assert.That(source.MorphName(0), Is.EqualTo("KD_View_00"));
        Assert.That(source.MorphName(1), Is.Empty);
        Assert.That(source.MorphKeys.Count(), Is.EqualTo(grid ? 5 : 2));
        Assert.That(source.Grid.Linear, Is.EqualTo(linear));
        Assert.That(source.ViewFrame != null, Is.EqualTo(frame));
        var doc = VlatSerializer.Load(fixture.Json);
        var reference = new KeyformReferenceEvaluator(doc.Document, doc.Buffers);
        var exact = new Float3[4];
        var weights = new double[source.Grid.KeyCount];
        foreach (var yaw in new[] { -150, -122, -90, -25, 0, 64, 90, 125, 150, 190, 450 })
        foreach (var pitch in new[] { -60, -30, -11, 28, 30, 60 })
        {
            reference.Evaluate(yaw, pitch, exact);
            source.Grid.Evaluate(yaw, pitch, weights);
            for (var vertex = 0; vertex < exact.Length; vertex++)
            {
                var actual = Vector3.Zero;
                foreach (var k in source.MorphKeys) actual += source.Deltas(k)[vertex] * (float)weights[k];
                var value = exact[vertex];
                Assert.That(Vector3.Distance(actual, new Vector3((float)value.X, (float)value.Y, (float)value.Z)), Is.LessThan(1e-7));
            }
        }
    }

    /// <summary>位置、トポロジー、長さ、ヘッダーを照合し、誤った組み合わせを拒否します。</summary>
    [TestCase(0)]
    [TestCase(8)]
    [TestCase(15)]
    [TestCase(84)]
    public void CorruptMesh(int index)
    {
        using var f = new ShapeFixture();
        var bytes = File.ReadAllBytes(f.Mesh);
        bytes[index] ^= 1;
        File.WriteAllBytes(f.Mesh, bytes);
        Assert.Throws<InvalidDataException>(() => ShapeSource.Load(f.Json, f.Mesh));
    }

    /// <summary>補正以外の情報を暗黙に失わず、外部バッファの不在を検出します。</summary>
    [Test]
    public void NoSilentLoss()
    {
        using var f = new ShapeFixture(normals: true);
        Assert.Throws<InvalidDataException>(() => ShapeSource.Load(f.Json, f.Mesh));
        Assert.That(ShapeSource.Load(f.Json, f.Mesh, true).SkippedTracks, Is.True);
        File.Move(Path.Combine(f.DirectoryName, "shape.vlat.bin"), Path.Combine(f.DirectoryName, "missing"));
        Assert.Throws<InvalidDataException>(() => ShapeSource.Load(f.Json, f.Mesh, true));
    }
}
