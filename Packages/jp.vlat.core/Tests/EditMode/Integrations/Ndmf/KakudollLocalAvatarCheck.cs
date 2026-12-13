#if KAKUDOLL_AVATARS_SDK
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using nadena.dev.ndmf;
using nadena.dev.ndmf.platform;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using VLat.Core.Evaluation;
using VLat.Core.Model;
using VLat.Core.Serialization;
using VLat.Editor.Authoring;
using VLat.Runtime;
using VLat.Tests.Edit;

namespace VLat.Tests.Ndmf
{
    /// <summary>
    /// ローカルでのみ使う実アバターの PC 検証。専用の複製プロジェクトで明示した Prefab から
    /// A（元の状態）、B（頭部）、C（動くボーン）、D（境界の補正を弱めた C）のシーンを作る。SDK の送信処理は呼ばない。
    /// </summary>
    public static class KakudollLocalAvatarCheck
    {
        /// <summary>Unity の -executeMethod 用。通常のテストではユーザーのアセットを検索しない。</summary>
        public static void Run()
        {
            if (!Application.isBatchMode || EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64)
                throw new InvalidOperationException("専用の Windows PC 向けプロジェクトで -batchmode を指定してください。");
            if (!KakudollLilToonVariants.IsInstalled() || !KakudollLilToonVariants.LilToonAvailable)
                throw new InvalidOperationException("先に lilToon と Kakudoll の拡張 Shader を準備してください。");

            var args = Environment.GetCommandLineArgs();
            var name = Option(args, "-kdRun");
            var paths = Option(args, "-kdPrefabs").Split(';');
            var cases = Cases(args.Contains("-kdCases") ? Option(args, "-kdCases") : "ABCD");
            var folder = OutputFolder(name);
            if (Directory.Exists(folder) || File.Exists(folder) || File.Exists(folder + ".meta"))
                throw new IOException("既存の検証結果を上書きしません。別の -kdRun を指定してください。");
            var sources = paths.Select(LoadPrefab).ToArray();
            Directory.CreateDirectory(folder);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            var failures = new List<string>();
            for (int i = 0; i < sources.Length; ++i)
            {
                foreach (char variant in cases)
                {
                    var id = $"{i + 1:D2}-{variant}";
                    try
                    {
                        Validate(sources[i], folder + "/" + id, variant);
                        Debug.Log($"[Local-Avatar] {id} PASS");
                    }
                    catch (Exception e)
                    {
                        failures.Add(id);
                        Debug.LogError($"[Local-Avatar] {id} FAIL {e}");
                    }
                }
            }
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            if (failures.Count != 0) throw new InvalidOperationException("検証失敗 " + string.Join(", ", failures));
        }

        private static string Option(string[] args, string key)
        {
            int index = Array.IndexOf(args, key);
            if (index < 0 || index + 1 == args.Length || string.IsNullOrWhiteSpace(args[index + 1]))
                throw new ArgumentException(key + " が必要です。");
            return args[index + 1];
        }

        internal static string OutputFolder(string name)
        {
            if (!Regex.IsMatch(name, @"\A[A-Za-z0-9_-]{1,32}\z")) throw new ArgumentException("-kdRun は英数字、-、_ のみです。");
            return "Assets/KakudollLocal/Run-" + name;
        }

        internal static string Cases(string value)
        {
            if (value.Length == 0 || value.Any(c => !"ABCD".Contains(c)) || value.Distinct().Count() != value.Length)
                throw new ArgumentException("-kdCases は ABCD の中から重複なく指定してください。");
            return value;
        }

        private static GameObject LoadPrefab(string path)
        {
            if (!path.StartsWith("Assets/", StringComparison.Ordinal) || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)
                || path.Contains('\\') || path.Split('/').Any(p => p == ".." || p == "." || p.Length == 0))
                throw new ArgumentException("Assets 内の Prefab を指定してください。");
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null || prefab.GetComponent<Animator>()?.isHuman != true ||
                prefab.GetComponentInChildren<KakudollViewDependentPlayer>(true) != null)
                throw new ArgumentException("Player を付けていない Humanoid の Prefab が必要です。");
            return prefab;
        }

        private static void Validate(GameObject prefab, string path, char variant)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var avatar = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            var scripts = avatar.GetComponentsInChildren<MonoBehaviour>(true);
            Assert.That(scripts.Any(s => s == null), Is.False, "Missing Script");
            foreach (var component in scripts.Where(s => s.GetType().Name == "PipelineManager"))
            {
                using var pipeline = new SerializedObject(component);
                var id = pipeline.FindProperty("blueprintId");
                if (id == null || !string.IsNullOrEmpty(id.stringValue))
                    throw new InvalidOperationException("Blueprint ID がないローカル確認用の複製を指定してください。");
            }

            var head = avatar.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
            var camera = CreatePreview(head);
            (float[] mask, string hash) expected = default;
            var moving = variant == 'C' || variant == 'D';
            if (variant != 'A')
            {
                var file = path + ".vlat.json";
                expected = CreateDocument(avatar, head, moving, variant == 'D', file);
                var player = avatar.AddComponent<KakudollViewDependentPlayer>();
                player.ConfigureLoadOnStart(avatar.transform, head, camera, file);
                player.BuildRuntime = KakudollBuildRuntime.Gpu;
            }
            Assert.That(EditorSceneManager.SaveScene(scene, path + ".unity"), Is.True);
            var roots = EditorSceneManager.OpenScene(path + ".unity", OpenSceneMode.Single).GetRootGameObjects();
            var saved = roots.Single(g => g.GetComponent<Animator>() != null);
            // 数値試験は独自の光源を使う。保存したシーンにはプレビュー用の光源を残す。
            roots.Single(g => g.GetComponent<Light>() != null).GetComponent<Light>().enabled = false;
            var platform = PlatformRegistry.GetPrimaryPlatformForAvatar(saved);
            Assert.That(platform?.QualifiedName, Is.EqualTo(WellKnownPlatforms.VRChatAvatar30));
            var before = new HashSet<string>(Reports());
            GameObject clone = null;
            var errors = ErrorReport.CaptureErrors(() => clone = AvatarProcessor.ManualProcessAvatar(saved, platform));
            var fatal = errors.Where(e => e.TheError.Severity >= ErrorSeverity.Error).Select(e => e.TheError.ToMessage()).ToArray();
            Assert.That(fatal, Is.Empty, string.Join("\n", fatal));
            Assert.That(clone, Is.Not.Null);
            Assert.That(clone.GetComponentsInChildren<MonoBehaviour>(true).Any(s => s != null &&
                s.GetType().Assembly == typeof(KakudollViewDependentPlayer).Assembly), Is.False);
            var reports = Reports().Except(before).ToArray();
            if (variant == 'A')
            {
                Assert.That(reports, Is.Empty);
                return;
            }
            var report = JsonUtility.FromJson<KakudollAvatarBuildReport>(File.ReadAllText(reports.Single()));
            Assert.That(report.errors, Is.Empty, string.Join("\n", report.errors));
            Assert.That(report.route, Is.EqualTo("vrchat-static"));
            var entry = report.players.Single();
            Assert.That(entry.runtime, Is.EqualTo("gpu-static"));
            var gpu = entry.gpu;
            Assert.That(gpu.unsupported, Is.Empty, string.Join("\n", gpu.unsupported));
            Assert.That(gpu.headSource, Is.EqualTo("object-matrix"));
            Assert.That(gpu.geometryMethod, Is.EqualTo("normal-length"));
            Assert.That(gpu.placement, Is.EqualTo("persistent-id"));
            Assert.That(gpu.idTaggedVertices, Is.GreaterThan(0).And.EqualTo(gpu.idResolvedVertices));
            Assert.That(gpu.removedKeyformVertices, Is.Zero);
            Assert.That(gpu.affectedVertices, Is.GreaterThan(0).And.EqualTo(gpu.keyformVertices));
            if (moving) Assert.That(gpu.localFrameVertices, Is.EqualTo(gpu.affectedVertices));
            clone.transform.SetPositionAndRotation(saved.transform.position, saved.transform.rotation);
            LocalAvatarGpuCheck.Measure(clone, moving, expected.mask, expected.hash);
        }

        private static string[] Reports() => Directory.Exists(KakudollAvatarBuild.ReportFolder)
            ? Directory.GetFiles(KakudollAvatarBuild.ReportFolder, "*.json") : Array.Empty<string>();

        // アバターの外に置く。再生中に親の Y を回すだけで正面と左右の比較ができる。
        private static Camera CreatePreview(Transform head)
        {
            var pivot = new GameObject("Kakudoll View").transform;
            pivot.SetPositionAndRotation(head.position, head.rotation * Quaternion.Euler(0, 60, 0));
            var camera = new GameObject("Main Camera") { tag = "MainCamera" }.AddComponent<Camera>();
            camera.transform.SetParent(pivot, false);
            camera.transform.localPosition = Vector3.forward * .8f;
            camera.transform.localRotation = Quaternion.Euler(0, 180, 0);
            camera.nearClipPlane = .01f;
            camera.fieldOfView = 42;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.gray;
            camera.gameObject.AddComponent<AudioListener>();
            var light = new GameObject("Preview Light").AddComponent<Light>();
            light.type = LightType.Directional;
            light.transform.rotation = Quaternion.Euler(30, 160, 0);
            return camera;
        }

        // 固有の名前に依存せず、B は Head に固定した顔、C は Head 以下で揺れる部分を優先する。
        private static (float[] mask, string hash) CreateDocument(GameObject avatar, Transform head, bool moving, bool falloff, string file)
        {
            var dynamicBones = KakudollDynamicBones.Find(avatar.transform);
            var candidates = avatar.GetComponentsInChildren<SkinnedMeshRenderer>()
                .Where(r => r.enabled && r.sharedMesh != null && (moving || r.sharedMesh.blendShapeCount > 0))
                .Select(r => (renderer: r, mask: Mask(r, head, dynamicBones, moving)))
                .OrderByDescending(c => c.mask.Sum());
            var (renderer, mask) = candidates.FirstOrDefault();
            if (renderer == null || !mask.Any(w => w > 0))
                throw new InvalidOperationException(moving ? "Head 以下の動くボーンに対応する頂点がありません。" : "Head 固定の表情付きの顔を選択できません。");
            var mesh = renderer.sharedMesh;
            var materials = renderer.sharedMaterials.Select((m, i) => new VlatMaterialSlot(i, m.name, m.shader.name)).ToArray();
            var binding = new MeshBinding(UniVrmAdapter.GetRelativeHierarchyPath(avatar.transform, renderer.transform),
                mesh.name, mesh.vertexCount, PositionHashUtility.Calculate(mesh), materials);
            var slot = Enumerable.Range(0, mesh.subMeshCount).OrderByDescending(s => mesh.GetIndices(s).Sum(i => mask[i])).First();
            // C と D の Renderer、slot、頂点集合はそろえ、混合部分の編集量だけを変える。製品の差分には適用しない。
            if (falloff)
                for (var i = 0; i < mask.Length; ++i) mask[i] *= mask[i];
            var offset = renderer.transform.InverseTransformVector(head.forward * 0.012f);
            Float3[] Delta(float scale) => mask.Select(w => new Float3(w * scale * offset.x, w * scale * offset.y, w * scale * offset.z)).ToArray();
            var zero = new Float3[mesh.vertexCount];
            var built = KeyformDocumentBuilder.CreateView(binding, VlatBlendShapeKeyformImporter.CalculateTopologyHash(mesh),
                new double[] { 0, 60, 0, 60, 0, 60 }, new double?[] { -25, -25, 0, 0, 25, 25 },
                new[] { zero, Delta(.5f), zero, Delta(1), zero, Delta(1.25f) }, null,
                -15, 120, -60, 60, Path.GetFileNameWithoutExtension(file) + ".bin");
            Assert.That(built.Success, Is.True, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
            var d = built.Document;
            var g = d.KeyformGroups.Single();
            var group = new KeyformGroup(g.Id, g.MeshBinding, g.TopologyHash, g.CoordinateSpace, ViewInterpolations.YawPitchLinear,
                g.SupportStart, g.SupportEnd, g.Keys, g.PitchSupportStart, g.PitchSupportEnd);
            var track = new AppearanceTrack("tint", null, AppearanceTrackKinds.Color, true, new AppearanceTarget(0, slot),
                "_Color", AppearanceBlendModes.Multiply, ViewInterpolations.Yaw, -120, 0,
                new[] { new AppearanceKey(-60, new double[] { .45, .85, 1, 1 }) });
            var metadata = new VlatMetadata("0.5.0", "Kakudoll", new TargetAvatar("Local", null, new[] { binding }));
            var document = new VlatDocument(metadata, d.Buffers, d.BufferViews, d.Textures, d.AngleBands, d.Layers,
                new[] { group }, new[] { track });
            var saved = VlatSerializer.Save(Path.GetFullPath(file), document, built.Buffers);
            Assert.That(saved.Success, Is.True, string.Join("\n", saved.Diagnostics.Select(x => x.Message)));
            return (mask, binding.PositionHash);
        }

        private static float[] Mask(SkinnedMeshRenderer renderer, Transform head, HashSet<Transform> dynamicBones, bool moving)
        {
            var mesh = renderer.sharedMesh;
            var bones = renderer.bones;
            var weights = mesh.boneWeights;
            var result = new float[mesh.vertexCount];
            var vertices = mesh.vertices;
            var matrix = head.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
            var front = 0f;
            for (int i = 0; i < weights.Length; ++i)
            {
                var w = weights[i];
                var bone = bones[w.boneIndex0];
                if (moving)
                {
                    if (bone != null && bone.IsChildOf(head) && dynamicBones.Contains(bone)) result[i] = w.weight0;
                }
                else if (bone == head && w.weight0 >= .99999f)
                {
                    result[i] = Mathf.Max(0, matrix.MultiplyPoint3x4(vertices[i]).z);
                    front = Mathf.Max(result[i], front);
                }
            }
            if (!moving && front > 0)
                for (int i = 0; i < result.Length; ++i) result[i] = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.45f * front, front, result[i]));
            return result;
        }
    }

    /// <summary>実在のアセットがない通常の試験環境でも出力先とケース選択の制約を確認する。</summary>
    public sealed class KakudollLocalAvatarCheckTests
    {
        [TestCase("../Assets")]
        [TestCase(@"a\b")]
        [TestCase("a/b")]
        [TestCase("")]
        [TestCase("a\n")]
        public void RejectsUnsafeOutputName(string value) =>
            Assert.Throws<ArgumentException>(() => KakudollLocalAvatarCheck.OutputFolder(value));

        [Test]
        public void KeepsCasesDistinctAndInsideOutputFolder()
        {
            Assert.That(KakudollLocalAvatarCheck.OutputFolder("abc_1-2"), Is.EqualTo("Assets/KakudollLocal/Run-abc_1-2"));
            Assert.That(KakudollLocalAvatarCheck.Cases("ABD"), Is.EqualTo("ABD"));
            foreach (var value in new[] { "", "ABBA", "X", "a" })
                Assert.Throws<ArgumentException>(() => KakudollLocalAvatarCheck.Cases(value));
        }
    }
}
#endif
