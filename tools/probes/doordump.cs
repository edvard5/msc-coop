using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using HutongGames.PlayMaker;

public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_doordump"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<DoorDump>(); log("started"); }
}

public class DoorDump : MonoBehaviour
{
    float t0 = -1f;
    static string Path(Transform t) { var s = t.name; while (t.parent != null) { t = t.parent; s = t.name + "/" + s; } return s; }
    void Update()
    {
        if (!MSCCoop.Core.I.InGame || MSCCoop.Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup; return; }
        if (Time.realtimeSinceStartup - t0 < 12f) return;
        var sb = new StringBuilder(); var seen = new System.Collections.Generic.HashSet<string>();
        foreach (var fsm in Resources.FindObjectsOfTypeAll<PlayMakerFSM>())
        {
            if (fsm.gameObject.hideFlags != HideFlags.None) continue;
            var p = Path(fsm.transform);
            if (p.IndexOf("door", StringComparison.OrdinalIgnoreCase) < 0) continue;
            if (p.StartsWith("TRAFFIC") || p.StartsWith("NPC_CARS") || p.Contains("(Clone)") || p.Contains("kg") || p.Contains("psi") || p.StartsWith("RCO_")) continue;
            if (!seen.Add(p + fsm.FsmName)) continue;
            fsm.Fsm.InitData();
            sb.AppendLine("== " + p + " [" + fsm.FsmName + "] active " + fsm.gameObject.activeInHierarchy + " start " + fsm.Fsm.StartState);
            foreach (var st in fsm.FsmStates)
            {
                sb.Append("  " + st.Name + ": " + string.Join(", ", st.Actions.Where(a => a != null).Select(a => a.GetType().Name).ToArray()));
                sb.AppendLine("  -> " + string.Join(", ", st.Transitions.Select(t => (t.FsmEvent != null ? t.FsmEvent.Name : "?") + ">" + t.ToState).ToArray()));
            }
        }
        File.WriteAllText("_MSCCoop_dev/doordump.txt", sb.ToString());
        Probe.L("done"); Destroy(gameObject);
    }
}
