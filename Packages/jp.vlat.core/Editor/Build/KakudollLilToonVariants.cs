using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;
using VLat.Runtime;

namespace VLat.Editor.Authoring
{
    /// <summary>
    /// lilToonの拡張Shader（Kakudoll/lilToon、lilToon公式のカスタムShader機構）の準備と、元のlilToonのShaderに対応する拡張版の検索です。
    /// lilToonへの参照（asmdef）は持たず、Shader名とアセットのパスだけを使います。lilToonがない環境では何もしません。
    /// </summary>
    internal static class KakudollLilToonVariants
    {
        /// <summary>拡張Shaderを写す先（lilToonの取り込み処理がファイルとして読めるAssets内）。</summary>
        internal const string Destination = "Assets/Kakudoll/lilToon";

        /// <summary>パッケージ内のソース（Unityが読み込まない「~」のフォルダ）。</summary>
        internal const string SourceAssetPath = "Packages/jp.vlat.core/Runtime/Shaders/lilToon~";

        /// <summary>写した内容の指紋を書くファイル（ソースが変わったら写し直す）。</summary>
        internal const string StampFile = "kakudoll-liltoon.stamp";

        /// <summary>動作を確かめたlilToonの版。これ以外は「未検証」として報告します。</summary>
        internal static readonly string[] VerifiedVersions = { "2.3.4" };

        /// <summary>lilToonの元のShader（Kakudollの拡張版ではない）かどうか。</summary>
        internal static bool IsLilToon(Shader shader) =>
            shader != null && KakudollShaderProfiles.IsLilToonName(shader.name) && !IsVariant(shader);

        /// <summary>Kakudollの拡張版かどうか。</summary>
        internal static bool IsVariant(Shader shader)
        {
            var name = shader != null ? shader.name : string.Empty;
            return name.StartsWith(KakudollShaderProfiles.LilToonKakudollPrefix + "/", StringComparison.Ordinal) ||
                name.StartsWith("Hidden/" + KakudollShaderProfiles.LilToonKakudollPrefix + "/", StringComparison.Ordinal);
        }

        /// <summary>lilToonがプロジェクトにあるかどうか（Shader「lilToon」で判定）。</summary>
        internal static bool LilToonAvailable => Shader.Find("lilToon") != null;

        /// <summary>プロジェクトのlilToonの版（分からなければ空文字列）。</summary>
        internal static string LilToonVersion()
        {
            var shader = Shader.Find("lilToon");
            var path = shader != null ? AssetDatabase.GetAssetPath(shader) : null;
            if (string.IsNullOrEmpty(path)) return string.Empty;
            var info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path);
            return info != null ? info.version : string.Empty;
        }

        /// <summary>
        /// 元のlilToonのShaderに対応する拡張版を返します。対応はShaderのファイル名（lts_o.shader → lts_o.lilcontainer）で決めます
        /// （lilToon 2.3.2・2.3.4で同じファイル名）。見つからなければnullと理由。
        /// </summary>
        internal static Shader Find(Shader original, out string reason)
        {
            reason = string.Empty;
            var path = original != null ? AssetDatabase.GetAssetPath(original) : null;
            var stem = string.IsNullOrEmpty(path) ? null : Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrEmpty(stem))
            {
                reason = "lilToonのShader「" + (original != null ? original.name : "(なし)") + "」のファイルが見つかりません。";
                return null;
            }
            var variant = AssetDatabase.LoadAssetAtPath<Shader>(Destination + "/Shaders/" + stem + ".lilcontainer");
            if (variant != null && variant.isSupported)
            {
                // isSupportedはpassのコンパイルエラーを見ない。拡張版とUsePassの先（ltspass_*）のエラーを確かめ、あれば使わない（参照Shaderで描く）。
                var problem = CompileProblem();
                if (problem == null) return variant;
                reason = "lilToonの拡張Shaderにコンパイルエラーがあります（" + problem + "）。このlilToonの版に未対応の可能性があります。";
                return null;
            }
            reason = variant != null
                ? "lilToonの拡張Shader（" + stem + "）がこの環境でコンパイルできません（Consoleのエラーを確認してください）。"
                : !IsInstalled()
                    ? "lilToonの拡張Shaderがまだありません（Kakudoll > lilToon > 拡張Shaderを準備する）。"
                    : "lilToonの拡張Shader（" + stem + ".lilcontainer）がありません。このlilToonの種類には未対応です。";
            return null;
        }

        /// <summary>写した拡張Shaderのうち、コンパイルエラーのある最初のもののメッセージ（なければnull）。</summary>
        internal static string CompileProblem()
        {
            if (!AssetDatabase.IsValidFolder(Destination + "/Shaders")) return null;
            foreach (var guid in AssetDatabase.FindAssets("t:Shader", new[] { Destination + "/Shaders" }))
            {
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(AssetDatabase.GUIDToAssetPath(guid));
                if (shader == null || !ShaderUtil.ShaderHasError(shader)) continue;
                foreach (var message in ShaderUtil.GetShaderMessages(shader))
                    if (message.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error)
                        return shader.name + ": " + message.message + " (" + message.file + ":" + message.line + ")";
                return shader.name;
            }
            return null;
        }

        private static readonly string[] Notices = { "README.md", "LICENSE-lilToon-template.txt" };

        private static bool Matches(string source, string destination, string name)
        {
            var original = Path.Combine(source, name);
            var copy = Path.Combine(destination, name);
            return File.Exists(original) && File.Exists(copy) && File.ReadAllBytes(original).SequenceEqual(File.ReadAllBytes(copy));
        }

        private static bool ShadersCurrent(string destination, string stamp) =>
            File.Exists(Path.Combine(destination, StampFile)) &&
            File.ReadAllText(Path.Combine(destination, StampFile)).Trim() == stamp;

        /// <summary>Shader の指紋と、同梱文書の実際の内容を確認します。</summary>
        internal static bool IsInstalled()
        {
            var source = SourceDirectory();
            return source != null && ShadersCurrent(Destination, SourceStamp(source)) &&
                Notices.All(name => Matches(source, Destination, name));
        }

        // 旧版の指紋は Shader だけを対象とする。文書の更新・復元だけなら Shader を書き直さない。
        internal static bool SyncFiles(string source, string destination)
        {
            foreach (var name in Notices)
                if (!File.Exists(Path.Combine(source, name)))
                    throw new FileNotFoundException("lilToon 拡張に必要な文書がありません。", name);

            var stamp = SourceStamp(source);
            var updateShaders = !ShadersCurrent(destination, stamp);
            var changed = false;
            Directory.CreateDirectory(destination);
            foreach (var name in Notices)
            {
                if (Matches(source, destination, name)) continue;
                File.Copy(Path.Combine(source, name), Path.Combine(destination, name), true);
                changed = true;
            }
            if (!updateShaders) return changed;

            var target = Path.Combine(destination, "Shaders");
            Directory.CreateDirectory(target);
            foreach (var file in Directory.GetFiles(Path.Combine(source, "Shaders")))
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
            File.WriteAllText(Path.Combine(destination, StampFile), stamp + "\n");
            return true;
        }

        /// <summary>
        /// パッケージのソースを<see cref="Destination"/>へ写します（lilToonと元のアセットは変えません）。同じ内容なら何もしません。
        /// </summary>
        /// <returns>写したかどうか。lilToonがない、またはソースがない場合はfalseと理由。</returns>
        internal static bool Install(out string message)
        {
            if (!LilToonAvailable)
            {
                message = "lilToonがプロジェクトにありません（lilToon 2.xを導入してから実行してください）。";
                return false;
            }
            var source = SourceDirectory();
            if (source == null)
            {
                message = "Kakudollのパッケージに拡張Shaderのソース（" + SourceAssetPath + "）が見つかりません。";
                return false;
            }
            bool changed;
            try { changed = SyncFiles(source, Destination); }
            catch (IOException e)
            {
                message = "lilToon の拡張 Shader と同梱文書を準備できませんでした。" + e.Message;
                return false;
            }
            if (!changed)
            {
                message = "lilToonの拡張Shaderは準備済みです（" + Destination + "）。";
                return true;
            }
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            var version = LilToonVersion();
            message = "lilToonの拡張Shaderを " + Destination + " に準備しました（lilToon " + (version.Length == 0 ? "版不明" : version) + "）。" +
                (Array.IndexOf(VerifiedVersions, version) < 0 ? " この版は未検証です（検証済み: " + string.Join(", ", VerifiedVersions) + "）。" : string.Empty);
            return true;
        }

        [MenuItem("Kakudoll/lilToon/拡張Shaderを準備する")]
        private static void InstallMenu()
        {
            if (!EditorUtility.DisplayDialog("lilToonの拡張Shader",
                "Kakudollの視点依存の形状・外観をlilToonで描くための拡張Shader（lilToon公式のカスタムShader機構）を " + Destination +
                " に作ります。lilToon本体と元のMaterial・アバターは変更しません。", "作る", "キャンセル")) return;
            Install(out var message);
            Debug.Log("Kakudoll: " + message);
            EditorUtility.DisplayDialog("lilToonの拡張Shader", message, "OK");
        }

        [MenuItem("Kakudoll/lilToon/拡張Shaderを準備する", true)]
        private static bool InstallMenuValidate() => LilToonAvailable;

        private static string SourceDirectory()
        {
            var full = Path.GetFullPath(SourceAssetPath);
            return Directory.Exists(Path.Combine(full, "Shaders")) ? full : null;
        }

        // ソースのファイル名と内容のSHA-256（写した内容が古くないかを確かめる）。
        private static string SourceStamp(string source)
        {
            var files = new List<string>(Directory.GetFiles(Path.Combine(source, "Shaders")));
            files.Sort(StringComparer.Ordinal);
            using var sha = SHA256.Create();
            var builder = new StringBuilder();
            foreach (var file in files)
            {
                builder.Append(Path.GetFileName(file)).Append(':');
                foreach (var b in sha.ComputeHash(File.ReadAllBytes(file))) builder.Append(b.ToString("x2"));
                builder.Append('\n');
            }
            var digest = sha.ComputeHash(Encoding.UTF8.GetBytes(builder.ToString()));
            var hex = new StringBuilder("sha256:");
            foreach (var b in digest) hex.Append(b.ToString("x2"));
            return hex.ToString();
        }
    }
}
