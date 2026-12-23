using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;

namespace MSCCoop
{
    // Small PlayMaker helpers: our own events/transitions and callback actions inside the game's FSMs.
    public static class FsmUtil
    {
        public class Hook : FsmStateAction
        {
            public Action action;
            public override void OnEnter()
            {
                try { if (action != null) action(); } catch (Exception e) { MSCCoop.Log.Error("fsm hook", e); }
                Finish();
            }
        }

        public static FsmEvent AddEvent(PlayMakerFSM fsm, string name)
        {
            var e = fsm.FsmEvents.FirstOrDefault(x => x.Name == name);
            if (e != null) return e;
            e = FsmEvent.GetFsmEvent(name);
            var list = fsm.FsmEvents.ToList(); list.Add(e);
            fsm.Fsm.Events = list.ToArray();
            return e;
        }

        public static void AddGlobalTransition(PlayMakerFSM fsm, FsmEvent ev, string toState)
        {
            if (fsm.FsmGlobalTransitions.Any(t => t.FsmEvent == ev)) return;
            var list = fsm.FsmGlobalTransitions.ToList();
            list.Add(new FsmTransition { FsmEvent = ev, ToState = toState });
            fsm.Fsm.GlobalTransitions = list.ToArray();
        }

        public static bool Insert(PlayMakerFSM fsm, string stateName, Action action, int index)
        {
            var st = fsm.FsmStates.FirstOrDefault(s => s.Name == stateName);
            if (st == null) return false;
            var list = st.Actions.ToList();
            var h = new Hook { action = action };
            if (index < 0 || index > list.Count) list.Add(h); else list.Insert(index, h);
            st.Actions = list.ToArray();
            return true;
        }

        // Replaying someone else's action: the game's sounds for it often play at the listener (the ratchet, clicks), so far
        // away they'd still be heard at full volume. Their sounds are left out beyond `range` meters (state and what it
        // runs into by itself).
        public static void FireQuiet(PlayMakerFSM fsm, string eventName, string state, float range)
        {
            var player = Core.I != null ? Core.I.PlayerRoot : null;
            bool far = player != null && (player.position - fsm.transform.position).magnitude > range;
            var off = new List<FsmStateAction>();
            if (far)
            {
                var visit = new HashSet<string>(); var q = new Queue<string>(); q.Enqueue(state);
                while (q.Count > 0 && visit.Count < 6)
                {
                    var sn = q.Dequeue(); if (!visit.Add(sn)) continue;
                    var st = fsm.FsmStates.FirstOrDefault(s => s.Name == sn); if (st == null) continue;
                    foreach (var a in st.Actions)
                        if (a != null && a.Enabled && (a.GetType().Name.StartsWith("MasterAudio") || a.GetType().Name.Contains("AudioPlay") || a.GetType().Name == "PlaySound")) { a.Enabled = false; off.Add(a); }
                    foreach (var tr in st.Transitions) if (tr.FsmEvent != null && tr.FsmEvent.Name == "FINISHED") q.Enqueue(tr.ToState);
                }
            }
            try { Fire(fsm, eventName); }
            finally { foreach (var a in off) a.Enabled = true; }
        }

        public static void Fire(PlayMakerFSM fsm, string eventName)
        {
            var e = fsm.FsmEvents.FirstOrDefault(x => x.Name == eventName);
            if (e != null) fsm.Fsm.Event(e);
        }
    }
}
