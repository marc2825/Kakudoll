using System.Numerics;
using Kakudoll.Transfer;

namespace Kakudoll.UeCompiler;

internal static class Program
{
    internal static int Main(string[] args)
    {
        if (args.Length < 3)
        {
            Console.WriteLine("dotnet run --project platforms/ue5/Compiler -- face.vlat.json source.kdmesh face.kdu " +
                              "[--axes z,x,y] [--scale 100] [--offset 0,0,0] [--part 1] [--geometry-only]");
            return args is ["--help"] ? 0 : 2;
        }
        try
        {
            var options = new Dictionary<string, string>();
            for (var i = 3; i < args.Length; i++)
            {
                var key = args[i];
                if (key == "--geometry-only") options.Add(key, "");
                else if (key is "--axes" or "--scale" or "--offset" or "--part" && i + 1 < args.Length)
                    options.Add(key, args[++i]);
                else throw new ArgumentException("引数を確認してください。" + key);
            }
            var basis = new Coordinates(options.GetValueOrDefault("--axes", "z,x,y"),
                options.GetValueOrDefault("--scale", "100"), options.GetValueOrDefault("--offset", "0,0,0"));
            var source = ShapeSource.Load(args[0], args[1], options.ContainsKey("--geometry-only"),
                options.GetValueOrDefault("--part"));
            if (!args[2].EndsWith(".kdu", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("新規の .kdu ファイルを指定してください。");
            if (source.SkippedTracks) Console.Error.WriteLine("外観・法線の指定を省略し、位置だけを書き出します。");
            var bytes = Compile(source, basis);
            using var output = new FileStream(args[2], FileMode.CreateNew, FileAccess.Write);
            output.Write(bytes);
            Console.WriteLine($"キー {source.Grid.KeyCount} 個、Morph Target {source.MorphKeys.Count()} 個。");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or
            UnauthorizedAccessException or OverflowException or NotSupportedException)
        {
            Console.Error.WriteLine("変換を中止しました。" + ex.Message);
            return 1;
        }
    }

    internal static byte[] Compile(ShapeSource source, Coordinates basis)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        var grid = source.Grid;
        // 1 パーツの既存ファイルはバイト単位で互換。番号付きは旧インポーターで読み込ませない。
        writer.Write(source.Part == 0 ? "KDUE0001"u8 : "KDUE0002"u8);
        writer.Write(source.Positions.Count);
        writer.Write((byte)grid.YawCount);
        writer.Write((byte)(grid.UsesPitch ? grid.PitchCount : 0));
        writer.Write((byte)(grid.Linear ? 1 : 0));
        writer.Write(source.Part);
        writer.Write(grid.SupportStart);
        writer.Write(grid.SupportEnd);
        writer.Write(grid.UsesPitch ? grid.PitchStart : -90.0);
        writer.Write(grid.UsesPitch ? grid.PitchEnd : 90.0);
        for (var i = 0; i < grid.YawCount; i++) writer.Write(grid.YawKey(i));
        if (grid.UsesPitch)
            for (var i = 0; i < grid.PitchCount; i++) writer.Write(grid.PitchKey(i));

        // 頭部の座標変換はボーンの基準軸に対して固定。メッシュのインポート設定とは独立。
        var origin = source.ViewFrame?.Origin;
        var q = source.ViewFrame?.Rotation;
        var norm = q == null ? 1.0 : Math.Sqrt(q.Sum(value => value * value));
        foreach (var axis in new[] { 2, 0, 1 }) writer.Write((origin?[axis] ?? 0) * 100);
        foreach (var axis in new[] { 2, 0, 1, 3 }) writer.Write(q == null ? (axis == 3 ? 1.0 : 0.0) : q[axis] / norm);

        void Write(Vector3 p)
        {
            writer.Write(p.X); writer.Write(p.Y); writer.Write(p.Z);
        }
        foreach (var point in source.Positions) Write(basis.Transform(point, true));
        for (var k = 0; k < grid.KeyCount; k++)
        {
            var offsets = source.Deltas(k);
            var count = 0;
            foreach (var value in offsets) if (value != Vector3.Zero) count++;
            if (data.Length + 4 + 16L * count > 24 * 1024 * 1024)
                throw new InvalidDataException("変換結果が UE 読み込み上限の 24 MiB を超えます。");
            writer.Write(count);
            for (var i = 0; i < offsets.Length; i++)
            {
                if (offsets[i] == Vector3.Zero) continue;
                writer.Write(i);
                var mapped = basis.Transform(offsets[i], false);
                if (mapped == Vector3.Zero) throw new InvalidDataException("変換後の差分が小さすぎます。");
                Write(mapped);
            }
        }
        return data.ToArray();
    }
}
