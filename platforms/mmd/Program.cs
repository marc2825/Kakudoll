using Kakudoll.Transfer;

namespace Kakudoll.Mmd;

internal static class Program
{
    private const string Help = """
        Kakudoll MMD  |  PMX 2.0 / 2.1 + VMD 0002
        dotnet run --project platforms/mmd -- --document face.vlat.json --mesh source.kdmesh
          --model original.pmx (--poses views.csv | --camera camera.vmd) (--axes x,y,z --scale 1 | --fit) (--output result | --dry-run)
          [--head-bone 頭 | --head-position 0,10,0 | --head-poses head.csv] [--first-frame 0] [--last-frame 120]
          [--offset 0,0,0] [--tolerance 0.0001] [--map vertices.csv | --allow-extra-vertices] [--motion base.vmd]
          [--allow-model-name-mismatch] [--part 1] [--anchors pairs.csv] [--material 顔]
          [--geometry-only] [--vmd-only [--replace-corrections | --replace-range]] [--keep-pmx-format | --qdef-as-bdef4]
        MMD 用の出力は PMX 2.0 / UTF-16 です。他のツール向けに入力形式を保つ場合は --keep-pmx-format を指定します。
        --qdef-as-bdef4 は QDEF を BDEF4 で近似します。関節やねじりの形が変わることがあります。
        --replace-corrections は撮り直し時に --motion 内の同じ補正の全キーを新しい出力で置き換えます。
        --replace-range は指定区間の既存の補正だけを置き換えます。前後 1 フレームを含む連続したキーが必要です。
        --allow-model-name-mismatch は PMX に全ボーン・表情・IK 名がある場合に別名の VMD を指定できます。
        --part は別の文書を同じモデルへ追加する場合の番号です。パーツごとに 1～99 の別の番号を指定します。
        --camera では標準でモデルの「頭」と親ボーンの動きを --motion から計算します。IK・物理が関わる場合は --head-poses を使います。
        --output は元の PMX と同じフォルダーに作る新規ファイル名の拡張子を除いた部分です。
        --dry-run は書き込みを行わず、頂点の対応と出力内容を検査します。--output は省略できます。
        --axes auto は軸を一意に特定できる場合だけ利用できます。--scale と必要に応じて --offset を指定してください。
        --fit は軸、倍率、原点を推定します。必要なら --axes で向きを指定できます。
        --model original.pmx --list-materials で材質名と三角形数を表示できます。
        --material で対象を材質の日本語名に限定します。複数なら --material を繰り返します。
        別パーツを含むモデルの --fit には材質名、または対応する少数の点を --anchors で指定します。見出しは source,target です。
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
        var materials = new HashSet<string>(StringComparer.Ordinal);
        string[] headOptions = ["--head-bone", "--head-position", "--head-poses"];
        string[] cameraOptions = [..headOptions, "--first-frame", "--last-frame"];
        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            var value = "";
            if (key is not ("--geometry-only" or "--dry-run" or "--vmd-only" or "--keep-pmx-format" or
                "--allow-extra-vertices" or "--qdef-as-bdef4" or "--replace-corrections" or "--replace-range" or
                "--allow-model-name-mismatch" or "--fit" or "--list-materials"))
            {
                if (key is not ("--document" or "--mesh" or "--model" or "--poses" or "--camera" or "--output" or
                    "--axes" or "--scale" or "--offset" or "--map" or "--motion" or "--tolerance" or "--part" or "--anchors" or "--material") &&
                    !cameraOptions.Contains(key))
                    throw new ArgumentException("不明な引数です。" + key);
                if (++i == args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException(key + " の値が必要です。");
                value = args[i];
            }
            if (key == "--material" ? !materials.Add(value) : !options.TryAdd(key, value))
                throw new ArgumentException("引数が重複しています。" + key);
        }
        if (options.ContainsKey("--list-materials"))
        {
            if (options.Count != 2 || materials.Count != 0 || !options.TryGetValue("--model", out var path))
                throw new ArgumentException("--list-materials には --model だけを指定してください。");
            var input = new PmxModel(BinaryInput.Load(path, 512));
            Console.WriteLine("三角形数\t材質名");
            foreach (var (name, count) in input.Materials)
                Console.WriteLine($"{count / 3}\t{string.Concat(name.Select(c => char.IsControl(c) ? ' ' : c))}");
            return;
        }
        if (options.ContainsKey("--poses") == options.ContainsKey("--camera"))
            throw new ArgumentException("--poses と --camera のいずれか 1 つを指定してください。");
        if (options.ContainsKey("--poses") && cameraOptions.Any(options.ContainsKey))
            throw new ArgumentException("頭部・フレーム範囲の指定には --camera が必要です。");
        if (headOptions.Count(options.ContainsKey) > 1)
            throw new ArgumentException("--head-bone、--head-position、--head-poses は同時に指定できません。");
        var replace = options.ContainsKey("--replace-corrections");
        var range = options.ContainsKey("--replace-range");
        var reuse = options.ContainsKey("--allow-model-name-mismatch");
        if (reuse && !options.ContainsKey("--motion"))
            throw new ArgumentException("--allow-model-name-mismatch には --motion が必要です。");
        if (replace && range) throw new ArgumentException("--replace-corrections と --replace-range は併用できません。");
        if ((replace || range) && !(options.ContainsKey("--vmd-only") && options.ContainsKey("--motion")))
            throw new ArgumentException("補正の置き換えには --vmd-only と --motion が必要です。");
        string Required(string key) => options.TryGetValue(key, out var value) ? value :
            throw new ArgumentException(key + " が必要です。--help で指定方法を確認してください。");
        var model = Path.GetFullPath(Required("--model"));
        var dryRun = options.ContainsKey("--dry-run");
        var stem = dryRun ? options.GetValueOrDefault("--output") : Required("--output");
        if (stem != null && (stem.IndexOfAny(['/', '\\', ':']) >= 0 || stem is "." or ".." ||
            stem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new ArgumentException("--output はフォルダーを含まないファイル名で指定してください。");
        var fit = options.ContainsKey("--fit");
        var anchors = options.GetValueOrDefault("--anchors");
        if (fit && (options.ContainsKey("--scale") || options.ContainsKey("--offset")))
            throw new ArgumentException("--fit の使用時は --scale と --offset を外してください。");
        if (anchors != null && (!fit || options.ContainsKey("--map")))
            throw new ArgumentException("--anchors は --fit と一緒に指定し、--map と併用しないでください。");
        var axes = fit ? options.GetValueOrDefault("--axes", "auto") : Required("--axes");
        var scale = fit ? null : Required("--scale");
        var offset = options.GetValueOrDefault("--offset", "0,0,0");
        var tolerance = Coordinates.Number(options.GetValueOrDefault("--tolerance", "0.0001"));
        var table = options.GetValueOrDefault("--map");
        var extra = options.ContainsKey("--allow-extra-vertices");
        if (table != null && extra) throw new ArgumentException("--map と --allow-extra-vertices は同時に指定できません。");
        if (fit && extra && anchors == null && materials.Count == 0)
            throw new ArgumentException("別パーツを含む --fit では --material で対象を絞るか、--anchors に対応点の CSV を指定してください。");
        var source = ShapeSource.Load(Required("--document"), Required("--mesh"), options.ContainsKey("--geometry-only"),
            options.GetValueOrDefault("--part"));
        if (source.SkippedTracks) Console.Error.WriteLine("外観トラックまたは法線の差分を省略して位置のみを変換します。");
        var pmx = new PmxModel(BinaryInput.Load(model, 512));
        var onlyMotion = options.ContainsKey("--vmd-only");
        var forMmd = !options.ContainsKey("--keep-pmx-format");
        var qdef = options.ContainsKey("--qdef-as-bdef4");
        if (qdef && (!forMmd || onlyMotion))
            throw new ArgumentException("--qdef-as-bdef4 は --keep-pmx-format や --vmd-only と併用できません。");
        if (forMmd) pmx.RequireMmdOutput(onlyMotion, qdef);
        if (qdef && pmx.QdefCount != 0)
            Console.Error.WriteLine($"QDEF {pmx.QdefCount} 頂点を BDEF4 で近似します。関節やねじりの形が変わることがあります。");
        if (!pmx.MmdHeader)
            Console.WriteLine(forMmd ? "複製は PMX 2.0 / UTF-16 で出力します。" :
                "入力形式を保ちます。この形式は MikuMikuDance 9.32 では開けません。");
        var selection = materials.Count == 0 ? null : pmx.SelectMaterials(materials);
        // 対応表の番号は常に PMX 全体のもの。自動推定だけを選択範囲の座標で行う。
        var target = selection != null && (fit || axes == "auto") && anchors == null && table == null
            ? pmx.Positions.Where((_, i) => selection.Contains(i)).ToArray()
            : pmx.Positions;
        if (fit)
        {
            (axes, scale, offset) = VertexTransfer.Fit(source.Positions, target, axes, tolerance, anchors ?? table);
            Console.WriteLine($"頂点から推定しました。--axes {axes} --scale {scale} --offset {offset}");
        }
        else if (axes == "auto")
        {
            axes = VertexTransfer.DetectAxes(source.Positions, target, scale, offset, tolerance, table);
            Console.WriteLine($"頂点位置から軸を判定しました。--axes {axes}");
        }
        var coordinates = new Coordinates(axes, scale, offset);
        var shapes = VertexTransfer.Map(source, pmx.Positions, coordinates, tolerance, table, extra, selection);
        if (onlyMotion) pmx.RequireBaked(shapes);
        if (replace) Console.Error.WriteLine("出力 VMD では今回の補正と同じ名前のキーを指定区間外も含めて置き換えます。");
        var vmd = new VmdMotion(pmx, options.TryGetValue("--motion", out var motion) ? BinaryInput.Load(motion, 256) : null, reuse);
        if (reuse) Console.Error.WriteLine("出力には PMX のモデル名を使います。体格やボーンの配置に応じた移動・回転の調整は行いません。");
        var samples = options.TryGetValue("--camera", out var camera)
            ? new CameraMotion(BinaryInput.Load(camera, 256)).Sample(pmx, vmd, Coordinates.Number(scale), source.ViewFrame, options)
            : PoseSample.Load(Required("--poses"), source.ViewFrame);
        void Model(Stream output) => pmx.Write(output, shapes, forMmd, qdef, source.Part);
        void Motion(Stream output)
        {
            if (range) vmd.WriteRange(output, source, samples);
            else vmd.Write(output, source, samples, replace);
        }
        if (dryRun)
        {
            if (!onlyMotion) Model(Stream.Null);
            Motion(Stream.Null);
            var moved = shapes.SelectMany(s => s.Offsets).Select(d => d.Index).Distinct().Count();
            Console.WriteLine($"基準 {source.Positions.Count} 頂点、PMX の対象 {selection?.Count ?? pmx.Positions.Length} 頂点、補正あり {moved} 頂点。");
            Console.WriteLine("検査成功。ファイルは作成していません。");
        }
        else
        {
            var file = Path.Combine(Path.GetDirectoryName(model)!, stem);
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
