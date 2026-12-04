using System.Collections.Generic;
using UnityEngine;

// 試験専用の偽物: VRChat SDK の VRCPhysBone と同じ完全名と、同じ名前のフィールド（rootTransform・ignoreTransforms）だけを持つ。
// KakudollDynamicBones が SDK に依存せず、型の名前と reflection で PhysBone を読めることを確かめる。
// Editor 専用のアセンブリの MonoBehaviour は GameObject に付けられないため、試験のときだけコンパイルされる実行時のアセンブリ（VLat.Tests.Fakes）に置く。
// このアセンブリは VRChat SDK を参照しない（asmdef の overrideReferences）。
namespace VRC.SDK3.Dynamics.PhysBone.Components
{
    /// <summary>試験専用: VRChat SDK の VRCPhysBone の偽物（動作はしない）。</summary>
    public sealed class VRCPhysBone : MonoBehaviour
    {
        /// <summary>揺れの根のTransform（nullなら部品のTransform）。</summary>
        public Transform rootTransform;

        /// <summary>揺らさない部分木。</summary>
        public List<Transform> ignoreTransforms = new List<Transform>();
    }
}
