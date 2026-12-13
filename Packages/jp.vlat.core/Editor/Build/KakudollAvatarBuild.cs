using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VLat.Core.Serialization;
using VLat.Core.Validation;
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
        public string formatSupported = VlatValidator.SupportedVersion + "〜" + VlatValidator.ExtensibleVersion;
        // 焼いた時点: "single"（1回で、元のMeshに焼く）か "resolving-optimizing"（NDMF: 最初に永続IDを書き、最適化の後の最終のMeshに焼く）。
        public string buildOrder = "single";
        // 経路: "generic"（一般Unity）、"vrchat-static"（VRChat向けの静的経路。rootBone = 頭部、実行時のC#なし）、"vrchat-strip"（効果を含めない）。
        public string route = "generic";
        public List<Entry> players = new List<Entry>();
        public List<string> removedComponents = new List<string>();
        // 静的経路で頭部の下に作ったrootBone（Kakudoll Head Frame）と、Head Chop・PhysBoneの設定。
        public List<string> headFrames = new List<string>();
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
        // VRChat向けの静的経路（rootBoneを頭部にし、実行時のC#を残さない）。
        internal bool StaticHead;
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
    /// VRChat（PC）: 静的経路で焼きます。GPU Runtimeと同じ生成物を、実行時のC#なしで動く設定（Materialの _KdHeadSource = 1、対象のRendererの
    /// rootBone = 頭部、形状はS1）で割り当て、Kakudollのコンポーネントをすべて外します（VRChatクライアントでの製品のビルドの確認は未実施）。
    /// VRChat（Android・iOS）: 独自のShaderを使えないため、Kakudollのコンポーネントを外し、視点依存の効果を含めないことを報告します。
    /// </summary>
    internal static class KakudollAvatarBuild
    {
        internal const string ReportFolder = "Library/Kakudoll/BuildReports";

        /// <summary>一般Unity向けのビルド（1回で、元のMeshに焼く。手動の焼き込み）。saveAssetは生成したTexture・Mesh・Materialを保存する関数（nullなら保存しない）。</summary>
        internal static KakudollAvatarBuildReport BuildGeneric(GameObject avatarRoot, Action<Object> saveAsset, string platform = "generic") =>
            FinishGeneric(PrepareGeneric(avatarRoot, platform, false), avatarRoot, saveAsset);

        /// <summary>VRChat向けの静的経路のビルド（1回で、元のMeshに焼く。試験と手動の焼き込み）。NDMFのビルドは <see cref="PrepareVRChat"/> と <see cref="FinishVRChat"/>。</summary>
        internal static KakudollAvatarBuildReport BuildVRChat(GameObject avatarRoot, Action<Object> saveAsset, string platform = "vrchat") =>
            FinishVRChat(Prepare(avatarRoot, platform, false, null, true), avatarRoot, saveAsset);

        /// <summary>
        /// VRChat向けの静的経路の最初の段階（NDMFのResolving）。<see cref="PrepareGeneric"/>と同じく文書を読み、Meshの複製に永続IDを書きます。
        /// VRChatでは実行時のC#（CPU Runtime）を使えないため、PlayerのBuildRuntimeがCpuでもGPU Runtimeの静的経路で焼きます（診断に書く）。
        /// </summary>
        internal static KakudollGenericBuildState PrepareVRChat(GameObject avatarRoot, string platform, Action<Object, Object> register = null) =>
            Prepare(avatarRoot, platform, true, register, true);

        /// <summary>
        /// VRChat向けの静的経路の最後の段階（NDMFのOptimizing、Modular Avatar・Avatar Optimizerの後）。最終のMeshに焼き、対象のRendererの
        /// rootBoneを頭部の子の Kakudoll Head Frame（頭部と同じ位置・回転、VRCHeadChopでHead Chopから外す。<see cref="KakudollStaticHeadFrame"/>）にして、
        /// Kakudollのコンポーネントをすべて外します（実行時のC#を残さない）。
        /// </summary>
        internal static KakudollAvatarBuildReport FinishVRChat(KakudollGenericBuildState state, GameObject avatarRoot, Action<Object> saveAsset)
        {
            if (!state.StaticHead) throw new ArgumentException("PrepareVRChat で作った状態が必要です。");
            var report = FinishGeneric(state, avatarRoot, saveAsset);
            RemoveKakudollComponents(avatarRoot, report, "VRChatでは実行時のC#を使えないため外す");
            return report;
        }

        /// <summary>ビルド先がAndroid・iOS（VRChatのQuest・スマートフォン）か。これらのアバターは独自のShaderを使えないため、静的経路でも効果を含められません。</summary>
        internal static bool IsMobileTarget(BuildTarget target) => target == BuildTarget.Android || target == BuildTarget.iOS;

        /// <summary>いまのビルド先がAndroid・iOSか（<see cref="IsMobileTarget"/>）。</summary>
        internal static bool BuildsForMobile() => IsMobileTarget(EditorUserBuildSettings.activeBuildTarget);

        /// <summary>
        /// 一般Unity向けのビルドの最初の段階。文書を読み、頭部とtextureを決めます。persistentIdsなら、GPU Runtimeにする文書が照合したMeshを
        /// 複製して永続IDを書き、Rendererに割り当てます（registerは元と複製の対応をNDMFに知らせる関数）。
        /// </summary>
        internal static KakudollGenericBuildState PrepareGeneric(GameObject avatarRoot, string platform, bool persistentIds,
            Action<Object, Object> register = null) => Prepare(avatarRoot, platform, persistentIds, register, false);

        private static KakudollGenericBuildState Prepare(GameObject avatarRoot, string platform, bool persistentIds,
            Action<Object, Object> register, bool vrchat)
        {
            var report = NewReport(avatarRoot, platform);
            report.buildOrder = persistentIds ? "resolving-optimizing" : "single";
            report.route = vrchat ? "vrchat-static" : "generic";
            var state = new KakudollGenericBuildState { Report = report, PersistentIds = persistentIds, StaticHead = vrchat };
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
                var plan = new KakudollGenericBuildState.Plan
                {
                    Index = index++, Player = player, Entry = entry, Load = load, Root = root, Head = head,
                    Gpu = vrchat || player.BuildRuntime != KakudollBuildRuntime.Cpu,
                };
                if (!ValidateTargets(avatarRoot.transform, plan, report)) continue;
                var problems = new List<string>();
                var textures = player.Textures != null && player.Textures.Length == load.Document.Textures.Count
                    ? player.Textures : VlatAuthoringTextures.Resolve(load.Document, load.Buffers, fullPath, problems);
                entry.diagnostics.AddRange(problems);
                plan.Textures = textures;
                state.Plans.Add(plan);
                if (vrchat && player.BuildRuntime == KakudollBuildRuntime.Cpu)
                    entry.diagnostics.Add("VRChatでは実行時のC#（CPU Runtime）を使えないため、GPU Runtimeの静的経路で焼きます。");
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

        // 永続 ID の書き込み前と、他のプラグインが階層を組み替えた後の両方で確認する。
        // Player の Start は VRM の指定も使うため、失敗時は複製内に残った Player の自動実行も止める。
        private static bool ValidateTargets(Transform avatar, KakudollGenericBuildState.Plan plan, KakudollAvatarBuildReport report)
        {
            var player = plan.Player;
            var inside = player != null && player.transform.IsChildOf(avatar);
            string error;
            if (player != null && !inside) error = "Player がビルド対象のアバターの外に移動しました。";
            else if (plan.Root == null || !plan.Root.IsChildOf(avatar) ||
                     (inside && player.AvatarRootOverride != null && !player.AvatarRootOverride.IsChildOf(avatar)))
                error = "アバターのルートが消えたか、ビルド対象の外にあります。";
            else if (plan.Head == null) error = "頭部が見つかりません（PlayerのHeadを指定するか、Humanoidのアバターにしてください）。";
            else if (!plan.Head.IsChildOf(avatar) ||
                     (inside && player.HeadOverride != null && !player.HeadOverride.IsChildOf(avatar)))
                error = "頭部がビルド対象のアバターの外にあります。";
            else if (inside && player.VrmInstance != null && !player.VrmInstance.transform.IsChildOf(avatar))
                error = "VRM がビルド対象のアバターの外にあります。";
            else return true;

            report.errors.Add(plan.Entry.path + ": " + error);
            plan.Entry.runtime = "none";
            if (inside) player.enabled = false;
            return false;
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
            // 静的経路のrootBone（頭部ごとに1つ。Head Chopで縮まない頭部の子）。
            var frames = new Dictionary<Transform, Transform>();
            foreach (var plan in state.Plans)
            {
                if (!ValidateTargets(avatarRoot.transform, plan, report)) continue;
                if (!plan.Gpu)
                {
                    if (state.PersistentIds) CheckCpuBindings(plan, report);
                    continue;
                }
                if (!state.PersistentIds)
                {
                    placements[plan] = null;
                    continue;
                }
                var document = plan.Load.Document;
                var geometry = document.KeyformGroups.Count != 0 ? document.KeyformGroups[0].MeshBinding : -1;
                var placement = KakudollPersistentIds.Place(avatarRoot, plan.Bindings, plan.Index, geometry);
                foreach (var failure in plan.Failures) placement.Failures[failure.Key] = failure.Value;
                placements[plan] = placement;
            }
            foreach (var plan in state.Plans)
            {
                if (!placements.TryGetValue(plan, out var placement)) continue;
                var entry = plan.Entry;
                KakudollGpuBuild build;
                try
                {
                    // 生成物をアセットとして保存する（NDMFのAssetSaver）ので、textureのCPU側の写しを残す。
                    var options = new KakudollGpuCompileOptions { ReleaseTextureCpuCopy = saveAsset == null };
                    var dynamicBones = 0;
                    if (state.StaticHead)
                    {
                        // 静的経路: 頭部の行列は描画のObject行列（rootBone = 頭部）。PhysBone・Constraintが動かすBoneの頂点は頭部剛体にしない。
                        options.HeadSource = KakudollHeadSource.ObjectMatrix;
                        options.IsDynamicBone = KakudollDynamicBones.Predicate(avatarRoot.transform, out dynamicBones);
                    }
                    build = KakudollGpuCompiler.Compile(plan.Root, plan.Head, plan.Load.Document, plan.Load.Buffers, options, plan.Textures, placement);
                    build.Report.dynamicBones = dynamicBones;
                }
                catch (Exception exception) when (exception is ArgumentException || exception is InvalidOperationException)
                {
                    report.errors.Add(entry.path + ": GPU Runtimeを作れません: " + exception.Message);
                    entry.runtime = "none";
                    continue;
                }
                entry.runtime = state.StaticHead ? "gpu-static" : "gpu";
                entry.gpu = build.Report;
                if (state.StaticHead)
                {
                    Transform frame = null;
                    if (build.Materials.Keys.Any(r => r is SkinnedMeshRenderer) && !frames.TryGetValue(plan.Head, out frame))
                        frames[plan.Head] = frame = KakudollStaticHeadFrame.Create(avatarRoot.transform, plan.Head, report.headFrames, report.warnings);
                    KakudollGpuCompiler.ApplyStatic(build, plan.Head, frame);
                }
                else KakudollGpuCompiler.Apply(build, plan.Head);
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
                    report.removedComponents.Add(entry.path + (state.StaticHead
                        ? ": KakudollViewDependentPlayer（GPU Runtimeの静的経路に置き換え）" : ": KakudollViewDependentPlayer（GPU Runtimeに置き換え）"));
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
        /// VRChatのAndroid・iOS（Quest・スマートフォン）向けのビルド。これらのアバターは独自のShaderを使えないため、Kakudollの実行時コンポーネント（C#）を
        /// すべて外し、視点依存の効果を含めません（元のアバターの見た目のままアップロードされます）。PC向けは <see cref="PrepareVRChat"/> の静的経路。
        /// </summary>
        internal static KakudollAvatarBuildReport StripForVRChat(GameObject avatarRoot, string platform = "vrchat")
        {
            var report = NewReport(avatarRoot, platform);
            report.route = "vrchat-strip";
            RemoveKakudollComponents(avatarRoot, report, null);
            if (report.removedComponents.Count != 0)
                report.warnings.Add("VRChatのAndroid・iOS向けのアバターは独自のShaderを使えないため、Kakudollのコンポーネントを外しました。" +
                    "このビルドには視点依存の形状・外観は含まれません（PC向けのビルドでは静的経路で含めます）。");
            return report;
        }

        // Kakudollの実行時コンポーネント（VLat.Runtimeのアセンブリの部品）をすべて外す。
        private static void RemoveKakudollComponents(GameObject avatarRoot, KakudollAvatarBuildReport report, string reason)
        {
            var assembly = typeof(KakudollViewDependentPlayer).Assembly;
            foreach (var component in avatarRoot.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (component == null || component.GetType().Assembly != assembly) continue;
                report.removedComponents.Add(PathOf(avatarRoot.transform, component.transform) + ": " + component.GetType().Name +
                    (reason != null ? "（" + reason + "）" : string.Empty));
                Object.DestroyImmediate(component);
            }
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
