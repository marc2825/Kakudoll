using System.Numerics;
using System.Text;
using Kakudoll.Transfer;
using Kakudoll.Transfer.Testing;
using NUnit.Framework;

namespace Kakudoll.UeCompiler.Tests;

/// <summary>UE がインストールされていない環境でも座標系、キー、出力制約を検査します。</summary>
public sealed class CompilerTests
{
    /// <summary>番号はヘッダーだけを変え、旧形式と区別できます。</summary>
    [Test]
    public void OptionalPartNumber()
    {
        using var model = new ShapeFixture();
        var path = Path.Combine(model.DirectoryName, "numbered.kdu");
        string[] basic = [model.Json, model.Mesh, path];
        Assert.That(Program.Main([..basic, "--part", "100"]), Is.Not.Zero);
        Assert.That(File.Exists(path), Is.False);
        Assert.That(Program.Main([..basic, "--part", "12"]), Is.Zero);
        var bytes = File.ReadAllBytes(path);
        Assert.That(Encoding.ASCII.GetString(bytes, 0, 8), Is.EqualTo("KDUE0002"));
        Assert.That(bytes[15], Is.EqualTo(12));
        var baseline = Program.Compile(ShapeSource.Load(model.Json, model.Mesh), new Coordinates("z,x,y", "100", "0,0,0"));
        bytes[7] = (byte)'1';
        bytes[15] = 0;
        Assert.That(bytes, Is.EqualTo(baseline));
    }

    /// <summary>メッシュを変換してもカメラの角度と基準は変えず、原点は差分に加えません。</summary>
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void DataLayout(bool grid, bool linear)
    {
        using var model = new ShapeFixture(grid, linear);
        var source = ShapeSource.Load(model.Json, model.Mesh);
        var bytes = Program.Compile(source, new Coordinates("-y,-z,x", "4", "1,2,3"));
        using var input = new BinaryReader(new MemoryStream(bytes));
        Vector3 ReadPoint() => new(input.ReadSingle(), input.ReadSingle(), input.ReadSingle());
        Assert.That(Encoding.ASCII.GetString(input.ReadBytes(8)), Is.EqualTo("KDUE0001"));
        Assert.That(input.ReadInt32(), Is.EqualTo(4));
        Assert.That(input.ReadByte(), Is.EqualTo(3));
        Assert.That(input.ReadByte(), Is.EqualTo(grid ? 2 : 0));
        Assert.That(input.ReadByte(), Is.EqualTo(linear ? 1 : 0));
        Assert.That(input.ReadByte(), Is.Zero);
        var angles = new List<double> { -150, 150, grid ? -60 : -90, grid ? 60 : 90, -90, 0, 90 };
        if (grid) angles.AddRange([-30, 30]);
        foreach (var a in angles) Assert.That(input.ReadDouble(), Is.EqualTo(a));
        foreach (var a in new[] { 3, 1, 2, 0, 0, Math.Sin(Math.PI / 12), Math.Cos(Math.PI / 12) })
            Assert.That(input.ReadDouble(), Is.EqualTo(a).Within(1e-12));
        Assert.That(ReadPoint(), Is.EqualTo(new Vector3(3, 2, 1)));
        Assert.That(ReadPoint(), Is.EqualTo(new Vector3(3, 1, 5)));
        ReadPoint();
        ReadPoint();
        for (var i = 0; i < (grid ? 6 : 3); i++)
        {
            Assert.That(input.ReadInt32(), Is.EqualTo(i == 1 ? 0 : 2));
            if (i == 1) continue;
            Assert.That(input.ReadInt32(), Is.Zero);
            Assert.That(Vector3.Distance(ReadPoint(), new Vector3(-.08f, .12f, (i + 1) * .04f)), Is.LessThan(1e-6));
            Assert.That(input.ReadInt32(), Is.EqualTo(3));
            Assert.That(Vector3.Distance(ReadPoint(), new Vector3(-.16f, 0, -.08f)), Is.LessThan(1e-6));
        }
        Assert.That(input.BaseStream.Position, Is.EqualTo(bytes.Length));
    }

    /// <summary>軸の重複や非有限の設定を拒否します。</summary>
    [TestCase("x,y,-x", "1", "0,0,0")]
    [TestCase("x,z", "1", "0,0,0")]
    [TestCase("z,x,y", "0", "0,0,0")]
    [TestCase("z,x,y", "NaN", "0,0,0")]
    [TestCase("z,x,y", "1", "0,Infinity,0")]
    public void RejectBasis(string axes, string scale, string offset) =>
        Assert.Throws<ArgumentException>(() => new Coordinates(axes, scale, offset));

    /// <summary>出力の上書きと暗黙の法線欠落を防ぎます。</summary>
    [Test]
    public void NoOverwriteOrSilentLoss()
    {
        using var model = new ShapeFixture(normals: true);
        var path = Path.Combine(model.DirectoryName, "test.kdu");
        string[] basic = [model.Json, model.Mesh, path];
        Assert.That(Program.Main(basic), Is.Not.Zero);
        Assert.That(File.Exists(path), Is.False);
        Assert.That(Program.Main([.. basic, "--geometry-only", "--scale", "1e-45"]), Is.Not.Zero);
        Assert.That(File.Exists(path), Is.False);
        Assert.That(Program.Main([.. basic, "--geometry-only"]), Is.Zero);
        var original = File.ReadAllBytes(path);
        Assert.That(Program.Main([.. basic, "--geometry-only", "--scale", "1"]), Is.Not.Zero);
        Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));
    }
}
