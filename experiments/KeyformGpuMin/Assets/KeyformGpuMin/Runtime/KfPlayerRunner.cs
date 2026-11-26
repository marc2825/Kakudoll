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
            Directory.CreateDirectory(output);
            var log = new List<string> { "UTC " + DateTime.UtcNow.ToString("O"), KfEnv.Describe(), "label " + label };
            var e2 = new Csv(Path.Combine(output, "e2_attributes.csv"), KfAttributes.Header);
            var bil = new Csv(Path.Combine(output, "bilinear_precision.csv"), KfBilinear.Header);
            var perf = new Csv(Path.Combine(output, "perf.csv"), KfPerf.Header);
            bool failed = false;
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
