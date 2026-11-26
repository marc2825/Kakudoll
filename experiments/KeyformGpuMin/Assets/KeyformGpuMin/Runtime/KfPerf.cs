using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using VLat.Core.Evaluation;

namespace KeyformGpuMin
{
    /// <summary>GPU / CPU time, GC and texture memory of the S1 + delta texture draw vs the same draw without Keyform code.</summary>
    public static class KfPerf
    {
        public const string Header = "context,vertices,keys,fraction,affected,format,fetch,layout,texture_w,texture_h,texture_bytes_formula,texture_runtime_bytes," +
            "gpu_ns_kf_median,gpu_ns_base_median,gpu_ns_diff_median,gpu_ns_kf_p90,gpu_ns_base_p90,render_cpu_ns_kf_median,render_cpu_ns_base_median," +
            "sync_ms_kf,sync_ms_base,gc_bytes_kf_loop,frames,recorder_valid,batched_us_per_draw_kf,batched_us_per_draw_base,batched_us_per_draw_diff," +
            "frame_timing_gpu_ms_kf,frame_timing_gpu_ms_base";

        private const int Frames = 90, Warmup = 8, SyncIterations = 30, BatchDraws = 64, BatchRepeats = 5;

        public static IEnumerator Run(string context, Csv csv, List<string> log, bool quick)
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            int[] sizes = quick ? new[] { 10000, 70000 } : new[] { 10000, 70000, 130000, 200000 };
            int[] keyCounts = quick ? new[] { 5 } : new[] { 3, 5, 9, 16 };
            float[] fractions = quick ? new[] { 0.10f } : new[] { 0.05f, 0.10f, 0.25f, 1.0f };
            Shader draw = Shader.Find("KeyformGpuMin/Draw");
            var rt = new RenderTexture(1024, 1024, 24, RenderTextureFormat.ARGB32) { antiAliasing = 1 };
            rt.Create();
            var one = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            Recorder rec = Recorder.Get("KfOpaque");
            rec.enabled = true;
            var gpuKf = new long[Frames]; var gpuBase = new long[Frames]; var cpuKf = new long[Frames]; var cpuBase = new long[Frames];
            var ftKf = new double[Frames]; var ftBase = new double[Frames];
            foreach (int size in sizes)
            {
                using (var rig = new KfRig(new KfRigOptions { MisalignedHead = true, SphereVertices = size }))
                {
                    var camGo = new GameObject("KfPerfCamera");
                    Camera cam = camGo.AddComponent<Camera>();
                    cam.enabled = false;   // rendered manually once per frame (batch-mode players do not render cameras by themselves)
                    cam.targetTexture = rt; cam.cullingMask = 1 << rig.Options.Layer; cam.fieldOfView = 30;
                    cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = Color.black;
                    cam.transform.position = KfE1.ViewPosition(rig, 25, 5) - rig.HeadProxy.position + rig.Root.transform.TransformPoint(KfRig.HeadPivot);
                    cam.transform.position = rig.Root.transform.TransformPoint(KfRig.HeadPivot) + (cam.transform.position - rig.Root.transform.TransformPoint(KfRig.HeadPivot)) * 0.6f;
                    cam.transform.LookAt(rig.Root.transform.TransformPoint(KfRig.HeadPivot));
                    var begin = new CommandBuffer { name = "KfBegin" }; begin.BeginSample("KfOpaque");
                    var end = new CommandBuffer { name = "KfEnd" }; end.EndSample("KfOpaque");
                    cam.AddCommandBuffer(CameraEvent.BeforeForwardOpaque, begin);
                    cam.AddCommandBuffer(CameraEvent.AfterForwardOpaque, end);
                    var kfMat = new Material(draw); var baseMat = new Material(draw);
                    baseMat.EnableKeyword("KD_OFF");
                    // calibration assumed from the measured H1 relation (timing does not depend on the values)
                    Matrix4x4 m0 = Matrix4x4.TRS(rig.HeadProxy.position, rig.HeadProxy.rotation, Vector3.one);
                    Vector4[] frame = KfBake.FrameRows(m0, rig.HeadProxy);
                    DMat q = KfBake.HeadQ(rig, m0, out double cBind);
                    int n = rig.Mesh.vertexCount;
                    try
                    {
                        foreach (int keys in keyCounts)
                            foreach (float fraction in fractions)
                            {
                                var select = new bool[n];
                                int take = Mathf.RoundToInt(fraction * n);
                                for (int i = 0; i < take; ++i) select[i] = true;
                                var yaws = new double[keys];
                                for (int k = 0; k < keys; ++k) yaws[k] = -140 + 280.0 * (k + 0.5) / keys;
                                var kf = new KfKeyform(n, yaws, -150, 150, KfKeyform.MakeDeltas(rig, keys, select, 0.01f, "smooth", 3));
                                Vector4[][] content = KfBake.Content(rig, kf, KfContent.S1, q, DMat.From(m0).AffineInverse());
                                var variants = new List<(TextureFormat f, int fetch, KfLayout l)> { (TextureFormat.RGBAHalf, 0, KfLayout.Reorder) };
                                if (!quick && size == 70000 && keys == 9 && Math.Abs(fraction - 0.10f) < 1e-6)
                                    foreach (TextureFormat f in new[] { TextureFormat.RGBAFloat, TextureFormat.RGBAHalf })
                                        foreach (int fetch in new[] { 0, 1 })
                                            foreach (KfLayout l in new[] { KfLayout.Dense, KfLayout.UvIndex, KfLayout.Reorder })
                                                if (!(f == TextureFormat.RGBAHalf && fetch == 0 && l == KfLayout.Reorder)) variants.Add((f, fetch, l));
                                foreach (var (fmt, fetch, layout) in variants)
                                {
                                    using (KfBaked baked = KfBake.Pack(rig, kf, content, layout, fmt))
                                    {
                                        baked.Apply(kfMat, kf, frame, 1, fetch, (float)cBind);
                                        baked.Apply(baseMat, kf, frame, 1, fetch, (float)cBind);
                                        rig.Smr.sharedMesh = baked.GpuMesh;
                                        for (int b = 0; b < rig.Mesh.blendShapeCount; ++b) rig.Smr.SetBlendShapeWeight(b, 0);
                                        long gc = 0;
                                        // ABA ordering: baseline, Keyform, baseline (second baseline is discarded; it only checks drift)
                                        rig.Smr.sharedMaterial = baseMat;
                                        for (int w = 0; w < Warmup; ++w) { cam.Render(); yield return null; }
                                        for (int f = 0; f < Frames; ++f) { cam.Render(); yield return null; gpuBase[f] = rec.gpuElapsedNanoseconds; cpuBase[f] = rec.elapsedNanoseconds; ftBase[f] = FrameGpuMs(); }
                                        rig.Smr.sharedMaterial = kfMat;
                                        for (int w = 0; w < Warmup; ++w) { cam.Render(); yield return null; }
                                        long before = GC.GetAllocatedBytesForCurrentThread();
                                        for (int f = 0; f < Frames; ++f) { cam.Render(); yield return null; gpuKf[f] = rec.gpuElapsedNanoseconds; cpuKf[f] = rec.elapsedNanoseconds; ftKf[f] = FrameGpuMs(); }
                                        gc = GC.GetAllocatedBytesForCurrentThread() - before;
                                        double batchKf = Batched(cam, rt, one, rig.Smr, kfMat), batchBase = Batched(cam, rt, one, rig.Smr, baseMat);
                                        double syncKf = SyncMs(cam, rt, one);
                                        rig.Smr.sharedMaterial = baseMat;
                                        double syncBase = SyncMs(cam, rt, one);
                                        long[] dk = (long[])gpuKf.Clone(), db = (long[])gpuBase.Clone();
                                        var diff = new long[Frames];
                                        for (int f = 0; f < Frames; ++f) diff[f] = gpuKf[f] - gpuBase[f];
                                        csv.Row(context, n, keys, fraction, kf.AffectedCount, fmt, fetch == 0 ? "load2" : "bilinear", layout, baked.Texture.width, baked.Texture.height,
                                            baked.TextureBytesFormula, Profiler.GetRuntimeMemorySizeLong(baked.Texture),
                                            Pct(dk, 0.5), Pct(db, 0.5), Pct(dk, 0.5) - Pct(db, 0.5), Pct(dk, 0.9), Pct(db, 0.9),
                                            Pct((long[])cpuKf.Clone(), 0.5), Pct((long[])cpuBase.Clone(), 0.5), syncKf, syncBase, gc, Frames, rec.isValid,
                                            batchKf, batchBase, batchKf - batchBase, PctD((double[])ftKf.Clone(), 0.5), PctD((double[])ftBase.Clone(), 0.5));
                                        rig.Smr.sharedMesh = rig.Mesh;
                                    }
                                }
                                log.Add($"{context} perf n={n} keys={keys} fraction={fraction}: done");
                            }
                    }
                    finally
                    {
                        UnityEngine.Object.DestroyImmediate(camGo);
                        UnityEngine.Object.DestroyImmediate(kfMat);
                        UnityEngine.Object.DestroyImmediate(baseMat);
                        begin.Release(); end.Release();
                    }
                }
            }
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
            UnityEngine.Object.DestroyImmediate(one);
        }

        /// <summary>Wall clock per Camera.Render with a GPU sync (1-pixel ReadPixels) after the batch.</summary>
        private static double SyncMs(Camera cam, RenderTexture rt, Texture2D one)
        {
            RenderTexture old = RenderTexture.active;
            RenderTexture.active = rt;
            one.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false);
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < SyncIterations; ++i) cam.Render();
            RenderTexture.active = rt;
            one.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false);
            sw.Stop();
            RenderTexture.active = old;
            return sw.Elapsed.TotalMilliseconds / SyncIterations;
        }

        private static readonly FrameTiming[] Timing = new FrameTiming[1];

        private static double FrameGpuMs()
        {
            FrameTimingManager.CaptureFrameTimings();
            return FrameTimingManager.GetLatestTimings(1, Timing) > 0 ? Timing[0].gpuFrameTime : double.NaN;
        }

        private static CommandBuffer batch;

        /// <summary>GPU-bound estimate: 64 draws of the same skinned renderer per command buffer, synchronised, microseconds per draw.</summary>
        private static double Batched(Camera cam, RenderTexture rt, Texture2D one, Renderer r, Material m)
        {
            cam.Render(); // skin this frame
            if (batch == null) batch = new CommandBuffer { name = "KfBatched" };
            batch.Clear();
            batch.SetRenderTarget(rt);
            batch.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);
            for (int i = 0; i < BatchDraws; ++i) batch.DrawRenderer(r, m, 0, 0);
            RenderTexture old = RenderTexture.active;
            RenderTexture.active = rt;
            one.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false);
            double best = double.MaxValue;
            for (int rep = 0; rep < BatchRepeats; ++rep)
            {
                var sw = Stopwatch.StartNew();
                Graphics.ExecuteCommandBuffer(batch);
                one.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false);
                sw.Stop();
                best = Math.Min(best, sw.Elapsed.TotalMilliseconds * 1000.0 / BatchDraws);
            }
            RenderTexture.active = old;
            return best;
        }

        private static double PctD(double[] v, double p)
        {
            Array.Sort(v);
            int i = (int)Math.Round(p * (v.Length - 1));
            return v[i];
        }

        private static double Pct(long[] v, double p)
        {
            Array.Sort(v);
            int i = (int)Math.Round(p * (v.Length - 1));
            return v[i];
        }
    }
}
