using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using VLat.Editor.Authoring;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.PhysBone.Components;
using Object = UnityEngine.Object;

namespace VLat.Tests.Edit
{
    // SDK と試験用の型は完全名が同じでも別の型。SDK があるプロジェクトでは実物の保存対象フィールドを検査する。
    internal static class HeadChopAssertions
    {
        internal static Type ComponentType => Type.GetType(typeof(VRCHeadChop).FullName + ", VRCSDK3A") ?? typeof(VRCHeadChop);

        internal static void Check(Transform root, Transform frame)
        {
            var chop = root.GetComponentsInChildren(ComponentType, true).Single();
            Assert.That(chop.transform.parent, Is.SameAs(root));
            Assert.That(chop.name, Is.EqualTo(KakudollStaticHeadFrame.HeadChopObjectName));
            using var serialized = new SerializedObject(chop);
            Assert.That(serialized.FindProperty("globalScaleFactor").floatValue, Is.EqualTo(1f));
            var targets = serialized.FindProperty("targetBones");
            Assert.That(targets.arraySize, Is.EqualTo(1));
            var target = targets.GetArrayElementAtIndex(0);
            Assert.That(target.FindPropertyRelative("transform").objectReferenceValue, Is.SameAs(frame));
            Assert.That(target.FindPropertyRelative("scaleFactor").floatValue, Is.EqualTo(1f));
            var condition = target.FindPropertyRelative("applyCondition");
            Assert.That(condition.enumNames[condition.enumValueIndex], Is.EqualTo("AlwaysApply"));
        }
    }

    /// <summary>
    /// 静的経路（VRChat向け）のビルドの部品の試験（描画なし）: 頭部に対して動くBoneの判定（PhysBone・Constraint）と、rootBoneを頭部にしたときの
    /// bounds（関節の回転とアバターのスケールの変化で、体の頂点がはみ出さないこと）と、Head Chopで縮まないrootBone（Kakudoll Head Frame）。
    /// </summary>
    public sealed class KakudollStaticRouteBuildTests
    {
        private readonly List<Object> _owned = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _owned) if (o != null) Object.DestroyImmediate(o);
            _owned.Clear();
        }

        /// <summary>
        /// PhysBoneはrootTransform以下（rootTransformがnullなら部品のTransform以下）を、ignoreTransformsの部分木を除いて、Constraintは部品のTransformを、
        /// 動くと判定することを検証します。頭部とその祖先は動くと判定しません。
        /// </summary>
        [Test]
        public void DynamicBones_FindsPhysBonesAndConstraints()
        {
            var root = New("DynamicAvatar", null);
            var head = New("Head", root);
            var hair = New("Hair", head);
            var hairTip = New("HairTip", hair);
            var ears = New("Ears", head);
            var earL = New("EarL", ears);
            var earR = New("EarR", ears);
            var ribbon = New("Ribbon", head);
            var accessory = New("Accessory", head);
            var still = New("Still", head);
            hair.gameObject.AddComponent<VRCPhysBone>();                        // rootTransform = null → 部品のTransform
            var earBone = head.gameObject.AddComponent<VRCPhysBone>();
            earBone.rootTransform = ears;
            earBone.ignoreTransforms.Add(earR);
            accessory.gameObject.AddComponent<ParentConstraint>();
            var moving = KakudollDynamicBones.Find(root);
            foreach (var t in new[] { hair, hairTip, ears, earL, accessory }) Assert.That(moving.Contains(t), Is.True, t.name + " は動く");
            Assert.That(moving.Contains(earR), Is.False, "ignoreTransformsの部分木は除く");
            foreach (var t in new[] { head, root, still, ribbon }) Assert.That(moving.Contains(t), Is.False, t.name + " は動かない");
            var predicate = KakudollDynamicBones.Predicate(root, out var count);
            Assert.That(count, Is.EqualTo(moving.Count));
            Assert.That(predicate(hairTip), Is.True);
            Assert.That(predicate(still), Is.False);
        }

        /// <summary>
        /// rootBoneを頭部にした体のMesh（脚・腕・BlendShapeあり）のboundsが、ビルドの後に関節を最大90°ずつ回し、アバターのスケールを0.5〜2倍に変えても、
        /// 全頂点のworld位置を含むことを検証します（200姿勢）。負対照: restの頂点だけを囲む頭部局所のboundsは、同じ姿勢ではみ出す。
        /// </summary>
        [Test]
        public void StaticBounds_ContainBodyUnderJointRotationsAndAvatarScale()
        {
            var (root, head, bones, body, mesh, shape) = NewBody();
            var rest = Skin(body, mesh, shape);
            var bounds = KakudollGpuCompiler.StaticBounds(body, head, 0, out var radius);
            Assert.That(radius, Is.GreaterThan(1.0).And.LessThan(3.0), "体の半径（m）");
            var tight = TightHeadBounds(head, rest);
            body.rootBone = head;
            body.localBounds = bounds;
            var random = new System.Random(20261204);
            var outside = 0;
            var outsideTight = 0;
            for (var trial = 0; trial < 200; trial++)
            {
                foreach (var bone in bones)
                    bone.localRotation = Quaternion.Euler((float)Rand(random, 90), (float)Rand(random, 90), (float)Rand(random, 90));
                root.localScale = Vector3.one * (float)Math.Exp(Rand(random, Math.Log(2)));
                var world = body.bounds;
                world.Expand(1e-4f * root.localScale.x);
                var tightWorld = Transformed(head, tight);
                foreach (var p in Skin(body, mesh, shape))
                {
                    if (!world.Contains(p)) outside++;
                    if (!tightWorld.Contains(p)) outsideTight++;
                }
            }
            Debug.Log($"[KakudollStaticRoute] bounds radius {radius:F3} m, outside {outside}, tight-negative-control outside {outsideTight}");
            Assert.That(outside, Is.Zero, "boundsの外の頂点");
            Assert.That(outsideTight, Is.GreaterThan(0), "負対照: restだけを囲むboundsははみ出す（試験が検出できること）");
        }

        /// <summary>
        /// HC1: 静的経路のrootBone（Kakudoll Head Frame）が頭部の子で、頭部と同じ位置・回転、スケール1になり、VRCHeadChop（偽物）でHead Chopから外れ、
        /// rootTransformが頭部のPhysBoneの除外の一覧に加わることを検証します。ほかのPhysBone（髪の部分木、頭部を除外済み）は変えません。
        /// </summary>
        [Test]
        public void HeadFrame_IsExcludedFromHeadChopAndPhysBones()
        {
            var root = New("FrameAvatar", null);
            var neck = New("Neck", root, new Vector3(0, 1.4f, 0));
            var head = New("Head", neck, new Vector3(0, 0.1f, 0.01f));
            head.localRotation = Quaternion.Euler(10, 20, 0);
            var hair = New("Hair", head, new Vector3(0, 0.1f, -0.05f));
            var headBone = head.gameObject.AddComponent<VRCPhysBone>();                // rootTransform = null → 頭部
            var hairBone = hair.gameObject.AddComponent<VRCPhysBone>();
            var neckBone = root.gameObject.AddComponent<VRCPhysBone>();
            neckBone.rootTransform = neck;
            neckBone.ignoreTransforms.Add(head);                                      // 頭部の部分木は除外済み
            var report = new List<string>();
            var warnings = new List<string>();
            var frame = KakudollStaticHeadFrame.Create(root, head, report, warnings);
            Assert.That(warnings, Is.Empty, string.Join("\n", warnings));
            Assert.That(frame.name, Is.EqualTo(KakudollStaticHeadFrame.ObjectName));
            Assert.That(frame.parent, Is.SameAs(head));
            Assert.That(frame.localPosition, Is.EqualTo(Vector3.zero));
            Assert.That(frame.localRotation, Is.EqualTo(Quaternion.identity));
            Assert.That(frame.localScale, Is.EqualTo(Vector3.one));
            Assert.That((frame.position - head.position).magnitude, Is.LessThan(1e-6f));
            Assert.That(Quaternion.Angle(frame.rotation, head.rotation), Is.LessThan(1e-3f));
            Assert.That(headBone.ignoreTransforms, Is.EqualTo(new[] { frame }), "頭部のPhysBoneは除外する");
            Assert.That(hairBone.ignoreTransforms, Is.Empty, "髪の部分木の外");
            Assert.That(neckBone.ignoreTransforms, Is.EqualTo(new[] { head }), "頭部を除外済み");
            HeadChopAssertions.Check(root, frame);
            Assert.That(report.Single(), Does.Contain("Neck/Head/" + KakudollStaticHeadFrame.ObjectName).And.Contain("PhysBoneの除外に追加 1 件"));
        }

        /// <summary>
        /// HC2: 体のMesh（SBと同じ試験体）のrootBoneを Kakudoll Head Frame にし、VRChatのHead Chopを模擬（頭部のスケール1e-4、VRCHeadChopのscaleFactor 1の効果として
        /// Head Frameのスケール1e4）して関節を最大90°ずつ回す200姿勢で、全頂点のworld位置がRenderer.boundsに入ることを検証します。
        /// 負対照: 同じboundsでrootBoneを頭部そのものにしたRendererは、boundsが縮んで頂点がはみ出す（一人称で描画されない）。条件は GPU_ROBUSTNESS.md §9。
        /// </summary>
        [Test]
        public void HeadFrame_KeepsBodyBoundsUnderHeadChop()
        {
            var (root, head, bones, body, mesh, shape) = NewBody();
            var bounds = KakudollGpuCompiler.StaticBounds(body, head, 0, out _);
            var frame = KakudollStaticHeadFrame.Create(root, head, new List<string>(), new List<string>());
            var control = New("Control", root).gameObject.AddComponent<SkinnedMeshRenderer>();
            control.sharedMesh = mesh; control.bones = bones; control.updateWhenOffscreen = false;
            control.rootBone = head; control.localBounds = bounds;
            body.rootBone = frame; body.localBounds = bounds;
            // Head Chopの模擬（VRChatの挙動の模型。実機の確認は VRCHAT_STATIC_ROUTE_CHECK.md の S-5）。
            head.localScale = Vector3.one * 1e-4f;
            frame.localScale = Vector3.one * 1e4f;
            var random = new System.Random(20261206);
            var outside = 0;
            var outsideControl = 0;
            for (var trial = 0; trial < 200; trial++)
            {
                foreach (var bone in bones)
                    bone.localRotation = Quaternion.Euler((float)Rand(random, 90), (float)Rand(random, 90), (float)Rand(random, 90));
                var world = body.bounds;
                world.Expand(1e-4f);
                var controlWorld = control.bounds;
                controlWorld.Expand(1e-4f);
                foreach (var p in Skin(body, mesh, shape))
                {
                    if (!world.Contains(p)) outside++;
                    if (!controlWorld.Contains(p)) outsideControl++;
                }
            }
            Debug.Log($"[KakudollStaticRoute] HC2 head chop: outside {outside}, rootBone-head negative control outside {outsideControl}, " +
                      $"bounds edge {body.bounds.size.x:F3} m vs control {control.bounds.size.x:F5} m");
            Assert.That(outside, Is.Zero, "Head Frameのboundsの外の頂点");
            Assert.That(outsideControl, Is.GreaterThan(0), "負対照: rootBoneが頭部だとboundsが縮む（試験が検出できること）");
        }

        /// <summary>HC3: アバターにVRCHeadChopがすでに上限（16）あるときは、17個目を付けずに警告し、Head Frameは作ることを検証します。</summary>
        [Test]
        public void HeadFrame_HeadChopLimit_Warns()
        {
            var root = New("ChopLimitAvatar", null);
            var head = New("Head", root, new Vector3(0, 1.5f, 0));
            var type = HeadChopAssertions.ComponentType;
            for (var i = 0; i < VRCHeadChop.MaxComponentCount; i++) New("Chop" + i, root).gameObject.AddComponent(type);
            var report = new List<string>();
            var warnings = new List<string>();
            var frame = KakudollStaticHeadFrame.Create(root, head, report, warnings);
            Assert.That(root.GetComponentsInChildren(type, true).Length, Is.EqualTo(VRCHeadChop.MaxComponentCount));
            Assert.That(warnings.Single(), Does.Contain("上限 16"));
            Assert.That(frame.parent, Is.SameAs(head));
            Assert.That(report.Single(), Does.Contain("VRCHeadChop なし"));
        }

        // 体の Mesh の試験体（脚・腕・BlendShape あり、rootBone = Hips、updateWhenOffscreen 無効）。
        private (Transform root, Transform head, Transform[] bones, SkinnedMeshRenderer body, Mesh mesh, Vector3[] shape) NewBody()
        {
            var root = New("BoundsAvatar", null);
            var hips = New("Hips", root, new Vector3(0, 1.0f, 0));
            var spine = New("Spine", hips, new Vector3(0, 0.2f, 0));
            var neck = New("Neck", spine, new Vector3(0, 0.3f, 0));
            var head = New("Head", neck, new Vector3(0, 0.1f, 0));
            var upperLeg = New("UpperLeg", hips, new Vector3(0.1f, -0.1f, 0));
            var lowerLeg = New("LowerLeg", upperLeg, new Vector3(0, -0.42f, 0));
            var foot = New("Foot", lowerLeg, new Vector3(0, -0.42f, 0.05f));
            var upperArm = New("UpperArm", spine, new Vector3(0.18f, 0.25f, 0));
            var lowerArm = New("LowerArm", upperArm, new Vector3(0.28f, 0, 0));
            var bones = new[] { hips, spine, neck, head, upperLeg, lowerLeg, foot, upperArm, lowerArm };
            var body = New("Body", root).gameObject.AddComponent<SkinnedMeshRenderer>();
            var vertices = new List<Vector3>();
            var weights = new List<BoneWeight>();
            var offsets = new[] { new Vector3(0.05f, 0, 0), new Vector3(-0.05f, 0, 0), new Vector3(0, 0.04f, 0.06f), new Vector3(0, -0.04f, -0.06f) };
            for (var b = 0; b < bones.Length; b++)
                foreach (var o in offsets)
                {
                    vertices.Add(body.transform.InverseTransformPoint(bones[b].position + o));
                    weights.Add(new BoneWeight { boneIndex0 = b, weight0 = 1 });
                    if (bones[b].parent == null || Array.IndexOf(bones, bones[b].parent) < 0) continue;
                    // 親との中間（50:50）の頂点。
                    vertices.Add(body.transform.InverseTransformPoint(Vector3.Lerp(bones[b].position, bones[b].parent.position, 0.5f) + o));
                    weights.Add(new BoneWeight { boneIndex0 = b, weight0 = 0.5f, boneIndex1 = Array.IndexOf(bones, bones[b].parent), weight1 = 0.5f });
                }
            var mesh = new Mesh { name = "BoundsBody" };
            _owned.Add(mesh);
            mesh.SetVertices(vertices);
            mesh.SetIndices(Enumerable.Range(0, vertices.Count).ToArray(), MeshTopology.Points, 0);
            mesh.boneWeights = weights.ToArray();
            mesh.bindposes = bones.Select(t => t.worldToLocalMatrix * body.transform.localToWorldMatrix).ToArray();
            var shape = new Vector3[vertices.Count];
            for (var i = 0; i < shape.Length; i++) if (weights[i].boneIndex0 == 6) shape[i] = new Vector3(0, 0, 0.12f);   // 足先を伸ばす
            mesh.AddBlendShapeFrame("Toe", 100, shape, null, null);
            mesh.RecalculateBounds();
            body.sharedMesh = mesh; body.bones = bones; body.rootBone = hips;
            body.updateWhenOffscreen = false;
            body.SetBlendShapeWeight(0, 100);
            return (root, head, bones, body, mesh, shape);
        }

        private Transform New(string name, Transform parent, Vector3 localPosition = default)
        {
            var go = new GameObject(name);
            if (parent == null) _owned.Add(go);
            else go.transform.SetParent(parent, false);
            go.transform.localPosition = localPosition;
            return go.transform;
        }

        private static double Rand(System.Random r, double max) => (r.NextDouble() * 2 - 1) * max;

        // Σ w B P (v + shape)（BlendShapeの重み100）。
        private static Vector3[] Skin(SkinnedMeshRenderer renderer, Mesh mesh, Vector3[] shape)
        {
            var bones = renderer.bones;
            var bind = mesh.bindposes;
            var vertices = mesh.vertices;
            var bw = mesh.boneWeights;
            var result = new Vector3[vertices.Length];
            for (var i = 0; i < vertices.Length; i++)
            {
                var v = vertices[i] + shape[i];
                var p = bw[i].weight0 * (bones[bw[i].boneIndex0].localToWorldMatrix * bind[bw[i].boneIndex0]).MultiplyPoint3x4(v);
                if (bw[i].weight1 > 0) p += bw[i].weight1 * (bones[bw[i].boneIndex1].localToWorldMatrix * bind[bw[i].boneIndex1]).MultiplyPoint3x4(v);
                result[i] = p;
            }
            return result;
        }

        // 負対照: restのworld位置を頭部局所で囲む最小の箱。
        private static Bounds TightHeadBounds(Transform head, Vector3[] world)
        {
            var b = new Bounds(head.InverseTransformPoint(world[0]), Vector3.zero);
            foreach (var p in world) b.Encapsulate(head.InverseTransformPoint(p));
            return b;
        }

        private static Bounds Transformed(Transform head, Bounds local)
        {
            var c = local.center; var e = local.extents;
            var b = new Bounds(head.TransformPoint(c), Vector3.zero);
            for (var k = 0; k < 8; k++)
                b.Encapsulate(head.TransformPoint(c + Vector3.Scale(e, new Vector3((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1))));
            return b;
        }
    }
}
