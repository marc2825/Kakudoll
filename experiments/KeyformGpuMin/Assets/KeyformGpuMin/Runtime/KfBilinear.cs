using System;
using System.Collections.Generic;
using UnityEngine;

namespace KeyformGpuMin
{
    /// <summary>Directly measures the bilinear weight the sampler uses (G1-7): 4096 fractional positions between two texels.</summary>
    public static class KfBilinear
    {
        public const string Header = "context,format,axis,samples,distinct_weights,smallest_step,max_abs_weight_error,mean_abs_weight_error";

        public static void Run(string context, Csv csv, List<string> log)
        {
            Shader shader = Shader.Find("KeyformGpuMin/BilinearWeightProbe");
            if (shader == null) throw new InvalidOperationException("BilinearWeightProbe shader missing");
            var mat = new Material(shader);
            const int count = 4096;
            var rt = new RenderTexture(count, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point };
            rt.Create();
            var rb = new Texture2D(count, 1, TextureFormat.RGBAFloat, false, true);
            try
            {
                foreach (TextureFormat fmt in new[] { TextureFormat.RGBAFloat, TextureFormat.RGBAHalf })
                    foreach (bool vertical in new[] { false, true })
                    {
                        var tex = vertical ? new Texture2D(1, 2, fmt, false, true) : new Texture2D(2, 1, fmt, false, true);
                        tex.SetPixels(new[] { new Color(0, 0, 0, 0), new Color(1, 1, 1, 1) });
                        tex.Apply(false, false);
                        mat.SetTexture("_KdDelta", tex);
                        mat.SetFloat("_Count", count);
                        mat.SetFloat("_Vertical", vertical ? 1 : 0);
                        Graphics.Blit(null, rt, mat);
                        RenderTexture old = RenderTexture.active;
                        RenderTexture.active = rt;
                        rb.ReadPixels(new Rect(0, 0, count, 1), 0, 0);
                        rb.Apply(false, false);
                        RenderTexture.active = old;
                        Color[] px = rb.GetPixels();
                        var distinct = new SortedSet<float>();
                        double maxErr = 0, sumErr = 0;
                        for (int i = 0; i < count; ++i)
                        {
                            float f = (float)i / count;
                            distinct.Add(px[i].r);
                            double e = Math.Abs(px[i].r - f);
                            maxErr = Math.Max(maxErr, e); sumErr += e;
                        }
                        float prev = float.NaN, step = float.MaxValue;
                        foreach (float v in distinct) { if (!float.IsNaN(prev)) step = Math.Min(step, v - prev); prev = v; }
                        csv.Row(context, fmt, vertical ? "v" : "u", count, distinct.Count, step, maxErr, sumErr / count);
                        log.Add($"{context} bilinear {fmt} {(vertical ? "v" : "u")}: {distinct.Count} distinct weights, step {step:G6}, max |w - f| {maxErr:G6}");
                        UnityEngine.Object.DestroyImmediate(tex);
                    }
            }
            finally
            {
                rt.Release();
                UnityEngine.Object.DestroyImmediate(rt);
                UnityEngine.Object.DestroyImmediate(rb);
                UnityEngine.Object.DestroyImmediate(mat);
            }
        }
    }
}
