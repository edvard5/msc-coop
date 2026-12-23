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
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_multidump"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<MultiDump>(); log("started"); }
}

public class MultiDump : MonoBehaviour
{
    float t0 = -1f;
    static string Path(Transform t) { var s = t.name; while (t.parent != null) { t = t.parent; s = t.name + "/" + s; } return s; }
    static readonly string[] Keys = { "shower", "piss", "urin", "death", "dead", "grave", "window", "glass", "crack", "windshield", "breakable" };

    static string Act(FsmStateAction a)
    {
        var sb = new StringBuilder(a.GetType().Name);
        foreach (var f in a.GetType().GetFields())
        {
            object v; try { v = f.GetValue(a); } catch { continue; }
            string s = null;
            if (v is FsmString) s = ((FsmString)v).Value;
            else if (v is FsmEvent) s = ((FsmEvent)v).Name;
            else if (v is FsmOwnerDefault) { var o = (FsmOwnerDefault)v; s = o.OwnerOption == OwnerDefaultOption.UseOwner ? "owner" : o.GameObject != null && o.GameObject.Value != null ? o.GameObject.Value.name : null; }
            else if (v is FsmGameObject) s = ((FsmGameObject)v).Value != null ? ((FsmGameObject)v).Value.name : ((FsmGameObject)v).Name;
            else if (v is FsmBool) s = ((FsmBool)v).Name != "" ? ((FsmBool)v).Name : ((FsmBool)v).Value.ToString();
            else if (v is FsmFloat) s = ((FsmFloat)v).Name != "" ? ((FsmFloat)v).Name : ((FsmFloat)v).Value.ToString();
            if (!string.IsNullOrEmpty(s)) sb.Append(" " + f.Name + "=" + s);
        }
        return sb.ToString();
    }

    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup; return; }
        if (Time.realtimeSinceStartup - t0 < 15f) return;
        var sb = new StringBuilder();
        try
        {
            foreach (var fsm in Resources.FindObjectsOfTypeAll<PlayMakerFSM>())
            {
                if (fsm.gameObject.hideFlags != HideFlags.None) continue;
                var p = Path(fsm.transform); var pl = (p + "/" + fsm.FsmName).ToLower();
                fsm.Fsm.InitData();
                bool hit = Keys.Any(k => pl.Contains(k)) || fsm.FsmStates.Any(s => Keys.Any(k => s.Name.ToLower().Contains(k)));
                if (!hit || p.StartsWith("TRAFFIC") || p.StartsWith("NPC_CARS") || p.Contains("RALLY/Spectators") || p.Contains("COMPUTER")) continue;
                sb.AppendLine("== " + p + " [" + fsm.FsmName + "] active " + fsm.gameObject.activeInHierarchy);
                foreach (var st in fsm.FsmStates)
                {
                    sb.AppendLine("  " + st.Name + " -> " + string.Join(", ", st.Transitions.Select(t => (t.FsmEvent != null ? t.FsmEvent.Name : "?") + ">" + t.ToState).ToArray()));
                    foreach (var a in st.Actions) if (a != null) sb.AppendLine("      " + Act(a));
                }
            }
            sb.AppendLine("=== BOAT");
            var boat = GameObject.Find("BOAT");
            if (boat != null)
            {
                sb.AppendLine("vehicle root: " + Core.I.vehicles.IsVehicleRoot(boat.transform));
                foreach (var rb in boat.GetComponentsInChildren<Rigidbody>(true)) sb.AppendLine("  rb " + Path(rb.transform) + " layer " + LayerMask.LayerToName(rb.gameObject.layer) + " tag " + rb.tag + " kin " + rb.isKinematic + " active " + rb.gameObject.activeInHierarchy);
            }
            sb.AppendLine("roots named like boat: " + string.Join(", ", Resources.FindObjectsOfTypeAll<Transform>().Where(t => t.parent == null && t.gameObject.hideFlags == HideFlags.None && t.name.ToLower().Contains("boat")).Select(t => t.name).ToArray()));
        }
        catch (Exception e) { sb.AppendLine("error " + e); }
        File.WriteAllText("_MSCCoop_dev/multidump.txt", sb.ToString());
        Probe.L("done"); Destroy(gameObject);
    }
}
