using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace KeyformGpuMin
{
    /// <summary>Windows Player entry point for the E2 attribute check, the bilinear precision check and the timing runs.
    /// Experiment-only component: it is never part of an uploaded avatar.</summary>
    public sealed class KfPlayerRunner : MonoBehaviour
    {
        private IEnumerator Start()
        {
            string output = KfEnv.Arg("-kfOutput", Path.Combine(Application.persistentDataPath, "kf-player"));
            string label = KfEnv.Arg("-kfLabel", "player");
            bool quick = KfEnv.Arg("-kfQuick", "0") == "1";
            bool e1Only = KfEnv.Arg("-kfStage", "default") == "e1";
            Directory.CreateDirectory(output);
            var log = new List<string> { "UTC " + DateTime.UtcNow.ToString("O"), KfEnv.Describe(), "label " + label };
            var e2 = new Csv(Path.Combine(output, "e2_attributes.csv"), KfAttributes.Header);
            var bil = new Csv(Path.Combine(output, "bilinear_precision.csv"), KfBilinear.Header);
            var perf = new Csv(Path.Combine(output, "perf.csv"), KfPerf.Header);
            bool failed = false;
            if (e1Only)
            {
                // E1 in the Windows Player (ROADMAP stage 2 asks for a Windows build): the first accuracy spec (quick = full variant grid).
                var agg = new Csv(Path.Combine(output, "e1_accuracy.csv"), KfE1.AggHeader);
                var pairs = new Csv(Path.Combine(output, "e1_continuity.csv"), KfE1.PairHeader);
                var cams = new Csv(Path.Combine(output, "e1_multicamera.csv"), KfE1.CamHeader);
                var bl = new Csv(Path.Combine(output, "e1_bilinear_vs_load.csv"), KfE1.BilinearHeader);
                foreach (KfAccuracySpec spec in KfSpecs.All(true))
                    yield return Guard(KfE1.Run(label, spec, Path.Combine(output, "keyform-files"), agg, pairs, cams, bl, log), output, log, () => failed = true);
                agg.Flush(); pairs.Flush(); cams.Flush(); bl.Flush();
                File.WriteAllLines(Path.Combine(output, "player_log.txt"), log);
                Application.Quit(failed ? 1 : 0);
                yield break;
            }
            yield return Guard(KfAttributes.Run(label, e2, log), output, log, () => failed = true);
            e2.Flush();
            if (!failed)
            {
                try { KfBilinear.Run(label, bil, log); } catch (Exception ex) { Fail(output, log, ex); failed = true; }
                bil.Flush();
            }
            if (!failed) yield return Guard(KfPerf.Run(label, perf, log, quick), output, log, () => failed = true);
            perf.Flush();
            File.WriteAllLines(Path.Combine(output, "player_log.txt"), log);
            Application.Quit(failed ? 1 : 0);
        }

        private static IEnumerator Guard(IEnumerator inner, string output, List<string> log, Action onFail)
        {
            while (true)
            {
                object current;
                try
                {
                    if (!inner.MoveNext()) yield break;
                    current = inner.Current;
                }
                catch (Exception ex)
                {
                    Fail(output, log, ex);
                    onFail();
                    yield break;
                }
                yield return current;
            }
        }

        private static void Fail(string output, List<string> log, Exception ex)
        {
            log.Add("HARNESS FAILED: " + ex);
            File.WriteAllText(Path.Combine(output, "HARNESS_FAILED.txt"), ex.ToString());
        }
    }
}
