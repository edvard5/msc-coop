using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEngine;
using HutongGames.PlayMaker;
using MSCCoop;

// what a death leaves on the camera and the player: everything recorded before, the player stung to death, compared after
public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_deathfx"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<DeathFx>(); log("started"); }
}

public class DeathFx : MonoBehaviour
{
    float t0 = -1f; int step; string before;
    static string Path(Transform t) { var s = t.name; while (t.parent != null) { t = t.parent; s = t.name + "/" + s; } return s; }

    static string Snapshot()
    {
        var sb = new StringBuilder();
        var player = GameObject.Find("PLAYER");
        foreach (var tr in player.GetComponentsInChildren<Transform>(true))
        {
            sb.AppendLine("obj " + Path(tr) + " active=" + tr.gameObject.activeSelf + " pos=" + tr.localPosition.ToString("F2") + " scale=" + tr.localScale.ToString("F2"));
            foreach (var c in tr.GetComponents<Component>())
            {
                if (c == null || c is Transform) continue;
                var b = c as Behaviour; var line = "  " + Path(tr) + " " + c.GetType().Name + (b != null ? " enabled=" + b.enabled : "");
                if (c is Camera) { var cam = (Camera)c; line += " fov=" + cam.fieldOfView + " far=" + cam.farClipPlane + " near=" + cam.nearClipPlane; }
                if (b != null && c.GetType().Namespace != "HutongGames.PlayMaker" && !(c is PlayMakerFSM))
                    foreach (var f in c.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
                        if (f.FieldType == typeof(float) || f.FieldType == typeof(bool) || f.FieldType == typeof(int)) { try { line += " " + f.Name + "=" + f.GetValue(c); } catch { } }
                if (c is PlayMakerFSM) line += " [" + ((PlayMakerFSM)c).FsmName + "] state=" + ((PlayMakerFSM)c).ActiveStateName;
                sb.AppendLine(line);
            }
        }
        foreach (var v in FsmVariables.GlobalVariables.FloatVariables) sb.AppendLine("gfloat " + v.Name + "=" + v.Value.ToString("F2"));
        foreach (var v in FsmVariables.GlobalVariables.BoolVariables) sb.AppendLine("gbool " + v.Name + "=" + v.Value);
        sb.AppendLine("RenderSettings fog=" + RenderSettings.fog + " fogDensity=" + RenderSettings.fogDensity + " ambient=" + RenderSettings.ambientLight + " timeScale=" + Time.timeScale);
        return sb.ToString();
    }

    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup; return; }
        float t = Time.realtimeSinceStartup - t0;
        try
        {
            if (step == 0 && t > 18f)
            {
                before = Snapshot();
                Application.CaptureScreenshot("_MSCCoop_fx_before.png");
                // stung badly: the game's own allergy takes it from here
                FsmVariables.GlobalVariables.FindFsmFloat("PlayerAllergy").Value = 100f;
                step++;
            }
            else if (step == 1 && (t > 60f || Core.I.Log_Died))
            {
                Probe.L("died by itself: " + Core.I.Log_Died + " at " + t.ToString("0") + " s");
                if (!Core.I.Log_Died)
                {
                    // the game didn't kill: as the wasp does
                    var fsm = Resources.FindObjectsOfTypeAll<PlayMakerFSM>().First(f => f.FsmName == "Activate Dead Body" && f.name == "Death" && f.gameObject.hideFlags == HideFlags.None);
                    fsm.FsmVariables.FindFsmBool("Wasp").Value = true; fsm.gameObject.SetActive(true);
                }
                step++; t0 = Time.realtimeSinceStartup - 1000f;
            }
            else if (step == 2 && t > 1006f)
            {
                var after = Snapshot();
                var a = before.Split('\n'); var b = after.Split('\n');
                var setA = new System.Collections.Generic.HashSet<string>(a);
                var diff = b.Where(x => !setA.Contains(x)).ToList();
                File.WriteAllText("_MSCCoop_dev/deathfx_diff.txt", "AFTER (changed lines):\n" + string.Join("\n", diff.ToArray()) + "\n\nBEFORE (those lines):\n" + string.Join("\n", a.Where(x => !new System.Collections.Generic.HashSet<string>(b).Contains(x)).ToArray()));
                Probe.L(diff.Count + " lines changed by the death");
                Application.CaptureScreenshot("_MSCCoop_fx_after.png");
                step++;
            }
            else if (step == 3 && t > 1009f) { Probe.L("done"); Destroy(gameObject); }
        }
        catch (Exception e) { Probe.L("probe error: " + e); Destroy(gameObject); }
    }
}
