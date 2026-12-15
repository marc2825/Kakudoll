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
