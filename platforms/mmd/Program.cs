using Kakudoll.Transfer;

namespace Kakudoll.Mmd;

internal static class Program
{
    private const string Help = """
        Kakudoll MMD  |  PMX 2.0 / 2.1 + VMD 0002
        dotnet run --project platforms/mmd -- --document face.vlat.json --mesh source.kdmesh
          --model original.pmx --poses views.csv --axes x,y,z --scale 1 --output result
          [--offset 0,0,0] [--tolerance 0.0001] [--map vertices.csv] [--motion base.vmd]
          [--geometry-only] [--dry-run] [--vmd-only] [--keep-pmx-format]
        MMD 用の出力は PMX 2.0 / UTF-16 です。他のツール向けに入力形式を保つ場合は --keep-pmx-format を指定します。
        --output は元の PMX と同じフォルダーに作る新規ファイル名の拡張子を除いた部分です。
        --axes と --scale は例です。実際のモデル変換に合わせて明示してください。
        """;

    private static int Main(string[] args)
    {
        if (args.Length == 0 || args is ["--help"]) { Console.WriteLine(Help); return args.Length == 0 ? 2 : 0; }
        try { Run(args); return 0; }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or
            InvalidDataException or OverflowException or NotSupportedException)
        {
            Console.Error.WriteLine("変換を中止しました。" + error.Message);
            return 1;
        }
    }

    internal static void Run(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            if (key is not ("--document" or "--mesh" or "--model" or "--poses" or "--output" or "--axes" or
                "--scale" or "--offset" or "--map" or "--motion" or "--tolerance" or "--geometry-only" or "--dry-run" or "--vmd-only" or "--keep-pmx-format"))
                throw new ArgumentException("不明な引数です。" + key);
            var value = "";
            if (key is not ("--geometry-only" or "--dry-run" or "--vmd-only" or "--keep-pmx-format"))
            {
                if (++i == args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException(key + " の値が必要です。");
                value = args[i];
            }
            if (!options.TryAdd(key, value)) throw new ArgumentException("引数が重複しています。" + key);
        }
        string Required(string key) => options.TryGetValue(key, out var value) ? value :
            throw new ArgumentException(key + " が必要です。--help で指定方法を確認してください。");
        var model = Path.GetFullPath(Required("--model"));
        var stem = Required("--output");
        if (stem.IndexOfAny(['/', '\\', ':']) >= 0 || stem is "." or ".." || stem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("--output はフォルダーを含まないファイル名で指定してください。");
        var file = Path.Combine(Path.GetDirectoryName(model)!, stem);
        var coordinates = new Coordinates(Required("--axes"), Required("--scale"), options.GetValueOrDefault("--offset", "0,0,0"));
        var source = ShapeSource.Load(Required("--document"), Required("--mesh"), options.ContainsKey("--geometry-only"));
        if (source.SkippedTracks) Console.Error.WriteLine("外観トラックまたは法線の差分を省略して位置のみを変換します。");
        var pmx = new PmxModel(BinaryInput.Load(model, 512));
        var onlyMotion = options.ContainsKey("--vmd-only");
        var forMmd = !options.ContainsKey("--keep-pmx-format");
        if (forMmd) pmx.RequireMmdOutput(onlyMotion);
        if (!pmx.MmdHeader)
            Console.WriteLine(forMmd ? "複製は PMX 2.0 / UTF-16 で出力します。" :
                "入力形式を保ちます。この形式は MikuMikuDance 9.32 では開けません。");
        var shapes = VertexTransfer.Map(source, pmx.Positions, coordinates,
            Coordinates.Number(options.GetValueOrDefault("--tolerance", "0.0001")), options.GetValueOrDefault("--map"));
        var samples = PoseSample.Load(Required("--poses"), source.ViewFrame);
        var vmd = new VmdMotion(pmx.Name, options.TryGetValue("--motion", out var motion) ? BinaryInput.Load(motion, 256) : null);
        if (onlyMotion) pmx.RequireBaked(shapes);
        void Model(Stream output) => pmx.Write(output, shapes, forMmd);
        void Motion(Stream output) => vmd.Write(output, source, samples);
        if (options.ContainsKey("--dry-run"))
        {
            if (!onlyMotion) Model(Stream.Null);
            Motion(Stream.Null);
            Console.WriteLine("検査成功。ファイルは作成していません。");
        }
        else
        {
            WriteOutput(file + ".pmx", file + ".vmd", onlyMotion ? null : Model, Motion);
            Console.WriteLine(onlyMotion ? $"作成しました。{stem}.vmd" : $"作成しました。{stem}.pmx / {stem}.vmd");
        }
        Console.WriteLine($"頂点モーフ {shapes.Count} 個、視点 {samples.Count} フレーム。");
    }

    // 2 ファイルとも完了してから公開する。失敗時に削除するのはこの呼び出しが作ったファイルだけ。
    private static void WriteOutput(string pmx, string vmd, Action<Stream> model, Action<Stream> motion)
    {
        if (model != null && File.Exists(pmx) || File.Exists(vmd))
            throw new IOException("出力先にファイルがあります。別の名前を指定してください。");
        // 同じディスク内の一時ファイルから移動し、モデルやテクスチャの相対位置を保つ。
        var prefix = Path.Combine(Path.GetDirectoryName(vmd)!, ".kd-" + Guid.NewGuid().ToString("N"));
        var a = prefix + ".pmx.tmp";
        var b = prefix + ".vmd.tmp";
        bool ownModel = false, ownMotion = false;
        try
        {
            if (model != null)
            {
                using var file = new FileStream(a, FileMode.CreateNew, FileAccess.Write);
                ownModel = true;
                model(file);
            }
            using (var file = new FileStream(b, FileMode.CreateNew, FileAccess.Write))
            {
                ownMotion = true;
                motion(file);
            }
            if (model != null) File.Move(a, pmx, false);
            try { File.Move(b, vmd, false); }
            catch
            {
                if (model != null) File.Delete(pmx);
                throw;
            }
        }
        finally
        {
            if (ownModel) File.Delete(a);
            if (ownMotion) File.Delete(b);
        }
    }
}
