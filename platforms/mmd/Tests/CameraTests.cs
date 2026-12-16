using System.Numerics;
using Kakudoll.Mmd.Example;
using Kakudoll.Transfer;
using Kakudoll.Transfer.Testing;
using NUnit.Framework;

namespace Kakudoll.Mmd.Tests;

/// <summary>カメラ回転、補間と実際の PMX の親子関係を使う経路を検査します。</summary>
public sealed class CameraTests
{
    private static PmxModel Model(bool physics = false) =>
        new(ExampleModel.Make(ShapeFixture.Points, withHead: true, withPhysics: physics));
    private static VmdMotion Motion() => new(ExampleModel.Name);
    private static readonly HeadPose Origin = new(Vector3.Zero, Quaternion.Identity);

    /// <summary>符号付き距離、角度の単位、カメラのロールと全周回転を確認します。</summary>
    [Test]
    public void RotationAndUnwrappedTurn()
    {
        var camera = new CameraMotion(ExampleMotion.Camera([
            new(60, Vector3.Zero, new(0, 2 * MathF.PI, MathF.PI / 2)),
            new(0, Vector3.Zero, Vector3.Zero),
            new(90, Vector3.Zero, new(-MathF.PI / 6, -MathF.PI / 4, .8f))
        ]));
        var p = camera.At(15, Origin, 1, null);
        Assert.That(p.Yaw, Is.EqualTo(90).Within(.0001));
        Assert.That(p.Pitch, Is.EqualTo(0).Within(.0001));
        Assert.That(camera.At(45, Origin, 1, null).Yaw, Is.EqualTo(-90).Within(.0001));
        Assert.That(camera.At(60, Origin, 1, null).Yaw, Is.Zero.Within(.0001));
        p = camera.At(120, Origin, 1, null);
        Assert.That(p.Yaw, Is.EqualTo(-45).Within(.0001));
        Assert.That(p.Pitch, Is.EqualTo(30).Within(.0001));
        Assert.That(camera.At(0, Origin, 1, null).Yaw, Is.Zero);
    }

    /// <summary>後から始まるカメラとボーンは初期状態の 0 フレームを補います。</summary>
    [Test]
    public void DelayedKeys()
    {
        var camera = new CameraMotion(ExampleMotion.Camera([new(120, new(0, 10, 0), new(0, -.8f, 0))]));
        var mid = camera.At(60, new HeadPose(new Vector3(0, 10, 0), Quaternion.Identity), 10, null);
        Assert.That(mid.Yaw, Is.EqualTo(-.4 * 180 / Math.PI).Within(1e-5));
        var motion = new VmdMotion(ExampleModel.Name, ExampleMotion.Model([
            new("センター", 140, new(2, 0, 0), Quaternion.Identity)]));
        var model = Model();
        Assert.That(new HeadMotion(model, "頭", motion).At(70).Position.X, Is.EqualTo(1).Within(1e-6));
        var samples = camera.Sample(model, motion, 10, null, new Dictionary<string, string>());
        Assert.That(samples.Count, Is.EqualTo(141));
        Assert.That(samples[0].Yaw, Is.Zero);
    }

    /// <summary>平行投影は位置のずれを無視し、視点の枠の回転を引き続き使います。</summary>
    [Test]
    public void PerspectiveAndOrthographic()
    {
        using var source = new ShapeFixture();
        var view = ShapeSource.Load(source.Json, source.Mesh).ViewFrame;
        var camera = new CameraMotion(ExampleMotion.Camera([
            new(0, new(.1f, .2f, -.3f), Vector3.Zero, -10),
            new(1, new(1000, 50, 2), Vector3.Zero, -10, Orthographic: true),
            new(2, new(5, 0, 0), Vector3.Zero, -5)
        ]));
        var p = camera.At(0, Origin, 10, view);
        Assert.That(p.Yaw, Is.EqualTo(30).Within(.0001));
        Assert.That(p.Pitch, Is.Zero.Within(.0001));
        p = camera.At(1, new HeadPose(Vector3.One, Quaternion.Identity), 10, view);
        Assert.That(p.Yaw, Is.EqualTo(30).Within(.0001));
        Assert.That(p.Pitch, Is.Zero.Within(.0001));
        Assert.That(camera.At(2, Origin, 10, null).Yaw, Is.EqualTo(45).Within(.0001));
    }

    /// <summary>到着側の補間曲線を X 軸と回転にだけ適用します。非線形の x も逆算します。</summary>
    [Test]
    public void BezierAtDestination()
    {
        var t = (3 * 35.0 / 127 + 1) / 8;
        var camera = new CameraMotion(ExampleMotion.Camera([
            new(0, Vector3.Zero, Vector3.Zero),
            new(10, Vector3.Zero, new(0, MathF.PI / 2, 0), Ease: true)
        ]));
        Assert.That(camera.At(5, Origin, 1, null).Yaw, Is.EqualTo(90 * t).Within(.0001));
        var curve = new Bezier(0, 0, 127, 127);
        Assert.That(curve.At(.125f), Is.EqualTo(.875).Within(.00001));
        var motion = new VmdMotion(ExampleModel.Name, ExampleMotion.Model(ExampleMotion.Movement));
        var head = new HeadMotion(Model(), "頭", motion).At(30);
        Assert.That(head.Position.X, Is.EqualTo(2 * t).Within(.00001));
        Assert.That(head.Position.Y, Is.EqualTo(10));
        var forward = Vector3.Transform(Vector3.UnitZ, head.Rotation);
        Assert.That(forward.X, Is.EqualTo(Math.Sin(.175)).Within(1e-5));
    }

    /// <summary>視線軸回りのロールだけ変えても、斜めからの視点位置は変わりません。</summary>
    [Test]
    public void CameraPositionIsIndependentOfRoll()
    {
        PoseSample View(float roll) => new CameraMotion(ExampleMotion.Camera([
            new(0, new(2, 9, -1), new(.357f, -.433f, roll), -21)
        ])).At(0, Origin, 10, null);
        Assert.That(View(2.347f), Is.EqualTo(View(0)));
    }

    /// <summary>正負の表現が混在する回転や微小回転でも、頭部の補間は短い方の弧をたどります。</summary>
    [Test]
    public void HeadRotationMatchesAnalyticArc([Values(-.1f, .4499999f, .45f)] float start, [Values] bool negate)
    {
        var a = Quaternion.CreateFromAxisAngle(Vector3.UnitY, start);
        var b = Quaternion.CreateFromAxisAngle(Vector3.UnitY, .45f);
        var fk = new HeadMotion(Model(), "頭", new VmdMotion(ExampleModel.Name, ExampleMotion.Model([
            new("頭", 0, Vector3.Zero, a), new("頭", 60, Vector3.Zero, negate ? -b : b)])));
        for (var i = 0; i <= 60; i++)
        {
            var head = fk.At(i);
            var angle = start + ((double).45f - start) * i / 60;
            Assert.That(head.Rotation.Length(), Is.EqualTo(1).Within(1e-7));
            Assert.That(Math.Abs(head.Rotation.Y), Is.EqualTo(Math.Abs(Math.Sin(angle * .5))).Within(6e-8));
        }
    }

    /// <summary>親の回転で子の原点と視線の両方が動き、無関係な剛体は計算を妨げません。</summary>
    [Test]
    public void ParentAndChild()
    {
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        var r = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var motion = new VmdMotion(ExampleModel.Name, ExampleMotion.Model([
            new("頭", 0, Vector3.Zero, r), new("センター", 0, new(2, 4, 0), q)]));
        var fk = new HeadMotion(Model(true), "頭", motion);
        var head = fk.At(0);
        Assert.That(Vector3.Distance(head.Position, new Vector3(-8, 4, 0)), Is.LessThan(.00001));
        var camera = new CameraMotion(ExampleMotion.Camera([new(0, new(-8, 4, 0), Vector3.Zero)]));
        Assert.That(camera.At(0, head, 1, null).Yaw, Is.EqualTo(90).Within(.0001));
    }

    /// <summary>物理、IK や未知の頭部を静止とみなさず、実測のワールド姿勢で処理できます。</summary>
    [Test]
    public void RequireExplicitSamplesForConstraints()
    {
        using var f = new ShapeFixture();
        var model = Model(true);
        var camera = new CameraMotion(ExampleMotion.Camera([new(0, new(0, 10, 0), Vector3.Zero)]));
        Assert.Throws<InvalidDataException>(() => new HeadMotion(model, "no bone", Motion()));
        Assert.Throws<InvalidDataException>(() => new HeadMotion(model, "落下", Motion()));
        Assert.Throws<InvalidDataException>(() => new HeadMotion(
            new PmxModel(ExampleModel.Make(ShapeFixture.Points, extended: true, withHead: true)), "頭", Motion()));
        var path = Path.Combine(f.DirectoryName, "head.csv");
        var options = new Dictionary<string, string> { ["--head-poses"] = path };
        const string header = "frame,headX,headY,headZ,qx,qy,qz,qw\n";
        File.WriteAllText(path, header + "0,0,10,0,0,0.70710678,0,0.70710678\n");
        var sample = camera.Sample(model, Motion(), 10, null, options).Single();
        Assert.That(sample.Yaw, Is.EqualTo(90).Within(.0001));
        options["--last-frame"] = "1";
        Assert.Throws<InvalidDataException>(() => camera.Sample(model, Motion(), 10, null, options));
        File.WriteAllText(path, header + "0,0,0,0,0,0,0,0\n");
        Assert.Throws<InvalidDataException>(() => HeadPose.Load(path));
    }

    /// <summary>固定カメラの最終キー以降も頭部の実測データを最後まで使用します。</summary>
    [Test]
    public void MeasuredHeadOutlastsCamera()
    {
        using var f = new ShapeFixture();
        var camera = new CameraMotion(ExampleMotion.Camera([new(0, new(0, 10, 0), Vector3.Zero)]));
        var path = Path.Combine(f.DirectoryName, "head.csv");
        var options = new Dictionary<string, string> { ["--head-poses"] = path };
        File.WriteAllText(path, "frame,headX,headY,headZ,qx,qy,qz,qw\n");
        Assert.Throws<InvalidDataException>(() => camera.Sample(Model(), Motion(), 10, null, options));
        File.AppendAllText(path, "0,0,10,0,0,0,0,1\n1,0,10,0,0,0.70710678,0,0.70710678\n");
        var samples = camera.Sample(Model(), Motion(), 10, null, options);
        Assert.That(samples.Count, Is.EqualTo(2));
        Assert.That(samples[1].Yaw, Is.EqualTo(90).Within(.0001));
        options["--last-frame"] = "0";
        Assert.That(camera.Sample(Model(), Motion(), 10, null, options).Count, Is.EqualTo(1));
    }

    /// <summary>頭部に影響しないグループ表情は FK と併用し、頭部のボーンモーフがあれば停止します。</summary>
    [Test]
    public void ActiveGroupsOnly([Values] bool flip)
    {
        PmxModel Face(int target) => new(ExampleModel.Make(ShapeFixture.Points, flip, morphs: 3,
            withHead: true, groupTarget: target));
        var active = new VmdMotion(ExampleModel.Name, ExampleMotion.Model([], expression: true));
        Assert.DoesNotThrow(() => new HeadMotion(Face(2), "頭", active));
        Assert.DoesNotThrow(() => new HeadMotion(Face(1), "頭", Motion()));
        Assert.Throws<InvalidDataException>(() => new HeadMotion(Face(1), "頭", active));
        Assert.Throws<InvalidDataException>(() => Face(3));
        Assert.Throws<InvalidDataException>(() => Face(-1));
    }

    /// <summary>範囲外、投影や補間の異常、重複と切断を検出します。</summary>
    [Test]
    public void MalformedInput()
    {
        var k = new ExampleMotion.CameraKey(0, Vector3.Zero, Vector3.Zero);
        var bytes = ExampleMotion.Camera([k]);
        foreach (var offset in new[] { 62 + 32, 62 + 60 })
        {
            var invalid = bytes.ToArray();
            invalid[offset] = 200;
            Assert.Throws<InvalidDataException>(() => new CameraMotion(invalid));
        }
        Assert.Throws<InvalidDataException>(() => new CameraMotion(ExampleMotion.Camera([])));
        Assert.Throws<InvalidDataException>(() => new CameraMotion(ExampleMotion.Camera([k, k])));
        Assert.Throws<InvalidDataException>(() => new CameraMotion(ExampleMotion.Camera([k with { Frame = -1 }])));
        Assert.Throws<InvalidDataException>(() => new CameraMotion(ExampleMotion.Camera([k with { Distance = float.NaN }])));
        Assert.Throws<InvalidDataException>(() => new CameraMotion(bytes[..^1]));
        var camera = new CameraMotion(bytes);
        var options = new Dictionary<string, string> { ["--last-frame"] = "500000" };
        Assert.Throws<InvalidDataException>(() => camera.Sample(Model(), Motion(), 1, null, options));
        var q = new ExampleMotion.BoneKey("頭", 1, Vector3.Zero, Quaternion.Identity);
        Assert.Throws<InvalidDataException>(() => new HeadMotion(Model(), "頭", new VmdMotion(ExampleModel.Name,
            ExampleMotion.Model([q, q]))));
    }

    /// <summary>固定軸を暗黙に無視せず、評価後の姿勢を使うと同じモーションと表情を保持します。</summary>
    [Test]
    public void FixedAxisNeedsEvaluatedHead()
    {
        using var f = new ShapeFixture();
        string PathFor(string name) => Path.Combine(f.DirectoryName, name);
        var points = ShapeFixture.Points.Select(p => p * 10).ToArray();
        File.WriteAllBytes(PathFor("fixed.pmx"), ExampleModel.Make(points, fixedHeadAxis: true));
        File.WriteAllBytes(PathFor("camera.vmd"), ExampleMotion.Camera(ExampleMotion.Orbit));
        var motion = ExampleMotion.Model(ExampleMotion.Movement, true);
        File.WriteAllBytes(PathFor("motion.vmd"), motion);
        string[] Args(string stem) => ["--document", f.Json, "--mesh", f.Mesh, "--model", PathFor("fixed.pmx"),
            "--camera", PathFor("camera.vmd"), "--motion", PathFor("motion.vmd"), "--scale", "10",
            "--axes", "x,y,z", "--first-frame", "30", "--last-frame", "32", "--output", stem];
        var result = Args("result");
        Assert.Throws<InvalidDataException>(() => Program.Run(result));
        var csv = PathFor("head.csv");
        File.WriteAllText(csv, "frame,headX,headY,headZ,qx,qy,qz,qw\n30,0,10,0,0,0,0,1\n31,0,10,0,0,0,0,1\n");
        Assert.Throws<InvalidDataException>(() => Program.Run([..result, "--head-poses", csv]));
        Assert.That(File.Exists(PathFor("result.vmd")) || File.Exists(PathFor("result.pmx")), Is.False);
        File.AppendAllText(csv, "32,0,10,0,0,0,0,1\n");
        Program.Run([..result, "--head-poses", csv]);
        Program.Run([..Args("stationary"), "--head-position", "0,10,0"]);
        var vmd = File.ReadAllBytes(PathFor("result.vmd"));
        Assert.That(vmd, Is.EqualTo(File.ReadAllBytes(PathFor("stationary.vmd"))));
        const int bonesEnd = 54 + 6 * 111;
        Assert.That(vmd[..bonesEnd], Is.EqualTo(motion[..bonesEnd]));
        Assert.That(vmd.AsSpan(bonesEnd + 4, 3 * 23).ToArray(), Is.EqualTo(motion.AsSpan(bonesEnd + 4, 3 * 23).ToArray()));
        var clone = new PmxModel(File.ReadAllBytes(PathFor("result.pmx")));
        Assert.Throws<InvalidDataException>(() => new HeadMotion(clone, "頭", Motion()));
    }

    /// <summary>既存モーション、カメラ、VMD だけの再出力を実ファイルで照合します。</summary>
    [Test]
    public void BakeWithCameraAndOriginalMotion()
    {
        using var f = new ShapeFixture();
        string FileName(string name) => Path.Combine(f.DirectoryName, name);
        var pmx = FileName("base.pmx");
        var camera = FileName("camera.vmd");
        var model = FileName("motion.vmd");
        var existing = ExampleMotion.Model(ExampleMotion.Movement, true);
        File.WriteAllBytes(pmx, ExampleModel.Make(ShapeFixture.Points.Select(p => p * 10).ToArray(), withHead: true));
        File.WriteAllBytes(camera, ExampleMotion.Camera(ExampleMotion.Orbit));
        File.WriteAllBytes(model, existing);
        string[] Args(string file, string stem) => ["--document", f.Json, "--mesh", f.Mesh, "--model", file,
            "--camera", camera, "--motion", model, "--scale", "10", "--axes", "x,y,z", "--output", stem];
        var args = Args(pmx, "result");
        Assert.Throws<ArgumentException>(() => Program.Run(["--camera", camera, "--allow-model-name-mismatch"]));
        Assert.Throws<ArgumentException>(() => Program.Run([..args, "--poses", "ignored"]));
        Assert.Throws<ArgumentException>(() => Program.Run([..args, "--head-position", "0,0,0", "--head-bone", "頭"]));
        Program.Run(args);
        var result = File.ReadAllBytes(FileName("result.vmd"));
        const int bonesEnd = 54 + 6 * 111;
        Assert.That(result[..bonesEnd], Is.EqualTo(existing[..bonesEnd]));
        Assert.That(BitConverter.ToInt32(result, bonesEnd), Is.EqualTo(608));
        Assert.That(result.AsSpan(bonesEnd + 4, 69).ToArray(), Is.EqualTo(existing.AsSpan(bonesEnd + 4, 69).ToArray()));
        var baked = FileName("result.pmx");
        var legacy = existing.ToArray();
        Array.Clear(legacy, 30, 20);
        "earlier"u8.CopyTo(legacy.AsSpan(30));
        File.WriteAllBytes(model, legacy);
        Assert.Throws<InvalidDataException>(() => Program.Run([..Args(baked, "reuse"), "--vmd-only"]));
        Program.Run([..Args(baked, "reuse"), "--allow-model-name-mismatch", "--vmd-only"]);
        Assert.That(File.ReadAllBytes(FileName("reuse.vmd")), Is.EqualTo(result));
        Assert.That(File.ReadAllBytes(model), Is.EqualTo(legacy));
        File.WriteAllBytes(model, existing);
        Program.Run([..Args(baked, "again"), "--vmd-only"]);
        Assert.That(File.ReadAllBytes(FileName("again.vmd")), Is.EqualTo(result));
        Program.Run([..Args(baked, "clip"), "--vmd-only", "--first-frame", "30", "--last-frame", "50", "--head-position", "0,10,0"]);
        Assert.That(BitConverter.ToInt32(File.ReadAllBytes(FileName("clip.vmd")), bonesEnd), Is.EqualTo(113));
        Assert.Throws<ArgumentException>(() => Program.Run([..args, "--replace-corrections"]));
        Assert.Throws<InvalidDataException>(() => Program.Run([..Args(baked, "missing"), "--vmd-only", "--replace-corrections"]));
        var retake = Args(baked, "replaced");
        retake[Array.IndexOf(retake, model)] = FileName("result.vmd");
        Assert.Throws<InvalidDataException>(() => Program.Run([..retake, "--vmd-only"]));
        File.WriteAllBytes(camera, ExampleMotion.Camera([new(0, new(0, 10, 0), Vector3.Zero)]));
        Program.Run([..retake, "--vmd-only", "--replace-corrections"]);
        Program.Run([..Args(baked, "fresh"), "--vmd-only"]);
        var replaced = File.ReadAllBytes(FileName("replaced.vmd"));
        Assert.That(replaced, Is.Not.EqualTo(result));
        Assert.That(replaced, Is.EqualTo(File.ReadAllBytes(FileName("fresh.vmd"))));
        var partial = Args(baked, "partial");
        partial[Array.IndexOf(partial, model)] = FileName("result.vmd");
        Assert.Throws<ArgumentException>(() => Program.Run([..partial, "--replace-range"]));
        Assert.Throws<ArgumentException>(() => Program.Run([..partial, "--vmd-only", "--replace-range", "--replace-corrections"]));
        Assert.Throws<InvalidDataException>(() => Program.Run([..partial, "--vmd-only", "--replace-range"]));
        Assert.That(Directory.GetFiles(f.DirectoryName, "partial.*"), Is.Empty);
        Program.Run([..partial, "--vmd-only", "--replace-range", "--first-frame", "30", "--last-frame", "50"]);
        var range = File.ReadAllBytes(FileName("partial.vmd"));
        const int start = bonesEnd + 4 + (3 + 30 * 5) * 23;
        const int end = start + 21 * 5 * 23;
        Assert.That(range[..start], Is.EqualTo(result[..start]));
        Assert.That(range[start..end], Is.EqualTo(replaced[start..end]));
        Assert.That(range[end..], Is.EqualTo(result[end..]));
        Assert.That(range, Is.Not.EqualTo(result));
        Assert.That(File.Exists(FileName("partial.pmx")), Is.False);
        Assert.That(File.ReadAllBytes(FileName("result.vmd")), Is.EqualTo(result));
        Assert.That(File.Exists(FileName("replaced.pmx")), Is.False);
    }
}
