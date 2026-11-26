using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace VLat.HeadFrameExperiment
{
    /// <summary>
    /// P2 overlay: generates the unchanged P0-S2-R1 diagnostic avatar, then saves a SEPARATE prefab with three VLP2 telemetry
    /// cards (head-rigid, Head/Neck 50:50 blend, renderer scale x100) and a visual S1 marker. Editor preflight only:
    /// no SDK panel, no account, no Build &amp; Test, no upload.
    /// </summary>
    [InitializeOnLoad]
    public static class ClientP2Setup
    {
        private const string Active = "VLat.ClientP2.Active";

        // The SDK project reloads the script domain after -executeMethod returns; re-register after every reload
        // (the frozen ClientValidationSetup uses the same SessionState pattern).
        static ClientP2Setup()
        {
            if (SessionState.GetBool(Active, false)) EditorApplication.update += Tick;
        }

        internal const string P2Prefab = ClientAvatarAssets.Folder + "/ClientDiagnosticP2.prefab";
        private static string Output => Path.GetFullPath("results-client-p2-preflight");
        private static readonly Vector3 TestDeltaWorld = new Vector3(1, 1, 1).normalized * 0.010f;  // 10 mm at avatar scale 1
        private static readonly Vector3 MarkerDeltaWorld = new Vector3(0, 0.020f, 0);              // 20 mm upwards

        public static void RunBatch()
        {
            if (!Application.isBatchMode || !File.Exists("client-p2-inputs.json") || Application.unityVersion != "2022.3.22f1")
                throw new InvalidOperationException("P2 staging (22f1, client-p2-inputs.json) only.");
            if (Directory.Exists(Output)) throw new InvalidOperationException("refusing to overwrite " + Output);
            Directory.CreateDirectory(Output);
            File.WriteAllText(Path.Combine(Output, "progress.txt"), "RunBatch\n");
            SessionState.SetBool(Active, true);
            EditorApplication.update += Tick;
        }

        private static int ticks;

        private static void Tick()
        {
            if (!SessionState.GetBool(Active, false)) { EditorApplication.update -= Tick; return; }
            if (EditorApplication.isCompiling || EditorApplication.isUpdating || ++ticks < 3) return;
            EditorApplication.update -= Tick;
            SessionState.SetBool(Active, false);
            Run();
        }

        private static void Step(string name) => File.AppendAllText(Path.Combine(Output, "progress.txt"), name + "\n");

        private static void Run()
        {
            Step("Run");
            var checks = new Dictionary<string, object>();
            try
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                GameObject root = ClientAvatarAssets.Create();
                Step("base avatar created");
                PrefabUtility.UnpackPrefabInstance(root, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                root.name = "VLatClientDiagnosticP2";
                var expected = AddP2(root);
                PrefabUtility.SaveAsPrefabAsset(root, P2Prefab);
                Step("P2 prefab saved");
                checks["evidence_source"] = "UnityEditorPreflight"; checks["unity"] = Application.unityVersion;
                checks["gpu"] = SystemInfo.graphicsDeviceName; checks["graphics_api"] = SystemInfo.graphicsDeviceType.ToString();
                checks["utc"] = DateTime.UtcNow.ToString("O"); checks["p2_prefab"] = P2Prefab; checks["base_prefab_unchanged_name"] = ClientAvatarAssets.Prefab;
                var types = new List<string>();
                foreach (Component c in root.GetComponentsInChildren<Component>(true))
                {
                    if (c == null) throw new InvalidOperationException("Missing script");
                    string name = c.GetType().FullName; if (!types.Contains(name)) types.Add(name);
                    if (!name.StartsWith("UnityEngine.") && !name.StartsWith("VRC.")) throw new InvalidOperationException("runtime component not allowed: " + name);
                }
                checks["component_types"] = types;
                Shader shader = Shader.Find("VLat/Experiments/ClientP2Card");
                if (shader == null || !shader.isSupported || ShaderUtil.ShaderHasError(shader)) throw new InvalidOperationException("ClientP2Card shader error");
                checks["shader_messages"] = ShaderUtil.GetShaderMessages(shader);
                checks["expected"] = expected;
                // Card images at avatar scale 1 and 2 (Editor preflight: decode with decode_card_p2.py; not client evidence)
                var camGo = new GameObject("P2PreviewCamera"); Camera cam = camGo.AddComponent<Camera>(); cam.enabled = false;
                cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(.08f, .08f, .08f, 1); cam.nearClipPlane = .01f; cam.farClipPlane = 20;
                var images = new List<string>();
                foreach (float scale in new[] { 1f, 2f })
                {
                    root.transform.localScale = Vector3.one * scale;
                    foreach (var r in root.GetComponentsInChildren<SkinnedMeshRenderer>()) r.enabled = false;
                    foreach (int id in new[] { 10, 11, 12 })
                    {
                        var r = root.transform.Find("P2Card" + id).GetComponent<SkinnedMeshRenderer>(); r.enabled = true;
                        Vector3 center = root.transform.TransformPoint(CardCenter(id)); float height = CardWidth * 64 / 34 * scale, distance = 1;
                        cam.transform.SetPositionAndRotation(center + Vector3.forward * distance, Quaternion.Euler(0, 180, 0));
                        cam.fieldOfView = 2 * Mathf.Atan(height / (2 * distance)) * Mathf.Rad2Deg;
                        string file = $"p2card{id}-scale{scale:0}.png"; Save(cam, 272, 512, file); images.Add(file); r.enabled = false;
                    }
                    foreach (var r in root.GetComponentsInChildren<SkinnedMeshRenderer>()) r.enabled = true;
                }
                root.transform.localScale = Vector3.one;
                cam.transform.position = new Vector3(0.6f, 1.9f, 1.4f); cam.transform.LookAt(new Vector3(0, 1.8f, 0)); cam.fieldOfView = 35;
                Save(cam, 512, 512, "p2-avatar-preview.png"); images.Add("p2-avatar-preview.png");
                UnityEngine.Object.DestroyImmediate(camGo);
                checks["images"] = images;
                EditorSceneManager.SaveScene(UnityEngine.SceneManagement.SceneManager.GetActiveScene(), ClientAvatarAssets.Folder + "/ClientValidationP2.unity");
                Step("images saved");
                string bundles = Path.GetFullPath("client-p2-player-smoke"); Directory.CreateDirectory(bundles);
                var manifest = BuildPipeline.BuildAssetBundles(bundles, new[] { new AssetBundleBuild { assetBundleName = "vlat-client-p2-preflight", assetNames = new[] { P2Prefab } } },
                    BuildAssetBundleOptions.ForceRebuildAssetBundle, BuildTarget.StandaloneWindows64);
                checks["unity_player_assetbundle_built"] = manifest != null;
                checks["sdk_build_and_test"] = "NOT RUN (human only)"; checks["client_P2_items"] = "NOT RUN";
                File.WriteAllText(Path.Combine(Output, "preflight-p2.json"), JsonConvert.SerializeObject(checks, Formatting.Indented));
                AssetDatabase.SaveAssets();
                EditorApplication.Exit(manifest != null ? 0 : 1);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                File.WriteAllText(Path.Combine(Output, "FAILED.txt"), e.ToString());
                EditorApplication.Exit(1);
            }
        }

        private const float CardWidth = 0.14f;
        private static Vector3 CardCenter(int id) => new Vector3((id - 11) * 0.17f, 2.02f, 0);

        private static Dictionary<string, object> AddP2(GameObject root)
        {
            Transform head = Find(root.transform, "Head"), neck = Find(root.transform, "Neck"), proxy = Find(head, "CanonicalHeadProxy");
            if (head == null || neck == null || proxy == null) throw new InvalidOperationException("Head / Neck / CanonicalHeadProxy not found");
            Texture2D font = AssetDatabase.LoadAssetAtPath<Texture2D>(ClientAvatarAssets.Folder + "/Font.png");
            var bones = new[] { head, neck };
            var expected = new Dictionary<string, object>();
            foreach (int id in new[] { 10, 11, 12 })
            {
                float rendererScale = id == 12 ? 100 : 1;
                Transform node = new GameObject("P2Card" + id).transform; node.SetParent(root.transform, false); node.localScale = Vector3.one * rendererScale;
                Vector3 c = CardCenter(id); float w = CardWidth, h = CardWidth * 64 / 34;
                // One large triangle whose unit-square part is the card (the shader discards the rest), so every payload pixel uses
                // the same provoking vertex. This was first tried as the fix for a checksum mismatch on card 11; the actual cause was
                // a signed zero (see P2U in ClientP2Card.cginc). The single triangle is kept as a harmless precaution.
                var pos = new List<Vector3>(); var uv = new List<Vector2>();
                foreach (Vector2 q in new[] { new Vector2(0, 0), new Vector2(2, 0), new Vector2(0, 2) })
                { pos.Add(node.InverseTransformPoint(c + new Vector3((q.x - .5f) * w, (q.y - .5f) * h, 0))); uv.Add(new Vector2(1 - q.x, q.y)); }
                Vector3 n = node.InverseTransformDirection(Vector3.forward).normalized, t = node.InverseTransformDirection(Vector3.right).normalized;
                BoneWeight bw = id == 11 ? new BoneWeight { boneIndex0 = 0, weight0 = .5f, boneIndex1 = 1, weight1 = .5f } : new BoneWeight { boneIndex0 = 0, weight0 = 1 };
                Mesh mesh = Build("P2Card" + id, node, bones, pos, uv, new[] { 0, 2, 1 }, n, t, bw, Color.white);
                Material m = Card(id, font, 1, Bake(node, proxy, head, mesh, TestDeltaWorld, out Vector4 s2), s2);
                Renderer(node, mesh, bones, proxy, m);
                expected["card" + id] = new Dictionary<string, object>
                {
                    ["renderer_scale"] = rendererScale, ["weights"] = id == 11 ? "Head 0.5 + Neck 0.5" : "Head 1",
                    ["expected_normal_length_at_rest_under_H1"] = id == 12 ? 100.0 : 1.0,
                    ["test_delta_world_m"] = new[] { TestDeltaWorld.x, TestDeltaWorld.y, TestDeltaWorld.z },
                    ["expectation"] = "head-rigid cards: |normalOS| = avatar scale x renderer scale; S1 world delta = avatar scale x test delta (Head rotated)"
                };
            }
            // visual S1 marker (head-rigid cube on top of the head): rises by weight x 20 mm x avatar scale
            {
                Transform node = new GameObject("P2S1Marker").transform; node.SetParent(root.transform, false);
                var pos = new List<Vector3>(); var idx = new List<int>();
                Vector3 c = new Vector3(0, 1.84f, .04f); float s = .035f;
                for (int i = 0; i < 8; ++i) pos.Add(c + new Vector3(((i & 1) * 2 - 1) * s / 2, (((i >> 1) & 1) * 2 - 1) * s / 2, (((i >> 2) & 1) * 2 - 1) * s / 2));
                idx.AddRange(new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 });
                var uv = new List<Vector2>(); for (int i = 0; i < 8; ++i) uv.Add(Vector2.zero);
                Mesh mesh = Build("P2S1Marker", node, new[] { head, neck }, pos, uv, idx.ToArray(), Vector3.up, Vector3.right,
                    new BoneWeight { boneIndex0 = 0, weight0 = 1 }, new Color(1, .85f, 0, 1));
                Material m = Card(13, font, 0, Bake(node, proxy, head, mesh, MarkerDeltaWorld, out Vector4 s2), s2);
                Renderer(node, mesh, new[] { head, neck }, proxy, m);
            }
            return expected;
        }

        /// <summary>S1: Q D / |n| with Q the orthonormal part of L_M^-1 (B_head P_head) at rest; M assumed TRS(rootBone, 1) (H1, measured in E2).</summary>
        private static Vector4 Bake(Transform node, Transform root, Transform head, Mesh mesh, Vector3 deltaWorld, out Vector4 s2)
        {
            Matrix4x4 model = Matrix4x4.TRS(root.position, root.rotation, Vector3.one);
            Matrix4x4 g = model.inverse * head.localToWorldMatrix * mesh.bindposes[0];
            float c = Mathf.Pow(Mathf.Abs(g.determinant), 1f / 3f);
            Vector3 d = node.InverseTransformVector(deltaWorld);
            Vector3 n = mesh.normals[0], t = mesh.tangents[0];
            Vector3 s1 = g.MultiplyVector(d) / c / n.magnitude;
            Vector3 b = Vector3.Cross(n, t);
            float det = Vector3.Dot(t, Vector3.Cross(n, b));
            float alpha = Vector3.Dot(d, Vector3.Cross(n, b)) / det, gamma = Vector3.Dot(t, Vector3.Cross(d, b)) / det, beta = Vector3.Dot(t, Vector3.Cross(n, d)) / det;
            s2 = new Vector4(alpha, gamma, beta * Mathf.Sqrt(b.magnitude), 0);
            return new Vector4(s1.x, s1.y, s1.z, c);
        }

        private static Mesh Build(string name, Transform node, Transform[] bones, List<Vector3> pos, List<Vector2> uv, int[] tris, Vector3 n, Vector3 t, BoneWeight bw, Color color)
        {
            var m = new Mesh { name = "ClientP2" + name };
            m.SetVertices(pos); m.SetUVs(0, uv); m.SetTriangles(tris, 0);
            var normals = new Vector3[pos.Count]; var tangents = new Vector4[pos.Count]; var colors = new Color[pos.Count]; var weights = new BoneWeight[pos.Count];
            for (int i = 0; i < pos.Count; ++i) { normals[i] = n; tangents[i] = new Vector4(t.x, t.y, t.z, 1); colors[i] = color; weights[i] = bw; }
            m.normals = normals; m.tangents = tangents; m.colors = colors; m.boneWeights = weights;
            var bind = new Matrix4x4[bones.Length]; for (int i = 0; i < bones.Length; ++i) bind[i] = bones[i].worldToLocalMatrix * node.localToWorldMatrix;
            m.bindposes = bind; m.RecalculateBounds();
            AssetDatabase.CreateAsset(m, ClientAvatarAssets.Folder + "/" + name + ".asset");
            return m;
        }

        private static Material Card(int id, Texture2D font, int card, Vector4 s1, Vector4 s2)
        {
            var m = new Material(Shader.Find("VLat/Experiments/ClientP2Card")) { name = "P2Card" + id };
            m.SetTexture("_Font", font); m.SetFloat("_Card", card); m.SetFloat("_CardId", id); m.SetFloat("_Effect", 1);
            m.SetVector("_S1Vector", s1); m.SetVector("_S2Coef", s2);
            AssetDatabase.CreateAsset(m, ClientAvatarAssets.Folder + "/P2Card" + id + ".mat");
            return m;
        }

        private static void Renderer(Transform node, Mesh mesh, Transform[] bones, Transform root, Material m)
        {
            var r = node.gameObject.AddComponent<SkinnedMeshRenderer>();
            r.sharedMesh = mesh; r.bones = bones; r.rootBone = root; r.sharedMaterial = m; r.quality = SkinQuality.Bone4; r.updateWhenOffscreen = true;
            r.localBounds = new Bounds(Vector3.zero, new Vector3(4, 6, 4)); // diagnostic bounds only
        }

        private static Transform Find(Transform t, string name)
        {
            if (t.name == name) return t;
            foreach (Transform c in t) { Transform f = Find(c, name); if (f != null) return f; }
            return null;
        }

        private static void Save(Camera cam, int width, int height, string name)
        {
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { antiAliasing = 1 }; target.Create();
            RenderTexture old = RenderTexture.active; var tex = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
            try
            {
                cam.aspect = (float)width / height; cam.targetTexture = target; cam.Render(); RenderTexture.active = target;
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0); tex.Apply(); File.WriteAllBytes(Path.Combine(Output, name), tex.EncodeToPNG());
            }
            finally { cam.targetTexture = null; RenderTexture.active = old; target.Release(); UnityEngine.Object.DestroyImmediate(target); UnityEngine.Object.DestroyImmediate(tex); }
        }
    }
}
