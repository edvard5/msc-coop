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
        public float LastReplay = -100f;
        readonly Dictionary<PlayMakerFSM, HashSet<string>> targetsOf = new Dictionary<PlayMakerFSM, HashSet<string>>(); // what this game replays
        readonly HashSet<PlayMakerFSM> nearOnly = new HashSet<PlayMakerFSM>(); // replayed only for players close by (sauna steam)
        float lastInput = -100f;
        public bool PlayerActedRecently { get { return Time.realtimeSinceStartup - lastInput < 1.5f; } } // a press that isn't walking
        readonly HashSet<PlayMakerFSM> keyLikeFsms = new HashSet<PlayMakerFSM>();
        readonly HashSet<string> timerStates = new HashSet<string>();
        readonly Dictionary<string, float> lastSent = new Dictionary<string, float>();
        readonly Dictionary<string, int> repeats = new Dictionary<string, int>();
        public readonly Dictionary<PlayMakerFSM, float> ReplayedAt = new Dictionary<PlayMakerFSM, float>(); // for Spawns: objects made by a replay are copies
        readonly HashSet<PlayMakerFSM> replaying = new HashSet<PlayMakerFSM>();
        float nextScan = -1f;
        // NPCs, jobs, fires and the radio run on their own on every machine; the host's version wins: every state they
        // enter on the host is forced on the others
        static readonly HashSet<string> HostRoots = new HashSet<string> { "JOBS", "COPS", "KILJUGUY", "RADIO", "Radio", "PERAJARVI", "STRAWBERRYFIELD", "ChurchGrandma" };
        readonly Dictionary<int, PlayMakerFSM> hostFsms = new Dictionary<int, PlayMakerFSM>();
        readonly Dictionary<PlayMakerFSM, HashSet<string>> pressStates = new Dictionary<PlayMakerFSM, HashSet<string>>(); // reached by a click: anyone may send
        readonly Dictionary<PlayMakerFSM, int> sendCount = new Dictionary<PlayMakerFSM, int>();
        readonly Dictionary<PlayMakerFSM, float> mutedUntil = new Dictionary<PlayMakerFSM, float>();
        float countWindow;
        int hostStates;
        int hookedStates;
        GameObject playerRoot;

        void Start()
        {
            core = Core.I;
            core.net.On(Msg.Interact, OnInteract);
            core.net.On(Msg.HostState, OnHostState);
        }

        public void OnScene(bool inGame)
        {
            fsms.Clear(); targetsOf.Clear(); nearOnly.Clear(); keyLikeFsms.Clear(); timerStates.Clear(); lastSent.Clear(); repeats.Clear(); seen.Clear(); replaying.Clear(); hookedStates = 0;
            hostFsms.Clear(); sendCount.Clear(); mutedUntil.Clear(); hostStates = 0;
            nextScan = inGame ? Time.realtimeSinceStartup + 8f : -1f;
        }

        void Update()
        {
            // a fresh press of something that isn't walking (WASD, run, crouch, jump, arrows go on all the time)
            if (Input.anyKeyDown && !MovementKeyDown()) lastInput = Time.realtimeSinceStartup;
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
                try
                {
                    if (IsHostMirrored(fsm)) HookHost(fsm);
                    else if (Hook(fsm)) newFsms++;
                }
                catch (Exception e) { Log.Info("interact " + fsm.name + "/" + fsm.FsmName + ": " + e.Message); }
            }
            if (hostStates > 0 && hostFsms.Count > 0 && newFsms >= 0) { }
            if (hookedStates > before) Log.Info("host-run objects: " + hostFsms.Count + " (" + hostStates + " states)");
            if (hookedStates > before) Log.Info("interactions: +" + newFsms + " objects, " + (hookedStates - before) + " states (total " + fsms.Count + " objects, " + hookedStates + " states)");
        }

        // the ignition key is held, not clicked, and the starter follows it: mirror all of their states
        static readonly KeyCode[] MoveKeys = { KeyCode.W, KeyCode.A, KeyCode.S, KeyCode.D, KeyCode.LeftShift, KeyCode.RightShift, KeyCode.LeftControl, KeyCode.Space,
            KeyCode.UpArrow, KeyCode.DownArrow, KeyCode.LeftArrow, KeyCode.RightArrow, KeyCode.Q, KeyCode.Z, KeyCode.C, KeyCode.Tab };
        static bool MovementKeyDown()
        {
            if (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2)) return false;
            foreach (var k in MoveKeys) if (Input.GetKeyDown(k)) return true;
            return false;
        }

        // the same step arriving again and again (a timer someone's game sends): not replayed for a minute
        readonly Dictionary<string, List<float>> recvTimes = new Dictionary<string, List<float>>();
        readonly Dictionary<string, float> floodMuted = new Dictionary<string, float>();
        bool Flooding(int id, string state)
        {
            var key = id + ":" + state; float now = Time.realtimeSinceStartup, until;
            if (floodMuted.TryGetValue(key, out until) && now < until) return true;
            List<float> l; if (!recvTimes.TryGetValue(key, out l)) recvTimes[key] = l = new List<float>();
            l.Add(now); l.RemoveAll(t => now - t > 6f);
            if (l.Count > 4) { floodMuted[key] = now + 60f; l.Clear(); Log.Info("ignoring " + state + " on " + id + " for a minute: it keeps coming (a timer, not a player)"); return true; }
            return false;
        }

        static bool IsKeyLike(PlayMakerFSM fsm)
        {
            return fsm.gameObject.name.StartsWith("Ignition") || fsm.FsmName == "Starter" || fsm.gameObject.name == "Starter";
        }

        bool IsHostMirrored(PlayMakerFSM fsm)
        {
            var root = fsm.transform.root.name;
            if (HostRoots.Contains(root)) return true;
            if (fsm.FsmName.Contains("Fire") || fsm.gameObject.name.Contains("Fire")) return true; // fireplaces, grills, garbage barrel, house fire
            if (Ids.KeyOf(fsm.transform).Contains("/Telephone")) return true; // incoming calls are random on each machine: the host's ring
            return false;
        }

        void HookHost(PlayMakerFSM fsm)
        {
            fsm.Fsm.InitData();
            var states = fsm.FsmStates.Select(s => s.Name).Where(n => !IsHoverState(n) && !TouchesPlayer(fsm, n)).ToList();
            if (states.Count == 0) return;
            int id = Ids.Of(fsm.transform, "host:" + fsm.FsmName);
            if (hostFsms.ContainsKey(id)) return;
            hostFsms[id] = fsm;
            pressStates[fsm] = InputTargets(fsm);
            foreach (var st in states)
            {
                string state = st;
                FsmUtil.AddGlobalTransition(fsm, FsmUtil.AddEvent(fsm, "MSCCOOP_H_" + state), state);
                FsmUtil.Insert(fsm, state, () => HostEntered(id, fsm, state), 0);
                hostStates++; hookedStates++;
            }
        }

        void HostEntered(int id, PlayMakerFSM fsm, string state)
        {
            if (replaying.Remove(fsm) || !core.net.InLobby) return;
            // only what a player does: timers and the game's own logic (milk spoiling, loading) run in every game anyway.
            // The ignition key is held while cranking: its steps count while any key is down.
            bool keyLike = keyLikeFsms.Contains(fsm);
            if (keyLike ? !Input.anyKey && Time.realtimeSinceStartup - lastInput > 1.5f : Time.realtimeSinceStartup - lastInput > 1.5f) return;
            // a step that keeps coming back by itself (a timer) even right after presses: never sent again
            var sk = id + ":" + state;
            if (timerStates.Contains(sk)) return;
            float prev;
            if (!keyLike && lastSent.TryGetValue(sk, out prev) && Time.realtimeSinceStartup - prev < 3f && lastInput < prev)
            {
                int n; repeats.TryGetValue(sk, out n); repeats[sk] = ++n;
                if (n >= 3) { timerStates.Add(sk); Log.Info("not sending " + fsm.gameObject.name + " -> " + state + " any more: it runs by itself"); return; }
            }
            lastSent[sk] = Time.realtimeSinceStartup;
            // what a replay runs into by itself (the key's State 1 -> State 2 -> Start) is theirs, not ours: don't echo it
            float at; if (ReplayedAt.TryGetValue(fsm, out at) && Time.realtimeSinceStartup - at < 0.4f) return;
            HashSet<string> press;
            if (!core.net.IsHost && !(pressStates.TryGetValue(fsm, out press) && press.Contains(state))) return; // only the host runs these, except what a player clicks
            // FSMs that loop every frame would flood the network: mute them for a while
            float now = Time.realtimeSinceStartup;
            if (now > countWindow) { countWindow = now + 2f; sendCount.Clear(); }
            float until; if (mutedUntil.TryGetValue(fsm, out until) && now < until) return;
            int c; sendCount.TryGetValue(fsm, out c); sendCount[fsm] = ++c;
            if (c > 10) { mutedUntil[fsm] = now + 30f; if (Dev.Enabled) Log.Info("muted busy " + fsm.gameObject.name + "/" + fsm.FsmName); return; }
            var w = core.net.Writer(Msg.HostState); w.Write(id); w.Write(state); core.net.SendAll(w, true);
        }

        void OnHostState(Member m, BinaryReader r)
        {
            int id = r.ReadInt32(); string state = r.ReadString();
            PlayMakerFSM fsm;
            if (fsms.TryGetValue(id, out fsm) && fsm != null && !keyLikeFsms.Contains(fsm) && Flooding(id, state)) return;
            if (!hostFsms.TryGetValue(id, out fsm) || fsm == null) return;
            HashSet<string> press;
            if (!m.IsHost && !(pressStates.TryGetValue(fsm, out press) && press.Contains(state))) return;
            if (fsm.ActiveStateName == state) return;
            // already there (it got here by itself from their previous step): running it again would e.g. start the engine twice
            float last; bool recent = ReplayedAt.TryGetValue(fsm, out last) && Time.realtimeSinceStartup - last < 1f;
            if (recent && fsm.ActiveStateName == state) return;
            // only what this game itself counts as a player action (an older or different version may send more)
            HashSet<string> allowed;
            if (targetsOf.TryGetValue(fsm, out allowed) && !allowed.Contains(state)) return;
            if (nearOnly.Contains(fsm))
            {
                if (core.PlayerRoot == null || (core.PlayerRoot.position - fsm.transform.position).magnitude > 6f) return;
            }
            // checked again now: some of what a state acts on is only filled in while the game runs (not when it was hooked)
            else if (TouchesPlayer(fsm, state)) { Log.Info("not replaying " + fsm.gameObject.name + " -> " + state + ": it would act on this player"); return; }
            replaying.Add(fsm);
            ReplayedAt[fsm] = LastReplay = Time.realtimeSinceStartup;
            if (!fsm.enabled) fsm.enabled = true;
            FsmUtil.Fire(fsm, "MSCCOOP_H_" + state);
        }

        HashSet<string> InputTargets(PlayMakerFSM fsm)
        {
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
            return targets;
        }

        bool Hook(PlayMakerFSM fsm)
        {
            fsm.Fsm.InitData();
            var targets = new HashSet<string>(); var allPress = new HashSet<string>();
            if (IsKeyLike(fsm)) { keyLikeFsms.Add(fsm); foreach (var st in fsm.FsmStates) targets.Add(st.Name); }
            // the sauna stove: the player's thrown water hits its trigger, which gets an event (no press of its own) and
            // makes the steam (hiss, the blur of whoever is in the sauna). The others replay it if they're in there too.
            var forced = new HashSet<string>();
            if (fsm.FsmName == "Steam" || fsm.name == "StoveTrigger")
            {
                foreach (var gt in fsm.Fsm.GlobalTransitions) if (!string.IsNullOrEmpty(gt.ToState)) forced.Add(gt.ToState);
                if (forced.Count > 0) nearOnly.Add(fsm);
            }
            foreach (var st in fsm.FsmStates)
            {
                var inputEvents = new HashSet<string>();
                foreach (var a in st.Actions)
                    if (a != null && IsInput(a))
                        foreach (var ev in PressEvents(a)) inputEvents.Add(ev);
                if (inputEvents.Count == 0) continue;
                allPress.UnionWith(inputEvents);
                foreach (var tr in st.Transitions)
                    if (tr.FsmEvent != null && inputEvents.Contains(tr.FsmEvent.Name) && !string.IsNullOrEmpty(tr.ToState)) targets.Add(tr.ToState);
            }
            ExpandDoorStates(fsm, targets);
            ExpandHeld(fsm, targets, allPress);
            targets.RemoveWhere(t => IsHoverState(t) || TouchesPlayer(fsm, t));
            targets.UnionWith(forced);
            if (targets.Count == 0) return false;
            int id = Ids.Of(fsm.transform, "fsm:" + fsm.FsmName);
            if (fsms.ContainsKey(id)) { if (fsms[id] != fsm) Log.Info("interact: same id twice " + Ids.KeyOf(fsm.transform) + "/" + fsm.FsmName); return false; }
            fsms[id] = fsm;
            targetsOf[fsm] = new HashSet<string>(targets);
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

        // A click often goes to a check first: a door's "Check position" picks "Open door" or "Close door", the shower's
        // "Check water" picks the tap or the shower head. Check states are skipped as hover-like, so follow them through
        // to what they pick and hook that. Nothing that pays or charges money is replayed.
        static void ExpandDoorStates(PlayMakerFSM fsm, HashSet<string> targets)
        {
            var decisions = targets.Where(t => IsDecision(fsm, t)).ToList();
            var queue = new Queue<string>(targets.Where(IsHoverState).Concat(decisions));
            foreach (var d in decisions) targets.Remove(d); // replay what it decided (ON / OFF), never the toggle itself
            var seen = new HashSet<string>();
            while (queue.Count > 0 && seen.Count < 12)
            {
                var st = fsm.FsmStates.FirstOrDefault(x => x.Name == queue.Peek()); queue.Dequeue();
                if (st == null || !seen.Add(st.Name)) continue;
                foreach (var tr in st.Transitions)
                {
                    if (tr.FsmEvent == null || tr.FsmEvent.Name == "FINISHED" || string.IsNullOrEmpty(tr.ToState)) continue;
                    if (IsHoverState(tr.ToState) || IsDecision(fsm, tr.ToState)) { queue.Enqueue(tr.ToState); continue; }
                    var l = tr.ToState.ToLower();
                    if (l.Contains("buy") || l.Contains("pay") || l.Contains("money") || l.Contains("purchase") || UsesMoney(fsm, tr.ToState)) continue;
                    targets.Add(tr.ToState);
                }
            }
        }

        // a state that only looks at something and picks where to go (a switch's "is it on?"): replaying it on a game where
        // the answer differs would do the opposite, so its outcomes are what gets replayed
        static readonly HashSet<string> TestActions = new HashSet<string> { "BoolTest", "BoolNoneTrue", "BoolAllTrue", "BoolAnyTrue", "BoolChanged", "IntCompare", "FloatCompare",
            "StringCompare", "GetFsmBool", "GetFsmFloat", "GetFsmInt", "GetFsmString", "IntSwitch", "StringSwitch", "FsmStateSwitch", "Hook" };
        static bool IsDecision(PlayMakerFSM fsm, string state)
        {
            var st = fsm.FsmStates.FirstOrDefault(x => x.Name == state);
            if (st == null || st.Actions.Length == 0) return false;
            if (!st.Actions.All(a => a == null || TestActions.Contains(a.GetType().Name))) return false;
            return st.Transitions.Count(t => t.FsmEvent != null && t.FsmEvent.Name != "FINISHED" && !string.IsNullOrEmpty(t.ToState)) >= 2;
        }

        // does this state, or what it runs into by itself, touch the player's money?
        static bool UsesMoney(PlayMakerFSM fsm, string start)
        {
            var visit = new HashSet<string>(); var queue = new Queue<string>(); queue.Enqueue(start);
            while (queue.Count > 0 && visit.Count < 6)
            {
                string sn = queue.Dequeue();
                if (!visit.Add(sn)) continue;
                var st = fsm.FsmStates.FirstOrDefault(x => x.Name == sn);
                if (st == null) continue;
                foreach (var a in st.Actions)
                {
                    if (a == null) continue;
                    foreach (var f in a.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
                    {
                        var nv = f.GetValue(a) as NamedVariable;
                        if (nv != null && !string.IsNullOrEmpty(nv.Name) && nv.Name.IndexOf("Money", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                    }
                }
                foreach (var tr in st.Transitions) if (tr.FsmEvent != null && tr.FsmEvent.Name == "FINISHED") queue.Enqueue(tr.ToState);
            }
            return false;
        }

        // a press that has to be held (the windshield: hold the hit button 2 s): the state it ends in comes from a timer,
        // not a press, so on the other game it would never get there. Hook what the hooked states run into by a press event.
        static void ExpandHeld(PlayMakerFSM fsm, HashSet<string> targets, HashSet<string> pressEvents)
        {
            foreach (var t in targets.ToList())
            {
                var st = fsm.FsmStates.FirstOrDefault(x => x.Name == t);
                if (st == null) continue;
                foreach (var tr in st.Transitions)
                    if (tr.FsmEvent != null && pressEvents.Contains(tr.FsmEvent.Name) && !string.IsNullOrEmpty(tr.ToState) && !IsHoverState(tr.ToState) && !UsesMoney(fsm, tr.ToState))
                        targets.Add(tr.ToState);
            }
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
                else if (v is GameObject) go = (GameObject)v;
                else if (v is FsmEventTarget)
                {
                    // an event sent to something on the player (the helmet tells the player's head to show one)
                    var et = (FsmEventTarget)v;
                    if (et.target == FsmEventTarget.EventTarget.GameObject && et.gameObject != null && et.gameObject.OwnerOption == OwnerDefaultOption.SpecifyGameObject && et.gameObject.GameObject != null) go = et.gameObject.GameObject.Value;
                    else if (et.target == FsmEventTarget.EventTarget.GameObjectFSM && et.gameObject != null && et.gameObject.GameObject != null) go = et.gameObject.GameObject.Value;
                }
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
            FsmUtil.FireQuiet(fsm, "MSCCOOP_I_" + state, state, 30f);
            if (Dev.Enabled) Log.Info(m.Name + " used " + fsm.gameObject.name + " (" + fsm.FsmName + " -> " + state + ")");
        }
    }
}
