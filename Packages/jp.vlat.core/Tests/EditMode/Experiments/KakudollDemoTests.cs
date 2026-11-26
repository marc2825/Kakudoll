using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using VLat.Editor.Authoring;
using VLat.Runtime;
using Object = UnityEngine.Object;

namespace VLat.Tests.Edit
{
    /// <summary>
    /// 視点依存デモ（I5）: 形状と外観を1つの文書で再生し、CPU RuntimeとGPU Runtimeの描画が一致することを確かめます。
    /// 判定（実行前に固定）: 各視点で画素の平均絶対差 ≤ 2/255、99パーセンタイル ≤ 32/255（輪郭のアンチエイリアス差を許す）。
    /// </summary>
    [Category("Experiment")]
    public sealed class KakudollDemoTests
    {
        private const int CpuLayer = 27;
        private const int GpuLayer = 26;
        private static readonly string Out = Environment.GetEnvironmentVariable("KAKUDOLL_EXPERIMENT_OUT");

        /// <summary>CPU Runtimeで、角度ごとに各モジュールの状態が期待どおりに変わることを確かめます。</summary>
        [Test]
        public void CpuRuntime_ShowsEveryModuleAtItsAngle()
        {
            using var demo = KakudollDemoBuilder.Build();
            var camera = new GameObject("DemoCamera").AddComponent<Camera>();
            var player = demo.Root.AddComponent<KakudollViewDependentPlayer>();
            try
            {
                camera.enabled = false;
                Assert.That(player.Initialize(demo.Root.transform, demo.Head, camera, demo.Document, demo.Buffers), Is.True,
                    string.Join("\n", player.Diagnostics.Select(d => d.Message)));
                Assert.That(player.Appearance.Support.All(s => s.Level == AppearanceSupportLevel.Exact), Is.True,
                    string.Join("\n", player.Appearance.Support.Select(s => s.Level + " " + s.Message)));
                Place(camera, demo.Head, 0);
                player.EvaluateNow();
                Assert.That(demo.Bangs.sharedMaterial.shader.name, Is.Not.EqualTo(VlatAppearanceBinder.HiddenShaderName), "正面では前髪がある");
                Assert.That(Block(demo.Face).GetFloat("_OutlineWidth"), Is.EqualTo(0.0025f).Within(1e-7));
                Place(camera, demo.Head, 90);
                player.EvaluateNow();
                Assert.That(demo.Bangs.sharedMaterial.shader.name, Is.EqualTo(VlatAppearanceBinder.HiddenShaderName), "横顔で前髪が消える");
                Assert.That(Block(demo.Face).GetFloat("_OutlineWidth"), Is.EqualTo(0.0025f * 2.5f).Within(1e-6), "横顔で輪郭線が太い");
                var shape = demo.Face.sharedMesh.blendShapeCount - 1;
                Assert.That(demo.Face.GetBlendShapeWeight(shape), Is.EqualTo(100).Within(1e-3), "横顔のキーの形");
                Place(camera, demo.Head, -90);
                player.EvaluateNow();
                Assert.That(demo.Bangs.sharedMaterial.shader.name, Is.EqualTo(VlatAppearanceBinder.HiddenShaderName));
                Assert.That(Block(demo.Face).GetFloat("_OutlineWidth"), Is.EqualTo(0.00625f).Within(1e-6), "左の横顔は足す（同じ太さ）");
                Place(camera, demo.Head, 45);
                player.EvaluateNow();
                var skin = demo.Face.sharedMaterial.GetColor("_ShadeColor");
                Assert.That(Block(demo.Face).GetColor("_ShadeColor").g, Is.EqualTo(skin.g * 0.62f).Within(1e-4), "ななめで頬の影が濃い");
                Place(camera, demo.Head, 180);
                player.EvaluateNow();
                Assert.That(Block(demo.Brows).GetColor("_Color").a, Is.EqualTo(0.15f).Within(1e-4), "後ろで眉が薄い");
            }
            finally
            {
                Object.DestroyImmediate(player);
                Object.DestroyImmediate(camera.gameObject);
            }
        }

        /// <summary>同じデモをCPU RuntimeとGPU Runtimeで描き、画素を比べます（各12視点）。</summary>
        [Test]
        public void CpuAndGpuRuntimes_RenderTheSameDemo()
        {
            using var cpu = KakudollDemoBuilder.Build();
            using var gpu = KakudollDemoBuilder.Build();
            SetLayer(cpu.Root, CpuLayer);
            SetLayer(gpu.Root, GpuLayer);
            var light = new GameObject("DemoLight").AddComponent<Light>();
            light.type = LightType.Directional;
            light.transform.rotation = Quaternion.Euler(30, -30, 0);
            light.shadows = LightShadows.None;
            var camera = new GameObject("DemoCamera").AddComponent<Camera>();
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.2f, 0.25f, 0.3f, 1);
            camera.nearClipPlane = 0.05f;
            var target = new RenderTexture(256, 256, 24, RenderTextureFormat.ARGB32);
            camera.targetTexture = target;
            var player = cpu.Root.AddComponent<KakudollViewDependentPlayer>();
            using var build = KakudollGpuCompiler.Compile(gpu.Root.transform, gpu.Head, gpu.Document, gpu.Buffers);
            var csv = new StringBuilder("yaw,mean_abs,p99_abs,max_abs\n");
            try
            {
                Assert.That(build.Report.unsupported, Is.Empty, string.Join("\n", build.Report.unsupported));
                Assert.That(build.Report.affectedVertices, Is.GreaterThan(0));
                KakudollGpuCompiler.Apply(build, gpu.Head);
                Assert.That(player.Initialize(cpu.Root.transform, cpu.Head, camera, cpu.Document, cpu.Buffers), Is.True);
                // Edit ModeのCamera.Renderの連続では、BlendShapeの重みを変えても再skinされない（1回目は1視点遅れて描かれた）。
                // 実フレームではLateUpdateの後にskinされるので、試験の描画だけで毎回計算させる。
                cpu.Face.forceMatrixRecalculationPerRender = true;
                gpu.Face.forceMatrixRecalculationPerRender = true;
                for (var yaw = -150; yaw <= 180; yaw += 30)
                {
                    Place(camera, cpu.Head, yaw);
                    player.EvaluateNow();
                    camera.cullingMask = 1 << CpuLayer;
                    var a = Read(camera, target);
                    camera.cullingMask = 1 << GpuLayer;
                    var b = Read(camera, target);
                    var diffs = new List<int>(a.Length * 3);
                    for (var i = 0; i < a.Length; i++)
                    {
                        diffs.Add(Math.Abs(a[i].r - b[i].r));
                        diffs.Add(Math.Abs(a[i].g - b[i].g));
                        diffs.Add(Math.Abs(a[i].b - b[i].b));
                    }
                    diffs.Sort();
                    var mean = diffs.Average();
                    var p99 = diffs[(int)(diffs.Count * 0.99)];
                    csv.AppendLine(string.Join(",", yaw, mean.ToString("R", CultureInfo.InvariantCulture), p99, diffs[diffs.Count - 1]));
                    if (!string.IsNullOrEmpty(Out))
                    {
                        Directory.CreateDirectory(Out);
                        Save(a, Path.Combine(Out, "demo-cpu-" + yaw + ".png"));
                        Save(b, Path.Combine(Out, "demo-gpu-" + yaw + ".png"));
                    }
                    Assert.That(mean, Is.LessThanOrEqualTo(2.0), "yaw " + yaw);
                    Assert.That(p99, Is.LessThanOrEqualTo(32), "yaw " + yaw);
                }
            }
            finally
            {
                if (!string.IsNullOrEmpty(Out)) File.WriteAllText(Path.Combine(Out, "demo-cpu-vs-gpu.csv"), csv.ToString());
                KakudollGpuCompiler.Revert(build);
                Object.DestroyImmediate(player);
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(light.gameObject);
                target.Release();
                Object.DestroyImmediate(target);
            }
        }

        private static void Place(Camera camera, Transform head, double yaw)
        {
            var direction = head.rotation * (Quaternion.Euler(-5, (float)yaw, 0) * Vector3.forward);
            camera.transform.position = head.position + new Vector3(0, 0.09f, 0) + direction * 0.45f;
            camera.transform.LookAt(head.position + new Vector3(0, 0.09f, 0), head.up);
        }

        private static MaterialPropertyBlock Block(Renderer renderer)
        {
            var block = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(block, 0);
            return block;
        }

        private static void SetLayer(GameObject root, int layer)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
        }

        private static Color32[] Read(Camera camera, RenderTexture target)
        {
            camera.Render();
            var previous = RenderTexture.active;
            var texture = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = target;
                texture.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                texture.Apply();
                return texture.GetPixels32();
            }
            finally { RenderTexture.active = previous; Object.DestroyImmediate(texture); }
        }

        private static void Save(Color32[] pixels, string path)
        {
            var side = (int)Math.Sqrt(pixels.Length);
            var texture = new Texture2D(side, side, TextureFormat.RGBA32, false);
            texture.SetPixels32(pixels);
            texture.Apply();
            File.WriteAllBytes(path, texture.EncodeToPNG());
            Object.DestroyImmediate(texture);
        }
    }
}
