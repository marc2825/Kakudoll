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
    /// P3 overlay (protocol VLP3, specification experiments/VRCClientValidationP3/card_p3.py): generates the unchanged P0-S2-R1 diagnostic
    /// avatar, then saves a SEPARATE prefab with VLP3 cards, a long-arm S1 marker with its target ring, and aiming rings.
    /// Editor preflight only: no SDK panel, no account, no Build &amp; Test, no upload. The Material Contacts card (24) gets its material
    /// (KD_P3_MC) but NO Contact Receiver: that needs VRChat SDK 3.10.6+ in a separate project (NOT RUN here).
    /// </summary>
    [InitializeOnLoad]
    public static class ClientP3Setup
    {
        private const string Active = "VLat.ClientP3.Active";

        static ClientP3Setup()
        {
            if (SessionState.GetBool(Active, false)) EditorApplication.update += Tick;
        }

        internal const string P3Prefab = ClientAvatarAssets.Folder + "/ClientDiagnosticP3.prefab";
        private const string ShaderName = "VLat/Experiments/ClientP3Card";
        private static string Output => Path.GetFullPath("results-client-p3-preflight");
        private const float CardWidth = 0.38f, CardHeight = 0.34f;          // 38 x 28 grid of 10 mm cells + 6 header rows
        private static readonly Vector3 TestDeltaWorld = new Vector3(1, 1, 1).normalized * 0.010f;   // S1 ratio reference
        private static readonly Vector3 LongArmWorld = new Vector3(1.0f, 0, 0);                       // long-arm marker: 1 m to the side
        private static readonly Vector3 LongArmStart = new Vector3(0.12f, 1.62f, 0.10f);              // sphere at rest (avatar-root metres)

        public static void RunBatch()
        {
            if (!Application.isBatchMode || !File.Exists("client-p3-inputs.json") || Application.unityVersion != "2022.3.22f1")
                throw new InvalidOperationException("P3 staging (22f1, client-p3-inputs.json) only.");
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

        // Card layout on a board in front of the chest (mirror captures see it whole): id -> centre (avatar-root metres, scale 1).
        private static readonly Dictionary<int, Vector3> Centres = new Dictionary<int, Vector3>
        {
            [20] = new Vector3(-0.42f, 1.45f, 0.35f), [21] = new Vector3(0, 1.45f, 0.35f), [22] = new Vector3(0.42f, 1.45f, 0.35f),
            [23] = new Vector3(-0.42f, 1.05f, 0.35f), [24] = new Vector3(0, 1.05f, 0.35f), [25] = new Vector3(0.42f, 1.05f, 0.35f),
            [29] = new Vector3(0, 0.62f, 0.35f),   // golden-vector card (test mode), preflight only
        };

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
                root.name = "VLatClientDiagnosticP3";
                var expected = AddP3(root);
                Transform golden = root.transform.Find("P3Card29");
                golden.gameObject.SetActive(false);                       // the golden card is not part of the avatar the human uploads
                PrefabUtility.SaveAsPrefabAsset(root, P3Prefab);
                golden.gameObject.SetActive(true);
                Step("P3 prefab saved");
                checks["evidence_source"] = "UnityEditorPreflight"; checks["unity"] = Application.unityVersion;
                checks["gpu"] = SystemInfo.graphicsDeviceName; checks["graphics_api"] = SystemInfo.graphicsDeviceType.ToString();
                checks["utc"] = DateTime.UtcNow.ToString("O"); checks["p3_prefab"] = P3Prefab;
                Shader shader = Shader.Find(ShaderName);
                if (shader == null || !shader.isSupported || ShaderUtil.ShaderHasError(shader)) throw new InvalidOperationException("ClientP3Card shader error");
                checks["shader_messages"] = ShaderUtil.GetShaderMessages(shader);
                checks["expected"] = expected;
                var camGo = new GameObject("P3PreviewCamera"); Camera cam = camGo.AddComponent<Camera>(); cam.enabled = false;
                cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(.3f, .3f, .3f, 1); cam.nearClipPlane = .01f; cam.farClipPlane = 20;
                var images = new List<Dictionary<string, object>>();
                var markers = new List<Dictionary<string, object>>();
                foreach (float scale in new[] { 1f, 2f })
                {
                    root.transform.localScale = Vector3.one * scale;
                    foreach (int id in Centres.Keys)
                    {
                        if (id == 24) continue;                               // needs the Material Contacts receiver (SDK 3.10.6+)
                        Isolate(root, "P3Card" + id);
                        Vector3 centre = root.transform.TransformPoint(Centres[id]);
                        foreach (var (pixelsPerCell, roll) in new[] { (8, 0f), (3, 10f) })
                        {
                            float distance = 1.2f * scale, height = CardHeight * scale * 1.3f;
                            cam.transform.SetPositionAndRotation(centre + root.transform.forward * distance, Quaternion.LookRotation(-root.transform.forward) * Quaternion.Euler(0, 0, roll));
                            cam.fieldOfView = 2 * Mathf.Atan(height / (2 * distance)) * Mathf.Rad2Deg;
                            int h = Mathf.RoundToInt(34 * 1.3f * pixelsPerCell), w = Mathf.RoundToInt(h * 1.2f);
                            string file = $"p3card{id}-scale{scale:0}-{pixelsPerCell}px.png";
                            Save(cam, w, h, file);
                            images.Add(new Dictionary<string, object>
                            {
                                ["file"] = file, ["card"] = id, ["avatar_scale"] = scale, ["px_per_cell"] = pixelsPerCell, ["roll_deg"] = roll,
                                ["camera_world"] = new[] { cam.transform.position.x, cam.transform.position.y, cam.transform.position.z },
                                ["head_proxy_view"] = HeadView(root, cam.transform.position, id),
                            });
                        }
                    }
                    // Long-arm marker: looking along the target ring's axis, the S1-moved sphere must sit in the ring's centre.
                    Isolate(root, "P3LongArmMarker", "P3LongArmTarget");
                    Vector3 ring = root.transform.TransformPoint(LongArmStart + LongArmWorld);
                    cam.transform.SetPositionAndRotation(ring + root.transform.forward * 0.4f * scale, Quaternion.LookRotation(-root.transform.forward));
                    cam.fieldOfView = 30;
                    string arm = $"p3-longarm-scale{scale:0}.png"; Save(cam, 256, 256, arm);
                    // Aiming rings: seen from the camera they are concentric around the projected head origin (the view centre is this camera).
                    Isolate(root, "P3AimRings");
                    Transform proxy = root.transform.Find("P3AimRings").GetComponent<SkinnedMeshRenderer>().rootBone;
                    cam.transform.position = proxy.position + (root.transform.forward * 0.7f + root.transform.right * 0.3f + Vector3.up * 0.2f) * scale;
                    cam.transform.LookAt(proxy.position + root.transform.right * 0.05f * scale);
                    cam.fieldOfView = 40;
                    string aim = $"p3-aim-scale{scale:0}.png"; Save(cam, 256, 256, aim);
                    Vector3 vp = cam.WorldToViewportPoint(proxy.position);
                    markers.Add(new Dictionary<string, object> { ["file"] = arm, ["kind"] = "long_arm", ["avatar_scale"] = scale });
                    markers.Add(new Dictionary<string, object> { ["file"] = aim, ["kind"] = "aim", ["avatar_scale"] = scale,
                        ["head_px"] = new[] { vp.x * 256, (1 - vp.y) * 256 } });
                    foreach (var r in root.GetComponentsInChildren<Renderer>(true)) r.enabled = true;
                }
                root.transform.localScale = Vector3.one;
                cam.transform.position = new Vector3(1.3f, 1.6f, 2.6f); cam.transform.LookAt(new Vector3(0.3f, 1.3f, 0)); cam.fieldOfView = 50;
                golden.gameObject.SetActive(false);
                Save(cam, 640, 480, "p3-avatar-preview.png");
                UnityEngine.Object.DestroyImmediate(camGo);
                checks["images"] = images;
                checks["markers"] = markers;
                EditorSceneManager.SaveScene(UnityEngine.SceneManagement.SceneManager.GetActiveScene(), ClientAvatarAssets.Folder + "/ClientValidationP3.unity");
                Step("images saved");
                string bundles = Path.GetFullPath("client-p3-player-smoke"); Directory.CreateDirectory(bundles);
                var manifest = BuildPipeline.BuildAssetBundles(bundles, new[] { new AssetBundleBuild { assetBundleName = "vlat-client-p3-preflight", assetNames = new[] { P3Prefab } } },
                    BuildAssetBundleOptions.ForceRebuildAssetBundle, BuildTarget.StandaloneWindows64);
                checks["unity_player_assetbundle_built"] = manifest != null;
                checks["material_contacts_receiver"] = "NOT RUN (VRChat SDK 3.10.6+ separate project; card 24 has the KD_P3_MC material only)";
                checks["sdk_build_and_test"] = "NOT RUN (human only)"; checks["client_items"] = "NOT RUN";
                File.WriteAllText(Path.Combine(Output, "preflight-p3.json"), JsonConvert.SerializeObject(checks, Formatting.Indented));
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

        private static void Isolate(GameObject root, params string[] names)
        {
            foreach (var r in root.GetComponentsInChildren<Renderer>(true)) r.enabled = Array.IndexOf(names, r.gameObject.name) >= 0;
        }

        // Expected view from the head proxy (the cards' rootBone): yaw, pitch of the camera in the proxy frame (H1: TRS(proxy, 1)).
        private static double[] HeadView(GameObject root, Vector3 camera, int id)
        {
            var r = root.transform.Find("P3Card" + id).GetComponent<SkinnedMeshRenderer>();
            Transform frame = r.rootBone;
            Vector3 local = Quaternion.Inverse(frame.rotation) * (camera - frame.position);
            return new double[] { Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg, Mathf.Asin(Mathf.Clamp(local.y / local.magnitude, -1, 1)) * Mathf.Rad2Deg };
        }

        private static Dictionary<string, object> AddP3(GameObject root)
        {
            Transform head = Find(root.transform, "Head"), neck = Find(root.transform, "Neck"), proxy = Find(head, "CanonicalHeadProxy");
            Transform chest = Find(root.transform, "Chest") ?? Find(root.transform, "Spine") ?? Find(root.transform, "Hips");
            if (head == null || neck == null || proxy == null || chest == null) throw new InvalidOperationException("Head / Neck / CanonicalHeadProxy / Chest not found");
            // H1 / H2 card: rootBone below a static x2 parent. H1 (model = TRS(rootBone, 1)) gives column lengths 1, H2 (lossy scale) gives 2.
            Transform doubled = new GameObject("P3StaticScale2").transform; doubled.SetParent(proxy, false); doubled.localScale = Vector3.one * 2;
            Transform proxy2 = new GameObject("P3HeadProxyUnderScale2").transform; proxy2.SetParent(doubled, false);
            Texture2D proof = ProofTexture();
            var expected = new Dictionary<string, object>();
            foreach (int id in Centres.Keys)
            {
                float rendererScale = id == 22 ? 100 : 1;
                Transform node = new GameObject("P3Card" + id).transform; node.SetParent(root.transform, false); node.localScale = Vector3.one * rendererScale;
                Vector3 c = Centres[id];
                var pos = new List<Vector3>(); var uv = new List<Vector2>(); var rest = new List<Vector3>();
                foreach (Vector2 q in new[] { new Vector2(0, 0), new Vector2(2, 0), new Vector2(0, 2) })
                {
                    Vector3 world = root.transform.TransformPoint(c + new Vector3((q.x - .5f) * CardWidth, (q.y - .5f) * CardHeight, 0));
                    pos.Add(node.InverseTransformPoint(world)); uv.Add(new Vector2(1 - q.x, q.y)); rest.Add(root.transform.InverseTransformPoint(world));
                }
                Vector3 n = node.InverseTransformDirection(Vector3.forward).normalized, t = node.InverseTransformDirection(Vector3.right).normalized;
                Transform[] bones = id == 25 ? new[] { chest, neck } : new[] { head, neck };
                BoneWeight bw = id == 23 ? new BoneWeight { boneIndex0 = 0, weight0 = .5f, boneIndex1 = 1, weight1 = .5f } : new BoneWeight { boneIndex0 = 0, weight0 = 1 };
                Mesh mesh = Build("P3Card" + id, node, bones, pos, uv, rest, new[] { 0, 2, 1 }, n, t, bw);
                Transform rootBone = id == 21 ? proxy2 : (id == 25 ? chest : proxy);
                Material m = Card(id, 0, Bake(node, rootBone, bones[0], mesh, TestDeltaWorld), proof);
                if (id == 24)
                {
                    // Keyword and its [Toggle] property together: Unity resets the keyword to the property's value when it validates the
                    // material (the first client screenshot on 2026-12-04 showed card 24 without the Material Contacts variant).
                    m.SetFloat("_MaterialContacts", 1);
                    m.EnableKeyword("KD_P3_MC");
                }
                if (id == 29)
                {
                    // Golden vector (card_p3 test_card_p3.REFERENCE): must decode to the frozen 34 bytes.
                    m.SetFloat("_TestMode", 1); m.SetVector("_TestColumns", new Vector4(1, 2, 0.5f, 0)); m.SetVector("_TestAngles", new Vector4(90, -45, 1, 0));
                    m.SetFloat("_CardId", 1);
                }
                Renderer(node, mesh, bones, rootBone, m);
                expected["card" + id] = new Dictionary<string, object>
                {
                    ["renderer_scale"] = rendererScale, ["bones"] = id == 23 ? "Head 0.5 + Neck 0.5" : (id == 25 ? "Chest 1" : "Head 1"),
                    ["root_bone"] = rootBone.name,
                    ["column_length_H1"] = 1.0, ["column_length_H2"] = id == 21 ? 2.0 : 1.0,
                    ["normal_length_per_avatar_scale"] = rendererScale, ["world_scale_per_avatar_scale"] = 1.0, ["s1_ratio"] = 1.0,
                    ["golden"] = id == 29, ["material_contacts"] = id == 24,
                };
            }
            // Long-arm S1 marker: sphere moved 1 m to the side by S1 (weight 1); the white target ring is placed there in the mesh.
            {
                Transform node = new GameObject("P3LongArmMarker").transform; node.SetParent(root.transform, false);
                Vector3 start = LongArmStart;
                Mesh sphere = Sphere("P3LongArmMarker", node, root.transform, new[] { head, neck }, start, 0.02f);
                Renderer(node, sphere, new[] { head, neck }, proxy, Card(30, 1, Bake(node, proxy, head, sphere, LongArmWorld), proof));
                Transform target = new GameObject("P3LongArmTarget").transform; target.SetParent(root.transform, false);
                Mesh ring = Ring("P3LongArmTarget", target, root.transform, new[] { head, neck }, start + LongArmWorld, 0.03f, 0.008f, null);
                Renderer(target, ring, new[] { head, neck }, proxy, Card(31, 3, Vector4.zero, proof));
                expected["long_arm"] = new Dictionary<string, object> { ["delta_world_m"] = new[] { LongArmWorld.x, LongArmWorld.y, LongArmWorld.z },
                    ["pass"] = "the magenta sphere is centred in the white ring (1 % of scale = 10 mm, about 4.5 px in capture 1)" };
            }
            // Aiming rings on the head -> view-centre line (t = 0.25, 0.5, 0.75): concentric when the chosen view centre is the camera.
            {
                Transform node = new GameObject("P3AimRings").transform; node.SetParent(root.transform, false);
                Mesh rings = Ring("P3AimRings", node, root.transform, new[] { head, neck }, Vector3.zero, 1f, 0.12f, new[] { 0.25f, 0.5f, 0.75f });
                Renderer(node, rings, new[] { head, neck }, proxy, Card(32, 2, Vector4.zero, proof));
            }
            return expected;
        }

        /// <summary>S1: Q D / |n| with Q the orthonormal part of L_M^-1 (B_bone P_bone) at rest; M = TRS(rootBone, 1) (H1, measured in E2). w = |D| (m).</summary>
        private static Vector4 Bake(Transform node, Transform rootBone, Transform bone, Mesh mesh, Vector3 deltaWorld)
        {
            Matrix4x4 model = Matrix4x4.TRS(rootBone.position, rootBone.rotation, Vector3.one);
            Matrix4x4 g = model.inverse * bone.localToWorldMatrix * mesh.bindposes[0];
            float c = Mathf.Pow(Mathf.Abs(g.determinant), 1f / 3f);
            Vector3 d = node.InverseTransformVector(deltaWorld);
            Vector3 s1 = g.MultiplyVector(d) / c / mesh.normals[0].magnitude;
            return new Vector4(s1.x, s1.y, s1.z, deltaWorld.magnitude);
        }

        private static Mesh Build(string name, Transform node, Transform[] bones, List<Vector3> pos, List<Vector2> uv, List<Vector3> rest, int[] tris,
            Vector3 n, Vector3 t, BoneWeight bw)
        {
            var m = new Mesh { name = "ClientP3" + name };
            m.SetVertices(pos); m.SetUVs(0, uv); m.SetUVs(2, rest); m.SetTriangles(tris, 0);
            var normals = new Vector3[pos.Count]; var tangents = new Vector4[pos.Count]; var weights = new BoneWeight[pos.Count];
            for (int i = 0; i < pos.Count; ++i) { normals[i] = n; tangents[i] = new Vector4(t.x, t.y, t.z, 1); weights[i] = bw; }
            m.normals = normals; m.tangents = tangents; m.boneWeights = weights;
            var bind = new Matrix4x4[bones.Length]; for (int i = 0; i < bones.Length; ++i) bind[i] = bones[i].worldToLocalMatrix * node.localToWorldMatrix;
            m.bindposes = bind; m.RecalculateBounds();
            AssetDatabase.CreateAsset(m, ClientAvatarAssets.Folder + "/" + name + ".asset");
            return m;
        }

        private static Mesh Sphere(string name, Transform node, Transform root, Transform[] bones, Vector3 centre, float radius)
        {
            var pos = new List<Vector3>(); var uv = new List<Vector2>(); var rest = new List<Vector3>(); var tris = new List<int>();
            const int rings = 8, segments = 12;
            for (int r = 0; r <= rings; ++r)
                for (int s = 0; s <= segments; ++s)
                {
                    float th = Mathf.PI * r / rings, ph = 2 * Mathf.PI * s / segments;
                    Vector3 p = centre + radius * new Vector3(Mathf.Sin(th) * Mathf.Cos(ph), Mathf.Cos(th), Mathf.Sin(th) * Mathf.Sin(ph));
                    Vector3 world = root.TransformPoint(p);
                    pos.Add(node.InverseTransformPoint(world)); uv.Add(Vector2.zero); rest.Add(p);
                }
            for (int r = 0; r < rings; ++r)
                for (int s = 0; s < segments; ++s)
                {
                    int a = r * (segments + 1) + s, b = a + segments + 1;
                    tris.AddRange(new[] { a, b, a + 1, a + 1, b, b + 1 });
                }
            // One normal for all vertices: S1 uses |normalOS| (the same everywhere), so the sphere moves rigidly.
            return Build(name, node, bones, pos, uv, rest, tris.ToArray(), node.InverseTransformDirection(Vector3.forward).normalized,
                node.InverseTransformDirection(Vector3.right).normalized, new BoneWeight { boneIndex0 = 0, weight0 = 1 });
        }

        // Ring(s) as thin annuli. Static target: placed at centre facing +z. Aiming rings (fractions != null): uv = ring coordinates, rest.x = t.
        private static Mesh Ring(string name, Transform node, Transform root, Transform[] bones, Vector3 centre, float radius, float width, float[] fractions)
        {
            var pos = new List<Vector3>(); var uv = new List<Vector2>(); var rest = new List<Vector3>(); var tris = new List<int>();
            const int segments = 48;
            foreach (float t in fractions ?? new[] { 0f })
            {
                int start = pos.Count;
                for (int s = 0; s <= segments; ++s)
                {
                    float a = 2 * Mathf.PI * s / segments;
                    foreach (float k in new[] { 1 - width / radius, 1 })
                    {
                        Vector2 ring = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * k;
                        Vector3 p = fractions == null ? centre + new Vector3(ring.x, ring.y, 0) * radius : centre;
                        pos.Add(node.InverseTransformPoint(root.TransformPoint(p))); uv.Add(ring); rest.Add(fractions == null ? p : new Vector3(t, 0, 0));
                    }
                }
                for (int s = 0; s < segments; ++s)
                {
                    int a = start + 2 * s;
                    tris.AddRange(new[] { a, a + 2, a + 1, a + 1, a + 2, a + 3 });
                }
            }
            return Build(name, node, bones, pos, uv, rest, tris.ToArray(), node.InverseTransformDirection(Vector3.forward).normalized,
                node.InverseTransformDirection(Vector3.right).normalized, new BoneWeight { boneIndex0 = 0, weight0 = 1 });
        }

        private static Texture2D ProofTexture()
        {
            var tex = new Texture2D(4, 4, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point, name = "P3Proof" };
            for (int y = 0; y < 4; ++y) for (int x = 0; x < 4; ++x) tex.SetPixel(x, y, (x + y) % 2 == 0 ? Color.cyan : Color.magenta);
            tex.Apply();
            AssetDatabase.CreateAsset(tex, ClientAvatarAssets.Folder + "/P3Proof.asset");
            return tex;
        }

        private static Material Card(int id, int role, Vector4 s1, Texture2D proof)
        {
            var m = new Material(Shader.Find(ShaderName)) { name = "P3Card" + id };
            m.SetFloat("_CardId", id); m.SetFloat("_Role", role); m.SetVector("_S1Vector", s1); m.SetTexture("_ProofTex", proof);
            m.SetVector("_NegativeExpect", new Vector4(1.5f, 0, 0, 0)); m.SetFloat("_AimRadius", 0.03f);
            AssetDatabase.CreateAsset(m, ClientAvatarAssets.Folder + "/P3Card" + id + ".mat");
            return m;
        }

        private static void Renderer(Transform node, Mesh mesh, Transform[] bones, Transform root, Material m)
        {
            var r = node.gameObject.AddComponent<SkinnedMeshRenderer>();
            // Fixed bounds around the rootBone, not updateWhenOffscreen: Unity would cull by the skinned (undisplaced) vertices, and the
            // shader moves the long-arm sphere 1 m away and builds the aiming rings on the view line (found in the second preflight).
            r.sharedMesh = mesh; r.bones = bones; r.rootBone = root; r.sharedMaterial = m; r.quality = SkinQuality.Bone4; r.updateWhenOffscreen = false;
            r.localBounds = new Bounds(Vector3.zero, new Vector3(6, 6, 6)); // diagnostic bounds only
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
