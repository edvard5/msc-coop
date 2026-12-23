using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HutongGames.PlayMaker;
using UnityEngine;

namespace MSCCoop
{
    // Car parts: attaching a part to its trigger ("Assembly"/"Assemble" FSMs on the mount points) and detaching it
    // ("Removal" FSM on the part) run on everyone's game. Each FSM is hooked; when it fires locally we tell the
    // others, who drive their own copy of the same FSM through the same state.
    public class Parts : MonoBehaviour
    {
        const string AssembleEvent = "MSCCOOP_ASSEMBLE", RemoveEvent = "MSCCOOP_REMOVE";
        readonly Dictionary<int, PlayMakerFSM> assemblers = new Dictionary<int, PlayMakerFSM>();
        readonly Dictionary<int, PlayMakerFSM> removers = new Dictionary<int, PlayMakerFSM>(); // keyed by the part's object id
        readonly HashSet<PlayMakerFSM> replaying = new HashSet<PlayMakerFSM>();
        readonly Dictionary<int, PlayMakerFSM> bolts = new Dictionary<int, PlayMakerFSM>();
        Core core;
        float setupAt = -1f;
        public bool Ready { get; private set; }

        void Start()
        {
            core = Core.I;
            core.net.On(Msg.PartAssemble, OnAssemble);
            core.net.On(Msg.PartRemove, OnRemove);
            core.net.On(Msg.BoltStep, OnBolt);
        }

        public void OnScene(bool inGame)
        {
            assemblers.Clear(); removers.Clear(); replaying.Clear(); bolts.Clear(); hooked.Clear(); Ready = false;
            setupAt = inGame ? Time.realtimeSinceStartup + 6f : -1f; // after the save has spawned and placed the parts
        }

        void Update()
        {
            if (setupAt > 0f && Time.realtimeSinceStartup > setupAt)
            {
                setupAt = Time.realtimeSinceStartup + 10f; // again and again: parts made later (a tire on a rim, unpacked, spawned) too
                try { Setup(); } catch (Exception e) { Log.Error("Parts.Setup", e); }
            }
        }

        readonly HashSet<PlayMakerFSM> hooked = new HashSet<PlayMakerFSM>();

        void Setup()
        {
            int a = 0, rm = 0, b = 0, failed = 0;
            foreach (var fsm in Resources.FindObjectsOfTypeAll<PlayMakerFSM>())
            {
                if (fsm == null || fsm.gameObject.hideFlags != HideFlags.None || fsm.transform.root.name == "PLAYER" || !hooked.Add(fsm)) continue;
                string n = fsm.FsmName;
                try
                {
                    if (n == "Assembly" || n == "Assemble") { if (HookAssemble(fsm)) a++; else Skipped(fsm, ref failed); }
                    else if (n == "Removal") { if (HookRemove(fsm)) rm++; else Skipped(fsm, ref failed); }
                    else if (n == "Screw") { if (HookBolt(fsm)) b++; else Skipped(fsm, ref failed); }
                }
                catch (Exception e) { failed++; Log.Info("part fsm " + Ids.KeyOf(fsm.transform) + "/" + n + ": " + e.Message); }
            }
            Ready = true;
            if (a + rm + b == 0) return;
            Log.Info("parts: " + a + " mount points, " + rm + " removable parts, " + b + " bolts hooked" + (failed > 0 ? ", " + failed + " skipped" : ""));
        }

        // not hooked: named in the log with its states, so the ones that matter (an engine mount) can be looked at
        void Skipped(PlayMakerFSM fsm, ref int failed)
        {
            failed++;
            int id = Ids.Of(fsm.transform, fsm.FsmName);
            if (assemblers.ContainsKey(id) || removers.ContainsKey(Ids.Of(fsm.gameObject))) return; // a second FSM on something already hooked
            Log.Info("part fsm not synced: " + Ids.KeyOf(fsm.transform) + " [" + fsm.FsmName + "] states: " + string.Join(", ", fsm.FsmStates.Select(st => st.Name).ToArray()));
        }

        bool HookAssemble(PlayMakerFSM fsm)
        {
            fsm.Fsm.InitData();
            var first = fsm.FsmStates.Length > 0 ? fsm.FsmStates[0] : null;
            var tr = first != null ? first.Transitions.FirstOrDefault(t => t.EventName.Contains("ASSEMBL")) : null;
            var states = fsm.FsmStates.Where(s => s.Name.ToLower().Contains("assemble")).Select(s => s.Name).ToList();
            string target = tr != null ? tr.ToState : states.FirstOrDefault();
            if (target == null) return false; // wiring mounts have no "Part": they attach their own wire (part id 0)
            if (!states.Contains(target)) states.Add(target);
            int id = Ids.Of(fsm.transform, fsm.FsmName);
            if (assemblers.ContainsKey(id)) return false;
            assemblers[id] = fsm;
            FsmUtil.AddGlobalTransition(fsm, FsmUtil.AddEvent(fsm, AssembleEvent), target);
            foreach (var s in states.Distinct()) FsmUtil.Insert(fsm, s, () => Assembled(Ids.Of(fsm.transform, fsm.FsmName), fsm), 0);
            return true;
        }

        bool HookRemove(PlayMakerFSM fsm)
        {
            fsm.Fsm.InitData();
            var first = fsm.FsmStates.Length > 0 ? fsm.FsmStates[0] : null;
            var tr = first != null ? first.Transitions.FirstOrDefault(t => t.EventName.Contains("REMOV")) : null;
            string target = tr != null ? tr.ToState : (fsm.FsmStates.Any(s => s.Name == "Remove part") ? "Remove part" : null);
            if (target == null) return false;
            int id = Ids.Of(fsm.gameObject);
            if (removers.ContainsKey(id)) return false;
            removers[id] = fsm;
            FsmUtil.AddGlobalTransition(fsm, FsmUtil.AddEvent(fsm, RemoveEvent), target);
            FsmUtil.Insert(fsm, target, () => Removed(Ids.Of(fsm.gameObject), fsm), 0);
            return true;
        }

        // bolts: every step of tightening/loosening is the FSM entering a "Screw..." / "Unscrew..." state
        bool HookBolt(PlayMakerFSM fsm)
        {
            fsm.Fsm.InitData();
            var steps = fsm.FsmStates.Select(st => st.Name).Where(n => n.StartsWith("Screw") || n.StartsWith("Unscrew") || n.StartsWith("Rotate") || n.StartsWith("Adjust") || n == "INCREASE" || n == "DECREASE").ToList(); // bolts, camshaft gear, distributor
            if (steps.Count == 0) return false;
            int id = Ids.Of(fsm.transform, "Screw");
            if (bolts.ContainsKey(id)) return false;
            bolts[id] = fsm;
            for (int i = 0; i < steps.Count; i++)
            {
                byte step = (byte)i; string state = steps[i];
                FsmUtil.AddGlobalTransition(fsm, FsmUtil.AddEvent(fsm, "MSCCOOP_" + state.ToUpper()), state);
                FsmUtil.Insert(fsm, state, () => BoltTurned(Ids.Of(fsm.transform, "Screw"), fsm, step, state), 0);
            }
            return true;
        }

        void BoltTurned(int id, PlayMakerFSM fsm, byte step, string state)
        {
            if (replaying.Remove(fsm) || !core.net.InLobby) return;
            var w = core.net.Writer(Msg.BoltStep); w.Write(id); w.Write(state); core.net.SendAll(w, true);
        }

        void OnBolt(Member m, BinaryReader r)
        {
            int id = r.ReadInt32(); string state = r.ReadString();
            PlayMakerFSM fsm;
            if ((!bolts.TryGetValue(id, out fsm) || fsm == null) && (!Rekey() || !bolts.TryGetValue(id, out fsm) || fsm == null)) { Log.Info("bolt from " + m.Name + ": unknown bolt " + id); return; }
            replaying.Add(fsm);
            if (!fsm.enabled) fsm.enabled = true;
            FsmUtil.FireQuiet(fsm, "MSCCOOP_" + state.ToUpper(), state, 8f); // the ratchet only for who's next to it
        }

        // ---------------- local -> network ----------------
        void Assembled(int id, PlayMakerFSM fsm)
        {
            if (replaying.Remove(fsm) || !core.net.InLobby) return;
            var part = fsm.FsmVariables.FindFsmGameObject("Part");
            string slot = "Part";
            // some mounts keep what they take under another name (the engine mounts): the one holding a known item
            if (part == null || part.Value == null)
                foreach (var gv in fsm.FsmVariables.GameObjectVariables)
                    if (gv.Value != null && gv.Value != fsm.gameObject && core.items.IdOf(gv.Value) != 0) { part = gv; slot = gv.Name; break; }
            int partId = part != null && part.Value != null ? Ids.Of(part.Value) : 0;
            // no part: the game connects this by itself (wiring harness ends when the dash goes in), in every game alike;
            // only a player's own click is sent
            if (partId == 0 && (fsm.transform.name.StartsWith("Harness") || !core.interact.PlayerActedRecently)) return;
            var w = core.net.Writer(Msg.PartAssemble); w.Write(id); w.Write(partId); w.Write(slot); core.net.SendAll(w, true);
            Log.Info("attached " + (part != null && part.Value != null ? part.Value.name : "?") + " -> " + fsm.transform.name);
        }

        void Removed(int id, PlayMakerFSM fsm)
        {
            if (replaying.Remove(fsm) || !core.net.InLobby) return;
            var w = core.net.Writer(Msg.PartRemove); w.Write(id); core.net.SendAll(w, true);
            Log.Info("detached " + fsm.gameObject.name);
        }

        // ids can change after hooking (a copy takes the id the other game gave it): file everything under its id as it is now
        float lastRekey = -10f;
        bool Rekey()
        {
            if (Time.realtimeSinceStartup - lastRekey < 1f) return false;
            lastRekey = Time.realtimeSinceStartup;
            try { Setup(); } catch { }
            Rebuild(assemblers, f => Ids.Of(f.transform, f.FsmName));
            Rebuild(removers, f => Ids.Of(f.gameObject));
            Rebuild(bolts, f => Ids.Of(f.transform, "Screw"));
            return true;
        }
        static void Rebuild(Dictionary<int, PlayMakerFSM> d, Func<PlayMakerFSM, int> idOf)
        {
            var all = d.Values.Where(f => f != null).Distinct().ToList();
            d.Clear();
            foreach (var f in all) { int id = idOf(f); if (!d.ContainsKey(id)) d[id] = f; }
        }

        // ---------------- network -> local ----------------
        void OnAssemble(Member m, BinaryReader r)
        {
            int id = r.ReadInt32(), partId = r.ReadInt32(); string slot = r.ReadString();
            PlayMakerFSM fsm;
            if ((!assemblers.TryGetValue(id, out fsm) || fsm == null) && (!Rekey() || !assemblers.TryGetValue(id, out fsm) || fsm == null)) { Log.Info("attach from " + m.Name + ": unknown mount point " + id); return; }
            GameObject part = partId != 0 ? Ids.Find(partId) : null;
            if (partId != 0 && part == null) { Log.Info("attach from " + m.Name + ": unknown part " + partId + " for " + fsm.transform.name); return; }
            var partVar = fsm.FsmVariables.FindFsmGameObject(slot);
            if (part != null && partVar != null)
            {
                core.items.Release(part); // stop playing back its movement: the FSM takes it from here
                partVar.Value = part;
            }
            replaying.Add(fsm);
            if (!fsm.enabled) fsm.enabled = true;
            FsmUtil.Fire(fsm, AssembleEvent);
            Log.Info(m.Name + " attached " + (part != null ? part.name : "?") + " -> " + fsm.transform.name);
        }

        void OnRemove(Member m, BinaryReader r)
        {
            int id = r.ReadInt32();
            PlayMakerFSM fsm;
            if ((!removers.TryGetValue(id, out fsm) || fsm == null) && (!Rekey() || !removers.TryGetValue(id, out fsm) || fsm == null)) { Log.Info("detach from " + m.Name + ": unknown part " + id); return; }
            replaying.Add(fsm);
            FsmUtil.Fire(fsm, RemoveEvent);
            Log.Info(m.Name + " detached " + fsm.gameObject.name);
        }
    }

    // Stable object ids, the same on every machine (joiners load the host's save). The first id an object gets is
    // kept, so a part keeps its id after it is detached and moved elsewhere in the hierarchy.
    public static class Ids
    {
        static readonly Dictionary<GameObject, int> ids = new Dictionary<GameObject, int>();
        static readonly Dictionary<int, GameObject> objs = new Dictionary<int, GameObject>();
        static readonly Dictionary<int, string> keys = new Dictionary<int, string>();
        public static string KeyFor(int id) { string k; return keys.TryGetValue(id, out k) ? k : "?"; }

        public static void Clear() { ids.Clear(); objs.Clear(); keys.Clear(); bound.Clear(); }

        public static int Of(GameObject g)
        {
            int id;
            if (ids.TryGetValue(g, out id)) return id;
            string key = KeyOf(g.transform);
            id = Fnv(key);
            for (int n = 1; objs.ContainsKey(id) && objs[id] != g; n++) id = Fnv(key + "#" + n);
            ids[g] = id; objs[id] = g; keys[id] = key;
            return id;
        }

        public static int Of(Transform t, string suffix) { return Fnv(KeyOf(t) + "|" + suffix); }

        // a copy made for another player's new object takes the id their game gave it, for everything (attach, remove, bolts)
        static readonly Dictionary<GameObject, int> bound = new Dictionary<GameObject, int>();
        public static void Set(GameObject g, int id)
        {
            if (g == null || id == 0) return;
            bound[g] = id;
            int old;
            if (ids.TryGetValue(g, out old) && old != id) { objs.Remove(old); Log.Info("ids: " + g.name + " now " + id + " (was " + old + ")"); }
            GameObject other;
            if (objs.TryGetValue(id, out other) && other != null && other != g) ids.Remove(other);
            ids[g] = id; objs[id] = g; keys[id] = KeyOf(g.transform);
        }

        public static GameObject Find(int id) { GameObject g; return objs.TryGetValue(id, out g) && g != null ? g : null; }

        public static string KeyOf(Transform t)
        {
            foreach (var f in t.GetComponents<PlayMakerFSM>())
                if (f.FsmName == "Use")
                {
                    var v = f.FsmVariables.StringVariables.FirstOrDefault(x => x.Name == "ID");
                    if (v != null && !string.IsNullOrEmpty(v.Value)) return "id:" + v.Value;
                }
            var parts = new List<string>();
            for (var x = t; x != null; x = x.parent)
            {
                // inside a part with a shared id: named from that part, the same in every game
                int fid;
                if (bound.TryGetValue(x.gameObject, out fid)) { parts.Insert(0, "obj:" + fid); break; }
                int idx = 0;
                if (x.parent != null)
                    for (int i = 0; i < x.GetSiblingIndex(); i++) if (x.parent.GetChild(i).name == x.name) idx++;
                parts.Insert(0, idx == 0 ? x.name : x.name + "[" + idx + "]");
            }
            return string.Join("/", parts.ToArray());
        }

        public static int Fnv(string s) { uint h = 2166136261u; foreach (char c in s) { h ^= c; h *= 16777619; } return (int)h; }
    }
}
