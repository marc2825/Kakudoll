using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VLat.Core.Evaluation;
using VLat.Core.Model;
using VLat.Core.Serialization;
using VLat.Editor.Authoring;
using VLat.Runtime;
using Object = UnityEngine.Object;

namespace VLat.Tests.LilToon
{
    /// <summary>
    /// lilToonの拡張Shader（lilToon公式のカスタムShader機構、Kakudoll/lilToon）の統合試験。lilToonがあるプロジェクトでだけコンパイルされます。
    /// 事前登録の判定（docs/product/LILTOON_INTEGRATION.md §4）:
    /// L1 効果なし（行なし・適用停止）は元のlilToonと画素が完全に一致、L2 支持区間の外（LUTのhalfの丸め）は各画素1/255以内、
    /// L3〜L5 GPU（拡張Shader）とCPU（元のlilToon + MaterialPropertyBlock・BlendShape）の描画の差は平均2/255以下・99パーセンタイル32/255以下（I5と同じ）。
    /// </summary>
    [Category("Experiment")]
    public sealed class KakudollLilToonTests
    {
        private const int Layer = 29;
        private const int Size = 192;
        private static readonly string Out = Environment.GetEnvironmentVariable("KAKUDOLL_EXPERIMENT_OUT");

        [OneTimeSetUp]
        public void Install()
        {
            Assert.That(KakudollLilToonVariants.LilToonAvailable, Is.True, "lilToonがありません");
            Assert.That(KakudollLilToonVariants.Install(out var message), Is.True, message);
            Debug.Log("[KakudollLilToon] " + message + " lilToon " + KakudollLilToonVariants.LilToonVersion());
        }

        /// <summary>よく使うlilToonのShaderに、対応する拡張Shaderがあり、この環境でコンパイルできることを検証します。</summary>
        [TestCase("lilToon")]
        [TestCase("Hidden/lilToonOutline")]
        [TestCase("Hidden/lilToonCutout")]
        [TestCase("Hidden/lilToonCutoutOutline")]
        [TestCase("Hidden/lilToonTransparent")]
        [TestCase("Hidden/lilToonTransparentOutline")]
        [TestCase("Hidden/lilToonLite")]
        public void VariantExistsForCommonShaders(string name)
        {
            var original = Shader.Find(name);
            Assert.That(original, Is.Not.Null, name);
            Assert.That(KakudollLilToonVariants.CompileProblem(), Is.Null, "拡張Shaderのコンパイルエラー");
            var variant = KakudollLilToonVariants.Find(original, out var reason);
            Assert.That(variant, Is.Not.Null, reason);
            Assert.That(variant.isSupported, Is.True);
            Assert.That(KakudollLilToonVariants.IsVariant(variant), Is.True, variant.name);
            Assert.That(KakudollShaderProfiles.FamilyOf(variant), Is.EqualTo(KakudollShaderFamily.LilToon));
        }

        /// <summary>
        /// lilToonの拡張版が読むMaterialの値（KakudollViewDependent.cginc の _Kd のuniform）が、すべてShaderのPropertiesにあることを検証します。
        /// ないと、NDMFがMaterialをアセットとして保存したときに値が失われます（W10 で _KdKeys0〜3 について発見）。
        /// </summary>
        [Test]
        public void VariantUniforms_AreDeclaredProperties()
        {
            var variant = KakudollLilToonVariants.Find(Shader.Find("lilToon"), out var reason);
            Assert.That(variant, Is.Not.Null, reason);
            var text = File.ReadAllText(Path.GetFullPath("Packages/jp.vlat.core/Runtime/Shaders/KakudollViewDependent.cginc"));
            var names = new List<string>();
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text,
                         @"^(?:Texture2D<float4>|float4|float)\s+([^;(]+);", System.Text.RegularExpressions.RegexOptions.Multiline))
                names.AddRange(m.Groups[1].Value.Split(',').Select(s => s.Trim()).Where(s => s.StartsWith("_Kd", StringComparison.Ordinal)));
            Assert.That(names, Has.Member("_KdKeys0"));
            var missing = names.Where(name => variant.FindPropertyIndex(name) < 0).ToArray();
            Assert.That(missing, Is.Empty, "Propertiesにないuniform: " + string.Join(", ", missing));
        }

        /// <summary>L1: 行のない文書（形状だけ・支持区間の外）と、適用を止めた状態は、元のlilToonと画素が完全に一致することを検証します。</summary>
        [Test]
        public void Neutral_MatchesOriginalLilToonExactly()
        {
            using var rig = new LilRig("Hidden/lilToonOutline", tracks: false);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            Assert.That(build.Report.materials.All(m => m.Contains("Kakudoll/lilToon")), Is.True, string.Join("\n", build.Report.materials));
            var camera = rig.Camera(170);   // 形状の支持区間（−120〜120）の外
            var front = rig.Camera(0);      // キーの角度
            var original = rig.Render(camera);
            var originalFront = rig.Render(front);
            KakudollGpuCompiler.Apply(build, rig.Head);
            try
            {
                var neutral = rig.Render(camera);
                Dump("liltoon-neutral-original", original);
                Dump("liltoon-neutral-variant", neutral);
                Debug.Log("[KakudollLilToon] materials " + string.Join(" | ", rig.Face.sharedMaterials.Select(m => m.name + ":" + m.shader.name + ":" + m.renderQueue + ":" + string.Join(",", m.shaderKeywords))));
                Debug.Log("[KakudollLilToon] original " + string.Join(" | ", rig.Materials.Select(m => m.name + ":" + m.shader.name + ":" + m.renderQueue + ":" + string.Join(",", m.shaderKeywords))));
                var diff = Compare(original, neutral);
                foreach (var driver in rig.Root.GetComponentsInChildren<KakudollGpuRenderer>()) driver.ApplicationEnabled = false;
                var disabled = Compare(originalFront, rig.Render(front));
                Record("liltoon-neutral.csv", "case,mean,p99,max\nout-of-support," + diff + "\ndisabled-at-0," + disabled);
                Assert.That(diff.Max, Is.Zero, "L1: 支持区間の外の形状だけの文書");
                Assert.That(disabled.Max, Is.Zero, "L1: 適用を止めた状態（キーの角度でも元のまま）");
            }
            finally { KakudollGpuCompiler.Revert(build); }
        }

        /// <summary>L2: 外観トラックがあっても支持区間の外では、LUTのhalfの丸めの差（各画素1/255以内）だけになることを検証します。</summary>
        [Test]
        public void OutOfSupportTracks_DifferOnlyByHalfRounding()
        {
            using var rig = new LilRig("Hidden/lilToonOutline", tracks: true);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            var camera = rig.Camera(170);
            var original = rig.Render(camera);
            KakudollGpuCompiler.Apply(build, rig.Head);
            try
            {
                var diff = Compare(original, rig.Render(camera));
                Record("liltoon-out-of-support.csv", "case,mean,p99,max\nout-of-support," + diff);
                Assert.That(diff.Max, Is.LessThanOrEqualTo(1), "L2: " + diff);
            }
            finally { KakudollGpuCompiler.Revert(build); }
        }

        /// <summary>L3〜L5: キーの角度で、拡張Shader（GPU）と元のlilToon + CPU Runtimeの描画が一致することを検証します（形状・色・輪郭線・可視性）。</summary>
        [TestCase(0.0)]
        [TestCase(45.0)]
        [TestCase(90.0)]
        [TestCase(-60.0)]
        public void GpuVariantMatchesCpuRuntime(double yaw)
        {
            Color32[] cpu, plain;
            using (var cpuRig = new LilRig("Hidden/lilToonOutline", tracks: true))
            {
                var cpuCamera = cpuRig.Camera(yaw);
                plain = cpuRig.Render(cpuCamera);
                var player = cpuRig.Root.AddComponent<KakudollViewDependentPlayer>();
                Assert.That(player.Initialize(cpuRig.Root.transform, cpuRig.Head, cpuCamera, cpuRig.Document, cpuRig.Buffers), Is.True,
                    string.Join("\n", player.Diagnostics.Select(d => d.Message)));
                cpuRig.Face.forceMatrixRecalculationPerRender = true;
                Assert.That(player.EvaluateNow(), Is.True);
                cpu = cpuRig.Render(cpuCamera);
                player.ApplicationEnabled = false;
            }
            using var rig = new LilRig("Hidden/lilToonOutline", tracks: true);
            var camera = rig.Camera(yaw);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            Assert.That(build.Report.unsupported, Is.Empty, string.Join("\n", build.Report.unsupported));
            KakudollGpuCompiler.Apply(build, rig.Head);
            try
            {
                var gpu = rig.Render(camera);
                var diff = Compare(cpu, gpu);
                // 両方とも何もしていない、を除く: キーの角度では効果のない描画と目に見えて違う。
                var effect = Compare(plain, gpu);
                Assert.That(effect.Mean, Is.GreaterThan(2), "効果が描画に出ていない: " + effect);
                Record("liltoon-gpu-cpu-" + yaw + ".csv", "yaw,mean,p99,max,effect_mean,effect_p99,effect_max\n" + yaw + "," + diff + "," + effect);
                Assert.That(diff.Mean, Is.LessThanOrEqualTo(2), "L3〜L5 mean: " + diff);
                Assert.That(diff.P99, Is.LessThanOrEqualTo(32), "L3〜L5 p99: " + diff);
            }
            finally { KakudollGpuCompiler.Revert(build); }
        }

        /// <summary>NC6: 拡張版の形状のフックが描画に効いていることを、被覆（背景と違う画素）で検証します。
        /// GPU（拡張版）とCPU（元のlilToon + BlendShape）の被覆のXORが5画素以内で、形状のフックを止める（_KdGeometry = 0）と5画素を超えます。
        /// 平均・99パーセンタイルの画像の基準（L3〜L5）は輪郭の少数の画素の変化を通すため、形状だけを見る指標を別に置きます（事前登録の閾値 5 画素）。</summary>
        [TestCase(30, false, TestName = "GeometryHook_CoverageMatchesCpuRuntime")]
        [TestCase(15, true, TestName = "LinearGeometryHook_CoverageMatchesCpuRuntime")]
        public void GeometryHook_CoverageMatchesCpuRuntime(double yaw, bool linear)
        {
            const int threshold = 5;
            Color32[] cpu, plain, gpu, off;
            using (var cpuRig = new LilRig("Hidden/lilToonOutline", tracks: false, linear: linear))
            {
                var cpuCamera = cpuRig.Camera(yaw);
                plain = cpuRig.Render(cpuCamera);
                var player = cpuRig.Root.AddComponent<KakudollViewDependentPlayer>();
                Assert.That(player.Initialize(cpuRig.Root.transform, cpuRig.Head, cpuCamera, cpuRig.Document, cpuRig.Buffers), Is.True,
                    string.Join("\n", player.Diagnostics.Select(d => d.Message)));
                cpuRig.Face.forceMatrixRecalculationPerRender = true;
                Assert.That(player.EvaluateNow(), Is.True);
                cpu = cpuRig.Render(cpuCamera);
                player.ApplicationEnabled = false;
            }
            using var rig = new LilRig("Hidden/lilToonOutline", tracks: false, linear: linear);
            var camera = rig.Camera(yaw);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            Assert.That(build.Materials[rig.Face][0].GetFloat("_KdGeometryLinear"), Is.EqualTo(linear ? 1f : 0f));
            KakudollGpuCompiler.Apply(build, rig.Head);
            try
            {
                gpu = rig.Render(camera);
                foreach (var m in rig.Face.sharedMaterials) m.SetFloat("_KdGeometry", 0);
                off = rig.Render(camera);
            }
            finally { KakudollGpuCompiler.Revert(build); }
            var background = plain[0];
            bool Covered(Color32 c) => Math.Max(Math.Max(Math.Abs(c.r - background.r), Math.Abs(c.g - background.g)), Math.Abs(c.b - background.b)) > 2;
            int Xor(Color32[] a, Color32[] b) => a.Where((c, i) => Covered(c) != Covered(b[i])).Count();
            var effect = Xor(plain, cpu);
            var agree = Xor(cpu, gpu);
            var broken = Xor(cpu, off);
            Record(linear ? "liltoon-coverage-linear.csv" : "liltoon-coverage.csv", "yaw,effect_px,cpu_gpu_px,hook_off_px\n" + yaw + "," + effect + "," + agree + "," + broken);
            Debug.Log($"[KakudollLilToon] coverage: effect {effect} px, cpu-gpu {agree} px, hook off {broken} px");
            Assert.That(effect, Is.GreaterThan(threshold * 4), "効果が被覆に出ている（試験体の前提）");
            Assert.That(agree, Is.LessThanOrEqualTo(threshold), "拡張版とCPUの被覆");
            Assert.That(broken, Is.GreaterThan(threshold), "NC6: 形状のフックなしを検出する");
        }

        /// <summary>
        /// lilToonのビルド時最適化（アバター内で値が一定のプロパティを #define の定数にする。VRChatのアバタービルドで走る）を再現した状態で、
        /// 拡張版がコンパイルエラー・マクロの再定義の警告なしにコンパイルできることを検証します。
        /// 最適化した入力は lilToon 自身の <c>lilOptimizer.GetOptimizedText</c>（内部API、リフレクション）で作り、拡張版の生成済みソースに
        /// lilToonのimporterと同じ位置で読み込ませます。lilToon本体のファイルは変えません。
        /// </summary>
        // 主なShader（lts など）はpassの本体を ltspass_* から UsePass で読む。最適化の対象（passの本体）を確かめる。
        [TestCase("ltspass_opaque.lilcontainer")]
        [TestCase("ltspass_cutout.lilcontainer")]
        [TestCase("ltspass_transparent.lilcontainer")]
        public void CompilesWithLilToonBuildOptimization(string container)
        {
            var path = KakudollLilToonVariants.Destination + "/Shaders/" + container;
            var generated = AssetDatabase.LoadAllAssetsAtPath(path).OfType<TextAsset>().FirstOrDefault(t => t.name == "Shader Source");
            Assert.That(generated, Is.Not.Null, "拡張版の生成済みソース: " + path);
            var optimizer = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("lilToon.lilOptimizer")).FirstOrDefault(t => t != null);
            var method = optimizer?.GetMethod("GetOptimizedText", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.That(method, Is.Not.Null, "lilToonの最適化の内部API（lilOptimizer.GetOptimizedText）がない。lilToonの版を確かめる");
            var material = new Material(Shader.Find("Hidden/lilToonOutline")) { name = "OptimizedProbe" };
            // 陽性対照の #error はUnityがエラーのlogとして出す。判定はShaderのmessageで行うので、logのエラーでは落とさない。
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            const string folder = "Assets/KakudollTestTemp";
            var probePath = KakudollLilToonVariants.Destination + "/Shaders/KdOptimizedProbe.shader";
            var controlPath = KakudollLilToonVariants.Destination + "/Shaders/KdOptimizedControl.shader";
            var brokenPath = KakudollLilToonVariants.Destination + "/Shaders/KdOptimizedBroken.shader";
            try
            {
                material.SetColor("_Color", Color.white);
                var optimized = (string)method.Invoke(null, new object[] { new[] { material }, Array.Empty<AnimationClip>() });
                Assert.That(optimized, Does.Contain("#define _Color float4("), "lilToonが _Color を定数にした（再現の前提）");
                if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder("Assets", "KakudollTestTemp");
                var inputPath = folder + "/lil_common_input_opt_probe.hlsl";
                var brokenInputPath = folder + "/lil_common_input_opt_broken.hlsl";
                File.WriteAllText(inputPath, Lf(optimized));
                // 陽性対照: 同じ経路で読み込ませた入力の誤りが、ここの検出で必ず見えること（変種をコンパイルしていない試験を通さない）。
                File.WriteAllText(brokenInputPath, Lf(optimized) + "\n#error KD_POSITIVE_CONTROL\n");
                File.WriteAllText(probePath, Rename(InsertOptimizedInput(Lf(generated.text), inputPath), "Hidden/Kakudoll/Tests/OptimizedProbe"));
                File.WriteAllText(brokenPath, Rename(InsertOptimizedInput(Lf(generated.text), brokenInputPath), "Hidden/Kakudoll/Tests/OptimizedBroken"));
                File.WriteAllText(controlPath, Rename(Lf(generated.text), "Hidden/Kakudoll/Tests/OptimizedControl"));
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                var control = Problems(controlPath);
                var broken = Problems(brokenPath);
                var probe = Problems(probePath);
                Debug.Log("[KakudollLilToon] optimized " + container + ": control " + (control.Length == 0 ? "OK" : control) + " / positive control " +
                          (broken.Length == 0 ? "NOT DETECTED" : broken) + " / optimized " + (probe.Length == 0 ? "OK" : probe));
                Assert.That(broken, Does.Contain("KD_POSITIVE_CONTROL"), "INCONCLUSIVE: 変種をコンパイルしていない（陽性対照の誤りが見えない）");
                Assert.That(control, Is.Empty, "対照（最適化なし）がコンパイルできる");
                Assert.That(probe, Is.Empty, "H-5: lilToonのビルド時最適化の後もコンパイルできる");
            }
            finally
            {
                Object.DestroyImmediate(material);
                AssetDatabase.DeleteAsset(probePath);
                AssetDatabase.DeleteAsset(controlPath);
                AssetDatabase.DeleteAsset(brokenPath);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        // lilShaderContainerImporter（doOptimize）と同じ挿入: passの `#include ".../lil_pipeline_brp.hlsl"` の直後に、最適化した入力を読み込む。
        // importerはこの挿入を、UsePassの回避用の偽のpass（コメントにしたincludeを含む）を足す前に行うので、コメントの行には挿入しない。
        private static string InsertOptimizedInput(string source, string path)
        {
            var input = "\n            CBUFFER_START(UnityPerMaterial)\n            #include \"" + path + "\"\n" +
                        "            #if defined(LIL_CUSTOM_PROPERTIES)\n                LIL_CUSTOM_PROPERTIES\n            #endif\n            CBUFFER_END";
            var lines = source.Split('\n');
            var count = 0;
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimStart();
                if (!line.StartsWith("#include", StringComparison.Ordinal) || !line.Contains("lil_pipeline_brp.hlsl\"")) continue;
                lines[i] += input;
                count++;
            }
            Assert.That(count, Is.GreaterThan(0), "passの lil_pipeline_brp.hlsl のincludeがない");
            return string.Join("\n", lines);
        }

        private static string Lf(string text) => text.Replace("\r\n", "\n").Replace("\r", "\n");

        /// <summary>
        /// 拡張版の全てのShader（lilToonの全ての種類の .lilcontainer）の全passを同期でコンパイルし、エラーがないことを検証します
        /// （UnityはShaderの変種を使うまでコンパイルしないため、取り込みの成否だけではエラーが見えない）。
        /// </summary>
        [Test]
        public void AllVariants_CompileWithoutErrors()
        {
            var problems = new List<string>();
            var shaders = AssetDatabase.FindAssets("t:Shader", new[] { KakudollLilToonVariants.Destination + "/Shaders" })
                .Select(g => AssetDatabase.GUIDToAssetPath(g)).Where(p => p.EndsWith(".lilcontainer", StringComparison.Ordinal)).ToArray();
            Assert.That(shaders.Length, Is.GreaterThan(30), "拡張版のShaderの数");
            foreach (var path in shaders)
            {
                var problem = Problems(path);
                if (problem.Length != 0) problems.Add(Path.GetFileName(path) + ": " + problem);
            }
            Debug.Log("[KakudollLilToon] compiled " + shaders.Length + " variants, problems " + problems.Count);
            Assert.That(problems, Is.Empty, string.Join("\n", problems.Take(10)));
        }

        /// <summary>
        /// lilToonの拡張版が包み直すプロパティと、そのLUTの行のuniform（custom_insert.hlsl）が、Compilerの表
        /// （<c>LilToonHooks</c> と <c>HookRows</c>）と一致することを検証します。片方だけを変えると落ちます。
        /// </summary>
        [Test]
        public void WrappedProperties_MatchCompilerTable()
        {
            var text = File.ReadAllText(KakudollLilToonVariants.Destination + "/Shaders/custom_insert.hlsl");
            var wrapped = new Dictionary<string, string>();
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text,
                @"#define\s+(_\w+)\s+KdLil\w+\(\s*(_KdRows[A-D]\.[xyzw])"))
            {
                var property = m.Groups[1].Value;
                var row = m.Groups[2].Value;
                if (wrapped.TryGetValue(property, out var other)) Assert.That(row, Is.EqualTo(other), property + " の2つの定義の行が違う");
                wrapped[property] = row;
            }
            Assert.That(wrapped.Count, Is.GreaterThan(0), "包み直しが見つからない");
            var expected = KakudollGpuCompiler.LilToonHooks
                .Where(p => KakudollGpuCompiler.HookRows.ContainsKey(p.Value) && p.Key != "_KdDepthOffset" && p.Key != "_MainTex")
                .ToDictionary(p => p.Key, p => KakudollGpuCompiler.HookRows[p.Value]);
            Assert.That(wrapped, Is.EquivalentTo(expected), "custom_insert.hlsl とCompilerの表が違う");
        }

        /// <summary>
        /// Kakudollの custom.hlsl は lilToon の既定の OVERRIDE_MAIN の本体を写している。lilToonの既定が変わったら落ちて、写しの見直しを促します。
        /// </summary>
        [Test]
        public void DefaultOverrideMain_IsTheOneKakudollCopies()
        {
            var frag = File.ReadAllText(Path.GetFullPath("Packages/jp.lilxyzw.liltoon/Shader/Includes/lil_common_frag.hlsl")).Replace("\r", "");
            var start = frag.IndexOf("#define OVERRIDE_MAIN \\", StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0), "lilToonの既定の OVERRIDE_MAIN が見つからない");
            var lines = new List<string>();
            foreach (var raw in frag.Substring(start).Split('\n').Skip(1))
            {
                var line = raw.Trim();
                lines.Add(line.TrimEnd('\\').Trim());
                if (!line.EndsWith("\\", StringComparison.Ordinal)) break;
            }
            Assert.That(lines, Is.EqualTo(new[] { "LIL_GET_MAIN_TEX", "LIL_APPLY_MAIN_TONECORRECTION", "fd.col *= _Color;" }),
                "lilToonの既定の OVERRIDE_MAIN が変わった（custom.hlsl の写しを見直す）");
            var custom = File.ReadAllText(KakudollLilToonVariants.Destination + "/Shaders/custom.hlsl");
            foreach (var step in lines) Assert.That(custom, Does.Contain(step), "custom.hlsl の OVERRIDE_MAIN に " + step + " がない");
        }

        /// <summary>
        /// 可視性の行で隠したslotが、forward・輪郭線・影のどのpassでも描かれないことを検証します。
        /// 基準は同じslotを描かないShader（Hidden/Kakudoll/Hidden）に差し替えた描画。陽性対照として、可視性の行を外したslotは影と輪郭線で基準と違う。
        /// </summary>
        [Test]
        public void HiddenSlot_IsNotDrawnInAnyPass()
        {
            const double yaw = -60;   // bangs（slot 1）の可視性のキーの角度
            const int threshold = 5;
            using var rig = new LilRig("Hidden/lilToonOutline", tracks: true);
            rig.AddShadowScene();
            var camera = rig.Camera(yaw);
            using var build = KakudollGpuCompiler.Compile(rig.Root.transform, rig.Head, rig.Document, rig.Buffers);
            KakudollGpuCompiler.Apply(build, rig.Head);
            var hidden = new Material(Shader.Find(VlatAppearanceBinder.HiddenShaderName));
            try
            {
                var gpu = rig.Render(camera);
                var materials = rig.Face.sharedMaterials;
                var slot1 = materials[1];
                rig.Face.sharedMaterials = new[] { materials[0], hidden };
                var reference = rig.Render(camera);
                rig.Face.sharedMaterials = materials;
                var rows = slot1.GetVector("_KdRowsA");
                slot1.SetVector("_KdRowsA", new Vector4(-1, rows.y, rows.z, rows.w));
                var visible = rig.Render(camera);
                slot1.SetVector("_KdRowsA", rows);
                int Count(Color32[] a, Color32[] b) => a.Where((c, i) => Math.Max(Math.Max(Math.Abs(c.r - b[i].r), Math.Abs(c.g - b[i].g)), Math.Abs(c.b - b[i].b)) > 8).Count();
                var hiddenDiff = Count(gpu, reference);
                var visibleDiff = Count(visible, reference);
                Dump("liltoon-hidden-gpu", gpu); Dump("liltoon-hidden-reference", reference); Dump("liltoon-hidden-visible", visible);
                Record("liltoon-hidden.csv", "yaw,hidden_vs_reference_px,visible_vs_reference_px\n" + yaw + "," + hiddenDiff + "," + visibleDiff);
                Debug.Log($"[KakudollLilToon] hidden slot: hidden vs reference {hiddenDiff} px, visible vs reference {visibleDiff} px");
                Assert.That(visibleDiff, Is.GreaterThan(threshold * 10), "INCONCLUSIVE: 見えるslotの影・輪郭線が基準と区別できない");
                Assert.That(hiddenDiff, Is.LessThanOrEqualTo(threshold), "隠したslotがどれかのpassで描かれている");
            }
            finally
            {
                KakudollGpuCompiler.Revert(build);
                Object.DestroyImmediate(hidden);
            }
        }

        private static string Rename(string source, string name)
        {
            var start = source.IndexOf("Shader \"", StringComparison.Ordinal);
            var end = source.IndexOf('"', start + 8);
            return source.Substring(0, start) + "Shader \"" + name + "\"" + source.Substring(end + 1);
        }

        // コンパイルエラーと、マクロの再定義の警告。全passの既定の変種を同期でコンパイルしてから読む（Unityは変種を使うまでコンパイルしない）。
        private static string Problems(string path)
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            if (shader == null) return "Shaderを読めない: " + path;
            var material = new Material(shader);
            try
            {
                var compile = typeof(ShaderUtil).GetMethod("CompilePass", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                Assert.That(compile, Is.Not.Null, "ShaderUtil.CompilePass がない");
                for (var pass = 0; pass < material.passCount; pass++) compile.Invoke(null, new object[] { material, pass, true });
            }
            finally { Object.DestroyImmediate(material); }
            var problems = ShaderUtil.GetShaderMessages(shader)
                .Where(m => m.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error || m.message.IndexOf("redefinition", StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(m => m.message + " (" + Path.GetFileName(m.file) + ":" + m.line + ")").Distinct().Take(5).ToArray();
            if (problems.Length == 0 && ShaderUtil.ShaderHasError(shader)) return "ShaderHasError";
            return string.Join(" | ", problems);
        }

        private readonly struct Diff
        {
            internal Diff(double mean, double p99, int max) { Mean = mean; P99 = p99; Max = max; }
            internal double Mean { get; }
            internal double P99 { get; }
            internal int Max { get; }
            public override string ToString() => Mean.ToString("R") + "," + P99.ToString("R") + "," + Max;
        }

        private static void Dump(string name, Color32[] pixels)
        {
            if (string.IsNullOrEmpty(Out)) return;
            var texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            texture.SetPixels32(pixels);
            texture.Apply();
            Directory.CreateDirectory(Out);
            File.WriteAllBytes(Path.Combine(Out, name + ".png"), texture.EncodeToPNG());
            Object.DestroyImmediate(texture);
        }

        private static Diff Compare(Color32[] a, Color32[] b)
        {
            var values = new int[a.Length];
            long sum = 0;
            for (var i = 0; i < a.Length; i++)
            {
                var d = Math.Max(Math.Max(Math.Abs(a[i].r - b[i].r), Math.Abs(a[i].g - b[i].g)), Math.Max(Math.Abs(a[i].b - b[i].b), Math.Abs(a[i].a - b[i].a)));
                values[i] = d;
                sum += d;
            }
            Array.Sort(values);
            return new Diff((double)sum / a.Length, values[(int)(values.Length * 0.99)], values[values.Length - 1]);
        }

        private static void Record(string name, string content)
        {
            if (string.IsNullOrEmpty(Out)) return;
            Directory.CreateDirectory(Out);
            File.WriteAllText(Path.Combine(Out, name), content + "\n");
        }

        // 頭部の球（前面: 顔のMaterial、後ろ: 前髪のMaterial）。lilToonの輪郭線あり。Keyformは3キー、外観は色・輪郭線の幅・前髪の可視性。
        private sealed class LilRig : IDisposable
        {
            internal readonly GameObject Root;
            internal readonly Transform Head;
            internal readonly SkinnedMeshRenderer Face;
            internal readonly Mesh Mesh;
            internal readonly Material[] Materials;
            internal readonly VlatDocument Document;
            internal readonly IReadOnlyList<byte[]> Buffers;
            private readonly List<Object> _owned = new List<Object>();
            private readonly GameObject _light;

            internal LilRig(string shaderName, bool tracks, bool linear = false)
            {
                Root = new GameObject("LilRig");
                var hips = Bone("Hips", Root.transform, new Vector3(0, 1, 0));
                Head = Bone("Head", hips, new Vector3(0, 0.55f, 0));
                var face = new GameObject("Face") { layer = Layer };
                face.transform.SetParent(Root.transform, false);
                Face = face.AddComponent<SkinnedMeshRenderer>();
                const int segments = 40;
                var rings = 30;
                var vertices = new List<Vector3>();
                var center = Head.position + new Vector3(0, 0.08f, 0);
                for (var r = 0; r <= rings; r++)
                    for (var s = 0; s <= segments; s++)
                    {
                        var theta = Math.PI * r / rings; var phi = 2 * Math.PI * s / segments;
                        vertices.Add(center + new Vector3((float)(Math.Sin(theta) * Math.Sin(phi)) * 0.09f, (float)Math.Cos(theta) * 0.11f, (float)(Math.Sin(theta) * Math.Cos(phi)) * 0.1f));
                    }
                var front = new List<int>(); var back = new List<int>();
                for (var r = 0; r < rings; r++)
                    for (var s = 0; s < segments; s++)
                    {
                        int a = r * (segments + 1) + s, b = a + segments + 1;
                        (vertices[a].z - center.z < -0.03f ? back : front).AddRange(new[] { a, b, a + 1, a + 1, b, b + 1 });
                    }
                Mesh = new Mesh { name = "LilFace", indexFormat = IndexFormat.UInt32 };
                Mesh.SetVertices(vertices);
                Mesh.subMeshCount = 2;
                Mesh.SetTriangles(front, 0); Mesh.SetTriangles(back, 1);
                Mesh.boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 1, weight0 = 1 }, vertices.Count).ToArray();
                Mesh.RecalculateNormals(); Mesh.RecalculateTangents(); Mesh.RecalculateBounds();
                var bones = new[] { hips, Head };
                Mesh.bindposes = bones.Select(b => b.worldToLocalMatrix * face.transform.localToWorldMatrix).ToArray();
                Face.sharedMesh = Mesh; Face.bones = bones; Face.rootBone = hips; Face.updateWhenOffscreen = true;
                var shader = Shader.Find(shaderName);
                Assert.That(shader, Is.Not.Null, shaderName);
                Materials = new[] { new Material(shader) { name = "LilFace" }, new Material(shader) { name = "LilBangs" } };
                Materials[0].SetColor("_Color", new Color(0.95f, 0.85f, 0.75f, 1));
                Materials[1].SetColor("_Color", new Color(0.35f, 0.25f, 0.2f, 1));
                foreach (var m in Materials) if (m.HasProperty("_OutlineWidth")) m.SetFloat("_OutlineWidth", 0.08f);
                Face.sharedMaterials = Materials;
                _owned.Add(Mesh); _owned.AddRange(Materials);
                _light = new GameObject("LilLight");
                var light = _light.AddComponent<Light>();
                light.type = LightType.Directional;
                light.transform.rotation = Quaternion.Euler(30, 20, 0);
                light.cullingMask = 1 << Layer;

                var n = vertices.Count;
                var keys = new Float3[3][];
                for (var k = 0; k < 3; k++) keys[k] = new Float3[n];
                for (var i = 0; i < n; i++)
                {
                    var local = vertices[i] - center;
                    if (local.z < 0) continue;
                    var amount = 0.01 * local.z / 0.1;
                    keys[0][i] = new Float3(-amount, 0, 0);
                    keys[1][i] = new Float3(0, amount * 0.5, amount);
                    keys[2][i] = new Float3(amount, 0, 0);
                }
                var binding = new MeshBinding("Face", Mesh.name, n, PositionHashUtility.Calculate(Mesh),
                    new[] { new VlatMaterialSlot(0, "LilFace", shaderName), new VlatMaterialSlot(1, "LilBangs", shaderName) });
                var built = KeyformDocumentBuilder.Create(binding, VlatBlendShapeKeyformImporter.CalculateTopologyHash(Mesh), new[] { -60.0, 0, 60 }, keys, -120, 120);
                Assert.That(built.Success, Is.True, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
                var d = built.Document;
                var list = new List<AppearanceTrack>();
                if (tracks)
                {
                    list.Add(new AppearanceTrack("color", null, AppearanceTrackKinds.Color, true, new AppearanceTarget(0, 0), "_Color", AppearanceBlendModes.Multiply,
                        ViewInterpolations.Yaw, -90, 135, new[] { new AppearanceKey(0, new[] { 0.6, 0.8, 1, 1 }), new AppearanceKey(90, new[] { 1, 0.5, 0.5, 1 }) }));
                    list.Add(new AppearanceTrack("outline", null, AppearanceTrackKinds.Float, true, new AppearanceTarget(0, 0), null, AppearanceBlendModes.Multiply,
                        ViewInterpolations.Yaw, 0, 135, new[] { new AppearanceKey(45, new[] { 2.0 }) }, AppearanceSemantics.OutlineWidth));
                    list.Add(new AppearanceTrack("bangs", null, AppearanceTrackKinds.Visibility, true, new AppearanceTarget(0, 1), null, null,
                        ViewInterpolations.Yaw, -120, 0, new[] { new AppearanceKey(-60, new[] { 0d }) }));
                }
                var group = d.KeyformGroups[0];
                if (linear)
                    group = new KeyformGroup(group.Id, group.MeshBinding, group.TopologyHash, group.CoordinateSpace,
                        ViewInterpolations.YawLinear, group.SupportStart, group.SupportEnd, group.Keys);
                var version = linear ? "0.5.0" : tracks ? "0.4.0" : "0.2.0";
                Document = new VlatDocument(new VlatMetadata(version, "KakudollLilToonTests", d.Metadata.TargetAvatar),
                    d.Buffers, d.BufferViews, d.Textures, d.AngleBands, d.Layers, new[] { group }, list);
                Buffers = built.Buffers;
                var errors = VLat.Core.Validation.VlatValidator.Validate(Document, Buffers).Where(x => x.Severity == VLat.Core.Validation.VlatDiagnosticSeverity.Error).ToArray();
                Assert.That(errors, Is.Empty, string.Join("\n", errors.Select(x => x.Path + " " + x.Message)));
            }

            private static Transform Bone(string name, Transform parent, Vector3 local)
            {
                var t = new GameObject(name).transform;
                t.SetParent(parent, false);
                t.localPosition = local;
                return t;
            }

            // 影の試験用: 頭の下の受け面と、真上からの影つきの平行光。
            internal void AddShadowScene()
            {
                var plane = GameObject.CreatePrimitive(PrimitiveType.Plane);
                plane.name = "LilShadowReceiver";
                plane.layer = Layer;
                plane.transform.position = Head.position + new Vector3(0, -0.06f, 0);
                plane.transform.localScale = Vector3.one * 0.08f;
                var material = new Material(Shader.Find("Standard")) { color = Color.white };
                plane.GetComponent<MeshRenderer>().sharedMaterial = material;
                _owned.Add(plane); _owned.Add(material);
                var light = _light.GetComponent<Light>();
                light.shadows = LightShadows.Hard;
                light.shadowStrength = 1;
                light.transform.rotation = Quaternion.Euler(80, 30, 0);
                foreach (var m in Materials) if (m.HasProperty("_OutlineWidth")) m.SetFloat("_OutlineWidth", 0.3f);
                Face.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            }

            internal Camera Camera(double yaw)
            {
                var go = new GameObject("LilCamera " + yaw);
                _owned.Add(go);
                var camera = go.AddComponent<Camera>();
                camera.enabled = false;
                camera.cullingMask = 1 << Layer;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.2f, 0.3f, 0.4f, 1);
                camera.fieldOfView = 30;
                var direction = Head.rotation * (Quaternion.Euler(-5, (float)yaw, 0) * Vector3.forward);
                camera.transform.position = Head.position + new Vector3(0, 0.08f, 0) + direction * 0.7f;
                camera.transform.LookAt(Head.position + new Vector3(0, 0.08f, 0), Vector3.up);
                return camera;
            }

            internal Color32[] Render(Camera camera)
            {
                var target = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                var previous = RenderTexture.active;
                var texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
                try
                {
                    camera.targetTexture = target;
                    camera.Render();
                    RenderTexture.active = target;
                    texture.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
                    texture.Apply();
                    return texture.GetPixels32();
                }
                finally
                {
                    camera.targetTexture = null;
                    RenderTexture.active = previous;
                    target.Release();
                    Object.DestroyImmediate(target);
                    Object.DestroyImmediate(texture);
                }
            }

            public void Dispose()
            {
                Object.DestroyImmediate(Root);
                Object.DestroyImmediate(_light);
                foreach (var o in _owned) if (o != null) Object.DestroyImmediate(o);
            }
        }
    }
}
