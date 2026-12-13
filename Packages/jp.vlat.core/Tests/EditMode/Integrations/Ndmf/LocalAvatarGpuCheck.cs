#if KAKUDOLL_AVATARS_SDK
using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using VLat.Editor.Authoring;
using VLat.Runtime;
using VLat.Tests.Edit;
using static VLat.Tests.Edit.KakudollGpuRobustnessTests;
using Object = UnityEngine.Object;

namespace VLat.Tests.Ndmf
{
    // NDMF 後の実データを点として描く。画像は保存しない。最適化で頂点順が変わるケースは専用の統合試験で扱う。
    internal static class LocalAvatarGpuCheck
    {
        private static bool Target(Material m) => m != null && m.HasProperty("_KdGeometry") &&
            m.GetFloat("_KdGeometry") > .5f && m.GetVector("_KdRowsA").z >= 0;

        internal static void Measure(GameObject avatar, bool moving, float[] mask, string hash)
        {
            var renderer = avatar.GetComponentsInChildren<SkinnedMeshRenderer>().Single(r => r.sharedMaterials.Any(Target));
            var material = renderer.sharedMaterials.Single(Target);
            Assert.That(KakudollLilToonVariants.IsVariant(material.shader), Is.True);
            Assert.That(material.GetFloat("_KdHeadSource"), Is.EqualTo(1f));
            Assert.That(material.GetFloat("_KdGeometryLinear"), Is.EqualTo(1f));
            Assert.That(material.GetTexture("_KdDelta"), Is.Not.Null);
            Assert.That(material.GetTexture("_KdLut"), Is.Not.Null);
            var frame = renderer.rootBone;
            Assert.That(frame.name, Is.EqualTo(KakudollStaticHeadFrame.ObjectName));
            HeadChopAssertions.Check(avatar.transform, frame);
            var dynamicBones = KakudollDynamicBones.Find(avatar.transform);
            Assert.That(dynamicBones.Contains(frame), Is.False);
            var head = frame.parent;
            var mesh = renderer.sharedMesh;
            Assert.That(mesh.vertexCount, Is.EqualTo(mask.Length));
            Assert.That(PositionHashUtility.Calculate(mesh), Is.EqualTo(hash), "頂点位置か順序が変わったため、元のマスクで比較できません。");
            var camera = new GameObject("Kakudoll Local Probe").AddComponent<Camera>();
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.clear;
            void View(float yaw, float pitch)
            {
                var direction = Quaternion.Euler(-pitch, yaw, 0) * Vector3.forward;
                camera.transform.position = head.position + head.TransformVector(direction).normalized * .8f;
                camera.transform.LookAt(head.position, head.up);
            }

            try
            {
                CheckLilToon(renderer, camera, View);
                using var probe = new IndexProbe(renderer, head, mesh, material);
                probe.RemoveDriver();
                View(0, 0);
                probe.Geometry = false;
                var rest = probe.Read(camera, 0);
                probe.Geometry = true;
                double worst = 0;
                foreach (var (yaw, pitch, mm) in new[] { (0, 0, 0), (-60, 0, 0), (30, 0, 6), (60, -25, 6),
                    (60, 0, 12), (60, 25, 15), (150, 0, 0), (60, 70, 0) })
                {
                    View(yaw, pitch);
                    var deformed = probe.Read(camera, 0);
                    for (int i = 0; i < rest.Length; ++i)
                    {
                        var expected = head.forward * (mask[i] * mm * .001f);
                        var error = deformed[i] - rest[i] - new Vector3d { X = expected.x, Y = expected.y, Z = expected.z };
                        worst = Math.Max(worst, error.Magnitude * 1000);
                    }
                    if (yaw == 0 || yaw == -60)
                    {
                        var color = probe.Read(camera, 4)[0];
                        Assert.That(color.X, yaw == 0 ? Is.EqualTo(1).Within(.005) : Is.LessThan(.55));
                        Assert.That(color.Z, Is.EqualTo(1).Within(.005));
                    }
                }
                Debug.Log($"[Local-Avatar] rest worst={worst:F6} mm");
                Assert.That(worst, Is.LessThanOrEqualTo(.1));

                double scaleError = 0;
                var initialScale = avatar.transform.localScale;
                foreach (var scale in new[] { .5f, 2f })
                {
                    avatar.transform.localScale = initialScale * scale;
                    View(60, 0);
                    probe.Geometry = false;
                    var before = probe.Read(camera, 0);
                    probe.Geometry = true;
                    var after = probe.Read(camera, 0);
                    for (int i = 0; i < before.Length; ++i)
                        scaleError = Math.Max(scaleError, Math.Abs((after[i] - before[i]).Magnitude * 1000 - 12 * scale * mask[i]));
                }
                avatar.transform.localScale = initialScale;
                Debug.Log($"[Local-Avatar] scale worst={scaleError:F6} mm");
                Assert.That(scaleError, Is.LessThanOrEqualTo(.1));

                var weights = mesh.boneWeights;
                var bones = renderer.bones;
                var bind = mesh.bindposes;
                var delta = renderer.transform.InverseTransformVector(head.forward * .012f);
                void CheckPose(string label)
                {
                    View(60, 0);
                    probe.Geometry = false;
                    var posed = probe.Read(camera, 0);
                    probe.Geometry = true;
                    var on = probe.Read(camera, 0);
                    View(0, 0);
                    var off = probe.Read(camera, 0);
                    // ボーンごとに差分を運んでから重みで合成する。長さだけでは向きの誤りを検出できない。
                    var perBone = bones.Select((b, i) => b == null ? Vector3.zero : b.TransformVector(bind[i].MultiplyVector(delta))).ToArray();
                    double pose = 0, residual = 0, neutral = 0;
                    for (int i = 0; i < posed.Length; ++i)
                    {
                        var w = weights[i];
                        var expected = mask[i] * (w.weight0 * perBone[w.boneIndex0] + w.weight1 * perBone[w.boneIndex1] +
                            w.weight2 * perBone[w.boneIndex2] + w.weight3 * perBone[w.boneIndex3]);
                        var error = on[i] - posed[i] - new Vector3d { X = expected.x, Y = expected.y, Z = expected.z };
                        if (mask[i] > 0) pose = Math.Max(pose, (posed[i] - rest[i]).Magnitude * 1000);
                        residual = Math.Max(residual, error.Magnitude * 1000);
                        neutral = Math.Max(neutral, (off[i] - posed[i]).Magnitude * 1000);
                    }
                    Debug.Log($"[Local-Avatar] {label} pose={pose:F4} mm LBS={residual:F6} mm neutral={neutral:F6} mm");
                    Assert.That(pose, Is.GreaterThan(.1), "表情またはボーンが変化していません。");
                    Assert.That(residual, Is.LessThanOrEqualTo(.1), label);
                    Assert.That(neutral, Is.LessThanOrEqualTo(.1), label);
                }

                if (moving)
                {
                    var bone = weights.Select(w => bones[w.boneIndex0])
                        .Where(b => b != null && b.IsChildOf(head) && dynamicBones.Contains(b))
                        .GroupBy(b => b).OrderByDescending(g => g.Count()).First().Key;
                    var original = bone.localRotation;
                    try
                    {
                        foreach (var (label, axis) in new[] { ("Z", Vector3.forward), ("X", Vector3.right),
                            ("Y", Vector3.up), ("XYZ", Vector3.one.normalized) })
                        {
                            foreach (var angle in new[] { 20, -20 })
                            {
                                bone.localRotation = original * Quaternion.AngleAxis(angle, axis);
                                CheckPose(label + angle);
                            }
                        }
                    }
                    finally { bone.localRotation = original; }
                }
                else
                {
                    probe.SetShapeWeight(100);
                    CheckPose("BlendShape");
                }
            }
            finally { Object.DestroyImmediate(camera.gameObject); }
        }

        // 頂点の読み戻しとは別に製品 Shader の pass を通す。NDMF の複製の対象 Renderer だけを描き、画素は保存しない。
        private static void CheckLilToon(SkinnedMeshRenderer renderer, Camera camera, Action<float, float> view)
        {
            const int size = 256, layer = 29;
            var previousLayer = renderer.gameObject.layer;
            var previousMask = camera.cullingMask;
            var previousActive = RenderTexture.active;
            var previousAsync = ShaderUtil.allowAsyncCompilation;
            var target = RenderTexture.GetTemporary(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var pixels = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var light = new GameObject("Kakudoll Probe Light").AddComponent<Light>();
            light.type = LightType.Directional;
            light.transform.rotation = Quaternion.Euler(30, 160, 0);
            var original = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(original);
            var disabled = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(disabled);
            disabled.SetFloat("_KdEnabled", 0);
            Color32[] Render(MaterialPropertyBlock block)
            {
                renderer.SetPropertyBlock(block);
                camera.Render();
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                return pixels.GetPixels32();
            }
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                renderer.gameObject.layer = layer;
                camera.cullingMask = 1 << layer;
                camera.targetTexture = target;
                foreach (var angle in new[] { 0, -60, 60 })
                {
                    view(angle, 0);
                    var off = Render(disabled);
                    var on = Render(original);
                    int changed = 0;
                    for (int i = 0; i < on.Length; i++)
                        if (Math.Abs(off[i].r - on[i].r) + Math.Abs(off[i].g - on[i].g) + Math.Abs(off[i].b - on[i].b) > 12)
                            changed++;
                    Debug.Log($"[Local-Avatar] lilToon yaw={angle} changed={changed}");
                    if (angle == 0) Assert.That(changed, Is.Zero);
                    else Assert.That(changed, Is.GreaterThan(0), "lilToon の描画に差がありません。");
                }
            }
            finally
            {
                renderer.SetPropertyBlock(original);
                renderer.gameObject.layer = previousLayer;
                camera.cullingMask = previousMask;
                camera.targetTexture = null;
                RenderTexture.active = previousActive;
                RenderTexture.ReleaseTemporary(target);
                ShaderUtil.allowAsyncCompilation = previousAsync;
                Object.DestroyImmediate(pixels);
                Object.DestroyImmediate(light.gameObject);
            }
        }
    }
}
#endif
