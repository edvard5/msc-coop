using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEngine;
using HutongGames.PlayMaker;
using MSCCoop;

public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_stove"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<StoveDump>(); log("started"); }
}

public class StoveDump : MonoBehaviour
{
    float t0 = -1f;
    static string Path(Transform t) { var s = t.name; while (t.parent != null) { t = t.parent; s = t.name + "/" + s; } return s; }
    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup; return; }
        if (Time.realtimeSinceStartup - t0 < 12f) return;
        var sb = new StringBuilder();
        var tp = typeof(Interact).GetMethod("TouchesPlayer", BindingFlags.NonPublic | BindingFlags.Instance);
        foreach (var fsm in Resources.FindObjectsOfTypeAll<PlayMakerFSM>())
        {
            if (fsm.gameObject.hideFlags != HideFlags.None) continue;
            var p = Path(fsm.transform);
            fsm.Fsm.InitData();
            if (!fsm.FsmStates.Any(st => st.Name.ToLower().Contains("stove heat") || st.Name == "Steam" || st.Name.ToLower().Contains("loyly"))) continue;
            sb.AppendLine("== " + p + " [" + fsm.FsmName + "] active " + fsm.gameObject.activeInHierarchy);
            foreach (var gt in fsm.Fsm.GlobalTransitions) sb.AppendLine("  global " + (gt.FsmEvent != null ? gt.FsmEvent.Name : "?") + " > " + gt.ToState + " touchesPlayer=" + tp.Invoke(Core.I.interact, new object[] { fsm, gt.ToState }));
            foreach (var st in fsm.FsmStates)
                sb.AppendLine("  " + st.Name + ": " + string.Join(", ", st.Actions.Where(a => a != null).Select(a => a.GetType().Name).ToArray()) + " -> " + string.Join(", ", st.Transitions.Select(t => (t.FsmEvent != null ? t.FsmEvent.Name : "?") + ">" + t.ToState).ToArray()));
        }
        File.WriteAllText("_MSCCoop_dev/stovedump.txt", sb.ToString());
        Probe.L("done"); Destroy(gameObject);
    }
}
