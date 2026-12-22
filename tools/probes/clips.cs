using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using MSCCoop;

// dev probe: every animation clip in memory, who plays it, and whether it animates the human skeleton
public static class Probe
{
    public static Action<string> L;
    public static void Run(Action<string> log) { L = log; var g = new GameObject("probe_clips"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<Clips>(); log("started"); }
    public static string P(Transform t) { string p = t.name; for (var x = t.parent; x != null; x = x.parent) p = x.name + "/" + p; return p; }
}

public class Clips : MonoBehaviour
{
    float t0 = -1f;
    void Update()
    {
        if (!Core.I.InGame || Core.I.PlayerRoot == null) return;
        if (t0 < 0f) { t0 = Time.realtimeSinceStartup; return; }
        if (Time.realtimeSinceStartup - t0 < 6f) return;
        var owners = new Dictionary<string, List<string>>();
        foreach (var a in Resources.FindObjectsOfTypeAll<Animation>())
        {
            if (a == null || a.gameObject.hideFlags != HideFlags.None) continue;
            bool human = a.transform.Find("pelvis") != null || a.transform.Find("skeleton/pelvis") != null || a.name == "skeleton";
            foreach (AnimationState st in a)
            {
                if (st.clip == null) continue;
                List<string> l; if (!owners.TryGetValue(st.clip.name, out l)) owners[st.clip.name] = l = new List<string>();
                l.Add((human ? "[HUMAN] " : "") + Probe.P(a.transform));
            }
        }
        Probe.L("clips on animation components: " + owners.Count);
        foreach (var kv in owners.OrderBy(k => k.Key))
        {
            var c = Resources.FindObjectsOfTypeAll<AnimationClip>().FirstOrDefault(x => x.name == kv.Key);
            Probe.L(kv.Key + " len=" + (c != null ? c.length.ToString("0.0") : "?") + " legacy=" + (c != null && c.legacy) + " | " + string.Join(" ; ", kv.Value.Distinct().Take(3).ToArray()));
        }
        var loose = Resources.FindObjectsOfTypeAll<AnimationClip>().Select(c => c.name).Where(n => !owners.ContainsKey(n)).Distinct().OrderBy(n => n).ToArray();
        Probe.L("clips loaded but not on a component: " + string.Join(", ", loose));
        Probe.L("done");
        Destroy(gameObject);
    }
}
