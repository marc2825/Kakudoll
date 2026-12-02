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

    /// <summary>
    /// アバターのビルド時の処理（非破壊）。元のアバター・Material・Meshは変えず、渡されたビルド用の複製（NDMFのclone）だけを変えます。
    /// 一般Unity: KakudollViewDependentPlayerごとに、CPU Runtimeのまま残すか、GPU Runtime（Compilerの生成物とKakudollGpuRenderer）に置き換えます。
    /// VRChat: 実行時のC#を使えないため、Kakudollのコンポーネントをすべて外し、視点依存の効果を含めないことを報告します
    /// （C#なしのVRChat向けRuntimeは実機検証を待つ未実装の機能。docs/product/ROADMAP.md）。
    /// </summary>
    internal static class KakudollAvatarBuild
    {
        internal const string ReportFolder = "Library/Kakudoll/BuildReports";

        /// <summary>一般Unity向けのビルド。saveAssetは生成したTexture・Mesh・Materialを保存する関数（NDMFのAssetSaver。nullなら保存しない）。</summary>
        internal static KakudollAvatarBuildReport BuildGeneric(GameObject avatarRoot, Action<Object> saveAsset, string platform = "generic")
        {
            var report = NewReport(avatarRoot, platform);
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
                if (player.BuildRuntime == KakudollBuildRuntime.Cpu)
                {
                    entry.runtime = "cpu";
                    if (player.Textures == null || player.Textures.Length != textures.Length) player.Textures = textures;
                    entry.diagnostics.Add("CPU Runtime（KakudollViewDependentPlayer）のまま残します。");
                    continue;
                }
                KakudollGpuBuild build;
                try
                {
                    build = KakudollGpuCompiler.Compile(root, head, load.Document, load.Buffers, null, textures);
                }
                catch (Exception exception) when (exception is ArgumentException || exception is InvalidOperationException)
                {
                    report.errors.Add(entry.path + ": GPU Runtimeを作れません: " + exception.Message);
                    entry.runtime = "none";
                    continue;
                }
                entry.runtime = "gpu";
                entry.gpu = build.Report;
                KakudollGpuCompiler.Apply(build, head);
                foreach (var created in build.Created)
                {
                    if (created == null) continue;
                    created.hideFlags = HideFlags.None;
                    saveAsset?.Invoke(created);
                }
                // 差し替え画像のうち一時的なTexture（プロジェクトの外の画像・埋め込み画像）も保存する。保存したMaterialが参照するため
                // （保存しないと、保存したMaterialの差し替え画像の参照が失われていた）。
                if (saveAsset != null)
                    foreach (var texture in textures)
                        if (VlatAuthoringTextures.IsTemporary(texture))
                        {
                            texture.hideFlags = HideFlags.None;
                            saveAsset(texture);
                        }
                foreach (var u in build.Report.unsupported) report.warnings.Add(entry.path + ": " + u);
                foreach (var w in build.Report.warnings) report.warnings.Add(entry.path + ": " + w);
                report.removedComponents.Add(entry.path + ": KakudollViewDependentPlayer（GPU Runtimeに置き換え）");
                Object.DestroyImmediate(player);
            }
            return report;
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
