using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace VLat.Editor.Authoring
{
    internal sealed partial class VlatEditorWindow
    {
        [MenuItem("Kakudoll/Export/変換用の基準メッシュを書き出す…")]
        private static void ExportReferenceMesh()
        {
            try
            {
                var windows = Resources.FindObjectsOfTypeAll<VlatEditorWindow>();
                if (windows.Length != 1 || windows[0]._controller?.Document == null)
                    throw new InvalidOperationException("対象の Kakudoll Editor を 1 つだけ開いてください。");
                var editor = windows[0];
                var index = editor.DisplayGroupIndex();
                if (index < 0 || !editor.IsGroupBound(index) ||
                    !editor.TryGetBindingSource(index, out var root, out var renderer, out var mesh))
                    throw new InvalidOperationException("保存した文書と元のアバターを開き、直すパーツを確認してください。");
                var document = editor._controller.Document;
                var group = document.KeyformGroups[index];
                VlatKeyformBindingUtility.RequireMatch(root, renderer, document.Metadata.MeshBindings[group.MeshBinding],
                    group.TopologyHash, mesh);
                var path = EditorUtility.SaveFilePanel("変換用の基準メッシュ（モデルの形状を含みます）", "", "source", "kdmesh");
                if (string.IsNullOrEmpty(path)) return;
                SaveReferenceMesh(mesh != null ? mesh : VlatKeyformBindingUtility.GetSourceMesh(renderer), path);
                editor.ShowNotification(new GUIContent("基準メッシュを書き出しました。モデルと同様に保管してください。"));
            }
            catch (Exception error) { EditorUtility.DisplayDialog("Kakudoll", error.Message, "OK"); }
        }

        internal static void SaveReferenceMesh(Mesh mesh, string path)
        {
            if (!path.EndsWith(".kdmesh", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("新規の .kdmesh ファイルを指定してください。");
            VlatBlendShapeKeyformImporter.CalculateTopologyHash(mesh);
            using var memory = new MemoryStream();
            using var writer = new BinaryWriter(memory, Encoding.UTF8, true);
            writer.Write(Encoding.ASCII.GetBytes("KDMESH01"));
            writer.Write(mesh.vertexCount);
            foreach (var p in mesh.vertices) { writer.Write(p.x); writer.Write(p.y); writer.Write(p.z); }
            // 元の SHA-256 と同じバイト列。変形後のメッシュ、名前、マテリアルは書き出さない。
            writer.Write(mesh.vertexCount);
            writer.Write(mesh.subMeshCount);
            for (var part = 0; part < mesh.subMeshCount; part++)
            {
                var indices = mesh.GetIndices(part, true);
                writer.Write((int)mesh.GetTopology(part));
                writer.Write(indices.Length);
                foreach (var index in indices) writer.Write(index);
            }
            writer.Flush();
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            memory.WriteTo(file);
        }
    }
}
