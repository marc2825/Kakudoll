using System.Globalization;
using System.Numerics;
using Kakudoll.Transfer.Testing;
using Kakudoll.Mmd.Example;

if (args.Length != 1 || Directory.Exists(args[0]) || File.Exists(args[0]))
{
    Console.Error.WriteLine("新規フォルダーのパスを 1 つ指定してください。");
    return 1;
}
var directory = Directory.CreateDirectory(args[0]).FullName;
using var source = new ShapeFixture();
foreach (var path in Directory.GetFiles(source.DirectoryName))
    File.Copy(path, Path.Combine(directory, Path.GetFileName(path)));
var points = ShapeFixture.Points.Select(p => new Vector3(p.X * 10, 10 + p.Y * 10, -p.Z * 10)).ToArray();
File.WriteAllBytes(Path.Combine(directory, "demo.pmx"), ExampleModel.Make(points));
File.WriteAllBytes(Path.Combine(directory, "demo21.pmx"), ExampleModel.Make(points, true, 2));
File.WriteAllBytes(Path.Combine(directory, "tracking.pmx"), ExampleModel.Make(points, withHead: true));
File.WriteAllBytes(Path.Combine(directory, "fixed.pmx"), ExampleModel.Make(points, fixedHeadAxis: true));
File.WriteAllBytes(Path.Combine(directory, "parts.pmx"), ExampleModel.Make(points, withHead: true, twoParts: true));
File.WriteAllBytes(Path.Combine(directory, "panels.pmx"), ExampleModel.Make(points, withHead: true, twoParts: true, secondMaterial: "右"));
File.WriteAllBytes(Path.Combine(directory, "many21.pmx"), ExampleModel.Make(points, true, morphs: 128, withHead: true, fourWeights: true));
File.WriteAllBytes(Path.Combine(directory, "physics.pmx"), ExampleModel.Make(points, withPhysics: true));
File.WriteAllText(Path.Combine(directory, "physics.csv"), "source,target\n0,0\n1,1\n2,2\n3,3\n");
File.WriteAllText(Path.Combine(directory, "anchors.csv"), "source,target\n0,0\n1,1\n2,2\n");
File.WriteAllBytes(Path.Combine(directory, "camera.vmd"), ExampleMotion.Camera(ExampleMotion.Orbit));
var follow = ExampleMotion.Orbit.Select(key => key with { Rotation = Vector3.Zero }).ToArray();
File.WriteAllBytes(Path.Combine(directory, "camera-front.vmd"), ExampleMotion.Camera(follow));
File.WriteAllBytes(Path.Combine(directory, "motion.vmd"), ExampleMotion.Model(ExampleMotion.Movement, true));
using var poses = new StreamWriter(Path.Combine(directory, "views.csv"));
poses.WriteLine("frame,yaw,pitch");
for (var i = 0; i <= 120; i++)
{
    var yaw = i * 3 - 180;
    var pitch = 30 * Math.Sin(i * Math.PI / 60);
    poses.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{i},{yaw},{pitch:F6}"));
}
Console.WriteLine("合成データを作成しました。--axes x,y,-z --scale 10 --offset 0,10,0 を指定して変換できます。");
return 0;
