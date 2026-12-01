using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using VLat.Core.Model;

namespace VLat.Editor.Authoring
{
    /// <summary>
    /// 文書のtextures（v0.4のtextureトラックが参照する画像）を、Editorで使うTextureにします。
    /// プロジェクト内の画像はアセット（ビルドに含められる）、外の画像と埋め込み画像は一時的なTexture（HideAndDontSave）です。
    /// </summary>
    internal static class VlatAuthoringTextures
    {
        /// <summary>authoringの文書から、texturesと同じ順のTextureを作ります。読めない画像はnull（呼び出し側が未対応として報告）。</summary>
        internal static Texture[] Resolve(VlatAuthoringDocument document, string documentPath, List<string> problems = null)
        {
            if (document == null) return Array.Empty<Texture>();
            var result = new Texture[document.Textures.Count];
            for (var i = 0; i < result.Length; i++)
            {
                var texture = document.Textures[i];
                if (texture == null) continue;
                result[i] = texture.IsEmbedded
                    ? Decode(texture.EmbeddedBytes, texture.Name)
                    : Load(texture.Uri, documentPath, texture.Name, problems, i);
            }
            return result;
        }

        /// <summary>検証済みの文書（Core）から、texturesと同じ順のTextureを作ります。</summary>
        internal static Texture[] Resolve(VlatDocument document, IReadOnlyList<byte[]> buffers, string documentPath, List<string> problems = null)
        {
            if (document == null) return Array.Empty<Texture>();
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
                    result[i] = Decode(bytes, texture.Name);
                }
                else result[i] = Load(texture.Uri, documentPath, texture.Name, problems, i);
            }
            return result;
        }

        private static Texture Load(string uri, string documentPath, string name, List<string> problems, int index)
        {
            if (string.IsNullOrEmpty(uri) || string.IsNullOrEmpty(documentPath))
            {
                problems?.Add("textures[" + index + "]: 文書を保存すると画像を読めます。");
                return null;
            }
            var full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(documentPath)), Uri.UnescapeDataString(uri)));
            var project = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            if (full.StartsWith(Path.GetFullPath(Application.dataPath), StringComparison.OrdinalIgnoreCase))
            {
                var assetPath = full.Substring(project.Length).TrimStart('\\', '/').Replace('\\', '/');
                var asset = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
                if (asset != null) return asset;
            }
            if (!File.Exists(full))
            {
                problems?.Add("textures[" + index + "]: 画像が見つかりません（" + uri + "）。");
                return null;
            }
            return Decode(File.ReadAllBytes(full), name);
        }

        private static Texture Decode(byte[] bytes, string name)
        {
            if (bytes == null || bytes.Length == 0) return null;
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = (name ?? "Kakudoll Texture") + " (temporary)", hideFlags = HideFlags.HideAndDontSave };
            if (texture.LoadImage(bytes, false)) return texture;
            UnityEngine.Object.DestroyImmediate(texture);
            return null;
        }
    }
}
