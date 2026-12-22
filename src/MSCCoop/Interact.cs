using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using UnityEngine;

namespace MSCCoop
{
    // Everything you can use in My Summer Car is a PlayMaker FSM waiting for a click or key and then going to another
    // state: switches, dashboard buttons, ignition, horn, doors, radio, TV, stove, sauna, fireplace, shop counter...
    // Every state the game enters because of player input is hooked; when it is entered on your game, the other games
    // drive their copy of the same FSM into the same state.
    // Not replicated: states that act on the player themselves (entering a car, sleeping, the effect of eating on your
    // hunger, teleports), and the FSMs other parts of the mod sync already (parts, bolts, the hand, speech).
    public class Interact : MonoBehaviour
    {
        static readonly HashSet<string> SkipFsms = new HashSet<string> { "Assembly", "Assemble", "Removal", "Screw", "PickUp", "PlayerTrigger", "Speech", "PlayerFunctions", "Strafe" };
        // on-screen menus and pages are each player's own: options, console, photo mode, parts catalog, notepad, lotto...
        static readonly HashSet<string> SkipRoots = new HashSet<string> { "PLAYER", "Systems", "Sheets", "NoClip", "GUI" };
        Core core;
        readonly Dictionary<int, PlayMakerFSM> fsms = new Dictionary<int, PlayMakerFSM>();
        readonly HashSet<PlayMakerFSM> seen = new HashSet<PlayMakerFSM>();
        readonly HashSet<PlayMakerFSM> replaying = new HashSet<PlayMakerFSM>();
        float nextScan = -1f;
        int hookedStates;
        GameObject playerRoot;

        void Start()
        {
            core = Core.I;
            core.net.On(Msg.Interact, OnInteract);
        }

        public void OnScene(bool inGame)
        {
            fsms.Clear(); seen.Clear(); replaying.Clear(); hookedStates = 0;
            nextScan = inGame ? Time.realtimeSinceStartup + 8f : -1f;
        }

        void Update()
        {
            if (nextScan < 0f || Time.realtimeSinceStartup < nextScan) return;
            nextScan = Time.realtimeSinceStartup + 20f; // objects spawned later (shop items etc.)
            try { Scan(); } catch (Exception e) { Log.Error("Interact.Scan", e); }
        }

        void Scan()
        {
            if (playerRoot == null) { var p = GameObject.Find("PLAYER"); playerRoot = p; }
            int before = hookedStates, newFsms = 0;
            foreach (var fsm in Resources.FindObjectsOfTypeAll<PlayMakerFSM>())
            {
                if (fsm == null || !seen.Add(fsm)) continue;
                if (fsm.gameObject.hideFlags != HideFlags.None || SkipFsms.Contains(fsm.FsmName)) continue;
                var root = fsm.transform.root;
                if (SkipRoots.Contains(root.name) || root.name.StartsWith("MSCCoop")) continue;
                if (Ids.KeyOf(fsm.transform).Contains("/COMPUTER/SYSTEM/")) continue; // the games on the home computer: keyboard input of whoever sits there
                try { if (Hook(fsm)) newFsms++; } catch (Exception e) { Log.Info("interact " + fsm.name + "/" + fsm.FsmName + ": " + e.Message); }
            }
            if (hookedStates > before) Log.Info("interactions: +" + newFsms + " objects, " + (hookedStates - before) + " states (total " + fsms.Count + " objects, " + hookedStates + " states)");
        }

        bool Hook(PlayMakerFSM fsm)
        {
            fsm.Fsm.InitData();
            var targets = new HashSet<string>();
            foreach (var st in fsm.FsmStates)
            {
                var inputEvents = new HashSet<string>();
                foreach (var a in st.Actions)
                    if (a != null && IsInput(a))
                        foreach (var ev in PressEvents(a)) inputEvents.Add(ev);
                if (inputEvents.Count == 0) continue;
                foreach (var tr in st.Transitions)
                    if (tr.FsmEvent != null && inputEvents.Contains(tr.FsmEvent.Name) && !string.IsNullOrEmpty(tr.ToState)) targets.Add(tr.ToState);
            }
            targets.RemoveWhere(t => IsHoverState(t) || TouchesPlayer(fsm, t));
            if (targets.Count == 0) return false;
            int id = Ids.Of(fsm.transform, "fsm:" + fsm.FsmName);
            if (fsms.ContainsKey(id)) { if (fsms[id] != fsm) Log.Info("interact: same id twice " + Ids.KeyOf(fsm.transform) + "/" + fsm.FsmName); return false; }
            fsms[id] = fsm;
            if (Dev.Enabled) try { System.IO.File.AppendAllText("_MSCCoop_dev/interactions.txt", Ids.KeyOf(fsm.transform) + " [" + fsm.FsmName + "] " + string.Join(", ", targets.ToArray()) + "\n"); } catch { }
            foreach (var t in targets)
            {
                string state = t;
                FsmUtil.AddGlobalTransition(fsm, FsmUtil.AddEvent(fsm, "MSCCOOP_I_" + state), state);
                FsmUtil.Insert(fsm, state, () => Entered(id, fsm, state), 0);
                hookedStates++;
            }
            return true;
        }

        static bool IsInput(FsmStateAction a)
        {
            string n = a.GetType().Name;
            return n.Contains("MouseButton") || n.Contains("MousePick") || n.StartsWith("GetButton") || n.StartsWith("GetKey") || n.StartsWith("AnyKey")
                || n.StartsWith("CInputGetButton") || n.StartsWith("CInputGetKey");
        }

        // only presses count (button/key down, click on an object); releases and hovering are not actions
        static IEnumerable<string> PressEvents(FsmStateAction a)
        {
            string tn = a.GetType().Name;
            bool downAction = tn.Contains("Down") || tn.StartsWith("AnyKey");
            if (tn.Contains("Up") && !tn.Contains("Down")) yield break;
            foreach (var f in a.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (f.FieldType != typeof(FsmEvent)) continue;
                string fn = f.Name.ToLower();
                if (!downAction && !fn.Contains("down") && !fn.Contains("press")) continue;
                var e = f.GetValue(a) as FsmEvent;
                if (e != null && !string.IsNullOrEmpty(e.Name)) yield return e.Name;
            }
        }

        static bool IsHoverState(string s)
        {
            string l = s.ToLower();
            return l.StartsWith("wait") || l.StartsWith("mouse") || l.StartsWith("get scroll") || l.StartsWith("check") || l.StartsWith("delay");
        }

        // does this state, or what it runs into on its own (FINISHED chain), act on the player?
        bool TouchesPlayer(PlayMakerFSM fsm, string start)
        {
            var visit = new HashSet<string>(); var queue = new Queue<string>(); queue.Enqueue(start);
            while (queue.Count > 0 && visit.Count < 6)
            {
                string sn = queue.Dequeue();
                if (!visit.Add(sn)) continue;
                var st = fsm.FsmStates.FirstOrDefault(x => x.Name == sn);
                if (st == null) continue;
                foreach (var a in st.Actions) if (a != null && ActsOnPlayer(a)) return true;
                foreach (var tr in st.Transitions) if (tr.FsmEvent != null && tr.FsmEvent.Name == "FINISHED") queue.Enqueue(tr.ToState);
            }
            return false;
        }

        bool ActsOnPlayer(FsmStateAction a)
        {
            foreach (var f in a.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                object v; try { v = f.GetValue(a); } catch { continue; }
                if (v == null) continue;
                GameObject go = null;
                if (v is FsmGameObject) go = ((FsmGameObject)v).Value;
                else if (v is FsmOwnerDefault) { var od = (FsmOwnerDefault)v; if (od.OwnerOption == OwnerDefaultOption.SpecifyGameObject && od.GameObject != null) go = od.GameObject.Value; }
                if (go != null && playerRoot != null && go.transform.root == playerRoot.transform) return true;
                var nv = v as NamedVariable;
                if (nv != null && !string.IsNullOrEmpty(nv.Name) && nv.Name.StartsWith("Player") && nv.Name != "PlayerMoney" && IsGlobal(nv)) return true;
            }
            return false;
        }

        static bool IsGlobal(NamedVariable nv)
        {
            var g = PlayMakerGlobals.Instance.Variables;
            return g.GetVariable(nv.Name) == nv;
        }

        // ---------------- network ----------------
        void Entered(int id, PlayMakerFSM fsm, string state)
        {
            if (replaying.Remove(fsm) || !core.net.InLobby) return;
            var w = core.net.Writer(Msg.Interact); w.Write(id); w.Write(state); core.net.SendAll(w, true);
        }

        void OnInteract(Member m, BinaryReader r)
        {
            int id = r.ReadInt32(); string state = r.ReadString();
            PlayMakerFSM fsm;
            if (!fsms.TryGetValue(id, out fsm) || fsm == null) { Log.Info("interaction from " + m.Name + " on unknown object " + id + " (" + state + ")"); return; }
            replaying.Add(fsm);
            if (!fsm.enabled) fsm.enabled = true;
            FsmUtil.Fire(fsm, "MSCCOOP_I_" + state);
            if (Dev.Enabled) Log.Info(m.Name + " used " + fsm.gameObject.name + " (" + fsm.FsmName + " -> " + state + ")");
        }
    }
}
