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

    /// <summary>位置が完全に重なる 2 材質を全体の頂点番号で分離し、複数選択と対応表も確認します。</summary>
    [Test]
    public void MaterialFilter([Values(1, 2, 4)] int width, [Values] bool version21)
    {
        using var f = new ShapeFixture();
        var source = ShapeSource.Load(f.Json, f.Mesh);
        var file = ExampleModel.Make(ShapeFixture.Points, version21, width, twoParts: true, secondMaterial: "右", partOffset: 0);
        var model = new PmxModel(file);
        var selection = model.SelectMaterials(new HashSet<string> { "右" });
        Assert.That(selection.Count, Is.EqualTo(4));
        var list = VertexTransfer.Map(source, model.Positions, Identity, .0001f, selection: selection);
        Assert.That(list[0].Offsets.Select(p => p.Index), Is.EqualTo(new[] { 4, 7 }));
        var all = model.SelectMaterials(new HashSet<string> { "左", "右" });
        var both = VertexTransfer.Map(source, model.Positions, Identity, .0001f, allowExtraVertices: true, selection: all);
        Assert.That(both[0].Offsets.Select(p => p.Index), Is.EqualTo(new[] { 0, 3, 4, 7 }));
        var table = Path.Combine(f.DirectoryName, "map.csv");
        File.WriteAllText(table, "source,target\n0,4\n3,7\n");
        var mapped = VertexTransfer.Map(source, model.Positions, Identity, .0001f, table, selection: selection);
        Assert.That(mapped[0].Offsets, Is.EqualTo(list[0].Offsets));
        File.WriteAllText(table, "source,target\n0,0\n3,7\n");
        Assert.Throws<InvalidDataException>(() =>
            VertexTransfer.Map(source, model.Positions, Identity, .0001f, table, selection: selection));
        using var encoded = new MemoryStream();
        model.Write(encoded, list);
        var baked = new PmxModel(encoded.ToArray());
        Assert.That(baked.Materials, Is.EqualTo(model.Materials));
        baked.RequireBaked(list);
    }

    /// <summary>同じ位置の 2 面を材質で分け、符号なし頂点番号の境界を越えても末尾の面だけを補正します。</summary>
    [TestCase(1, 256)]
    [TestCase(2, 65536)]
    [TestCase(4, 65537)]
    public void MaterialAtEndOfVertexBuffer(int width, int count)
    {
        using var f = new ShapeFixture();
        var source = ShapeSource.Load(f.Json, f.Mesh);
        var vertices = new Vector3[count - 4];
        ShapeFixture.Points.CopyTo(vertices, 0);
        var bytes = ExampleModel.Make(vertices, width: width, twoParts: true, secondMaterial: "顔",
            partOffset: 0, withHead: true, fourWeights: true, morphWidth: 1);
        var model = new PmxModel(bytes);
        var names = new HashSet<string> { "顔" };
        var selected = model.SelectMaterials(names);
        Assert.That(selected.Count, Is.EqualTo(4));
        var shapes = VertexTransfer.Map(source, model.Positions, Identity, .0001f, selection: selected);
        Assert.That(shapes[0].Offsets.Select(v => v.Index), Is.EqualTo(new[] { count - 4, count - 1 }));
        Assert.That(shapes.SelectMany(s => s.Offsets).All(v => v.Index >= count - 4), Is.True);

        using var output = new MemoryStream();
        model.Write(output, shapes, forMmd: true);
        var baked = new PmxModel(output.ToArray());
        baked.RequireBaked(shapes);
        var face = baked.SelectMaterials(names);
        Assert.That(face.Contains(0), Is.False);
        Assert.That(face.Contains(count - 1), Is.True);
    }

    /// <summary>対象外の面も動く指定では、共有頂点を示して止めます。</summary>
    [Test]
    public void SharedMaterialVertex()
    {
        using var f = new ShapeFixture();
        var source = ShapeSource.Load(f.Json, f.Mesh);
        var bytes = ExampleModel.Make(ShapeFixture.Points, twoParts: true, secondMaterial: "右", partOffset: 0);
        var index = bytes.AsSpan().IndexOf(new byte[] { 0, 2, 1, 1, 2, 3, 4, 6, 5, 5, 6, 7 });
        Assert.That(index, Is.GreaterThan(0));
        bytes[index + 6] = 0;
        var model = new PmxModel(bytes);
        var left = model.SelectMaterials(new HashSet<string> { "左" });
        Assert.That(Assert.Throws<InvalidDataException>(() =>
            VertexTransfer.Map(source, model.Positions, Identity, .0001f, selection: left)).Message, Does.Contain("頂点 0"));
        var all = model.SelectMaterials(new HashSet<string> { "左", "右" });
        Assert.That(all.Count, Is.EqualTo(7));
        Assert.DoesNotThrow(() =>
            VertexTransfer.Map(source, model.Positions, Identity, .0001f, allowExtraVertices: true, selection: all));
        Assert.Throws<InvalidDataException>(() => model.SelectMaterials(new HashSet<string> { "Left" }));
        var duplicate = new PmxModel(ExampleModel.Make(ShapeFixture.Points, twoParts: true, secondMaterial: "左"));
        Assert.Throws<InvalidDataException>(() => duplicate.SelectMaterials(new HashSet<string> { "左" }));
    }

    /// <summary>並びが違っても全 48 通りで軸、倍率、原点を区別します。</summary>
    [Test]
    public void FitScaleAndOrigin()
    {
        Vector3[] input = [new(1, 3, 5), new(0, 2, 0), Vector3.Zero, new(-1, 0, .25f)];
        foreach (var order in new[] { "xyz", "xzy", "yxz", "yzx", "zxy", "zyx" })
        for (var mask = 0; mask < 8; mask++)
        {
            var axes = string.Join(",", order.Select((c, i) => ((mask & (1 << i)) == 0 ? "" : "-") + c));
            var manual = new Coordinates(axes, "7.25", "-11.25,0.5,1");
            var target = input.Reverse().Select(p => manual.Transform(p, true)).ToArray();
            var fit = VertexTransfer.Fit(input, target, "auto", .0001f);
            Assert.That(fit, Is.EqualTo((axes, "7.25", "-11.25,0.5,1")));
            target[0].X += .003f;
            Assert.Throws<InvalidDataException>(() => VertexTransfer.Fit(input, target, "auto", .0001f));
        }
    }

    /// <summary>小さなパーツで境界の差をとるときの丸め誤差を補い、共通の原点を保ちます。</summary>
    [Test]
    public void FitDistantPartAtSharedOrigin()
    {
        Vector3[] input = [new(-.06f, 1.542f, .039f), new(.05f, 1.557f, -.041f), new(.004f, 1.391f, .049f)];
        var manual = new Coordinates("x,z,-y", "10", "0,0,0");
        var pmx = input.Reverse().Select(v => manual.Transform(v, true)).ToArray();
        Assert.That(VertexTransfer.Fit(input, pmx, "auto", .0001f), Is.EqualTo(("x,z,-y", "10", "0,0,0")));
    }

    /// <summary>形状が対称の場合や、基準になる点が足りない場合は出力しません。</summary>
    [Test]
    public void AmbiguousFitAndInvalidAnchors()
    {
        using var f = new ShapeFixture();
        var input = ShapeFixture.Points;
        var anchors = Path.Combine(f.DirectoryName, "anchors.csv");
        Assert.Throws<InvalidDataException>(() => VertexTransfer.Fit(input, input, "auto", .0001f));
        Assert.Throws<InvalidDataException>(() => VertexTransfer.Fit(input, [Vector3.Zero], "x,y,z", .0001f));
        foreach (var rows in new[] { "", "1,1\n", "0,0\n0,0\n", "0,0\n1,4\n", "0,1\n1,1\n", "0,2\n1,1\n" })
        {
            File.WriteAllText(anchors, "source,target\n" + rows);
            Assert.Throws<InvalidDataException>(() => VertexTransfer.Fit(input, input, "x,y,z", .0001f, anchors));
        }
    }

    /// <summary>平行移動と倍率を指定し、並べ替え・分割・別パーツがあっても全 48 通りを区別します。</summary>
    [Test]
    public void DetectMeshAxes()
    {
        Vector3[] input = [new(1, 3, 5), new(0, 2, 0), Vector3.Zero];
        foreach (var choices in new[] { "xyz", "xzy", "yxz", "yzx", "zxy", "zyx" })
        for (var mask = 0; mask < 8; mask++)
        {
            var axes = string.Join(",", choices.Select((c, i) => ((mask & (1 << i)) == 0 ? "" : "-") + c));
            var manual = new Coordinates(axes, "10", "-3,5,1");
            var pmx = input.Reverse().Select(p => manual.Transform(p, true) - new Vector3(.00001f))
                .Append(Vector3.One).Append(manual.Transform(input[1], true)).ToArray();
            Assert.That(VertexTransfer.DetectAxes(input, pmx, "10", "-3,5,1", .0001f), Is.EqualTo(axes));
        }
        Assert.Throws<InvalidDataException>(() => VertexTransfer.DetectAxes(input, input[..2], "1", "0,0,0", .0001f));
        Assert.Throws<ArgumentException>(() => VertexTransfer.DetectAxes(input, input, "1", "0,0,0", 0));
    }

    /// <summary>対称形では推測を避けます。対応表が軸を一意に決めるなら、その組を使えます。</summary>
    [Test]
    public void AxisDetectionWithExplicitPairs()
    {
        using var f = new ShapeFixture();
        var pmx = ShapeFixture.Points.Reverse().Select(p => new Vector3(-p.Z, p.X, p.Y)).ToArray();
        var map = Path.Combine(f.DirectoryName, "map.csv");
        string Detect(string file) => VertexTransfer.DetectAxes(ShapeFixture.Points, pmx, "1", "0,0,0", .0001f, file);
        Assert.That(Assert.Throws<InvalidDataException>(() => Detect(null)).Message, Does.Contain("複数"));
        File.WriteAllText(map, "source,target\n0,3\n1,2\n2,1\n3,0\n");
        Assert.That(Detect(map), Is.EqualTo("-z,x,y"));
        File.WriteAllText(map, "source,target\n0,99\n");
        Assert.Throws<InvalidDataException>(() => Detect(map));
    }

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

    /// <summary>番号幅が変わるとき、グループ、フリップと表示枠の参照をまとめて拡張します。</summary>
    [TestCase(128, 1, 2, false, true)]
    [TestCase(128, 1, 2, true, false)]
    [TestCase(32768, 2, 4, false, true)]
    public void WidenMorphIndices(int count, int before, int after, bool flip, bool convert)
    {
        var shape = new VertexMorph("KD_View_00", [(0, Vector3.UnitY)]);
        byte[] Bake(int width)
        {
            var data = ExampleModel.Make(ShapeFixture.Points, flip, morphs: count, utf8: true, morphWidth: width, group: true);
            using var output = new MemoryStream();
            new PmxModel(data).Write(output, [shape], forMmd: convert);
            return output.ToArray();
        }
        var result = Bake(before);
        Assert.That(result[15], Is.EqualTo(after));
        Assert.That(result.AsSpan().SequenceEqual(Bake(after)), Is.True);
        new PmxModel(result).RequireBaked([shape]);
    }

    /// <summary>QDEF の近似は明示指定時だけ行い、番号とウェイトはそのまま残します。</summary>
    [Test]
    public void ExplicitQdefApproximation([Values(1, 2, 4)] int width, [Values] bool utf8)
    {
        var shape = new VertexMorph("Test", [(0, Vector3.UnitY)]);
        var input = ExampleModel.Make(ShapeFixture.Points, true, width, withHead: true, utf8: utf8, fourWeights: true);
        var copy = input.ToArray();
        var model = new PmxModel(input);
        Assert.That(model.QdefCount, Is.EqualTo(4));
        Assert.Throws<InvalidDataException>(() => model.Write(Stream.Null, [shape], forMmd: true));
        using var actual = new MemoryStream();
        model.Write(actual, [shape], forMmd: true, qdefAsBdef4: true);
        using var expected = new MemoryStream();
        new PmxModel(ExampleModel.Make(ShapeFixture.Points, false, width, withHead: true, fourWeights: true))
            .Write(expected, [shape]);
        Assert.That(actual.ToArray(), Is.EqualTo(expected.ToArray()));
        Assert.That(copy, Is.EqualTo(input));
        Assert.Throws<InvalidDataException>(() => new PmxModel(ExampleModel.Make(ShapeFixture.Points, true, width, extended: true))
            .Write(Stream.Null, [shape], forMmd: true, qdefAsBdef4: true));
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

    /// <summary>幅の拡張は自動で行い、既存の名前との衝突は拒否します。</summary>
    [Test]
    public void IndexCapacityAndNames()
    {
        var first = new VertexMorph("New", [(0, Vector3.UnitX)]);
        var full = new PmxModel(ExampleModel.Make(ShapeFixture.Points, morphs: 128));
        Assert.DoesNotThrow(() => full.Write(Stream.Null, [first]));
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

    /// <summary>顔の細かい頂点も、頂点数を厳密に照合したまま並び替えと丸めを扱います。</summary>
    [Test]
    public void DenseReorderedVertices()
    {
        var points = ShapeFixture.Points.ToArray();
        points[1] = points[0] + Vector3.UnitX * .00006f;
        using var f = new ShapeFixture(points: points);
        var source = ShapeSource.Load(f.Json, f.Mesh);
        var pmx = points.Reverse().Select(p => p + Vector3.UnitY * .000001f).ToArray();
        var result = VertexTransfer.Map(source, pmx, Identity, .0001f);
        foreach (var shape in result)
            Assert.That(shape.Offsets.Select(d => d.Index), Is.EqualTo(new[] { 0, 3 }));
        Assert.That(result[0].Offsets[1].Offset, Is.EqualTo(source.Deltas(0)[0]));
        // ほかの頂点に同じ最近点を使ったり、未使用という理由で遠い方に割り当てたりしない。
        pmx[2] = pmx[3];
        Assert.That(Assert.Throws<InvalidDataException>(() => VertexTransfer.Map(source, pmx, Identity, .0001f))
            .Message, Does.Contain("基準頂点 0 は割り当て済み"));
        Assert.Throws<InvalidDataException>(() => VertexTransfer.Map(source, pmx, Identity, .0001f, allowExtraVertices: true));
    }

    /// <summary>同位置、等距離、ちょうど 4 倍の異なる補正は推定しません。</summary>
    [TestCase(0, 0)]
    [TestCase(10, 5)]
    [TestCase(10, 2)]
    public void DenseConflict(int distance, int shift)
    {
        var points = ShapeFixture.Points.ToArray();
        points[0] = Vector3.Zero;
        var unit = Vector3.UnitX / 131072;
        points[1] = distance * unit;
        using var f = new ShapeFixture(points: points);
        var source = ShapeSource.Load(f.Json, f.Mesh);
        var pmx = points.ToArray();
        pmx[0] = shift * unit;
        Assert.That(Assert.Throws<InvalidDataException>(() => VertexTransfer.Map(source, pmx, Identity, .0001f))
            .Message, Does.Contain("PMX 頂点 0").And.Contain("基準頂点 0 と 1").And.Contain("--map"));
    }

    /// <summary>近い異なる位置の候補には十分な距離差が必要です。</summary>
    [Test]
    public void SeparatedNearestPoint()
    {
        using var f = new ShapeFixture();
        var source = ShapeSource.Load(f.Json, f.Mesh);
        var pmx = ShapeFixture.Points.Select(v => v + new Vector3(.01f)).ToArray();
        var result = VertexTransfer.Map(source, pmx, Identity, 1.1f, allowExtraVertices: true);
        Assert.That(result[0].Offsets.Select(x => x.Index), Is.EqualTo(new[] { 0, 3 }));
        pmx[0] = Vector3.Lerp(ShapeFixture.Points[0], ShapeFixture.Points[1], .4f);
        Assert.Throws<InvalidDataException>(() => VertexTransfer.Map(source, pmx, Identity, 1.1f, allowExtraVertices: true));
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
