using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using VLat.Core.Model;
using VLat.Core.Serialization;

namespace VLat.Editor.Authoring
{
    /// <summary>
    /// 文書のtextures（v0.4のtextureトラックが参照する画像）を、Editorで使うTextureにします。
    /// プロジェクト内の画像はアセット（ビルドに含められる）、外の画像と埋め込み画像は一時的なTexture（HideAndDontSave）です。
    /// </summary>
    /// <remarks>
    /// 外部の画像は v0.1 の外部ファイルと同じ安全規則で読みます（<see cref="VlatExternalFiles"/>: JSONのフォルダの外・リンク・予約名を拒否し、
    /// 大きさを確かめてから読む）。デコードの前にヘッダーで寸法を確かめ、1回の読み込みの合計を上限内に収めます（<see cref="VlatTextureBudget"/>）。
    /// 色空間は意味から決めます（法線マップ texture.normal は linear、それ以外は sRGB）。
    /// 一時的なTextureは呼び出し側の所有で、使い終わったら <see cref="ReleaseTemporary"/> で破棄します。
    /// </remarks>
    internal static class VlatAuthoringTextures
    {
        private const string TemporarySuffix = " (temporary)";

        /// <summary>authoringの文書から、texturesと同じ順のTextureを作ります。読めない画像はnull（理由をproblemsへ）。</summary>
        internal static Texture[] Resolve(VlatAuthoringDocument document, string documentPath, List<string> problems = null,
            VlatFileAccessPolicy policy = null)
        {
            if (document == null) return Array.Empty<Texture>();
            policy ??= VlatFileAccessPolicy.Default;
            var budget = new VlatTextureBudget(policy.Limits);
            var linear = new bool[document.Textures.Count];
            foreach (var track in document.AppearanceTracks)
                if (track != null && track.Semantic == AppearanceSemantics.NormalTexture)
                    foreach (var key in track.Keys) Mark(linear, key?.Value);
            var result = new Texture[document.Textures.Count];
            for (var i = 0; i < result.Length; i++)
            {
                var texture = document.Textures[i];
                if (texture == null) continue;
                result[i] = texture.IsEmbedded
                    ? Decode(texture.EmbeddedBytes, texture.Name, linear[i], budget, problems, i)
                    : Load(texture.Uri, documentPath, texture.Name, linear[i], policy, budget, problems, i);
            }
            return result;
        }

        /// <summary>検証済みの文書（Core）から、texturesと同じ順のTextureを作ります。</summary>
        internal static Texture[] Resolve(VlatDocument document, IReadOnlyList<byte[]> buffers, string documentPath, List<string> problems = null,
            VlatFileAccessPolicy policy = null)
        {
            if (document == null) return Array.Empty<Texture>();
            policy ??= VlatFileAccessPolicy.Default;
            var budget = new VlatTextureBudget(policy.Limits);
            var linear = new bool[document.Textures.Count];
            foreach (var track in document.AppearanceTracks)
                if (track != null && track.Semantic == AppearanceSemantics.NormalTexture)
                    foreach (var key in track.Keys) Mark(linear, key?.Value);
            var result = new Texture[document.Textures.Count];
            for (var i = 0; i < result.Length; i++)
            {
                var texture = document.Textures[i];
                if (texture == null) continue;
                if (texture.BufferView.HasValue)
                {
                    var view = document.BufferViews[texture.BufferView.Value];
                    var bytes = new byte[view.ByteLength];
                    Array.Copy(buffers[view.Buffer], view.ByteOffset, bytes, 0, view.ByteLength);
                    result[i] = Decode(bytes, texture.Name, linear[i], budget, problems, i);
                }
                else result[i] = Load(texture.Uri, documentPath, texture.Name, linear[i], policy, budget, problems, i);
            }
            return result;
        }

        /// <summary>Resolveが作った一時的なTexture（アセットでないもの）を破棄します。アセットの画像は破棄しません。</summary>
        internal static void ReleaseTemporary(IReadOnlyList<Texture> textures)
        {
            if (textures == null) return;
            foreach (var texture in textures)
                if (IsTemporary(texture)) UnityEngine.Object.DestroyImmediate(texture);
        }

        /// <summary>Resolveが作った一時的なTextureか（アセットとして保存されていない）。</summary>
        internal static bool IsTemporary(Texture texture) =>
            texture != null && !EditorUtility.IsPersistent(texture) && texture.name.EndsWith(TemporarySuffix, StringComparison.Ordinal);

        // texture トラックのキーの値（文書のtexturesの番号）に印を付ける。
        private static void Mark(bool[] linear, IReadOnlyList<double> value)
        {
            if (value == null || value.Count == 0) return;
            var index = (int)Math.Round(value[0]);
            if (index >= 0 && index < linear.Length) linear[index] = true;
        }

        private static Texture Load(string uri, string documentPath, string name, bool linear, VlatFileAccessPolicy policy, VlatTextureBudget budget,
            List<string> problems, int index)
        {
            if (string.IsNullOrEmpty(uri) || string.IsNullOrEmpty(documentPath))
            {
                problems?.Add("textures[" + index + "]: 文書を保存すると画像を読めます。");
                return null;
            }
            // v0.1 の外部ファイルと同じ規則で解決する（JSONのフォルダの外・リンク・予約名・制御文字を拒否する）。
            if (!VlatExternalFiles.TryResolve(documentPath, uri, policy, out var full, out var error))
            {
                problems?.Add("textures[" + index + "]: " + error);
                return null;
            }
            var assets = Path.GetFullPath(Application.dataPath);
            if (full.StartsWith(assets, StringComparison.OrdinalIgnoreCase) && !linear)
            {
                // プロジェクト内の画像はアセットを使う（ビルドに含められる。色空間はimporterの設定に従う）。
                var project = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                var assetPath = full.Substring(project.Length).TrimStart('\\', '/').Replace('\\', '/');
                var asset = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
                if (asset != null) return asset;
            }
            if (!budget.CheckEncodedLength(File.Exists(full) ? new FileInfo(full).Length : 0, out error) ||
                !VlatExternalFiles.TryReadAllBytes(full, policy.Limits.MaxTextureEncodedBytes, out var bytes, out error))
            {
                problems?.Add("textures[" + index + "]: " + (File.Exists(full) ? error : "画像が見つかりません（" + uri + "）。"));
                return null;
            }
            return Decode(bytes, name, linear, budget, problems, index);
        }

        private static Texture Decode(byte[] bytes, string name, bool linear, VlatTextureBudget budget, List<string> problems, int index)
        {
            if (bytes == null || bytes.Length == 0) return null;
            // デコードの前に、ヘッダーで形式・寸法と、1回の読み込みのデコード後の合計を確かめる（巨大な画像の展開を止める）。
            if (!budget.TryReserve(bytes, out var error))
            {
                problems?.Add("textures[" + index + "]: " + error);
                return null;
            }
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear)
            {
                name = (name ?? "Kakudoll Texture") + TemporarySuffix, hideFlags = HideFlags.HideAndDontSave,
            };
            if (texture.LoadImage(bytes, false)) return texture;
            UnityEngine.Object.DestroyImmediate(texture);
            problems?.Add("textures[" + index + "]: 画像をデコードできません。");
            return null;
        }
    }
}
