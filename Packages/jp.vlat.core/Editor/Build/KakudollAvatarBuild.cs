using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VLat.Core.Serialization;
using VLat.Runtime;
using Object = UnityEngine.Object;

namespace VLat.Editor.Authoring
{
    /// <summary>アバターのビルド（NDMFのpass、または手動の焼き込み）で何をしたかの報告。</summary>
    [Serializable]
    internal sealed class KakudollAvatarBuildReport
    {
        public string avatar = string.Empty;
        public string platform = string.Empty;
        public string startedUtc = string.Empty;
        public string formatSupported = "0.1.0〜0.4.0";
        // 焼いた時点: "single"（1回で、元のMeshに焼く）か "resolving-optimizing"（NDMF: 最初に永続IDを書き、最適化の後の最終のMeshに焼く）。
        public string buildOrder = "single";
        public List<Entry> players = new List<Entry>();
        public List<string> removedComponents = new List<string>();
        public List<string> errors = new List<string>();
        public List<string> warnings = new List<string>();
        public string reportPath = string.Empty;

        [Serializable]
        internal sealed class Entry
        {
            public string path = string.Empty;
            public string document = string.Empty;
            public string formatVersion = string.Empty;
            public string runtime = string.Empty;
            public KakudollGpuBuildReport gpu;
            public List<string> diagnostics = new List<string>();
        }

        internal bool HasWork => players.Count != 0 || removedComponents.Count != 0 || errors.Count != 0;
    }

    /// <summary>一般Unity向けのビルドの途中の状態（NDMFではResolvingで作り、Optimizingで使う）。</summary>
    internal sealed class KakudollGenericBuildState
    {
        internal KakudollAvatarBuildReport Report;
        internal bool PersistentIds;
        internal readonly List<Plan> Plans = new List<Plan>();

        internal sealed class Plan
        {
            internal int Index;
            internal KakudollViewDependentPlayer Player;
            internal KakudollAvatarBuildReport.Entry Entry;
            internal VlatLoadResult Load;
            internal Transform Root;
            internal Transform Head;
            internal Texture[] Textures;
            internal bool Gpu;
            // 永続IDを書いたときの、meshBindingごとの最初の状態と、照合できなかったmeshBindingの理由。
            internal readonly Dictionary<int, KakudollPersistentIds.Binding> Bindings = new Dictionary<int, KakudollPersistentIds.Binding>();
            internal readonly Dictionary<int, string> Failures = new Dictionary<int, string>();
        }
    }

    /// <summary>
    /// アバターのビルド時の処理（非破壊）。元のアバター・Material・Meshは変えず、渡されたビルド用の複製（NDMFのclone）だけを変えます。
    /// 一般Unity: KakudollViewDependentPlayerごとに、CPU Runtimeのまま残すか、GPU Runtime（Compilerの生成物とKakudollGpuRenderer）に置き換えます。
    /// NDMFでは2回に分けます。最初（Resolving）に文書を読んでMeshを照合し、Meshの複製に永続IDを書きます。最後（Optimizing、
    /// Modular Avatar・Avatar Optimizerの後）に最終のMeshからIDを読み、結合・削除・並べ替えの後の頂点とslotに焼きます。
    /// VRChat: 実行時のC#を使えないため、Kakudollのコンポーネントをすべて外し、視点依存の効果を含めないことを報告します
    /// （C#なしのVRChat向けRuntimeは実機検証を待つ未実装の機能。docs/product/ROADMAP.md）。
    /// </summary>
    internal static class KakudollAvatarBuild
    {
        internal const string ReportFolder = "Library/Kakudoll/BuildReports";

        /// <summary>一般Unity向けのビルド（1回で、元のMeshに焼く。手動の焼き込み）。saveAssetは生成したTexture・Mesh・Materialを保存する関数（nullなら保存しない）。</summary>
        internal static KakudollAvatarBuildReport BuildGeneric(GameObject avatarRoot, Action<Object> saveAsset, string platform = "generic") =>
            FinishGeneric(PrepareGeneric(avatarRoot, platform, false), avatarRoot, saveAsset);

        /// <summary>
        /// 一般Unity向けのビルドの最初の段階。文書を読み、頭部とtextureを決めます。persistentIdsなら、GPU Runtimeにする文書が照合したMeshを
        /// 複製して永続IDを書き、Rendererに割り当てます（registerは元と複製の対応をNDMFに知らせる関数）。
        /// </summary>
        internal static KakudollGenericBuildState PrepareGeneric(GameObject avatarRoot, string platform, bool persistentIds,
            Action<Object, Object> register = null)
        {
            var report = NewReport(avatarRoot, platform);
            report.buildOrder = persistentIds ? "resolving-optimizing" : "single";
            var state = new KakudollGenericBuildState { Report = report, PersistentIds = persistentIds };
            var index = 0;
            foreach (var player in avatarRoot.GetComponentsInChildren<KakudollViewDependentPlayer>(true))
            {
                var entry = new KakudollAvatarBuildReport.Entry { path = PathOf(avatarRoot.transform, player.transform), document = player.DocumentPath };
                report.players.Add(entry);
                var fullPath = ResolveDocumentPath(player.DocumentPath);
                var load = fullPath == null ? null : VlatSerializer.Load(fullPath);
                if (load == null || !load.Success)
                {
                    var message = entry.path + ": 文書を読めません（" + (fullPath ?? "パスが空です") + "）" +
                        (load == null ? string.Empty : " " + string.Join(" / ", load.Diagnostics.Select(d => d.Path + " " + d.Message)));
                    report.errors.Add(message);
                    entry.runtime = "none";
                    continue;
                }
                entry.formatVersion = load.Document.Metadata.Version;
                var root = player.AvatarRootOverride != null ? player.AvatarRootOverride
                    : player.VrmInstance != null ? player.VrmInstance.transform : avatarRoot.transform;
                var head = player.HeadOverride;
                if (head == null && player.VrmInstance != null && UniVrmAdapter.TryGetHead(player.VrmInstance, out var vrmHead)) head = vrmHead;
                if (head == null)
                {
                    var animator = avatarRoot.GetComponentInChildren<Animator>();
                    if (animator != null && animator.isHuman) head = animator.GetBoneTransform(HumanBodyBones.Head);
                }
                if (head == null)
                {
                    report.errors.Add(entry.path + ": 頭部が見つかりません（PlayerのHeadを指定するか、Humanoidのアバターにしてください）。");
                    entry.runtime = "none";
                    continue;
                }
                var problems = new List<string>();
                var textures = player.Textures != null && player.Textures.Length == load.Document.Textures.Count
                    ? player.Textures : VlatAuthoringTextures.Resolve(load.Document, load.Buffers, fullPath, problems);
                entry.diagnostics.AddRange(problems);
                var plan = new KakudollGenericBuildState.Plan
                {
                    Index = index++, Player = player, Entry = entry, Load = load, Root = root, Head = head, Textures = textures,
                    Gpu = player.BuildRuntime != KakudollBuildRuntime.Cpu,
                };
                state.Plans.Add(plan);
                if (!plan.Gpu)
                {
                    entry.runtime = "cpu";
                    if (player.Textures == null || player.Textures.Length != textures.Length) player.Textures = textures;
                    entry.diagnostics.Add("CPU Runtime（KakudollViewDependentPlayer）のまま残します。");
                    continue;
                }
                if (persistentIds) WritePersistentIds(plan, register);
            }
            return state;
        }

        /// <summary>
        /// 一般Unity向けのビルドの最後の段階。GPU Runtimeにする文書を焼き、Rendererに割り当て、Playerを外します。
        /// 永続IDを書いたビルドでは、最終のMeshのIDから対応を作って焼き、残ったIDを消します。
        /// </summary>
        internal static KakudollAvatarBuildReport FinishGeneric(KakudollGenericBuildState state, GameObject avatarRoot, Action<Object> saveAsset)
        {
            var report = state.Report;
            // 対応はすべてのPlayerについて先に作る（焼くとIDのチャンネルがcompact indexで上書きされるため）。
            var placements = new Dictionary<KakudollGenericBuildState.Plan, KakudollGpuPlacement>();
            foreach (var plan in state.Plans)
            {
                if (!plan.Gpu)
                {
                    if (state.PersistentIds) CheckCpuBindings(plan, report);
                    continue;
                }
                if (!state.PersistentIds) continue;
                var document = plan.Load.Document;
                var geometry = document.KeyformGroups.Count != 0 ? document.KeyformGroups[0].MeshBinding : -1;
                var placement = KakudollPersistentIds.Place(avatarRoot, plan.Bindings, plan.Index, geometry);
                foreach (var failure in plan.Failures) placement.Failures[failure.Key] = failure.Value;
                placements[plan] = placement;
            }
            foreach (var plan in state.Plans)
            {
                if (!plan.Gpu) continue;
                var entry = plan.Entry;
                if (plan.Head == null || plan.Root == null)
                {
                    report.errors.Add(entry.path + ": 頭部かアバターのルートが、ビルドの途中で消えました（他のツールが統合・削除した可能性）。");
                    entry.runtime = "none";
                    continue;
                }
                placements.TryGetValue(plan, out var placement);
                KakudollGpuBuild build;
                try
                {
                    // 生成物をアセットとして保存する（NDMFのAssetSaver）ので、textureのCPU側の写しを残す。
                    build = KakudollGpuCompiler.Compile(plan.Root, plan.Head, plan.Load.Document, plan.Load.Buffers,
                        new KakudollGpuCompileOptions { ReleaseTextureCpuCopy = saveAsset == null }, plan.Textures, placement);
                }
                catch (Exception exception) when (exception is ArgumentException || exception is InvalidOperationException)
                {
                    report.errors.Add(entry.path + ": GPU Runtimeを作れません: " + exception.Message);
                    entry.runtime = "none";
                    continue;
                }
                entry.runtime = "gpu";
                entry.gpu = build.Report;
                KakudollGpuCompiler.Apply(build, plan.Head);
                foreach (var created in build.Created)
                {
                    if (created == null) continue;
                    created.hideFlags = HideFlags.None;
                    saveAsset?.Invoke(created);
                }
                // 差し替え画像のうち一時的なTexture（プロジェクトの外の画像・埋め込み画像）も保存する。保存したMaterialが参照するため
                // （保存しないと、保存したMaterialの差し替え画像の参照が失われていた）。
                if (saveAsset != null)
                    foreach (var texture in plan.Textures)
                        if (VlatAuthoringTextures.IsTemporary(texture))
                        {
                            texture.hideFlags = HideFlags.None;
                            saveAsset(texture);
                        }
                foreach (var u in build.Report.unsupported) report.warnings.Add(entry.path + ": " + u);
                foreach (var w in build.Report.warnings) report.warnings.Add(entry.path + ": " + w);
                if (plan.Player != null)
                {
                    report.removedComponents.Add(entry.path + ": KakudollViewDependentPlayer（GPU Runtimeに置き換え）");
                    Object.DestroyImmediate(plan.Player);
                }
            }
            if (state.PersistentIds)
                foreach (var plan in state.Plans)
                    if (plan.Gpu) KakudollPersistentIds.Clear(avatarRoot, plan.Bindings, plan.Index);
            return report;
        }

        // 文書が照合したMesh（完全一致のハッシュ）を複製してIDを書き、Rendererに割り当てる。元のMeshは変えない。
        private static void WritePersistentIds(KakudollGenericBuildState.Plan plan, Action<Object, Object> register)
        {
            var document = plan.Load.Document;
            var resolution = UniVrmAdapter.Resolve(plan.Root, document);
            var geometry = document.KeyformGroups.Count != 0 ? document.KeyformGroups[0].MeshBinding : -1;
            for (var b = 0; b < document.Metadata.TargetAvatar.MeshBindings.Count; b++)
            {
                var resolved = resolution[b];
                if (!resolved.IsSuccess)
                {
                    plan.Failures[b] = resolved.Message;
                    continue;
                }
                var original = resolved.Mesh;
                var binding = new KakudollPersistentIds.Binding { Index = b, Renderer = resolved.Renderer, Mesh = original };
                KakudollPersistentIds.IndexSlots(original, binding);
                // slotの数はRendererのMaterialの数（元のCompilerと同じ。subMeshより多いMaterialは最後のsubMeshを重ねて描く）。
                binding.SlotCount = resolved.Renderer.sharedMaterials.Length;
                if (b == geometry && resolved.Renderer is SkinnedMeshRenderer skinned)
                {
                    binding.Positions = original.vertices;
                    binding.HeadBindpose = KakudollGpuCompiler.HeadBindpose(skinned, plan.Head);
                }
                var copy = KakudollPersistentIds.Write(original, b, plan.Index, out binding.Channel);
                if (copy != null)
                {
                    KakudollPersistentIds.SetMesh(resolved.Renderer, copy);
                    binding.Mesh = copy;
                    register?.Invoke(original, copy);
                }
                else plan.Entry.diagnostics.Add("mesh " + b + ": UV4〜UV7が空いていないため永続IDを書けません。ビルドの途中でこのMeshが変わると焼けません。");
                plan.Bindings[b] = binding;
            }
        }

        // CPU Runtimeは実行時に文書のハッシュでMeshを照合するので、最適化でMeshが変わると効かない。最終のアバターで照合し直して報告する。
        private static void CheckCpuBindings(KakudollGenericBuildState.Plan plan, KakudollAvatarBuildReport report)
        {
            if (plan.Root == null) return;
            var resolution = UniVrmAdapter.Resolve(plan.Root, plan.Load.Document);
            var failed = new List<int>();
            for (var b = 0; b < plan.Load.Document.Metadata.TargetAvatar.MeshBindings.Count; b++)
                if (!resolution[b].IsSuccess) failed.Add(b);
            if (failed.Count != 0)
                report.warnings.Add(plan.Entry.path + ": CPU Runtimeの文書の mesh " + string.Join(", ", failed) +
                    " が、ビルドの後のアバターで照合できません（Modular Avatar・Avatar Optimizerなどが結合・削除したMeshは実行時に見つかりません）。GPU Runtimeにすると最終のMeshに焼けます。");
        }

        /// <summary>
        /// VRChat向けのビルド。Kakudollの実行時コンポーネント（C#）をすべて外します。C#なしのVRChat向けRuntimeは未実装のため、
        /// 視点依存の効果はこのビルドに含まれません（元のアバターの見た目のままアップロードされます）。
        /// </summary>
        internal static KakudollAvatarBuildReport StripForVRChat(GameObject avatarRoot, string platform = "vrchat")
        {
            var report = NewReport(avatarRoot, platform);
            var assembly = typeof(KakudollViewDependentPlayer).Assembly;
            foreach (var component in avatarRoot.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (component == null || component.GetType().Assembly != assembly) continue;
                report.removedComponents.Add(PathOf(avatarRoot.transform, component.transform) + ": " + component.GetType().Name);
                Object.DestroyImmediate(component);
            }
            if (report.removedComponents.Count != 0)
                report.warnings.Add("VRChat向けのKakudoll Runtime（実行時のC#を使わない方式）は、VRChatクライアントでの検証が終わっていないため未実装です。" +
                    "Kakudollのコンポーネントを外したので、このビルドには視点依存の形状・外観は含まれません。");
            return report;
        }

        /// <summary>報告をJSONで書き、パスを返します（プロジェクトのLibrary配下。リポジトリには入りません）。</summary>
        internal static string WriteReport(KakudollAvatarBuildReport report)
        {
            Directory.CreateDirectory(ReportFolder);
            var name = Sanitize(report.avatar) + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".json";
            var path = Path.Combine(ReportFolder, name);
            report.reportPath = path.Replace('\\', '/');
            File.WriteAllText(path, JsonUtility.ToJson(report, true));
            return report.reportPath;
        }

        /// <summary>Playerの文書のパスを絶対パスにします（絶対、Assets/・Packages/から始まるプロジェクトのパス、StreamingAssetsからの相対）。</summary>
        internal static string ResolveDocumentPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            if (Path.IsPathRooted(path)) return path;
            if (path.StartsWith("Assets/", StringComparison.Ordinal) || path.StartsWith("Packages/", StringComparison.Ordinal)) return Path.GetFullPath(path);
            return Path.Combine(Application.streamingAssetsPath, path);
        }

        private static KakudollAvatarBuildReport NewReport(GameObject avatarRoot, string platform) => new KakudollAvatarBuildReport
        {
            avatar = avatarRoot != null ? avatarRoot.name : string.Empty, platform = platform, startedUtc = DateTime.UtcNow.ToString("o"),
        };

        private static string PathOf(Transform root, Transform target)
        {
            var parts = new List<string>();
            for (var t = target; t != null && t != root; t = t.parent) parts.Insert(0, t.name);
            return parts.Count == 0 ? root.name : string.Join("/", parts);
        }

        private static string Sanitize(string name)
        {
            var chars = (string.IsNullOrEmpty(name) ? "avatar" : name).ToCharArray();
            for (var i = 0; i < chars.Length; i++) if (!char.IsLetterOrDigit(chars[i]) && chars[i] != '-' && chars[i] != '_') chars[i] = '_';
            return new string(chars);
        }
    }
}
