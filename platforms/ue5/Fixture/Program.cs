using Kakudoll.Transfer;
using Kakudoll.Transfer.Testing;
using VLat.Core.Evaluation;
using VLat.Core.Serialization;
using Compiler = Kakudoll.UeCompiler.Program;

if (args.Length != 1 || Directory.Exists(args[0]) || File.Exists(args[0]))
{
    Console.Error.WriteLine("合成モデルの出力先に新規フォルダーを指定してください。");
    return 1;
}
var folder = Directory.CreateDirectory(args[0]).FullName;
for (var i = 0; i < 4; i++)
{
    using var model = new ShapeFixture(grid: (i & 1) != 0, linear: (i & 2) != 0, frame: i >= 2);
    var source = ShapeSource.Load(model.Json, model.Mesh, part: i == 3 ? "12" : null);
    var path = Path.Combine(folder, "Fixture" + i);
    var bytes = Compiler.Compile(source, new Coordinates("z,x,y", "100", "0,0,0"));
    File.WriteAllBytes(path + ".kdu", bytes);
    // 入力元の VLat.Core から独立に計算した期待値を UE のテストに渡す。
    var loaded = VlatSerializer.Load(model.Json);
    var weights = new YawKeyformEvaluator(loaded.Document.KeyformGroups[0]);
    var deltas = new KeyformReferenceEvaluator(loaded.Document, loaded.Buffers);
    var values = new double[source.Grid.KeyCount];
    var positions = new Float3[source.Positions.Count];
    using var writer = new BinaryWriter(File.Create(path + ".expected"));
    foreach (var yaw in new[] { -510, -180, -150, -123, -90, -32, 0, 37, 90, 103, 150, 180, 450 })
    foreach (var pitch in new[] { -90, -60, -45, -30, -16, 0, 11, 30, 51, 60, 90 })
    {
        writer.Write((double)yaw);
        writer.Write((double)pitch);
        weights.Evaluate(yaw, pitch, values);
        foreach (var value in values) writer.Write(value);
        deltas.Evaluate(yaw, pitch, positions);
        foreach (var p in positions)
        {
            writer.Write(p.Z * 100); writer.Write(p.X * 100); writer.Write(p.Y * 100);
        }
    }
}
Console.WriteLine("4 件のプロファイルと 572 視点の参照結果を生成しました。");
return 0;
