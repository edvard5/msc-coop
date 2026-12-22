using System;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using UnityEngine;
using MSCCoop;

// dev probe: the player's FSMs that react to keys or play voice sounds
public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_speech"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<Speech>(); log("started"); }
    public static string P(Transform t) { string p = t.name; for (var x = t.parent; x != null; x = x.parent) p = x.name + "/" + p; return p; }
}

public class Speech : MonoBehaviour
{
    float t0 = -1f;
    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup; return; }
        if (Time.realtimeSinceStartup - t0 < 6f) return;
        foreach (var fsm in Resources.FindObjectsOfTypeAll<PlayMakerFSM>())
        {
            if (fsm == null || fsm.gameObject.hideFlags != HideFlags.None || fsm.transform.root.name != "PLAYER") continue;
            fsm.Fsm.InitData();
            string text = "";
            foreach (var st in fsm.FsmStates)
                foreach (var a in st.Actions)
                {
                    if (a == null) continue;
                    string tn = a.GetType().Name, args = "";
                    foreach (var f in a.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
                    {
                        var v = f.GetValue(a);
                        string s = v is FsmString ? ((FsmString)v).Value : v is string ? (string)v : v is FsmEvent ? ((FsmEvent)v).Name : null;
                        if (!string.IsNullOrEmpty(s)) args += f.Name + "=" + s + " ";
                    }
                    text += "\n      " + st.Name + ": " + tn + " " + args;
                }
            bool interesting = text.Contains("cInput") || text.Contains("Key") || text.Contains("MasterAudio") || text.Contains("Sound") || text.ToLower().Contains("swear") || text.ToLower().Contains("speak");
            if (interesting) Probe.L(Probe.P(fsm.transform) + " [" + fsm.FsmName + "]" + text);
        }
        Probe.L("done");
        Destroy(gameObject);
    }
}
