using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using VLat.Core.Model;
using VLat.Core.Serialization;
using VLat.Core.Validation;
using VLat.Runtime;
using Object = UnityEngine.Object;

namespace VLat.Editor.Authoring
{
    /// <summary>
    /// 視点依存デモ（docs/product/APPEARANCE_RUNTIME_DESIGN.md §8）。第三者素材を使わない合成アバターで、
    /// 形状（横顔で鼻と輪郭）・前髪が横顔で消える・ななめで頬の影が強くなる・後ろで眉が薄くなる・横顔で輪郭線が太くなる、を1つの文書で示す。
    /// テクスチャの切り替え（影テクスチャの差し替え）はテクスチャ モジュールが未対応のため含めない。
    /// </summary>
    internal static class KakudollDemoBuilder
    {
        internal const string DemoFolder = "Assets/StreamingAssets/KakudollDemo";
        internal const string DocumentName = "kakudoll-demo.vlat.json";

        internal sealed class Demo : IDisposable
        {
            internal GameObject Root;
            internal Transform Head;
            internal SkinnedMeshRenderer Face;
            internal MeshRenderer Bangs;
            internal MeshRenderer Brows;
            internal VlatDocument Document;
            internal IReadOnlyList<byte[]> Buffers;
            internal readonly List<Object> Owned = new List<Object>();

            public void Dispose()
            {
                if (Root != null) Object.DestroyImmediate(Root);
                foreach (var o in Owned) if (o != null) Object.DestroyImmediate(o);
            }
        }

        [MenuItem("Kakudoll/Demo/視点依存デモの場面を作る (CPU Runtime)")]
        private static void CreateDemoScene()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            var demo = Build(persistent: true);
            Directory.CreateDirectory(DemoFolder);
            var path = Path.Combine(DemoFolder, DocumentName);
            var save = VlatSerializer.Save(path, demo.Document, demo.Buffers);
            if (!save.Success) throw new InvalidOperationException("デモ文書を保存できません: " + save.Diagnostics[0].Message);
            AssetDatabase.Refresh();
            var camera = Camera.main;
            camera.transform.position = demo.Head.position + new Vector3(0, 0, 0.9f);
            camera.transform.LookAt(demo.Head.position);
            camera.nearClipPlane = 0.05f;
            camera.gameObject.AddComponent<KakudollDemoTurntable>().Configure(demo.Head, 0.9f, 20f);
            var player = demo.Root.AddComponent<KakudollViewDependentPlayer>();
            player.ConfigureLoadOnStart(demo.Root.transform, demo.Head, camera, "KakudollDemo/" + DocumentName);
            EditorSceneManager.MarkSceneDirty(scene);
            Selection.activeGameObject = demo.Root;
            EditorUtility.DisplayDialog("Kakudoll デモ",
                "再生すると、カメラが頭のまわりを回り、角度ごとに形と外観が変わります。\n文書: " + path +
                "\nKakudoll Editorで開くと、形状・可視性・透明度・色・輪郭線のトラックを編集できます（シーンのアバターで始めてください）。", "OK");
        }

        /// <summary>デモのアバターと文書を作ります。persistent=falseなら生成物はHideAndDontSaveで、Disposeで消えます。</summary>
        internal static Demo Build(bool persistent = false)
        {
            var demo = new Demo { Root = new GameObject("Kakudoll Demo Avatar") };
            var root = demo.Root.transform;
            var hips = Bone("Hips", root, new Vector3(0, 1.0f, 0));
            var neck = Bone("Neck", hips, new Vector3(0, 0.45f, 0));
            demo.Head = Bone("Head", neck, new Vector3(0, 0.1f, 0));
            var shader = Shader.Find(KakudollGpuCompiler.ShaderName);
            Material Make(string name, Color color, bool transparent = false)
            {
                var m = new Material(shader) { name = name };
                m.SetColor("_Color", color);
                m.SetColor("_ShadeColor", color * 0.75f);
                m.SetFloat("_OutlineWidth", 0.0025f);
                if (transparent)
                {
                    m.renderQueue = (int)RenderQueue.Transparent;
                    m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                    m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                    m.SetFloat("_ZWrite", 0);
                }
                if (!persistent) m.hideFlags = HideFlags.HideAndDontSave;
                demo.Owned.Add(m);
                return m;
            }

            // 顔: 頭部剛体の楕円体。前面中央に鼻のふくらみ。
            var faceObject = new GameObject("Face");
            faceObject.transform.SetParent(root, false);
            demo.Face = faceObject.AddComponent<SkinnedMeshRenderer>();
            var center = demo.Head.position + new Vector3(0, 0.09f, 0);
            var face = Ellipsoid("Kakudoll Demo Face", center, new Vector3(0.085f, 0.11f, 0.095f), 48, 36, nose: true);
            face.boneWeights = Weights(face.vertexCount);
            face.bindposes = new[] { demo.Head.worldToLocalMatrix * faceObject.transform.localToWorldMatrix };
            if (!persistent) face.hideFlags = HideFlags.HideAndDontSave;
            demo.Owned.Add(face);
            demo.Face.sharedMesh = face;
            demo.Face.bones = new[] { demo.Head };
            demo.Face.rootBone = demo.Head;
            demo.Face.sharedMaterial = Make("Demo Skin", new Color(1f, 0.86f, 0.78f));

            // 前髪と眉: 頭部の子のMeshRenderer。
            demo.Bangs = Part("Bangs", demo.Head, Ellipsoid("Kakudoll Demo Bangs", Vector3.zero, new Vector3(0.093f, 0.06f, 0.1f), 32, 12, cap: true),
                new Vector3(0, 0.13f, 0.004f), Make("Demo Hair", new Color(0.35f, 0.22f, 0.18f)), demo, persistent);
            demo.Brows = Part("Brows", demo.Head, Ellipsoid("Kakudoll Demo Brows", Vector3.zero, new Vector3(0.05f, 0.006f, 0.01f), 16, 6),
                new Vector3(0, 0.125f, 0.088f), Make("Demo Brows", new Color(0.25f, 0.15f, 0.12f, 1), transparent: true), demo, persistent);

            // 文書: 形状（横顔で鼻を低く・輪郭を細く）と外観トラック。
            var n = face.vertexCount;
            var vertices = face.vertices;
            var keys = new[] { -90.0, 0, 90 };
            var deltas = new VLat.Core.Evaluation.Float3[3][];
            for (var k = 0; k < 3; k++) deltas[k] = new VLat.Core.Evaluation.Float3[n];
            for (var i = 0; i < n; i++)
            {
                var p = vertices[i] - center;
                var noseWeight = Mathf.Clamp01(1 - new Vector2(p.x / 0.025f, (p.y + 0.01f) / 0.03f).magnitude) * (p.z > 0.06f ? 1 : 0);
                var cheek = Mathf.Clamp01((p.z + 0.02f) / 0.08f) * Mathf.Clamp01(1 - Mathf.Abs(p.y + 0.03f) / 0.06f);
                // 横顔（±90°）で鼻を低く、頬の輪郭を内へ。正面（0°）は元の形。
                foreach (var k in new[] { 0, 2 })
                    deltas[k][i] = new VLat.Core.Evaluation.Float3(-0.003 * cheek * Mathf.Sign(p.x), 0, -0.012 * noseWeight);
            }
            var faceBinding = new MeshBinding("Face", face.name, n, PositionHashUtility.Calculate(face),
                new[] { new VlatMaterialSlot(0, "Demo Skin", shader.name) });
            var built = KeyformDocumentBuilder.Create(faceBinding, VlatBlendShapeKeyformImporter.CalculateTopologyHash(face), keys, deltas, -150, 150);
            if (!built.Success) throw new InvalidOperationException(built.Diagnostics[0].Message);
            var bangsMesh = demo.Bangs.GetComponent<MeshFilter>().sharedMesh;
            var browsMesh = demo.Brows.GetComponent<MeshFilter>().sharedMesh;
            var bindings = new[]
            {
                faceBinding,
                new MeshBinding("Hips/Neck/Head/Bangs", bangsMesh.name, bangsMesh.vertexCount, PositionHashUtility.Calculate(bangsMesh),
                    new[] { new VlatMaterialSlot(0, "Demo Hair", shader.name) }),
                new MeshBinding("Hips/Neck/Head/Brows", browsMesh.name, browsMesh.vertexCount, PositionHashUtility.Calculate(browsMesh),
                    new[] { new VlatMaterialSlot(0, "Demo Brows", shader.name) }),
            };
            AppearanceTrack T(string id, string name, string kind, int binding, string property, string blend, double start, double end,
                params (double yaw, double[] value)[] k)
            {
                var list = new List<AppearanceKey>();
                foreach (var key in k) list.Add(new AppearanceKey(key.yaw, key.value));
                return new AppearanceTrack(id, name, kind, true, new AppearanceTarget(binding, 0), property, blend, "yaw-smoothstep", start, end, list);
            }
            var tracks = new[]
            {
                T("bangs-right", "前髪: 右の横顔で消す", AppearanceTrackKinds.Visibility, 1, null, null, 50, 130, (90, new[] { 0.0 })),
                T("bangs-left", "前髪: 左の横顔で消す", AppearanceTrackKinds.Visibility, 1, null, null, -130, -50, (-90, new[] { 0.0 })),
                T("cheek-shade", "頬の影: ななめで濃く", AppearanceTrackKinds.Color, 0, "_ShadeColor", "multiply", -90, 90,
                    (-45, new[] { 0.7, 0.62, 0.66, 1 }), (45, new[] { 0.7, 0.62, 0.66, 1 })),
                T("brows-back", "眉: 後ろで薄く", AppearanceTrackKinds.Opacity, 2, null, null, 100, 260, (180, new[] { 0.15 })),
                T("outline-profile", "輪郭線: 横顔で太く", AppearanceTrackKinds.Float, 0, "_OutlineWidth", "multiply", 0, 180, (90, new[] { 2.5 })),
                T("outline-profile-left", "輪郭線: 左の横顔で太く", AppearanceTrackKinds.Float, 0, "_OutlineWidth", "add", -180, 0, (-90, new[] { 0.00375 })),
            };
            var d = built.Document;
            demo.Document = new VlatDocument(new VlatMetadata("0.3.0", "Kakudoll Demo", new TargetAvatar("Kakudoll Demo Avatar", "1.0", bindings)),
                d.Buffers, d.BufferViews, d.Textures, d.AngleBands, d.Layers, d.KeyformGroups, tracks);
            demo.Buffers = built.Buffers;
            foreach (var diagnostic in VlatValidator.Validate(demo.Document, demo.Buffers))
                if (diagnostic.Severity == VlatDiagnosticSeverity.Error) throw new InvalidOperationException(diagnostic.Path + " " + diagnostic.Message);
            return demo;
        }

        private static MeshRenderer Part(string name, Transform parent, Mesh mesh, Vector3 local, Material material, Demo demo, bool persistent)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = local;
            if (!persistent) mesh.hideFlags = HideFlags.HideAndDontSave;
            demo.Owned.Add(mesh);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            return renderer;
        }

        private static Transform Bone(string name, Transform parent, Vector3 local)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false);
            t.localPosition = local;
            return t;
        }

        private static BoneWeight[] Weights(int n)
        {
            var w = new BoneWeight[n];
            for (var i = 0; i < n; i++) w[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1 };
            return w;
        }

        // 楕円体。capなら上半分の前寄り、noseなら前面中央にふくらみ。
        private static Mesh Ellipsoid(string name, Vector3 center, Vector3 radius, int segments, int rings, bool nose = false, bool cap = false)
        {
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            for (var r = 0; r <= rings; r++)
                for (var s = 0; s <= segments; s++)
                {
                    var theta = (cap ? 0.55f : 1f) * Mathf.PI * r / rings;
                    var phi = 2 * Mathf.PI * s / segments;
                    var v = new Vector3(Mathf.Sin(theta) * Mathf.Sin(phi), Mathf.Cos(theta), Mathf.Sin(theta) * Mathf.Cos(phi));
                    var p = Vector3.Scale(v, radius);
                    if (nose)
                    {
                        var bump = Mathf.Clamp01(1 - new Vector2(v.x / 0.22f, (v.y + 0.08f) / 0.25f).magnitude) * Mathf.Max(0, v.z);
                        p.z += 0.022f * bump * bump;
                    }
                    vertices.Add(center + p);
                }
            for (var r = 0; r < rings; r++)
                for (var s = 0; s < segments; s++)
                {
                    int a = r * (segments + 1) + s, b = a + segments + 1;
                    triangles.AddRange(new[] { a, b, a + 1, a + 1, b, b + 1 });
                }
            var mesh = new Mesh { name = name };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
