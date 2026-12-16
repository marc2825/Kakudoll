using System.Numerics;
using Kakudoll.Mmd.Example;
using Kakudoll.Transfer;
using Kakudoll.Transfer.Testing;
using NUnit.Framework;

namespace Kakudoll.Mmd.Tests;

/// <summary>VMD の重み、既存データと入力ファイルの保護を確認します。</summary>
public sealed class MotionTests
{
    /// <summary>材質だけで倍率と原点が決まり、明示指定と同じ PMX と VMD を作れます。</summary>
    [Test]
    public void MaterialFitAndRetake()
    {
        using var f = new ShapeFixture();
        string PathOf(string name) => Path.Combine(f.DirectoryName, name);
        var manual = new Coordinates("x,y,-z", "10", "0,10,0");
        var points = ShapeFixture.Points.Select(p => manual.Transform(p, true)).ToArray();
        var input = PathOf("input.pmx");
        File.WriteAllBytes(input, ExampleModel.Make(points, withHead: true, twoParts: true, secondMaterial: "右"));
        File.WriteAllBytes(PathOf("camera.vmd"), ExampleMotion.Camera(ExampleMotion.Orbit));
        string[] common = ["--document", f.Json, "--mesh", f.Mesh, "--axes", "x,y,-z",
            "--part", "2", "--camera", PathOf("camera.vmd")];
        Program.Run(["--model", input, "--list-materials"]);
        Program.Run([..common, "--model", input, "--output", "manual", "--scale", "10", "--offset", "12,10,0", "--allow-extra-vertices"]);
        Program.Run([..common, "--model", input, "--output", "right", "--fit", "--material", "右"]);
        foreach (var extension in new[] { ".pmx", ".vmd" })
            Assert.That(File.ReadAllBytes(PathOf("right" + extension)), Is.EqualTo(File.ReadAllBytes(PathOf("manual" + extension))));
        string[] repeat = [..common, "--model", PathOf("right.pmx"), "--fit", "--output", "retake", "--vmd-only"];
        Assert.Throws<InvalidDataException>(() => Program.Run([..repeat, "--material", "左"]));
        Assert.Throws<ArgumentException>(() => Program.Run([..repeat, "--material", "右", "--material", "右"]));
        Assert.Throws<ArgumentException>(() => Program.Run([..repeat, "--list-materials"]));
        Assert.That(File.Exists(PathOf("retake.vmd")), Is.False);
        Program.Run([..repeat, "--material", "右"]);
        Assert.That(File.ReadAllBytes(PathOf("retake.vmd")), Is.EqualTo(File.ReadAllBytes(PathOf("right.vmd"))));
    }

    /// <summary>編集済みの順序・名前の余白を保ち、前後の欠落や重複は拒否します。</summary>
    [Test]
    public void ReplaceOnlyExistingRangeWeights()
    {
        using var f = new ShapeFixture();
        var source = ShapeSource.Load(f.Json, f.Mesh, part: "2");
        var input = new VmdMotion(ExampleModel.Name, ExampleMotion.Model(ExampleMotion.Movement, true));
        using var output = new MemoryStream();
        input.Write(output, source, [new(0, 0, 0), new(1, 0, 0), new(2, 0, 0), new(3, 0, 0)]);
        var bytes = output.ToArray();
        const int start = 54 + 6 * 111 + 4 + 3 * 23;
        const int stride = 5 * 23;
        var middle = bytes[(start + stride)..(start + stride * 2)];
        bytes.AsSpan(start + 3 * stride, stride).CopyTo(bytes.AsSpan(start + stride));
        middle.CopyTo(bytes, start + stride * 3);
        var first = start + stride * 3;
        bytes[first + 14] = 0x55; // 文字列終端の後
        var expected = bytes.ToArray();
        BitConverter.GetBytes(1f).CopyTo(expected, first + 19);
        BitConverter.GetBytes(0f).CopyTo(expected, first + 3 * 23 + 19);
        using var changed = new MemoryStream();
        var motion = new VmdMotion(ExampleModel.Name, bytes);
        motion.WriteRange(changed, source, [new(1, -90, -30)]);
        Assert.That(changed.ToArray(), Is.EqualTo(expected));
        Assert.DoesNotThrow(() => motion.WriteRange(Stream.Null, source, [new(0, 0, 0)]));
        foreach (var frame in new[] { 0, 1, 2 })
        {
            var incomplete = bytes.ToArray();
            var index = frame == 1 ? first : start + frame * stride;
            incomplete[index] = (byte)'M';
            Assert.Throws<InvalidDataException>(() =>
                new VmdMotion(ExampleModel.Name, incomplete).WriteRange(Stream.Null, source, [new(1, 0, 0)]));
        }
        BitConverter.GetBytes(1).CopyTo(bytes, start + stride + 15);
        Assert.Throws<InvalidDataException>(() => motion.WriteRange(Stream.Null, source, [new(1, 0, 0)]));
    }

    /// <summary>対応点による推定でも表にない頂点を照合し、カメラ距離には推定倍率を使います。</summary>
    [Test]
    public void PartialCalibrationAndCamera()
    {
        using var f = new ShapeFixture();
        string PathOf(string name) => Path.Combine(f.DirectoryName, name);
        var manual = new Coordinates("x,y,-z", "10", "0,10,0");
        var points = ShapeFixture.Points.Select(p => manual.Transform(p, true)).ToArray();
        var input = PathOf("input.pmx");
        File.WriteAllBytes(input, ExampleModel.Make(points, withPhysics: true));
        File.WriteAllBytes(PathOf("camera.vmd"), ExampleMotion.Camera(ExampleMotion.Orbit));
        var anchors = PathOf("anchors.csv");
        File.WriteAllText(anchors, "source,target\n0,0\n1,1\n2,2\n");
        string[] Args(string name) => ["--document", f.Json, "--mesh", f.Mesh, "--model", input,
            "--camera", PathOf("camera.vmd"), "--output", name, "--allow-extra-vertices"];
        string[] fit = ["--fit", "--anchors", anchors];
        Program.Run([..Args("manual"), "--scale", "10", "--offset", "0,10,0", "--axes", "x,y,-z"]);
        Program.Run([..Args("automatic"), ..fit]);
        foreach (var ext in new[] { ".pmx", ".vmd" })
            Assert.That(File.ReadAllBytes(PathOf("automatic" + ext)), Is.EqualTo(File.ReadAllBytes(PathOf("manual" + ext))));
        Assert.Throws<ArgumentException>(() => Program.Run([..Args("bad"), "--fit"]));
        Assert.Throws<ArgumentException>(() => Program.Run([..Args("bad"), ..fit, "--scale", "1"]));
        Assert.Throws<ArgumentException>(() => Program.Run([..Args("bad"), ..fit, "--offset", "0,0,0"]));
        Assert.Throws<ArgumentException>(() => Program.Run([..Args("bad"), ..fit, "--map", anchors]));
        Assert.Throws<ArgumentException>(() => Program.Run([..Args("bad"), "--anchors", anchors]));
        points[3].X -= .01f;
        File.WriteAllBytes(input, ExampleModel.Make(points, withPhysics: true));
        Assert.Throws<InvalidDataException>(() => Program.Run([..Args("bad"), ..fit]));
        Assert.That(Directory.GetFiles(f.DirectoryName, "bad.*"), Is.Empty);
    }

    /// <summary>異なるパーツの同じ番号のキーを 1 組の PMX/VMD に追加し、片方だけを撮り直します。</summary>
    [Test]
    public void TwoPartsAndSelectiveRetake()
    {
        using var f = new ShapeFixture();
        string PathOf(string file) => Path.Combine(f.DirectoryName, file);
        var source = ExampleModel.Make(ShapeFixture.Points, withHead: true, twoParts: true);
        File.WriteAllBytes(PathOf("parts.pmx"), source);
        File.WriteAllBytes(PathOf("input.vmd"), ExampleMotion.Model(ExampleMotion.Movement, expression: true));
        File.WriteAllText(PathOf("a.csv"), "frame,yaw,pitch\n0,-90,-30\n1,0,0\n");
        File.WriteAllText(PathOf("b.csv"), "frame,yaw,pitch\n0,90,30\n1,-25,15\n");
        string[] Args(string model, string motion, string part, string poses, string output) =>
            ["--document", f.Json, "--mesh", f.Mesh, "--scale", "1", "--axes", "x,y,z",
             "--model", PathOf(model + ".pmx"), "--motion", PathOf(motion + ".vmd"),
             "--offset", part == "1" ? "0,0,0" : "12,0,0", "--allow-extra-vertices", "--part", part,
             "--poses", PathOf(poses + ".csv"), "--output", output];
        Program.Run(Args("parts", "input", "1", "a", "one"));
        Program.Run(Args("one", "one", "2", "b", "both"));
        var both = new PmxModel(File.ReadAllBytes(PathOf("both.pmx")));
        Assert.That(both.Positions.Length, Is.EqualTo(8));
        foreach (var part in new[] { "1", "2" })
        {
            var shape = ShapeSource.Load(f.Json, f.Mesh, part: part);
            var coords = new Coordinates("x,y,z", "1", part == "1" ? "0,0,0" : "12,0,0");
            var list = VertexTransfer.Map(shape, both.Positions, coords, .0001f, allowExtraVertices: true);
            both.RequireBaked(list);
            Assert.That(list[0].Offsets.Select(v => v.Index), Is.EqualTo(part == "1" ? new[] { 0, 3 } : new[] { 4, 7 }));
        }
        Assert.Throws<InvalidDataException>(() => Program.Run(Args("both", "input", "2", "b", "duplicate")));
        Assert.Throws<InvalidDataException>(() => Program.Run([..Args("both", "both", "3", "b", "wrong"), "--vmd-only"]));
        Program.Run([..Args("both", "both", "2", "a", "new"), "--vmd-only", "--replace-corrections"]);
        var previous = File.ReadAllBytes(PathOf("both.vmd"));
        var retake = File.ReadAllBytes(PathOf("new.vmd"));
        var countOffset = 54 + 6 * 111;
        Assert.That(BitConverter.ToInt32(retake, countOffset), Is.EqualTo(23));
        var part2 = countOffset + 4 + 13 * 23;
        Assert.That(retake[..part2], Is.EqualTo(previous[..part2]));
        Assert.That(retake[part2..], Is.Not.EqualTo(previous[part2..]));
        Assert.That(File.ReadAllBytes(PathOf("parts.pmx")), Is.EqualTo(source));
        Assert.That(File.Exists(PathOf("new.pmx")), Is.False);
    }

    /// <summary>通常は MMD 向けの複製を作り、2.1 の保持と専用機能のあるモデルは明示指定を求めます。</summary>
    [Test]
    public void NativeMmdByDefault()
    {
        using var f = new ShapeFixture();
        var csv = Path.Combine(f.DirectoryName, "poses.csv");
        File.WriteAllText(csv, "frame,yaw,pitch\n0,0,0\n");
        var path = Path.Combine(f.DirectoryName, "source.pmx");
        File.WriteAllBytes(path, ExampleModel.Make(ShapeFixture.Points, true));
        string[] Args(string model, string stem) => ["--document", f.Json, "--mesh", f.Mesh, "--model", model,
            "--poses", csv, "--scale", "1", "--axes", "x,y,z", "--output", stem];
        string Model(string stem) => Path.Combine(f.DirectoryName, stem + ".pmx");
        Program.Run(Args(path, "native"));
        Assert.That(new PmxModel(File.ReadAllBytes(Model("native"))).MmdHeader, Is.True);
        Program.Run([..Args(path, "keep"), "--keep-pmx-format"]);
        Assert.That(new PmxModel(File.ReadAllBytes(Model("keep"))).MmdHeader, Is.False);
        Assert.Throws<InvalidDataException>(() => Program.Run([..Args(Model("keep"), "reject"), "--vmd-only"]));
        Program.Run([..Args(Model("keep"), "repeat"), "--keep-pmx-format", "--vmd-only"]);
        File.WriteAllBytes(path, ExampleModel.Make(ShapeFixture.Points, true, extended: true));
        Assert.Throws<InvalidDataException>(() => Program.Run([..Args(path, "reject"), "--dry-run"]));
        Assert.Throws<InvalidDataException>(() => Program.Run(Args(path, "reject")));
        foreach (var flag in new[] { "--keep-pmx-format", "--vmd-only" })
            Assert.Throws<ArgumentException>(() => Program.Run([..Args(path, "reject"), "--qdef-as-bdef4", flag]));
        Assert.That(Directory.GetFiles(f.DirectoryName, "reject.*"), Is.Empty);
    }

    /// <summary>自動判定の曖昧な入力は出力しません。対応表で指定すると手動とバイト単位で同じになります。</summary>
    [Test]
    public void AxisSelectionAndDryRun()
    {
        using var f = new ShapeFixture();
        var csv = Path.Combine(f.DirectoryName, "poses.csv");
        File.WriteAllText(csv, "frame,yaw,pitch\n0,0,0\n1,1,0\n");
        var model = Path.Combine(f.DirectoryName, "input.pmx");
        File.WriteAllBytes(model, ExampleModel.Make(ShapeFixture.Points));
        var map = Path.Combine(f.DirectoryName, "map.csv");
        File.WriteAllText(map, "source,target\n0,0\n1,1\n2,2\n3,3\n");
        string[] Args(string axes, string stem) => ["--document", f.Json, "--mesh", f.Mesh, "--model", model,
            "--poses", csv, "--scale", "1", "--axes", axes, "--output", stem];
        var auto = Args("auto", "detected");
        Assert.Throws<InvalidDataException>(() => Program.Run(auto));
        Assert.Throws<ArgumentException>(() => Program.Run([..auto, "--map", map, "--allow-extra-vertices"]));
        Program.Run([..auto, "--map", map, "--dry-run"]);
        Assert.That(Directory.GetFiles(f.DirectoryName, "detected.*"), Is.Empty);
        Program.Run([..auto, "--map", map]);
        Program.Run(Args("x,y,z", "manual"));
        byte[] Read(string name) => File.ReadAllBytes(Path.Combine(f.DirectoryName, name));
        foreach (var ext in new[] { ".pmx", ".vmd" })
            Assert.That(Read("detected" + ext), Is.EqualTo(Read("manual" + ext)));
    }

    /// <summary>別名の VMD の再利用時には全ボーン・表情・IK の名前を照合します。</summary>
    [Test]
    public void DifferentModelNameRequiresMatchingTracks()
    {
        var model = new PmxModel(ExampleModel.Make(ShapeFixture.Points, withHead: true));
        var input = ExampleMotion.Model(ExampleMotion.Movement, true);
        Array.Clear(input, 30, 20);
        "previous"u8.CopyTo(input.AsSpan(30));
        Assert.Throws<InvalidDataException>(() => new VmdMotion(model, input, false));
        Assert.DoesNotThrow(() => new VmdMotion(model, input, true));
        var noFace = new PmxModel(ExampleModel.Make(ShapeFixture.Points, withHead: true, existingName: "other"));
        Assert.Throws<InvalidDataException>(() => new VmdMotion(noFace, input, true));
        var noHead = new PmxModel(ExampleModel.Make(ShapeFixture.Points));
        Assert.Throws<InvalidDataException>(() => new VmdMotion(noHead, input, true));
        Assert.Throws<InvalidDataException>(() => new VmdMotion(model, ExampleMotion.Camera(ExampleMotion.Orbit), true));
        input[^4] = 1;
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(input);
        writer.Write(0); writer.Write((byte)1); writer.Write(1); writer.Write("unknown"u8);
        writer.Write(new byte[13]); writer.Write((byte)1);
        Assert.Throws<InvalidDataException>(() => new VmdMotion(model, bytes.ToArray(), true));
    }

    /// <summary>頭部の回転と v0.5 の視点の枠を、指定した順に一度だけ適用します。</summary>
    [Test]
    public void HeadAndViewFrame()
    {
        using var f = new ShapeFixture();
        var source = ShapeSource.Load(f.Json, f.Mesh);
        var csv = Path.Combine(f.DirectoryName, "poses.csv");
        File.WriteAllText(csv, "frame,x,y,z\n0,0.01,0.02,1.03\n");
        var pose = PoseSample.Load(csv, source.ViewFrame).Single();
        Assert.That(pose.Yaw, Is.EqualTo(30).Within(1e-4));
        Assert.That(pose.Pitch, Is.EqualTo(0).Within(1e-4));
        File.WriteAllText(csv, "frame,cameraX,cameraY,cameraZ,headX,headY,headZ,qx,qy,qz,qw\n" +
            "10,1.03,1.02,-0.01,0,1,0,0,0.70710678,0,0.70710678\n");
        pose = PoseSample.Load(csv, source.ViewFrame).Single();
        Assert.That(pose.Yaw, Is.EqualTo(30).Within(1e-4));
        Assert.That(pose.Pitch, Is.EqualTo(0).Within(1e-4));
        File.WriteAllText(csv, "frame,yaw,pitch\n13,-10,0\n");
        Assert.That(PoseSample.Load(csv, source.ViewFrame).Single().Yaw, Is.EqualTo(-10));
    }

    /// <summary>飛び・重複フレームや無効なカメラ位置を拒否します。</summary>
    [TestCase("frame,yaw,pitch\n0,0,0\n2,0,0")]
    [TestCase("frame,yaw,pitch\n0,0,0\n0,1,0")]
    [TestCase("frame,yaw,pitch\n0,NaN,0")]
    [TestCase("frame,yaw,pitch\n0,0,91")]
    [TestCase("frame,x,y,z\n0,0,0,0")]
    [TestCase("frame,yaw,pitch\n")]
    public void BadSamples(string text)
    {
        using var f = new ShapeFixture();
        var path = Path.Combine(f.DirectoryName, "poses.csv");
        File.WriteAllText(path, text);
        Assert.Throws<InvalidDataException>(() => PoseSample.Load(path, null));
    }

    /// <summary>中間の空キーと支持端、巻き戻した Yaw、開始直前のゼロを残します。</summary>
    [Test]
    public void VmdSamples()
    {
        using var f = new ShapeFixture(grid: false, linear: false, frame: false);
        var source = ShapeSource.Load(f.Json, f.Mesh);
        using var stream = new MemoryStream();
        new VmdMotion("テスト").Write(stream, source,
            [new(2, -150, 0), new(3, -90, 0), new(4, 0, 0), new(5, 450, 0), new(6, 135, 0)]);
        var r = new BinaryInput(stream.ToArray());
        Assert.That(VmdMotion.ReadField(r.Take(30)), Is.EqualTo("Vocaloid Motion Data 0002"));
        Assert.That(VmdMotion.ReadField(r.Take(20)), Is.EqualTo("テスト"));
        Assert.That(r.Int32(), Is.Zero);
        Assert.That(r.Int32(), Is.EqualTo(12));
        for (var i = 1; i <= 6; i++)
        foreach (var k in new[] { 0, 2 })
        {
            Assert.That(VmdMotion.ReadField(r.Take(15)), Is.EqualTo(source.MorphName(k)));
            Assert.That(r.Int32(), Is.EqualTo(i));
            var expected = k == 0 && i == 3 || k == 2 && i == 5 ? 1 : k == 2 && i == 6 ? .15625 : 0;
            Assert.That(r.Floating(), Is.EqualTo(expected).Within(.00001));
        }
        Assert.That(r.Remaining, Is.EqualTo(16));
        Assert.Throws<InvalidDataException>(() => new VmdMotion("別名", stream.ToArray()));
        var duplicate = new VmdMotion("テスト", stream.ToArray());
        Assert.Throws<InvalidDataException>(() => duplicate.Write(Stream.Null, source, [new(0, 0, 0)]));
    }

    /// <summary>長い日本語名は文字の途中で切らず、ボーン・表情・カメラ・IK をバイト単位で保ちます。</summary>
    [Test]
    public void MergePreservesExistingMotion()
    {
        using var f = new ShapeFixture();
        var source = ShapeSource.Load(f.Json, f.Mesh);
        const string name = "xあいうえおかきくけこさし";
        using var baseline = new MemoryStream();
        new VmdMotion(name).Write(baseline, source, [new(0, 0, 0)]);
        var header = baseline.ToArray()[..50];
        Assert.That(VmdMotion.ReadField(header.AsSpan(30)), Is.EqualTo("xあいうえおかきくけ"));
        using var original = new MemoryStream();
        using var writer = new BinaryWriter(original);
        writer.Write(header);
        writer.Write(1); writer.Write(new byte[111]);
        writer.Write(1); writer.Write("Smile"u8); writer.Write(new byte[10]); writer.Write(0); writer.Write(.8f);
        var tail = (int)original.Length;
        writer.Write(1); writer.Write(new byte[61]);
        writer.Write(1); writer.Write(new byte[28]);
        writer.Write(1); writer.Write(new byte[9]);
        writer.Write(1); writer.Write(11); writer.Write((byte)1); writer.Write(1); writer.Write(new byte[21]);
        var bytes = original.ToArray();
        var motion = new VmdMotion(name, bytes);
        using var output = new MemoryStream();
        motion.Write(output, source, [new(0, 0, 0)]);
        var result = output.ToArray();
        Assert.That(result[..165], Is.EqualTo(bytes[..165]));
        Assert.That(result[169..tail], Is.EqualTo(bytes[169..tail]));
        Assert.That(result[(tail + 5 * 23)..], Is.EqualTo(bytes[tail..]));
        // 既存表情を補正キーの途中へ移し、撮り直し時に編集した分も残ることを確認する。
        var edited = result.ToArray();
        result.AsSpan(tail, 2 * 23).CopyTo(edited.AsSpan(tail - 23));
        result.AsSpan(tail - 23, 23).CopyTo(edited.AsSpan(tail + 23));
        BitConverter.GetBytes(.55f).CopyTo(edited, tail + 23 + 19);
        using var replaced = new MemoryStream();
        new VmdMotion(name, edited).Write(replaced, source, [new(0, 0, 0)], replaceCorrections: true);
        BitConverter.GetBytes(.55f).CopyTo(result, tail - 4);
        Assert.That(replaced.ToArray(), Is.EqualTo(result));
        edited[tail - 23] = (byte)'k';
        Assert.Throws<InvalidDataException>(() =>
            new VmdMotion(name, edited).Write(Stream.Null, source, [new(0, 0, 0)], replaceCorrections: true));
        Assert.Throws<InvalidDataException>(() => new VmdMotion(name, bytes[..^1]));
    }

    /// <summary>検査だけなら未指定の出力名で実行でき、無効な引数や入力は検出します。</summary>
    [Test]
    public void InspectWithoutOutput()
    {
        using var f = new ShapeFixture();
        var csv = Path.Combine(f.DirectoryName, "poses.csv");
        var model = Path.Combine(f.DirectoryName, "original.pmx");
        File.WriteAllBytes(model, ExampleModel.Make(ShapeFixture.Points));
        File.WriteAllText(csv, "frame,yaw,pitch\n0,0,0");
        var before = Directory.GetFiles(f.DirectoryName);
        string[] args = ["--document", f.Json, "--mesh", f.Mesh, "--model", model, "--poses", csv,
            "--fit", "--axes", "x,y,z"];
        Program.Run([..args, "--dry-run"]);
        Assert.Throws<ArgumentException>(() => Program.Run(args));
        Assert.Throws<ArgumentException>(() => Program.Run([..args, "--dry-run", "--output", "../other"]));
        Assert.Throws<InvalidDataException>(() => Program.Run([..args, "--dry-run", "--vmd-only"]));
        File.WriteAllText(csv, "frame,yaw,pitch\n0,0,100");
        Assert.Throws<InvalidDataException>(() => Program.Run([..args, "--dry-run"]));
        Assert.That(Directory.GetFiles(f.DirectoryName), Is.EquivalentTo(before));
    }

    /// <summary>実ファイルを使い、検査のみ、既存ファイル、2 件目の失敗を確認します。</summary>
    [Test]
    public void BakeBothAndProtectInputs()
    {
        using var f = new ShapeFixture();
        var csv = Path.Combine(f.DirectoryName, "poses.csv");
        var model = Path.Combine(f.DirectoryName, "original.pmx");
        var expected = ExampleModel.Make(ShapeFixture.Points);
        File.WriteAllBytes(model, expected);
        File.WriteAllText(csv, "frame,yaw,pitch\n0,0,0\n1,15,0");
        string[] args = ["--document", f.Json, "--mesh", f.Mesh, "--model", model, "--poses", csv,
            "--scale", "1", "--axes", "x,y,z", "--output", "new"];
        var pmx = Path.Combine(f.DirectoryName, "new.pmx");
        var vmd = Path.Combine(f.DirectoryName, "new.vmd");
        Program.Run([..args, "--dry-run"]);
        Assert.That(File.Exists(pmx) || File.Exists(vmd), Is.False);
        Program.Run(args);
        Assert.That(new PmxModel(File.ReadAllBytes(pmx)).Name, Is.EqualTo(ExampleModel.Name));
        Assert.DoesNotThrow(() => new VmdMotion(ExampleModel.Name, File.ReadAllBytes(vmd)));
        Assert.Throws<IOException>(() => Program.Run(args));
        Assert.Throws<InvalidDataException>(() => Program.Run([..args[..^1], "second", "--motion", vmd]));
        Assert.That(File.Exists(Path.Combine(f.DirectoryName, "second.pmx")), Is.False);
        Assert.Throws<InvalidDataException>(() => Program.Run([..args[..^1], "second", "--vmd-only"]));
        args[5] = pmx;
        File.WriteAllText(csv, "frame,yaw,pitch\n0,0,0\n1,80,30");
        Program.Run([..args[..^1], "second", "--vmd-only"]);
        var second = Path.Combine(f.DirectoryName, "second.vmd");
        Assert.That(File.ReadAllBytes(second), Is.Not.EqualTo(File.ReadAllBytes(vmd)));
        Assert.That(File.Exists(Path.Combine(f.DirectoryName, "second.pmx")), Is.False);
        Assert.That(Directory.GetFiles(f.DirectoryName, ".kd-*.tmp"), Is.Empty);
        Assert.That(File.ReadAllBytes(model), Is.EqualTo(expected));
    }
}
