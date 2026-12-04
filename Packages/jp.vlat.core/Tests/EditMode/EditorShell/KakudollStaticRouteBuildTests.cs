using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Animations;
using VLat.Editor.Authoring;
using VRC.SDK3.Dynamics.PhysBone.Components;
using Object = UnityEngine.Object;

namespace VLat.Tests.Edit
{
    /// <summary>
    /// 静的経路（VRChat向け）のビルドの部品の試験（描画なし）: 頭部に対して動くBoneの判定（PhysBone・Constraint）と、rootBoneを頭部にしたときの
    /// bounds（関節の回転とアバターのスケールの変化で、体の頂点がはみ出さないこと）。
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
