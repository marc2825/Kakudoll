using System;
using UnityEngine;

// 試験専用の偽物: VRChat SDK の VRCHeadChop と同じ完全名と、同じ名前のフィールド（targetBones・globalScaleFactor・HeadChopBone の transform・
// scaleFactor・applyCondition）と定数（MaxComponentCount）だけを持つ（SDK 3.10.5 の DLL のメタデータで確かめた形）。
// KakudollStaticHeadFrame が SDK に依存せず、型の名前と reflection で VRCHeadChop を付けられることを確かめる。動作（一人称のスケール）はしない。
namespace VRC.SDK3.Avatars.Components
{
    /// <summary>試験専用: VRChat SDK の VRCHeadChop の偽物（動作はしない）。</summary>
    public sealed class VRCHeadChop : MonoBehaviour
    {
        /// <summary>アバターに付けられる数の上限（SDK 3.10.5 と同じ値）。</summary>
        public const int MaxComponentCount = 16;

        /// <summary>一人称のスケールを指定するBone。</summary>
        public HeadChopBone[] targetBones = new HeadChopBone[0];

        /// <summary>全体の倍率。</summary>
        public float globalScaleFactor = 1;

        /// <summary>一人称のスケールを指定するBoneの1つ。</summary>
        [Serializable]
        public class HeadChopBone
        {
            /// <summary>対象のTransform。</summary>
            public Transform transform;

            /// <summary>一人称のスケール（1 = 元の大きさ）。</summary>
            public float scaleFactor = 1;

            /// <summary>適用する条件。</summary>
            public ApplyCondition applyCondition;

            /// <summary>適用する条件（VR・Desktop）。</summary>
            public enum ApplyCondition
            {
                /// <summary>常に。</summary>
                AlwaysApply = 0,

                /// <summary>VRだけ。</summary>
                VrOnly = 1,

                /// <summary>VRでないときだけ。</summary>
                NonVrOnly = 2,
            }
        }
    }
}
