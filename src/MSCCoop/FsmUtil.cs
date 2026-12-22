using System;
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

        public static void Fire(PlayMakerFSM fsm, string eventName)
        {
            var e = fsm.FsmEvents.FirstOrDefault(x => x.Name == eventName);
            if (e != null) fsm.Fsm.Event(e);
        }
    }
}
