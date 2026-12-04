using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Animations;

namespace VLat.Editor.Authoring
{
    /// <summary>
    /// 頭部に対して動くTransformの判定。GPU Runtimeの形状で、これらのBoneにweightを持つ頂点を頭部剛体として扱わず、局所枠（S2）で運ぶために使います。
    /// VRChat SDKに依存しないよう、部品は型の名前で探し、値はreflectionで読みます（読めなければ部品のTransformから広めに判定します）。
    /// </summary>
    /// <remarks>
    /// 判定する部品: VRC PhysBone（rootTransform以下のすべて。ignoreTransformsの部分木は除く）、DynamicBone（m_Root以下、m_Exclusionsを除く）、
    /// VRC Constraint（TargetTransformか部品のTransform）、UnityのConstraint（部品のTransform）。
    /// Animatorが動かすBone（耳・尻尾のアニメーションなど）は判定できません（ビルド報告と docs/product/CAPABILITY_MATRIX.md に書く制限）。
    /// </remarks>
    internal static class KakudollDynamicBones
    {
        private static readonly string[] PhysBoneTypes =
        {
            "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone", "VRC.Dynamics.VRCPhysBoneBase",
        };

        private const string VRChatConstraintNamespace = "VRC.SDK3.Dynamics.Constraint.Components.";
        private const string DynamicBoneType = "DynamicBone";

        /// <summary>アバターの中で、部品が動かすTransformの集合を返します。</summary>
        internal static HashSet<Transform> Find(Transform avatarRoot)
        {
            var moving = new HashSet<Transform>();
            if (avatarRoot == null) return moving;
            foreach (var component in avatarRoot.GetComponentsInChildren<Component>(true))
            {
                if (component == null || component is Transform) continue;
                var type = component.GetType();
                var name = type.FullName ?? string.Empty;
                if (IsPhysBone(type))
                    MarkSubtree(Read(component, "rootTransform") ?? component.transform, ReadList(component, "ignoreTransforms"), moving);
                else if (name == DynamicBoneType)
                    MarkSubtree(Read(component, "m_Root") ?? component.transform, ReadList(component, "m_Exclusions"), moving);
                else if (name.StartsWith(VRChatConstraintNamespace, StringComparison.Ordinal))
                    moving.Add(Read(component, "TargetTransform") ?? component.transform);
                else if (component is IConstraint)
                    moving.Add(component.transform);
            }
            return moving;
        }

        /// <summary>Compilerの <see cref="KakudollGpuCompileOptions.IsDynamicBone"/> に渡す判定。countは動くと判定したTransformの数。</summary>
        internal static Func<Transform, bool> Predicate(Transform avatarRoot, out int count)
        {
            var moving = Find(avatarRoot);
            count = moving.Count;
            return moving.Contains;
        }

        private static bool IsPhysBone(Type type)
        {
            for (var t = type; t != null; t = t.BaseType)
                if (Array.IndexOf(PhysBoneTypes, t.FullName) >= 0) return true;
            return false;
        }

        private static void MarkSubtree(Transform root, HashSet<Transform> ignores, HashSet<Transform> moving)
        {
            if (root == null || ignores.Contains(root)) return;
            moving.Add(root);
            for (var i = 0; i < root.childCount; i++) MarkSubtree(root.GetChild(i), ignores, moving);
        }

        private static object Member(Component component, string name)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            for (var type = component.GetType(); type != null; type = type.BaseType)
            {
                var field = type.GetField(name, flags | BindingFlags.DeclaredOnly);
                if (field != null) return field.GetValue(component);
                var property = type.GetProperty(name, flags | BindingFlags.DeclaredOnly);
                if (property != null && property.GetIndexParameters().Length == 0) return property.GetValue(component);
            }
            return null;
        }

        private static Transform Read(Component component, string name)
        {
            var value = Member(component, name) as Transform;
            return value != null ? value : null;
        }

        private static HashSet<Transform> ReadList(Component component, string name)
        {
            var result = new HashSet<Transform>();
            if (Member(component, name) is IEnumerable list)
                foreach (var item in list)
                    if (item is Transform t && t != null) result.Add(t);
            return result;
        }
    }
}
