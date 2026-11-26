using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace KeyformGpuMin.EditorTools
{
    /// <summary>
    /// Batch entry points (run from a NEW TEMP project made by prepare_project.py; never from VLatProject):
    ///   -executeMethod KeyformGpuMin.EditorTools.KfBatch.RunBatch  -kfOutput DIR [-kfStage all|e2|e1|c3|bilinear] [-kfQuick 1]
    ///   -executeMethod KeyformGpuMin.EditorTools.KfBatch.BuildPlayers -kfOutput DIR
    /// Do not pass -quit (EditorApplication.update drives the experiment) or -nographics (GPU readback is required).
    /// </summary>
    public static class KfBatch
    {
        private static IEnumerator routine;
        private static bool batch;
        private static string output;
        private static readonly List<string> Log = new List<string>();

        public static void RunBatch() { batch = true; Begin(); }

        [MenuItem("Keyform GPU Min/Run Experiments")]
        private static void RunMenu() { batch = false; Begin(); }

        private static void Begin()
        {
            if (routine != null) throw new InvalidOperationException("already running");
            output = Path.GetFullPath(KfEnv.Arg("-kfOutput", "kf-results-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")));
            if (Directory.Exists(output) && Directory.GetFileSystemEntries(output).Length > 0)
                throw new InvalidOperationException("refusing to overwrite results in " + output);
            Directory.CreateDirectory(output);
            routine = Sweep(KfEnv.Arg("-kfStage", "all"), KfEnv.Arg("-kfQuick", "0") == "1");
            EditorApplication.update += Tick;
        }

        private static void Tick()
        {
            try
            {
                if (routine.MoveNext()) { EditorApplication.QueuePlayerLoopUpdate(); return; }
                Finish(0);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                Log.Add("HARNESS FAILED: " + ex);
                File.WriteAllText(Path.Combine(output, "HARNESS_FAILED.txt"), ex.ToString());
                Finish(1);
            }
        }

        private static void Finish(int code)
        {
            EditorApplication.update -= Tick;
            (routine as IDisposable)?.Dispose();
            routine = null;
            File.WriteAllLines(Path.Combine(output, "editor_log.txt"), Log);
            if (batch) EditorApplication.Exit(code);
        }

        private static IEnumerator Sweep(string stage, bool quick)
        {
            Log.Add("UTC " + DateTime.UtcNow.ToString("O"));
            Log.Add(KfEnv.Describe());
            Log.Add("stage " + stage + ", quick " + quick + ", color space " + QualitySettings.activeColorSpace);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            bool original = PlayerSettings.gpuSkinning;
            string keyforms = Path.Combine(output, "keyform-files");
            var e2 = new Csv(Path.Combine(output, "e2_attributes.csv"), KfAttributes.Header);
            var agg = new Csv(Path.Combine(output, "e1_accuracy.csv"), KfE1.AggHeader);
            var pairs = new Csv(Path.Combine(output, "e1_continuity.csv"), KfE1.PairHeader);
            var cams = new Csv(Path.Combine(output, "e1_multicamera.csv"), KfE1.CamHeader);
            var bil = new Csv(Path.Combine(output, "e1_bilinear_vs_load.csv"), KfE1.BilinearHeader);
            var bilP = new Csv(Path.Combine(output, "bilinear_precision.csv"), KfBilinear.Header);
            var c3 = new Csv(Path.Combine(output, "c3_strand.csv"), KfC3.Header);
            try
            {
                if (stage == "all" || stage == "bilinear") KfBilinear.Run("editor", bilP, Log);
                foreach (bool gpu in new[] { true, false })
                {
                    PlayerSettings.gpuSkinning = gpu;
                    yield return null; yield return null;
                    string ctx = "editor_gpuSkinning=" + (gpu ? "on" : "off");
                    if (stage == "all" || stage == "e2") { IEnumerator r = KfAttributes.Run(ctx, e2, Log); while (r.MoveNext()) yield return r.Current; e2.Flush(); }
                    if (stage == "all" || stage == "e1")
                        foreach (KfAccuracySpec spec in KfSpecs.All(quick))
                        {
                            if (!gpu && spec.Name.StartsWith("misaligned_70k")) continue;
                            DateTime t0 = DateTime.UtcNow;
                            IEnumerator r = KfE1.Run(ctx, spec, Path.Combine(keyforms, ctx), agg, pairs, cams, bil, Log);
                            while (r.MoveNext()) yield return r.Current;
                            agg.Flush(); pairs.Flush(); cams.Flush(); bil.Flush();
                            Log.Add($"{ctx} {spec.Name}: {(DateTime.UtcNow - t0).TotalSeconds:F1} s");
                        }
                    if (stage == "all" || stage == "c3")
                    {
                        string dumpDir = Path.Combine(output, "c3-" + (gpu ? "gpu" : "cpu"));
                        Directory.CreateDirectory(dumpDir);
                        IEnumerator r = KfC3.Run(ctx, dumpDir, Path.Combine(keyforms, ctx), c3, Log);
                        while (r.MoveNext()) yield return r.Current;
                        c3.Flush();
                    }
                }
            }
            finally
            {
                PlayerSettings.gpuSkinning = original;
                e2.Flush(); agg.Flush(); pairs.Flush(); cams.Flush(); bil.Flush(); bilP.Flush(); c3.Flush();
            }
        }

        /// <summary>Builds two Windows Players (GPU skinning on / off) with KfPlayerRunner in an otherwise empty scene.</summary>
        public static void BuildPlayers()
        {
            output = Path.GetFullPath(KfEnv.Arg("-kfOutput", "kf-players"));
            Directory.CreateDirectory(output);
            bool original = PlayerSettings.gpuSkinning;
            int code = 0;
            try
            {
                Directory.CreateDirectory("Assets/KeyformGpuMin/Generated/Resources");
                foreach (string s in new[] { "KeyformGpuMin/Probe", "KeyformGpuMin/Draw", "KeyformGpuMin/BilinearWeightProbe", "Unlit/Color" })
                {
                    string path = "Assets/KeyformGpuMin/Generated/Resources/" + s.Replace('/', '_') + ".mat";
                    if (AssetDatabase.LoadAssetAtPath<Material>(path) == null) AssetDatabase.CreateAsset(new Material(Shader.Find(s)), path);
                }
                Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                new GameObject("KfPlayerRunner").AddComponent<KeyformGpuMin.KfPlayerRunner>();
                const string scenePath = "Assets/KeyformGpuMin/Generated/KfPlayer.unity";
                EditorSceneManager.SaveScene(scene, scenePath);
                AssetDatabase.SaveAssets();
                PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { UnityEngine.Rendering.GraphicsDeviceType.Direct3D11 });
                PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
                PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
                PlayerSettings.defaultScreenWidth = 320; PlayerSettings.defaultScreenHeight = 240;
                PlayerSettings.runInBackground = true;
                PlayerSettings.enableFrameTimingStats = true;
                foreach (bool gpu in new[] { true, false })
                {
                    PlayerSettings.gpuSkinning = gpu;
                    string dir = Path.Combine(output, gpu ? "player-gpuskin" : "player-cpuskin");
                    BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                    {
                        scenes = new[] { scenePath }, locationPathName = Path.Combine(dir, "KfPlayer.exe"),
                        target = BuildTarget.StandaloneWindows64, options = BuildOptions.Development
                    });
                    File.AppendAllText(Path.Combine(output, "build_log.txt"), $"{dir}: {report.summary.result}, {report.summary.totalSize} bytes, {report.summary.totalErrors} errors\n");
                    if (report.summary.result != BuildResult.Succeeded) code = 1;
                }
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(output, "BUILD_FAILED.txt"), ex.ToString());
                code = 1;
            }
            finally { PlayerSettings.gpuSkinning = original; }
            EditorApplication.Exit(code);
        }
    }
}
