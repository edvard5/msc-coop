using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HutongGames.PlayMaker;
using UnityEngine;

namespace MSCCoop
{
    // Developer scene dump (-coop-dump): characters, animations, items and the hand FSM -> _MSCCoop_dump.txt
    public static class Dump
    {
        public static bool Enabled = Array.IndexOf(Environment.GetCommandLineArgs(), "-coop-dump") >= 0;

        static string P(Transform t) { string p = t.name; for (var x = t.parent; x != null; x = x.parent) p = x.name + "/" + p; return p; }

        public static void Run()
        {
            var o = new List<string>();
            try
            {
                o.Add("== skinned meshes (scene, incl. inactive)");
                var smrs = Resources.FindObjectsOfTypeAll<SkinnedMeshRenderer>().Where(s => s.gameObject.hideFlags == HideFlags.None).ToList();
                foreach (var s in smrs.OrderBy(s => P(s.transform)))
                {
                    var anim = s.GetComponentInParent<Animation>() ?? s.transform.root.GetComponentsInChildren<Animation>(true).FirstOrDefault();
                    o.Add(P(s.transform) + " | active=" + s.gameObject.activeInHierarchy + " mesh=" + (s.sharedMesh ? s.sharedMesh.name + " v" + s.sharedMesh.vertexCount : "-") +
                          " bones=" + (s.bones != null ? s.bones.Length : 0) + " root=" + (s.rootBone ? P(s.rootBone) : "-") +
                          " mats=" + string.Join(",", s.sharedMaterials.Select(m => m ? m.name + "(" + (m.mainTexture ? m.mainTexture.name : "") + ")" : "-").ToArray()) +
                          (anim ? " anim@" + P(anim.transform) : ""));
                }
                o.Add("== animation components");
                foreach (var a in Resources.FindObjectsOfTypeAll<Animation>().Where(a => a.gameObject.hideFlags == HideFlags.None).OrderBy(a => P(a.transform)))
                {
                    var clips = new List<string>();
                    foreach (AnimationState st in a) clips.Add(st.name + ":" + st.length.ToString("0.0"));
                    if (clips.Count > 0 && a.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length > 0)
                        o.Add(P(a.transform) + " active=" + a.gameObject.activeInHierarchy + " clips=" + string.Join(" ", clips.ToArray()));
                }
                o.Add("== animators");
                foreach (var a in Resources.FindObjectsOfTypeAll<Animator>().Where(a => a.gameObject.hideFlags == HideFlags.None))
                    o.Add(P(a.transform) + " controller=" + (a.runtimeAnimatorController ? a.runtimeAnimatorController.name : "-") + " avatar=" + (a.avatar ? a.avatar.name : "-"));

                o.Add("== rigidbodies (active)");
                var rbs = UnityEngine.Object.FindObjectsOfType<Rigidbody>();
                o.Add("count " + rbs.Length + " by layer/tag: " + string.Join(", ", rbs.GroupBy(r => LayerMask.LayerToName(r.gameObject.layer) + "/" + r.gameObject.tag).OrderByDescending(g => g.Count()).Select(g => g.Key + "=" + g.Count()).ToArray()));
                foreach (var r in rbs.OrderBy(r => P(r.transform)))
                {
                    string id = "";
                    foreach (var f in r.GetComponents<PlayMakerFSM>())
                        if (f.FsmName == "Use") { var v = f.FsmVariables.StringVariables.FirstOrDefault(x => x.Name == "ID"); if (v != null) id = v.Value; }
                    o.Add(P(r.transform) + " | " + LayerMask.LayerToName(r.gameObject.layer) + "/" + r.gameObject.tag + " kin=" + r.isKinematic + " mass=" + r.mass +
                          (id != "" ? " ID=" + id : "") + " fsms=" + string.Join(",", r.GetComponents<PlayMakerFSM>().Select(f => f.FsmName).ToArray()));
                }

                o.Add("== hand");
                var pivot = FsmVariables.GlobalVariables.FindFsmGameObject("ItemPivot");
                if (pivot != null && pivot.Value != null)
                {
                    var par = pivot.Value.transform.parent;
                    o.Add("ItemPivot " + P(pivot.Value.transform) + "; parent children:");
                    for (int i = 0; i < par.childCount; i++)
                    {
                        var c = par.GetChild(i);
                        o.Add("  [" + i + "] " + c.name + " fsms=" + string.Join(",", c.GetComponents<PlayMakerFSM>().Select(f => f.FsmName).ToArray()));
                        foreach (var f in c.GetComponents<PlayMakerFSM>())
                        {
                            o.Add("     " + f.FsmName + " states: " + string.Join(", ", f.FsmStates.Select(s => s.Name).ToArray()));
                            o.Add("     vars: " + string.Join(", ", f.FsmVariables.GameObjectVariables.Select(v => "GO " + v.Name).Concat(f.FsmVariables.BoolVariables.Select(v => "bool " + v.Name)).ToArray()));
                        }
                    }
                }
                else o.Add("ItemPivot not set");

                o.Add("== walker hierarchy");
                var walkers = GameObject.Find("HUMANS");
                var kale = walkers != null ? walkers.transform.Find("Randomizer/Walkers/Kale") : null;
                if (kale != null) WalkPose(kale, 0, 14, o);
                o.Add("== PLAYER hierarchy (depth 6)");
                var pl = GameObject.Find("PLAYER");
                if (pl != null) Walk(pl.transform, 0, 6, o);
                o.Add("== roots");
                foreach (var g in UnityEngine.Object.FindObjectsOfType<GameObject>().Where(g => g.transform.parent == null).OrderBy(g => g.name))
                    o.Add(g.name + " children=" + g.transform.childCount);
            }
            catch (Exception e) { o.Add("dump failed: " + e); }
            File.WriteAllText("_MSCCoop_dump.txt", string.Join(Environment.NewLine, o.ToArray()));
            Log.Info("dump written, " + o.Count + " lines");
        }

        static void WalkPose(Transform t, int d, int max, List<string> o)
        {
            o.Add(new string(' ', d * 2) + t.name + (t.gameObject.activeSelf ? "" : " (off)") + " lp=" + t.localPosition.ToString("F3") + " le=" + t.localEulerAngles.ToString("F1") + " ls=" + t.localScale.ToString("F2") +
                  " [" + string.Join(",", t.GetComponents<Component>().Select(c => c ? (c is PlayMakerFSM ? "FSM:" + ((PlayMakerFSM)c).FsmName : c.GetType().Name) : "?").Where(n => n != "Transform").ToArray()) + "]");
            if (d >= max) return;
            for (int i = 0; i < t.childCount; i++) WalkPose(t.GetChild(i), d + 1, max, o);
        }

        static void Walk(Transform t, int d, int max, List<string> o)
        {
            o.Add(new string(' ', d * 2) + t.name + (t.gameObject.activeSelf ? "" : " (off)") + " [" + string.Join(",", t.GetComponents<Component>().Select(c => c ? c.GetType().Name : "?").Where(n => n != "Transform").ToArray()) + "]");
            if (d >= max) return;
            for (int i = 0; i < t.childCount; i++) Walk(t.GetChild(i), d + 1, max, o);
        }
    }
}
