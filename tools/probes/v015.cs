using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using HutongGames.PlayMaker;
using MSCCoop;

public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_v015"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<V015>(); log("started"); }
}

public class V015 : MonoBehaviour
{
    float t0 = -1f; int step;
    static string Path(Transform t) { var s = t.name; while (t.parent != null) { t = t.parent; s = t.name + "/" + s; } return s; }
    static string Act(FsmStateAction a)
    {
        var sb = new StringBuilder(a.GetType().Name);
        foreach (var fi in a.GetType().GetFields())
        {
            object v; try { v = fi.GetValue(a); } catch { continue; }
            string s = null;
            if (v is FsmString) s = ((FsmString)v).Value;
            else if (v is FsmEvent) s = ((FsmEvent)v).Name;
            else if (v is FsmOwnerDefault) { var o = (FsmOwnerDefault)v; s = o.OwnerOption == OwnerDefaultOption.UseOwner ? "owner" : o.GameObject != null ? (o.GameObject.Value != null ? Path(o.GameObject.Value.transform) : "var " + o.GameObject.Name) : null; }
            else if (v is FsmGameObject) s = ((FsmGameObject)v).Value != null ? Path(((FsmGameObject)v).Value.transform) : "var " + ((FsmGameObject)v).Name;
            else if (v is FsmBool) s = ((FsmBool)v).Name != "" ? ((FsmBool)v).Name : ((FsmBool)v).Value.ToString();
            else if (v is FsmFloat) s = ((FsmFloat)v).Name != "" ? ((FsmFloat)v).Name : ((FsmFloat)v).Value.ToString();
            if (!string.IsNullOrEmpty(s)) sb.Append(" " + fi.Name + "=" + s);
        }
        return sb.ToString();
    }
    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup; return; }
        float t = Time.realtimeSinceStartup - t0;
        if (step == 0 && t > 15f)
        {
            var sb = new StringBuilder();
            foreach (var tr in Resources.FindObjectsOfTypeAll<Transform>())
                if (tr.gameObject.hideFlags == HideFlags.None && tr.root.name == "PLAYER" && tr.name.ToLower().Contains("helmet"))
                    sb.AppendLine("PLAYER helmet obj: " + Path(tr) + " active " + tr.gameObject.activeSelf + " comps " + string.Join(",", tr.GetComponents<Component>().Select(c => c.GetType().Name).ToArray()));
            foreach (var fsm in Resources.FindObjectsOfTypeAll<PlayMakerFSM>())
            {
                if (fsm.gameObject.hideFlags != HideFlags.None) continue;
                var p = Path(fsm.transform);
                if (!(p.Contains("BatteryCharger") || p.StartsWith("ITEMS/helmet") || p.ToLower().Contains("charger"))) continue;
                fsm.Fsm.InitData();
                sb.AppendLine("== " + p + " [" + fsm.FsmName + "] active " + fsm.gameObject.activeInHierarchy);
                foreach (var st in fsm.FsmStates)
                {
                    sb.AppendLine("  " + st.Name + " -> " + string.Join(", ", st.Transitions.Select(x => (x.FsmEvent != null ? x.FsmEvent.Name : "?") + ">" + x.ToState).ToArray()));
                    foreach (var a in st.Actions) if (a != null) sb.AppendLine("      " + Act(a));
                }
            }
            var ch = GameObject.Find("YARD/Building/Garage/BatteryCharger");
            if (ch != null) foreach (var tr in ch.GetComponentsInChildren<Transform>(true)) sb.AppendLine("charger obj: " + Path(tr) + " active " + tr.gameObject.activeSelf);
            File.WriteAllText("_MSCCoop_dev/v015dump.txt", sb.ToString());
            Core.I.spawner.SetAllowed(true);
            Core.I.DevShow(5);
            step++;
        }
        else if (step == 1 && t > 22f) { Application.CaptureScreenshot("_MSCCoop_spawner.png"); step++; }
        else if (step == 2 && t > 24f) { Core.I.DevHide(); Probe.L("done"); Destroy(gameObject); }
    }
}
