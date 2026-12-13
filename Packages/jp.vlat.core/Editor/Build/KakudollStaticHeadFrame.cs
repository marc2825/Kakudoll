using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace VLat.Editor.Authoring
{
    /// <summary>
    /// 静的経路（VRChat向け）のrootBone。頭部の子に、頭部と同じ位置・回転でスケール1のTransform（<see cref="ObjectName"/>）を作り、
    /// VRChatのHead Chop（一人称で頭部のBoneをほぼ0に縮める）から外します（DECISIONS.md K-071）。
    /// </summary>
    /// <remarks>
    /// SkinnedMeshRendererのboundsはrootBoneの局所空間でスケールを含むため、rootBoneを頭部そのものにすると、updateWhenOffscreenが無効のRendererは
    /// 一人称でboundsがほぼ0になって描画されないおそれがあります（Modular Avatarの FixupHeadChopRootBone と同じ対策）。
    /// VRChat SDKに依存しないよう、VRCHeadChopは型の名前で探し、値はreflectionで書きます。描画のObject行列は TRS(頭部の位置, 頭部の回転, 1) のままです。
    /// </remarks>
    internal static class KakudollStaticHeadFrame
    {
        /// <summary>作るTransformの名前。</summary>
        internal const string ObjectName = "Kakudoll Head Frame";

        /// <summary>VRCHeadChopを付けるGameObjectの名前（アバターのルートの子）。</summary>
        internal const string HeadChopObjectName = "Kakudoll Head Chop";

        internal const string HeadChopTypeName = "VRC.SDK3.Avatars.Components.VRCHeadChop";

        // VRChat SDK 3.10.5 の VRCHeadChop.MaxComponentCount（型から読めないときに使う）。
        private const int DefaultMaxComponentCount = 16;

        /// <summary>
        /// 頭部の子に <see cref="ObjectName"/> を作り、VRCHeadChopで一人称のスケールを元の大きさ（scaleFactor 1、AlwaysApply）にし、
        /// このTransformを揺らすPhysBoneの除外の一覧に加えます。報告の行と警告をreport・warningsに書きます。
        /// </summary>
        internal static Transform Create(Transform avatarRoot, Transform head, List<string> report, List<string> warnings)
        {
            if (avatarRoot == null || head == null) throw new ArgumentException("アバターのルートと頭部が必要です。");
            var frame = new GameObject(ObjectName).transform;
            frame.SetParent(head, false);
            frame.localPosition = Vector3.zero;
            frame.localRotation = Quaternion.identity;
            frame.localScale = Vector3.one;

            var excluded = KakudollDynamicBones.Exclude(avatarRoot, frame, out var failed);
            if (failed != 0)
                warnings.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "頭部の下のPhysBone {0} 件の除外の一覧に {1} を加えられませんでした。この部品がrootBoneを揺らすと、視点依存の形状と外観がずれます。", failed, ObjectName));
            var chop = AddHeadChop(avatarRoot, frame, warnings);
            report.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "{0}: VRCHeadChop {1}、PhysBoneの除外に追加 {2} 件", PathOf(avatarRoot, frame),
                chop ? "（scaleFactor 1、AlwaysApply）" : "なし（一人称で体が描画されないことがある）", excluded));
            return frame;
        }

        // VRCHeadChopを付ける。付けられたらtrue。
        private static bool AddHeadChop(Transform avatarRoot, Transform frame, List<string> warnings)
        {
            var type = FindType(HeadChopTypeName);
            if (type == null)
            {
                warnings.Add("VRChat SDKのVRCHeadChopが見つかりません。rootBoneを頭部の下にしたRendererは、一人称で体が描画されないことがあります。");
                return false;
            }
            var limit = type.GetField("MaxComponentCount", BindingFlags.Public | BindingFlags.Static);
            var max = limit != null && limit.IsLiteral && limit.GetRawConstantValue() is int value
                ? value : DefaultMaxComponentCount;
            var existing = avatarRoot.GetComponentsInChildren(type, true).Length;
            if (existing >= max)
            {
                warnings.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "アバターにVRCHeadChopがすでに {0} 個（上限 {1}）あるため、{2} を一人称で縮めない設定を付けられません。一人称で体が描画されないことがあります。",
                    existing, max, ObjectName));
                return false;
            }
            var holder = new GameObject(HeadChopObjectName);
            holder.transform.SetParent(avatarRoot, false);
            try
            {
                var component = holder.AddComponent(type);
                var boneType = type.GetNestedType("HeadChopBone", BindingFlags.Public);
                var targetBones = type.GetField("targetBones", BindingFlags.Public | BindingFlags.Instance);
                var transformField = boneType?.GetField("transform", BindingFlags.Public | BindingFlags.Instance);
                var scaleField = boneType?.GetField("scaleFactor", BindingFlags.Public | BindingFlags.Instance);
                var conditionField = boneType?.GetField("applyCondition", BindingFlags.Public | BindingFlags.Instance);
                if (component == null || boneType == null || targetBones == null || transformField == null || scaleField == null || conditionField == null ||
                    !conditionField.FieldType.IsEnum || !Enum.IsDefined(conditionField.FieldType, "AlwaysApply"))
                    throw new MissingMemberException(HeadChopTypeName);
                var bone = Activator.CreateInstance(boneType);
                transformField.SetValue(bone, frame);
                scaleField.SetValue(bone, 1f);
                conditionField.SetValue(bone, Enum.Parse(conditionField.FieldType, "AlwaysApply"));
                var array = Array.CreateInstance(boneType, 1);
                array.SetValue(bone, 0);
                targetBones.SetValue(component, array);
                type.GetField("globalScaleFactor", BindingFlags.Public | BindingFlags.Instance)?.SetValue(component, 1f);
                return true;
            }
            catch (Exception exception) when (exception is MissingMemberException || exception is ArgumentException || exception is TargetException)
            {
                Object.DestroyImmediate(holder);
                warnings.Add("VRCHeadChopの形が想定と違うため（VRChat SDKの版の違い）、" + ObjectName + " を一人称で縮めない設定を付けられませんでした。一人称で体が描画されないことがあります。");
                return false;
            }
        }

        // 完全名で型を探す。複数のアセンブリにあるとき（試験専用の偽物とVRChat SDKの両方があるとき）は、VRChat SDKのアセンブリを優先する。
        private static Type FindType(string fullName)
        {
            Type found = null;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var type = assembly.GetType(fullName, false);
                if (type == null || !typeof(Component).IsAssignableFrom(type)) continue;
                if (assembly.GetName().Name.StartsWith("VRCSDK", StringComparison.Ordinal)) return type;
                found ??= type;
            }
            return found;
        }

        private static string PathOf(Transform root, Transform target)
        {
            var parts = new List<string>();
            for (var t = target; t != null && t != root; t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts);
        }
    }
}
