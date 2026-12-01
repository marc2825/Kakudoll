using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using VLat.Core.Model;

namespace VLat.Runtime
{
    /// <summary>Shaderの系統です。プロファイルは系統ごとに意味（semantic）とプロパティの対応を持ちます。</summary>
    public enum KakudollShaderFamily
    {
        /// <summary>プロファイルのないShader。意味で指定したトラックは未対応として報告します。</summary>
        Unknown,

        /// <summary>Kakudollの参照Shader（Kakudoll/View-Dependent Toon）。</summary>
        KakudollToon,

        /// <summary>lilToon 2.x（Kakudollの拡張版を含む）。</summary>
        LilToon,

        /// <summary>UniVRMのMToon 1.0（VRM10/MToon10）。</summary>
        MToon10,

        /// <summary>UniVRMのMToon 0.x（VRM/MToon）。</summary>
        MToon0,

        /// <summary>Unity Standard。</summary>
        Standard,
    }

    /// <summary>意味の効き方です。</summary>
    public enum KakudollSemanticBehavior
    {
        /// <summary>プロパティにそのまま書きます。</summary>
        Property,

        /// <summary>輪郭線の表示: 輪郭線の幅のプロパティに0か1を掛けます（輪郭線のpassを持つShaderで有効）。</summary>
        OutlineWidthGate,
    }

    /// <summary>1つの意味の、あるShaderでの実装です。</summary>
    public sealed class KakudollSemanticBinding
    {
        internal KakudollSemanticBinding(string semantic, string property, ShaderPropertyType type, KakudollSemanticBehavior behavior, string note)
        {
            Semantic = semantic;
            Property = property;
            Type = type;
            Behavior = behavior;
            Note = note ?? string.Empty;
        }

        /// <summary>意味（<see cref="AppearanceSemantics"/>）。</summary>
        public string Semantic { get; }

        /// <summary>書き込むShaderのプロパティ名。</summary>
        public string Property { get; }

        /// <summary>プロパティの型（Float・Color・Vector・Texture）。</summary>
        public ShaderPropertyType Type { get; }

        /// <summary>効き方。</summary>
        public KakudollSemanticBehavior Behavior { get; }

        /// <summary>利用者向けの補足（単位や近似など）。</summary>
        public string Note { get; }
    }

    /// <summary>あるShaderの系統で使える意味の一覧です。</summary>
    public sealed class KakudollShaderProfile
    {
        private readonly Dictionary<string, KakudollSemanticBinding> _semantics;

        internal KakudollShaderProfile(KakudollShaderFamily family, string displayName, string mainColor, string outlineWidth,
            params KakudollSemanticBinding[] semantics)
        {
            Family = family;
            DisplayName = displayName;
            MainColorProperty = mainColor;
            OutlineWidthProperty = outlineWidth;
            _semantics = new Dictionary<string, KakudollSemanticBinding>(StringComparer.Ordinal);
            foreach (var s in semantics) _semantics[s.Semantic] = s;
        }

        /// <summary>系統。</summary>
        public KakudollShaderFamily Family { get; }

        /// <summary>表示名。</summary>
        public string DisplayName { get; }

        /// <summary>主色のプロパティ（不透明度を掛ける先）。</summary>
        public string MainColorProperty { get; }

        /// <summary>輪郭線の幅のプロパティ（輪郭線がなければnull）。</summary>
        public string OutlineWidthProperty { get; }

        /// <summary>対応する意味の一覧。</summary>
        public IEnumerable<KakudollSemanticBinding> Semantics => _semantics.Values;

        /// <summary>意味の実装を返します。対応しなければfalse。</summary>
        public bool TryGet(string semantic, out KakudollSemanticBinding binding) =>
            _semantics.TryGetValue(semantic ?? string.Empty, out binding);
    }

    /// <summary>
    /// 意味（semantic）をShaderのプロパティへ対応づけるプロファイルの一覧です（docs/product/CAPABILITY_MATRIX.md）。
    /// 名前にOutlineを含むプロパティがあるだけでは対応とみなさず、ここに載っているShaderの系統だけを対応とします。
    /// 実際にプロパティがあるかどうかは、適用するMaterialでもう一度確かめます（<see cref="Resolve"/>）。
    /// </summary>
    public static class KakudollShaderProfiles
    {
        /// <summary>KakudollのlilToon拡張Shaderの名前の接頭辞。</summary>
        public const string LilToonKakudollPrefix = "Kakudoll/lilToon";

        private static readonly KakudollShaderProfile KakudollToon = new KakudollShaderProfile(
            KakudollShaderFamily.KakudollToon, "Kakudoll View-Dependent Toon", "_Color", "_OutlineWidth",
            Float(AppearanceSemantics.OutlineWidth, "_OutlineWidth", "Object空間の幅（m）"),
            Color(AppearanceSemantics.OutlineColor, "_OutlineColor"),
            Gate("_OutlineWidth"),
            Color(AppearanceSemantics.ShadowColor, "_ShadeColor"),
            Float(AppearanceSemantics.ShadingThreshold, "_ShadeShift", "明暗の境界（N·L、−1〜1）"),
            Float(AppearanceSemantics.ShadingSoftness, "_ShadeSoftness", "境界のぼかしの幅（N·L）"),
            Vector(AppearanceSemantics.LightDirection, "_KdLightDirection", "xyz: World空間の向き、w: 混ぜる割合（0で元の光）"),
            Float(AppearanceSemantics.DepthOffset, "_KdDepthOffset", "視点へ近づける距離（m）"),
            Texture(AppearanceSemantics.MainTexture, "_MainTex"),
            Texture(AppearanceSemantics.ShadowTexture, "_ShadeTex"),
            Texture(AppearanceSemantics.EmissionTexture, "_EmissionMap"));

        private static readonly KakudollShaderProfile LilToon = new KakudollShaderProfile(
            KakudollShaderFamily.LilToon, "lilToon 2.x", "_Color", "_OutlineWidth",
            Float(AppearanceSemantics.OutlineWidth, "_OutlineWidth", "lilToonの輪郭線の幅（cm）"),
            Color(AppearanceSemantics.OutlineColor, "_OutlineColor"),
            Gate("_OutlineWidth"),
            Color(AppearanceSemantics.ShadowColor, "_ShadowColor"),
            Float(AppearanceSemantics.ShadingThreshold, "_ShadowBorder", "lilToonの影の境界（0〜1）"),
            Float(AppearanceSemantics.ShadingSoftness, "_ShadowBlur", "lilToonの影のぼかし（0〜1）"),
            Vector(AppearanceSemantics.LightDirection, "_LightDirectionOverride", "lilToonの光の向きの上書き"),
            Float(AppearanceSemantics.DepthOffset, "_KdDepthOffset", "Kakudollの拡張Shaderだけ（元のlilToonにはありません）"),
            Texture(AppearanceSemantics.MainTexture, "_MainTex"),
            Texture(AppearanceSemantics.ShadowTexture, "_ShadowColorTex"),
            Texture(AppearanceSemantics.EmissionTexture, "_EmissionMap"),
            Texture(AppearanceSemantics.NormalTexture, "_BumpMap"));

        private static readonly KakudollShaderProfile MToon10 = new KakudollShaderProfile(
            KakudollShaderFamily.MToon10, "MToon 1.0 (VRM10/MToon10)", "_Color", "_OutlineWidth",
            Float(AppearanceSemantics.OutlineWidth, "_OutlineWidth", "MToon 1.0の輪郭線の幅（_OutlineWidthModeの単位）"),
            Color(AppearanceSemantics.OutlineColor, "_OutlineColor"),
            Gate("_OutlineWidth"),
            Color(AppearanceSemantics.ShadowColor, "_ShadeColor"),
            Float(AppearanceSemantics.ShadingThreshold, "_ShadingShiftFactor"),
            Float(AppearanceSemantics.ShadingSoftness, "_ShadingToonyFactor", "大きいほど境界が硬い（ぼかしとは逆向き）"),
            Texture(AppearanceSemantics.MainTexture, "_MainTex"),
            Texture(AppearanceSemantics.ShadowTexture, "_ShadeTex"),
            Texture(AppearanceSemantics.EmissionTexture, "_EmissionMap"),
            Texture(AppearanceSemantics.NormalTexture, "_BumpMap"));

        private static readonly KakudollShaderProfile MToon0 = new KakudollShaderProfile(
            KakudollShaderFamily.MToon0, "MToon 0.x (VRM/MToon)", "_Color", "_OutlineWidth",
            Float(AppearanceSemantics.OutlineWidth, "_OutlineWidth"),
            Color(AppearanceSemantics.OutlineColor, "_OutlineColor"),
            Gate("_OutlineWidth"),
            Color(AppearanceSemantics.ShadowColor, "_ShadeColor"),
            Float(AppearanceSemantics.ShadingThreshold, "_ShadeShift"),
            Float(AppearanceSemantics.ShadingSoftness, "_ShadeToony", "大きいほど境界が硬い（ぼかしとは逆向き）"),
            Texture(AppearanceSemantics.MainTexture, "_MainTex"),
            Texture(AppearanceSemantics.ShadowTexture, "_ShadeTexture"),
            Texture(AppearanceSemantics.EmissionTexture, "_EmissionMap"),
            Texture(AppearanceSemantics.NormalTexture, "_BumpMap"));

        private static readonly KakudollShaderProfile Standard = new KakudollShaderProfile(
            KakudollShaderFamily.Standard, "Unity Standard", "_Color", null,
            Texture(AppearanceSemantics.MainTexture, "_MainTex"),
            Texture(AppearanceSemantics.EmissionTexture, "_EmissionMap"),
            Texture(AppearanceSemantics.NormalTexture, "_BumpMap"));

        /// <summary>Shaderの系統を返します。</summary>
        public static KakudollShaderFamily FamilyOf(Shader shader)
        {
            if (shader == null) return KakudollShaderFamily.Unknown;
            var name = shader.name ?? string.Empty;
            if (name == "Kakudoll/View-Dependent Toon") return KakudollShaderFamily.KakudollToon;
            if (IsLilToonName(name)) return KakudollShaderFamily.LilToon;
            if (name == "VRM10/MToon10") return KakudollShaderFamily.MToon10;
            if (name == "VRM/MToon") return KakudollShaderFamily.MToon0;
            if (name == "Standard") return KakudollShaderFamily.Standard;
            return KakudollShaderFamily.Unknown;
        }

        /// <summary>lilToon（元のlilToonとKakudollの拡張版）の名前かどうか。</summary>
        public static bool IsLilToonName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (name.StartsWith(LilToonKakudollPrefix, StringComparison.Ordinal) ||
                name.StartsWith("Hidden/" + LilToonKakudollPrefix, StringComparison.Ordinal)) return true;
            return name == "lilToon" || name.StartsWith("Hidden/lilToon", StringComparison.Ordinal) ||
                name.StartsWith("_lil/", StringComparison.Ordinal) || name.StartsWith("Hidden/ltspass", StringComparison.Ordinal);
        }

        /// <summary>系統のプロファイル。Unknownならnull。</summary>
        public static KakudollShaderProfile For(KakudollShaderFamily family)
        {
            switch (family)
            {
                case KakudollShaderFamily.KakudollToon: return KakudollToon;
                case KakudollShaderFamily.LilToon: return LilToon;
                case KakudollShaderFamily.MToon10: return MToon10;
                case KakudollShaderFamily.MToon0: return MToon0;
                case KakudollShaderFamily.Standard: return Standard;
                default: return null;
            }
        }

        /// <summary>Shaderのプロファイル。なければnull。</summary>
        public static KakudollShaderProfile For(Shader shader) => For(FamilyOf(shader));

        /// <summary>
        /// Materialで意味を実装するプロパティを返します。プロファイルがない、意味に未対応、Materialにそのプロパティがない（型が違う）場合はfalseと理由。
        /// </summary>
        public static bool Resolve(Material material, string semantic, out KakudollSemanticBinding binding, out string reason)
        {
            binding = null;
            reason = string.Empty;
            if (material == null || material.shader == null)
            {
                reason = "Materialがありません。";
                return false;
            }
            var profile = For(material.shader);
            if (profile == null)
            {
                reason = "Shader「" + material.shader.name + "」は意味（" + semantic + "）を持つプロファイルがありません（対応: Kakudoll Toon・lilToon 2.x・MToon・Standard）。";
                return false;
            }
            if (!profile.TryGet(semantic, out binding))
            {
                reason = profile.DisplayName + "は「" + semantic + "」に対応していません。";
                return false;
            }
            var index = material.shader.FindPropertyIndex(binding.Property);
            if (index < 0)
            {
                reason = profile.DisplayName + "の" + binding.Property + "がMaterial「" + material.name + "」のShaderにありません。";
                binding = null;
                return false;
            }
            var type = material.shader.GetPropertyType(index);
            var expected = binding.Type;
            if (!(type == expected || (expected == ShaderPropertyType.Float && type == ShaderPropertyType.Range)))
            {
                reason = binding.Property + "は" + type + "型です（" + expected + "を想定）。";
                binding = null;
                return false;
            }
            return true;
        }

        private static KakudollSemanticBinding Float(string semantic, string property, string note = null) =>
            new KakudollSemanticBinding(semantic, property, ShaderPropertyType.Float, KakudollSemanticBehavior.Property, note);

        private static KakudollSemanticBinding Color(string semantic, string property, string note = null) =>
            new KakudollSemanticBinding(semantic, property, ShaderPropertyType.Color, KakudollSemanticBehavior.Property, note);

        private static KakudollSemanticBinding Vector(string semantic, string property, string note = null) =>
            new KakudollSemanticBinding(semantic, property, ShaderPropertyType.Vector, KakudollSemanticBehavior.Property, note);

        private static KakudollSemanticBinding Texture(string semantic, string property, string note = null) =>
            new KakudollSemanticBinding(semantic, property, ShaderPropertyType.Texture, KakudollSemanticBehavior.Property, note);

        private static KakudollSemanticBinding Gate(string widthProperty) =>
            new KakudollSemanticBinding(AppearanceSemantics.Outline, widthProperty, ShaderPropertyType.Float, KakudollSemanticBehavior.OutlineWidthGate,
                "輪郭線の幅に0か1を掛けます");
    }
}
