using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using HutongGames.PlayMaker;
using MSCCoop;

// dev probe: every item in the game (lying around, in stock, inactive, templates) and how far the mod syncs it
public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_itemaudit"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<ItemAudit>(); log("started"); }
}

public class ItemAudit : MonoBehaviour
{
    float t0 = -1f;
    static string Path(Transform t) { var s = t.name; while (t.parent != null) { t = t.parent; s = t.name + "/" + s; } return s; }
    static object Field(object o, string n) { return o.GetType().GetField(n, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(o); }
    static string Base(string n) { n = n.Replace("(Clone)", "").Replace("(itemx)", "").Replace("(xxxxx)", ""); return Regex.Replace(n, @"[\s_]*\d+$", "").Trim().ToLower(); }

    static readonly string[] SpawnActs = { "CreateObject", "CreateEmptyObject", "Instantiate", "SpawnObject", "CreateObjectAtPosition" };
    static readonly string[] GoneActs = { "DestroyObject", "DestroySelf", "DestroyComponent" };

    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup; return; }
        if (Time.realtimeSinceStartup - t0 < 20f) return;
        try { Audit(); } catch (Exception e) { Probe.L("probe error: " + e); }
        Probe.L("done"); Destroy(gameObject);
    }

    void Audit()
    {
        var byRb = (IDictionary)Field(Core.I.items, "byRb");
        var hookedI = new HashSet<PlayMakerFSM>(((IDictionary)Field(Core.I.interact, "fsms")).Values.Cast<PlayMakerFSM>());
        var hookedS = new HashSet<PlayMakerFSM>(((IDictionary)Field(Core.I.spawns, "byFsm")).Keys.Cast<PlayMakerFSM>());
        int partsLayer = LayerMask.NameToLayer("Parts");

        // every item-like object, active or not, in the world or kept as a template
        var all = Resources.FindObjectsOfTypeAll<GameObject>().Where(g => g.hideFlags == HideFlags.None && g.transform.root.name != "PLAYER" &&
            (g.name.Contains("(itemx)") || g.tag == "ITEM" || (g.GetComponent<Rigidbody>() != null && (g.layer == partsLayer || g.tag == "PART")))).ToList();
        var sb = new StringBuilder();
        sb.AppendLine("ITEMS (" + all.Count + " objects) - base name | count | active | registered | where | fsm: states [spawns/destroys/activates] hooked");
        foreach (var grp in all.GroupBy(g => Base(g.name)).OrderBy(g => g.Key))
        {
            var objs = grp.ToList();
            int active = objs.Count(o => o.activeInHierarchy);
            int reg = objs.Count(o => { var rb = o.GetComponent<Rigidbody>(); return rb != null && byRb.Contains(rb); });
            var roots = string.Join(",", objs.Select(o => o.transform.parent == null ? "(root)" : o.transform.root.name).Distinct().Take(4).ToArray());
            sb.AppendLine("- " + grp.Key + " | " + objs.Count + " | " + active + " | " + reg + " | " + roots);
            var sample = objs.FirstOrDefault(o => o.activeInHierarchy) ?? objs[0];
            foreach (var fsm in sample.GetComponentsInChildren<PlayMakerFSM>(true))
            {
                fsm.Fsm.InitData();
                var notes = new List<string>();
                foreach (var st in fsm.FsmStates)
                {
                    var acts = st.Actions.Where(a => a != null).Select(a => a.GetType().Name).ToList();
                    var tags = new List<string>();
                    if (acts.Any(a => SpawnActs.Contains(a))) tags.Add("SPAWN");
                    if (acts.Any(a => GoneActs.Contains(a))) tags.Add("DESTROY");
                    if (acts.Any(a => a.Contains("ActivateGameObject"))) tags.Add("ACT");
                    if (acts.Any(a => a.Contains("AddForce") || a.Contains("Explosion"))) tags.Add("FORCE");
                    if (acts.Any(a => a.Contains("Particle"))) tags.Add("FX");
                    if (tags.Count > 0) notes.Add(st.Name + "[" + string.Join("/", tags.ToArray()) + "]");
                }
                // same FSM on another copy may be the hooked one: check any copy
                bool hi = objs.Any(o => o.GetComponentsInChildren<PlayMakerFSM>(true).Any(f => f.FsmName == fsm.FsmName && f.name == fsm.name && hookedI.Contains(f)));
                sb.AppendLine("    " + (fsm.gameObject == sample ? "" : fsm.name + "/") + fsm.FsmName + ": " + fsm.FsmStates.Length + " states " + string.Join(" ", notes.ToArray()) + (hi ? "  <interact>" : ""));
            }
        }

        // everything in the world that creates objects: which are hooked as spawners
        sb.AppendLine();
        sb.AppendLine("OBJECT CREATORS (FSM states with CreateObject) - path [fsm] state -> template | hooked");
        foreach (var fsm in Resources.FindObjectsOfTypeAll<PlayMakerFSM>())
        {
            if (fsm.gameObject.hideFlags != HideFlags.None) continue;
            fsm.Fsm.InitData();
            foreach (var st in fsm.FsmStates)
                foreach (var a in st.Actions)
                {
                    if (a == null || !SpawnActs.Contains(a.GetType().Name)) continue;
                    string tmpl = "?";
                    var f = a.GetType().GetField("gameObject");
                    var v = f != null ? f.GetValue(a) as FsmGameObject : null;
                    if (v != null) tmpl = v.Value != null ? v.Value.name : "(var " + v.Name + ")";
                    sb.AppendLine("  " + Path(fsm.transform) + " [" + fsm.FsmName + "] " + st.Name + " -> " + tmpl + (hookedS.Contains(fsm) ? "  <spawns>" : hookedI.Contains(fsm) ? "  <interact>" : "  NOT HOOKED"));
                }
        }

        // the player's own tools (axe, sledgehammer, fireworks in hand, ...)
        sb.AppendLine();
        sb.AppendLine("PLAYER HAND TOOLS");
        var player = GameObject.Find("PLAYER");
        if (player != null)
            foreach (var fsm in player.GetComponentsInChildren<PlayMakerFSM>(true))
            {
                var p = Path(fsm.transform).ToLower();
                if (p.Contains("hand") || p.Contains("axe") || p.Contains("hammer") || p.Contains("tool") || p.Contains("firework") || p.Contains("item"))
                    sb.AppendLine("  " + Path(fsm.transform) + " [" + fsm.FsmName + "] " + string.Join(", ", fsm.FsmStates.Select(s => s.Name).Take(12).ToArray()));
            }
        File.WriteAllText("_MSCCoop_dev/itemaudit.txt", sb.ToString());
    }
}
