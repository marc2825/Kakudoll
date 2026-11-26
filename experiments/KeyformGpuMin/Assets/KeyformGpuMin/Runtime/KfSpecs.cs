using System.Collections.Generic;
using UnityEngine;

namespace KeyformGpuMin
{
    /// <summary>The E1 accuracy conditions (fixed before the first Unity run; see PREREGISTRATION.md).</summary>
    public static class KfSpecs
    {
        public static readonly KfPose[] MainPoses =
        {
            KfPose.Rest, KfPose.HeadYaw37, KfPose.HeadPitchYawRoll, KfPose.NeckHead, KfPose.BodyYaw63, KfPose.ExprPos100,
            KfPose.ExprFull100, KfPose.Scale05, KfPose.Scale2, KfPose.Scale1e4
        };

        private static KfVariant V(string name, string cls, KfContent content, TextureFormat f, KfLayout l, int fetch, int method = 1, bool cbind = false) =>
            new KfVariant { Name = name, Class = cls, Content = content, Format = f, Layout = l, Fetch = fetch, Method = method, ScaleContentByCBind = cbind };

        private static List<KfVariant> FullGrid()
        {
            var list = new List<KfVariant>();
            foreach (TextureFormat f in new[] { TextureFormat.RGBAFloat, TextureFormat.RGBAHalf })
                foreach (int fetch in new[] { 0, 1 })
                    foreach (KfLayout l in new[] { KfLayout.Dense, KfLayout.UvIndex, KfLayout.Reorder })
                        list.Add(V($"S1_{(f == TextureFormat.RGBAFloat ? "f32" : "f16")}_{(fetch == 0 ? "load2" : "bilinear")}_{l}", "main", KfContent.S1, f, l, fetch));
            return list;
        }

        private static List<KfVariant> Short()
        {
            return new List<KfVariant>
            {
                V("S1_f32_load2_Dense", "main", KfContent.S1, TextureFormat.RGBAFloat, KfLayout.Dense, 0),
                V("S1_f16_bilinear_Reorder", "main", KfContent.S1, TextureFormat.RGBAHalf, KfLayout.Reorder, 1),
            };
        }

        private static IEnumerable<KfVariant> Controls(bool literal)
        {
            yield return V("NoSigma_constant_c_bind", "control", KfContent.S1, TextureFormat.RGBAFloat, KfLayout.Dense, 0, 2);
            yield return V("NoK_raw_delta", "control", KfContent.NoK, TextureFormat.RGBAFloat, KfLayout.Dense, 0);
            if (literal) yield return V("FableLiteral_K_with_c_bind", "control", KfContent.S1, TextureFormat.RGBAFloat, KfLayout.Dense, 0, 1, true);
        }

        public static IEnumerable<KfAccuracySpec> All(bool quick)
        {
            double[] keys5 = { -120, -60, 0, 45, 100 };
            var grid = FullGrid(); grid.AddRange(Controls(false));
            yield return new KfAccuracySpec
            {
                Name = "misaligned_10k", Rig = new KfRigOptions { MisalignedHead = true, SphereVertices = 10000 }, Keys = keys5, Start = -150, End = 150,
                Poses = MainPoses, ExtraPoses = new[] { KfPose.ExprFull50 }, Yaws = KfE1.StandardYaws(), Variants = grid, MultiCamera = true
            };
            if (quick) yield break;
            var c = Short(); c.AddRange(Controls(false));
            yield return new KfAccuracySpec
            {
                Name = "canonical_10k", Rig = new KfRigOptions { SphereVertices = 10000 }, Keys = keys5, Start = -150, End = 150,
                Poses = MainPoses, Yaws = KfE1.StandardYaws(), Variants = c, MultiCamera = true
            };
            var f = Short(); f.AddRange(Controls(true));
            yield return new KfAccuracySpec
            {
                Name = "fbx_scale100_10k", Rig = new KfRigOptions { MisalignedHead = true, ArmatureScale = 100, RendererScale = 100, SphereVertices = 10000 },
                Keys = keys5, Start = -150, End = 150, Poses = MainPoses, Yaws = KfE1.StandardYaws(), Variants = f
            };
            var wrapYaws = new List<KfYaw>();
            foreach (double k in new[] { 150.0, 180, 210 }) wrapYaws.Add(new KfYaw("key", k));
            foreach (double m in new[] { 135.0, 165, 195, 225, -165, -135 }) wrapYaws.Add(new KfYaw("mid", m));
            foreach (double m in new[] { 128.3, 157.9, 171.2, 203.4, -147.1, -126.6 }) wrapYaws.Add(new KfYaw("mid_generic", m));
            foreach (double b in new[] { 180.0, 210, 120, 240 }) { wrapYaws.Add(new KfYaw("boundary", b - 0.001, "b" + b)); wrapYaws.Add(new KfYaw("boundary", b + 0.001, "b" + b)); }
            foreach (double o in new[] { 100.0, -100, 0 }) wrapYaws.Add(new KfYaw("outside", o));
            yield return new KfAccuracySpec
            {
                Name = "wrap_pm180_10k", Rig = new KfRigOptions { MisalignedHead = true, SphereVertices = 10000 }, Keys = new[] { 150.0, 180, 210 }, Start = 120, End = 240,
                Poses = new[] { KfPose.Rest, KfPose.HeadYaw37, KfPose.Scale2 }, Yaws = wrapYaws.ToArray(), Variants = Short()
            };
            var bil = new List<KfVariant>();
            foreach (TextureFormat tf in new[] { TextureFormat.RGBAFloat, TextureFormat.RGBAHalf })
                foreach (int fetch in new[] { 0, 1 })
                    bil.Add(V($"S1_{(tf == TextureFormat.RGBAFloat ? "f32" : "f16")}_{(fetch == 0 ? "load2" : "bilinear")}_Dense", "main", KfContent.S1, tf, KfLayout.Dense, fetch));
            yield return new KfAccuracySpec
            {
                Name = "alternating_20mm_10k", Rig = new KfRigOptions { MisalignedHead = true, SphereVertices = 10000 }, Keys = keys5, Start = -150, End = 150,
                DeltaStyle = "alternating", Poses = new[] { KfPose.Rest, KfPose.Scale2 }, Yaws = KfE1.StandardYaws(), Variants = bil, BilinearPairs = true
            };
            var big = new List<KfVariant>
            {
                V("S1_f16_load2_Reorder", "main", KfContent.S1, TextureFormat.RGBAHalf, KfLayout.Reorder, 0),
                V("S1_f32_bilinear_UvIndex", "main", KfContent.S1, TextureFormat.RGBAFloat, KfLayout.UvIndex, 1),
            };
            var y9 = new List<KfYaw>();
            double[] keys9 = { -130, -100, -70, -35, 0, 30, 60, 95, 125 };
            foreach (double k in keys9) y9.Add(new KfYaw("key", k));
            foreach (double m in new[] { -140.0, -115, -50, 15, 77, 110, 137 }) y9.Add(new KfYaw("mid_generic", m));
            y9.Add(new KfYaw("outside", 170));
            yield return new KfAccuracySpec
            {
                Name = "misaligned_70k_9keys", Rig = new KfRigOptions { MisalignedHead = true, SphereVertices = 70000 }, Keys = keys9, Start = -150, End = 150,
                Poses = new[] { KfPose.Rest, KfPose.NeckHead, KfPose.Scale2 }, Yaws = y9.ToArray(), Variants = big
            };
        }
    }
}
