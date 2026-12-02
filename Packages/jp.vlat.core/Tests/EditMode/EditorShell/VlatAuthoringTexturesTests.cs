using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using VLat.Core.Model;
using VLat.Editor.Authoring;
using Object = UnityEngine.Object;

namespace VLat.Tests.Edit
{
    /// <summary>
    /// v0.4 の textures の読み込み（VlatAuthoringTextures）が、v0.1 の外部ファイルと同じ安全規則と、画像の大きさの上限を通ること、
    /// 色空間を意味から決めること、一時的なTextureを破棄できることを検証します。
    /// </summary>
    public sealed class VlatAuthoringTexturesTests
    {
        private string _root;
        private string _documentPath;
        private VlatAuthoringDocument _document;
        private readonly List<Texture> _loaded = new List<Texture>();

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "KdTextures-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_root, "doc"));
            _documentPath = Path.Combine(_root, "doc", "avatar.vlat.json");
            File.WriteAllText(_documentPath, "{}");
            File.WriteAllBytes(Path.Combine(_root, "outside.png"), Png(4, 4));
            File.WriteAllBytes(Path.Combine(_root, "doc", "inside.png"), Png(4, 4));
            _document = ScriptableObject.CreateInstance<VlatAuthoringDocument>();
        }

        [TearDown]
        public void TearDown()
        {
            VlatAuthoringTextures.ReleaseTemporary(_loaded);
            Object.DestroyImmediate(_document);
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }

        /// <summary>JSONのフォルダの外を指す uri（"../outside.png"）は読まず、理由を報告します。</summary>
        [Test]
        public void UriOutsideTheDocumentFolder_IsRejected()
        {
            _document.Textures.Add(new VlatAuthoringTexture { Name = "Outside", Uri = "../outside.png" });
            var problems = new List<string>();
            var result = Resolve(problems);
            Assert.That(result[0], Is.Null, "フォルダの外の画像を読まない");
            Assert.That(problems, Has.Count.EqualTo(1));
        }

        /// <summary>JSONのフォルダの中の画像は読め、一時的なTextureとして ReleaseTemporary で破棄できます。</summary>
        [Test]
        public void UriInsideTheDocumentFolder_LoadsAndCanBeReleased()
        {
            _document.Textures.Add(new VlatAuthoringTexture { Name = "Inside", Uri = "inside.png" });
            var problems = new List<string>();
            var result = Resolve(problems);
            Assert.That(problems, Is.Empty, string.Join("\n", problems));
            Assert.That(result[0], Is.Not.Null);
            Assert.That(result[0].width, Is.EqualTo(4));
            Assert.That(VlatAuthoringTextures.IsTemporary(result[0]), Is.True);
            VlatAuthoringTextures.ReleaseTemporary(result);
            Assert.That(result[0] == null, Is.True, "破棄された");
        }

        /// <summary>寸法の上限（1辺 8192）を超える画像は、ヘッダーで拒否し、デコードしません（外部ファイル・埋め込みとも）。</summary>
        [Test]
        public void OversizedImage_IsRejectedBeforeDecoding()
        {
            File.WriteAllBytes(Path.Combine(_root, "doc", "huge.png"), PngHeader(9000, 9000));
            _document.Textures.Add(new VlatAuthoringTexture { Name = "Huge", Uri = "huge.png" });
            _document.Textures.Add(new VlatAuthoringTexture { Name = "HugeEmbedded", IsEmbedded = true, EmbeddedBytes = PngHeader(9000, 9000), MimeType = "image/png" });
            var problems = new List<string>();
            var result = Resolve(problems);
            Assert.That(result[0], Is.Null);
            Assert.That(result[1], Is.Null);
            Assert.That(problems, Has.Count.EqualTo(2), string.Join("\n", problems));
            Assert.That(problems.All(p => p.Contains("寸法")), Is.True, string.Join("\n", problems));
        }

        /// <summary>法線マップの意味（texture.normal）のトラックが参照する画像は linear、それ以外は sRGB で読みます。</summary>
        [Test]
        public void NormalMapTexture_IsLinear()
        {
            _document.Textures.Add(new VlatAuthoringTexture { Name = "Normal", Uri = "inside.png" });
            _document.Textures.Add(new VlatAuthoringTexture { Name = "Color", Uri = "inside.png" });
            var track = new VlatAuthoringAppearanceTrack { Kind = AppearanceTrackKinds.Texture, Semantic = AppearanceSemantics.NormalTexture, MeshBinding = 0 };
            var key = new VlatAuthoringAppearanceKey { Yaw = 0 };
            key.Value.Add(0);
            track.Keys.Add(key);
            _document.AppearanceTracks.Add(track);
            var problems = new List<string>();
            var result = Resolve(problems);
            Assert.That(problems, Is.Empty, string.Join("\n", problems));
            Assert.That(result[0].isDataSRGB, Is.False, "法線マップは linear");
            Assert.That(result[1].isDataSRGB, Is.True, "色の画像は sRGB");
        }

        private Texture[] Resolve(List<string> problems)
        {
            var result = VlatAuthoringTextures.Resolve(_document, _documentPath, problems);
            _loaded.AddRange(result.Where(t => t != null));
            return result;
        }

        private static byte[] Png(int width, int height)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            try { return texture.EncodeToPNG(); }
            finally { Object.DestroyImmediate(texture); }
        }

        // PNGの署名とIHDRだけ（寸法を読む処理だけが見る部分）。画素はない。
        private static byte[] PngHeader(int width, int height)
        {
            var bytes = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' };
            void BigEndian(int v) { bytes.Add((byte)(v >> 24)); bytes.Add((byte)(v >> 16)); bytes.Add((byte)(v >> 8)); bytes.Add((byte)v); }
            BigEndian(width); BigEndian(height);
            bytes.AddRange(new byte[] { 8, 6, 0, 0, 0, 0, 0, 0, 0 });
            return bytes.ToArray();
        }
    }
}
